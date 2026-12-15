using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Common;
using Microsoft.SemanticKernel;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.AzureSearchPlugins
{
    // The CALENDAR capability an admin ticks on an agent. Whoever ticks it brings their own idea of
    // what a calendar tool does — who is free, when should we hold this, how many fit in a morning,
    // when will I finish — and all of those are fair readings of the word. So this is a small family
    // of answers over one subject (time, the working day, and optionally people), not one feature
    // with the rest bolted on:
    //
    //  * WorkOutTiming   — the arithmetic alone. No record, no config, no calendars, no network.
    //  * SuggestMeetingTimes — when to hold something, narrowed by attendees' diaries when the
    //    record can name them, and still answered from office hours alone when it cannot.
    //    ("Who is busy when" questions route through here too — the standalone availability
    //    checker was retired 2026-08-24: suggestions answer the same question with bookable
    //    times, and one tool fewer is one guess fewer for the model.)
    //
    // Three deliberate design points:
    //
    //  * Checking diaries is an ENHANCEMENT, never a prerequisite. Most screens carry a date and a
    //    duration; very few carry a list of people with mailboxes on them. A screen that cannot name
    //    its people still gets a timetable, and is told plainly that nobody's availability went into
    //    it. (Getting this backwards made the tool work on exactly one screen.)
    //
    //  * NO tool takes an email address. A "check this mailbox" argument would let any chat user
    //    probe any calendar in the tenant — the server holds APPLICATION credentials, so Microsoft
    //    will not stop it and the boundary has to be here. People come from the record the user has
    //    open (keys off the URL, COMP_CODE forced to the session's).
    //
    //  * The model never does time arithmetic. The tools return fully computed answers; the model
    //    presents them and relays what could not be read. (LLMs are unreliable at timetable maths,
    //    and a computed answer is checkable.)
    public class CalendarPlugin
    {
        // Calendar diagnostics — OFF by default (entries carry names and meeting times). Enable
        // with MECWISE_CAL_LOG=1 + app-pool restart, or the LOGGING_ON.txt flag file.
        private static readonly bool CalLogEnabled =
            Environment.GetEnvironmentVariable("MECWISE_CAL_LOG") == "1" ||
            string.Equals(Environment.GetEnvironmentVariable("MECWISE_CAL_LOG"), "true", StringComparison.OrdinalIgnoreCase) ||
            PluginLogs.FlagFileOn;

        private static void Log(string message)
        {
            if (CalLogEnabled) PluginLogs.Write("[Calendar] " + message);
        }

        // One client for all calls, per-request headers only — DefaultRequestHeaders mutation on a
        // shared client is not thread-safe (same reasoning as ClaudeAIService).
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

        // App-only token cache: client-credentials tokens are app-wide, not per-user.
        private static readonly object _tokenLock = new object();
        private static string _cachedToken;
        private static DateTime _cachedTokenExpiryUtc = DateTime.MinValue;

        // ---- server-side notepad for suggestions ----
        // The Proposal payloads only exist inside one turn's tool result; the model's memory of
        // them is prose, which it is forbidden to turn back into times. So suggestions are kept
        // HERE, keyed to user + record, and the propose tool fetches them by window start — the
        // same pattern as the form plugin's answer notepad. 30 minutes is plenty for a decision;
        // after that the agent is told to refresh the suggestions.
        // NOT CacheHelper: this deployment runs CacheEnabled=false, under which CacheHelper.Add
        // returns true while storing NOTHING (found the hard way — propose could never see what
        // suggest had just stored). A private static dictionary has no such off-switch.
        private const int SuggestMinutes = 30;
        private static readonly object _suggestLock = new object();
        private static readonly Dictionary<string, Tuple<DateTime, string>> _suggestStore =
            new Dictionary<string, Tuple<DateTime, string>>();

        private static string SuggestKey(string comp, string user, string scrnId, string scrnParam)
            => $"{comp}|{user}|{scrnId}|{scrnParam}";

        internal static JObject TryGetSuggestions(string comp, string user, string scrnId, string scrnParam)
        {
            string key = SuggestKey(comp, user, scrnId, scrnParam);
            lock (_suggestLock)
            {
                Tuple<DateTime, string> entry;
                if (!_suggestStore.TryGetValue(key, out entry))
                {
                    Log("suggestion lookup MISS: " + key);
                    return null;
                }
                if ((DateTime.UtcNow - entry.Item1).TotalMinutes > SuggestMinutes)
                {
                    _suggestStore.Remove(key);
                    Log("suggestion lookup EXPIRED: " + key);
                    return null;
                }
                Log("suggestion lookup HIT: " + key);
                try { return JObject.Parse(entry.Item2); } catch { return null; }
            }
        }

        private static void StoreSuggestions(string comp, string user, string scrnId, string scrnParam, JObject payload)
        {
            string key = SuggestKey(comp, user, scrnId, scrnParam);
            lock (_suggestLock)
            {
                // Opportunistic prune keeps the dictionary from accumulating dead records.
                foreach (string stale in _suggestStore
                             .Where(kv => (DateTime.UtcNow - kv.Value.Item1).TotalMinutes > SuggestMinutes)
                             .Select(kv => kv.Key).ToList())
                {
                    _suggestStore.Remove(stale);
                }
                _suggestStore[key] = Tuple.Create(DateTime.UtcNow, payload.ToString(Formatting.None));
            }
            Log("suggestions stored: " + key);
        }

        // Scheduling policy — per-agent settings (CalendarPolicy, at the bottom of this file),
        // every default being exactly the value that used to be compiled in here. An agent with
        // no settings behaves identically to the constants-era build; the properties below keep
        // the original names so the arithmetic reads unchanged.
        private readonly CalendarPolicy _policy;

        private string TimeZoneName => _policy.TimeZoneName;
        private int WorkStartMinutes => _policy.WorkStartMinutes;   // e.g. 09:30
        private int WorkEndMinutes => _policy.WorkEndMinutes;       // e.g. 17:30
        private int LunchStartMinutes => _policy.LunchStartMinutes; // e.g. 12:00
        private int LunchEndMinutes => _policy.LunchEndMinutes;     // e.g. 14:00
        private int SearchStepMinutes => _policy.SearchStepMinutes;
        private int MaxWindowsReturned => _policy.MaxWindowsReturned;
        private int MaxRangeDays => _policy.MaxRangeDays;
        // How far ahead to look when the user does not name an end date: one week from wherever the
        // search starts. Kept <= MaxRangeDays by CalendarPolicy's validation.
        private int DefaultSearchDays => _policy.DefaultSearchDays;
        private int MaxPanelists => _policy.MaxPanelists;

        // The bookable stretches of a working day: office hours minus the lunch break. Derived from
        // the constants above rather than written out, so moving lunch or the office hours needs no
        // other change.
        //
        // A run of interviews must sit entirely inside ONE segment. That is not a scheduling
        // preference — the record stores a single Start Time and an Interval, and slots are computed
        // back-to-back from there, so a booking that paused for lunch could not be written to the
        // form at all. It follows that the longest bookable run is the longest single segment
        // (currently the afternoon), which is what the daily-capacity check below tests against.
        private List<Tuple<int, int>> DaySegments()
        {
            var segments = new List<Tuple<int, int>>();
            if (!_policy.LunchBlocked)
            {
                // No protected lunch for this agent: the day is one bookable stretch.
                if (WorkEndMinutes > WorkStartMinutes) segments.Add(Tuple.Create(WorkStartMinutes, WorkEndMinutes));
                return segments;
            }
            int morningEnd = Math.Min(LunchStartMinutes, WorkEndMinutes);
            if (morningEnd > WorkStartMinutes) segments.Add(Tuple.Create(WorkStartMinutes, morningEnd));
            int afternoonStart = Math.Max(LunchEndMinutes, WorkStartMinutes);
            if (WorkEndMinutes > afternoonStart) segments.Add(Tuple.Create(afternoonStart, WorkEndMinutes));
            return segments;
        }

        private int LongestRunMinutes()
            => DaySegments().Select(s => s.Item2 - s.Item1).DefaultIfEmpty(0).Max();

        private static string Hhmm(int minutesFromMidnight)
            => $"{minutesFromMidnight / 60:00}:{minutesFromMidnight % 60:00}";

        private string DayShapeText()
            => string.Join(" and ", DaySegments().Select(s => $"{Hhmm(s.Item1)}-{Hhmm(s.Item2)}"));

        // The lunch break as prose, composed from the SAME policy values the arithmetic uses —
        // quoting a literal here is how config and prose drift apart.
        private string LunchText()
            => _policy.LunchBlocked ? $"{Hhmm(LunchStartMinutes)}-{Hhmm(LunchEndMinutes)}" : "none";

        private string WorkingDaysText() => _policy.WorkingDaysText();

        private readonly DBHelper _db;
        private readonly string _compCode;
        private readonly string _userId;
        private readonly string _scrnId;
        private readonly string _scrnKeys;
        private readonly string _scrnParam;

        // The agent's Screen Action settings — the admin's notes saying which column plays which
        // role. Null = this agent was never configured; the tools then say what to set up rather
        // than falling back to any particular module's column names.
        private readonly List<ScreenFieldBinding> _bindings;

        // Whether the schedule-WRITE tools (ScreenActionPlugin's propose/confirm) are registered
        // this turn. When they are not, the suggestion result must not offer "I can write this
        // into the record" — offering a button that is not there was a live complaint.
        private readonly bool _scheduleWriteAvailable;

        public CalendarPlugin(string compCode, string userId, string scrnId, string scrnKeys, string scrnParam,
                              List<ScreenFieldBinding> fieldBindings = null,
                              string policyJson = null, bool scheduleWriteAvailable = false)
        {
            _db = new DBHelper(ApiSetting.ConnectionString);
            _compCode = compCode ?? string.Empty;
            _userId = userId ?? string.Empty;
            _scrnId = scrnId ?? string.Empty;
            _scrnKeys = scrnKeys ?? string.Empty;
            _scrnParam = scrnParam ?? string.Empty;
            _bindings = fieldBindings;
            _policy = CalendarPolicy.Parse(policyJson);
            _scheduleWriteAvailable = scheduleWriteAvailable;
            Log($"bindings={(_bindings == null ? "none" : string.Join("|", _bindings.Select(b => b.Describe())))} " +
                $"policy={_policy.Describe()} write={_scheduleWriteAvailable}");
        }

        // What to say when part of the settings box could not be applied. One unclear clause used
        // to take the WHOLE calendar offline — a fuzzy lunch also cost the office hours, the days
        // and the words that had all parsed perfectly (live, 2026-08-25: "Lunch around noonish").
        // So a fault now costs only its own setting, which falls back to the documented standard,
        // and the agent says which line was not understood every time it answers. That is not a
        // guess about what the admin meant: it is a stated default plus a visible complaint.
        private string SettingsWarning()
            => _policy.Warning == null ? null
             : "This agent's calendar settings could not be fully read: " + _policy.Warning +
               ". The standard values are being used for those settings — tell the user this in " +
               "your reply, and that an administrator should correct the Calendar Settings box.";

        private ScreenFieldBinding Binding()
            => _bindings?.FirstOrDefault(b => string.Equals(b.ScrnId, _scrnId, StringComparison.OrdinalIgnoreCase));

        // Configured names are interpolated into column lists, so only plain identifiers get through.
        private static bool SafeName(string s)
            => !string.IsNullOrEmpty(s) && System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9_]{1,128}$");

        // ---------------------------------------------------------------- tools

        // ---- the timetable sum, with the unknown wherever the user left it ----
        // "How many fit between 9 and 12 at half an hour each?" / "Ten people at twenty minutes,
        // when am I done?" / "Five people and one afternoon, how long can each be?" are the SAME
        // arithmetic asked three ways: start, end, how many, how long — you know three, you want
        // the fourth.
        //
        // Deliberately standalone. No record, no screen, no configuration, no calendars, no call to
        // Microsoft — just the working day. That is what makes it answerable anywhere, and it is why
        // it is a separate tool from the suggestion one rather than another argument on it.
        // ADVISORY ONLY: it never writes and never claims anyone is free.

        private static int? ParseClock(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            DateTime t;
            if (DateTime.TryParse(text.Trim(), out t)) return t.Hour * 60 + t.Minute;
            return null;
        }

        // The bookable stretches between two times, with lunch taken out. Given no bounds this is
        // just the working day; given bounds it is the user's own window, still minus lunch — they
        // are asking how much room there is, and lunch is not room.
        private List<Tuple<int, int>> BookableBetween(int fromMin, int toMin)
        {
            var segs = new List<Tuple<int, int>>();
            if (toMin <= fromMin) return segs;

            if (!_policy.LunchBlocked)                      // no protected lunch for this agent
            {
                segs.Add(Tuple.Create(fromMin, toMin));
                return segs;
            }

            int lunchFrom = Math.Max(fromMin, LunchStartMinutes);
            int lunchTo = Math.Min(toMin, LunchEndMinutes);
            if (lunchTo <= lunchFrom)                       // the window misses lunch entirely
            {
                segs.Add(Tuple.Create(fromMin, toMin));
                return segs;
            }
            if (lunchFrom > fromMin) segs.Add(Tuple.Create(fromMin, lunchFrom));
            if (toMin > lunchTo) segs.Add(Tuple.Create(lunchTo, toMin));
            return segs;
        }

        [KernelFunction]
        [Description("Work out meeting timings from the working day — the arithmetic only, with NO " +
                     "record, NO calendars and NO availability checking. Use it whenever the user asks a " +
                     "counting or fitting question: 'how many 30-minute slots fit between 9 and 12', " +
                     "'if I have 10 people at 20 minutes each when do I finish', 'how long can each one be " +
                     "if I have 5 people and an afternoon', 'does this fit in a day'. Give whichever values " +
                     "the user stated and LEAVE OUT the one they are asking for — it computes that. Office " +
                     "hours and the lunch break are applied automatically. This never books anything and " +
                     "never says anyone is free; for that use SuggestMeetingTimes instead.")]
        public string WorkOutTiming(
            [Description("Start of the window, e.g. '09:00'. Omit to use the start of the working day.")] string startTime = "",
            [Description("End of the window, e.g. '12:00'. Omit to use the end of the working day, or to ask when it finishes.")] string endTime = "",
            [Description("How many slots are needed. Omit to ask how many fit.")] int count = 0,
            [Description("Minutes per slot. Omit to ask how long each could be.")] int minutesEach = 0)
        {
            Log($"WorkOutTiming(start={startTime}, end={endTime}, count={count}, each={minutesEach})");

            // The record fills gaps — but ONLY when the user has given neither figure. The whole
            // point of this tool is that one value is the QUESTION, and a value quietly supplied
            // from the record could be that one: asked "how many fit at 45 minutes?", filling the
            // count in would answer something else entirely and look just as confident.
            var filledFrom = new List<string>();
            if (count <= 0 && minutesEach <= 0 && ValidateContext(out Dictionary<string, string> ctxKeys) == null)
            {
                LoadHeaderTiming(ctxKeys, out DateTime? _, out int recorded);
                if (recorded >= _policy.MinIntervalMinutes && recorded <= _policy.MaxIntervalMinutes)
                {
                    minutesEach = recorded;
                    filledFrom.Add($"{minutesEach} minutes each, from this record's own settings");
                }
            }

            int from = ParseClock(startTime) ?? WorkStartMinutes;
            int? toGiven = ParseClock(endTime);
            int to = toGiven ?? WorkEndMinutes;

            if (to <= from)
            {
                return Unavailable($"the window {Hhmm(from)} to {Hhmm(to)} ends before it starts — check the times");
            }

            var segs = BookableBetween(from, to);
            int available = segs.Sum(s => s.Item2 - s.Item1);

            var result = new JObject
            {
                ["Window"] = $"{Hhmm(from)} to {Hhmm(to)}",
                ["LunchExcluded"] = LunchText(),
                ["BookableStretches"] = new JArray(segs.Select(s =>
                    (JToken)$"{Hhmm(s.Item1)}-{Hhmm(s.Item2)} ({s.Item2 - s.Item1} min)")),
                ["BookableMinutes"] = available,
                ["WorkingDay"] = DayShapeText(),
                // Say where a number came from when the user did not give it, so an answer built on
                // the record's settings is never mistaken for one built on what they just said.
                ["TakenFromRecord"] = filledFrom.Count == 0 ? null : (JToken)string.Join("; ", filledFrom),
                ["SettingsWarning"] = SettingsWarning()
            };

            // A run of back-to-back slots cannot straddle lunch, so capacity is worked out per
            // stretch and added up — not by dividing the total, which would promise a slot that
            // half falls in the lunch hour.
            Func<int, int> fitFor = each => each <= 0 ? 0 : segs.Sum(s => (s.Item2 - s.Item1) / each);

            if (count <= 0 && minutesEach > 0)
            {
                int fits = fitFor(minutesEach);
                result["Question"] = $"how many {minutesEach}-minute slots fit";
                result["Answer"] = fits;
                result["Instruction"] = fits > 0
                    ? $"{fits} slots of {minutesEach} minutes fit in {Hhmm(from)}-{Hhmm(to)}. State that number and the " +
                      "stretches it is made up of. Nobody's calendar was checked — say so if the user is planning real " +
                      "meetings, and offer to check availability if they tell you whose."
                    : $"NOT EVEN ONE {minutesEach}-minute slot fits — the longest unbroken stretch is " +
                      $"{(segs.Count == 0 ? 0 : segs.Max(s => s.Item2 - s.Item1))} minutes. Say that plainly and suggest a shorter slot or a wider window.";
                return result.ToString();
            }

            if (count > 0 && minutesEach <= 0)
            {
                // Longest slot length at which they all still fit. Walked down in granularity steps
                // so the answer is a time somebody would actually put on a form.
                int g = _policy.SlotGranularityMinutes;
                int best = 0;
                for (int each = (available / count) / g * g; each >= g; each -= g)
                {
                    if (fitFor(each) >= count) { best = each; break; }
                }
                result["Question"] = $"how long each of {count} slots could be";
                result["Answer"] = best > 0 ? (JToken)best : null;
                result["Instruction"] = best > 0
                    ? $"All {count} fit at {best} minutes each. Say the number of minutes and that it is the longest that " +
                      "still fits; a shorter one obviously also works. No calendars were checked."
                    : $"{count} slots cannot fit in {Hhmm(from)}-{Hhmm(to)} at any sensible length — even {g} minutes each " +
                      $"does not go in ({fitFor(g)} would fit). Say so and suggest splitting across days or a wider window.";
                return result.ToString();
            }

            if (count > 0 && minutesEach > 0)
            {
                // When they finish, walked stretch by stretch so a lunch break pushes the tail into
                // the afternoon instead of being silently absorbed.
                int placed = 0, finish = from;
                foreach (var s in segs)
                {
                    int room = (s.Item2 - s.Item1) / minutesEach;
                    if (room <= 0) continue;
                    int take = Math.Min(room, count - placed);
                    placed += take;
                    finish = s.Item1 + take * minutesEach;
                    if (placed >= count) break;
                }

                bool allFit = placed >= count;
                result["Question"] = $"{count} slots of {minutesEach} minutes";
                result["Answer"] = allFit ? $"finishes at {Hhmm(finish)}" : $"only {placed} of {count} fit";
                result["TotalMinutes"] = count * minutesEach;
                result["Instruction"] = allFit
                    ? $"All {count} fit, starting {Hhmm(from)} and finishing {Hhmm(finish)}" +
                      (segs.Count > 1 ? $" (the run pauses for lunch {LunchText()})" : "") +
                      ". Give the finish time. No calendars were checked."
                    : $"Only {placed} of the {count} fit between {Hhmm(from)} and {Hhmm(to)} — that is " +
                      $"{count * minutesEach} minutes needed against {available} available. Say so, and offer either a " +
                      "shorter slot, a wider window, or splitting across days.";
                return result.ToString();
            }

            // Nothing but a window: say how much room there is and ask for the missing piece.
            result["Question"] = "how much room the window has";
            result["Answer"] = available;
            result["Instruction"] = $"There are {available} bookable minutes in {Hhmm(from)}-{Hhmm(to)}. The record does not " +
                "say how long each slot should be, so ask the user EITHER how long each one is (then this returns how many " +
                "fit) OR how many they need (then it returns how long each could be). Do not do the arithmetic yourself.";
            return result.ToString();
        }

        // (CheckAttendeeAvailability — the standalone busy/free reader — was retired 2026-08-24.
        // SuggestMeetingTimes consults the same diaries and answers "when is everyone free" with
        // actual bookable times; LoadPanel/FetchBusyAsync below are the shared machinery it uses.)

        [KernelFunction]
        [Description("Suggest WHEN to hold something for the record the user has open — interviews, a " +
                     "training session, a review, any booking the record describes. Returns up to 3 " +
                     "candidate days, each long enough for every slot back-to-back, inside office hours " +
                     "and never across lunch. Where the record says who must attend and their mailboxes " +
                     "can be reached, only times when EVERYONE is free are offered; where it cannot, times " +
                     "are still returned from office hours alone and the result says plainly that no " +
                     "calendar was checked — read CalendarsChecked and say which it was. " +
                     "Call it with NO arguments: it uses the record's own start date, length and number of " +
                     "rows. Only pass a value the user explicitly said. Never ask for a date range first. " +
                     "Present the times exactly as returned; NEVER invent or adjust one. " +
                     "For a counting question — how many fit, how long could each be, when would I finish — " +
                     "use WorkOutTiming instead; it needs no record.")]
        public async Task<string> SuggestMeetingTimes(
            [Description("First day to consider, yyyy-MM-dd. Omit to use the record's own start date.")] string fromDate = "",
            [Description("Last day to consider, yyyy-MM-dd. Omit to search one week from the start date.")] string toDate = "",
            [Description("Minutes per slot. Omit to use the length recorded on the record itself.")] int intervalMinutes = 0)
        {
            Log($"SuggestMeetingTimes({fromDate}, {toDate}, {intervalMinutes}) scrnId={_scrnId}");

            string problem = ValidateContext(out Dictionary<string, string> keys);
            if (problem != null) return problem;

            // Defaults come from the RECORD — the user already typed a Start Date and Interval when
            // creating the interview; asking again in chat is double entry. Anything the user says
            // in chat still wins (the model passes it, and passed values are used untouched).
            var defaultsUsed = new List<string>();
            LoadHeaderTiming(keys, out DateTime? recStart, out int recIntervalMinutes);

            if (intervalMinutes <= 0)
            {
                if (recIntervalMinutes >= _policy.MinIntervalMinutes && recIntervalMinutes <= _policy.MaxIntervalMinutes)
                {
                    intervalMinutes = recIntervalMinutes;
                    defaultsUsed.Add($"interval {intervalMinutes} min from the record's Interval fields");
                }
                else
                {
                    return Unavailable(recIntervalMinutes <= 0
                        ? "no length was given and the record does not record one — ask the user how many minutes each slot should take"
                        : $"no length was given and the record works out to {recIntervalMinutes} minutes each, which is not usable — ask the user how many minutes each slot should take");
                }
            }

            // The record's Start Date ANCHORS the search: the user has already said on the form when
            // they want the interviews to begin, so that is where the tool looks — asking again in
            // chat is double entry. A start date typed on the record plus a fixed look-ahead
            // (DefaultSearchDays) is a complete question on its own, so NEITHER end of the period is
            // asked for; anything the user says in chat still wins, because passed values are used
            // untouched. Nothing here is record-type specific: any screen whose header exposes a
            // start date gets the same behaviour.
            if (fromDate.IsEmpty())
            {
                // The earliest a rolled-forward search may begin. Same-day slots are not a real
                // offer for most bookings (they need arranging before they happen) — but that is
                // per-agent policy now, not a law.
                DateTime earliest = DateTime.Today.AddDays(_policy.SameDayBooking ? 0 : 1);
                DateTime start;
                if (!recStart.HasValue)
                {
                    // No usable date on the record — start from the earliest allowed day rather than refuse.
                    start = earliest;
                    defaultsUsed.Add($"the record has no usable Start Date, so the search starts from {start:yyyy-MM-dd} " +
                                     "(the earliest bookings may start)");
                }
                else if (recStart.Value.Date < DateTime.Today)
                {
                    // An out-of-date Start Date cannot be searched. Roll forward to the earliest
                    // allowed day; the week is then measured from there.
                    start = earliest;
                    defaultsUsed.Add($"the record's Start Date {recStart.Value:yyyy-MM-dd} has already passed, " +
                                     $"so the search starts from {start:yyyy-MM-dd}");
                }
                else
                {
                    start = recStart.Value.Date;
                    defaultsUsed.Add($"searching from the record's Start Date {start:yyyy-MM-dd}");
                }
                fromDate = start.ToString("yyyy-MM-dd");
            }

            // The end of the period is a fixed look-ahead from wherever the search begins — one week
            // by default. It is a starting assumption, not a deadline: the reply says exactly which
            // dates were searched, so the user can ask for a wider range if this week does not suit.
            if (toDate.IsEmpty())
            {
                DateTime searchFrom;
                if (!DateTime.TryParse(fromDate, out searchFrom))
                {
                    return Unavailable("the start date could not be understood — pass dates as yyyy-MM-dd");
                }
                DateTime end = searchFrom.Date.AddDays(DefaultSearchDays);
                defaultsUsed.Add($"looking ahead {DefaultSearchDays} days, up to {end:yyyy-MM-dd}");
                toDate = end.ToString("yyyy-MM-dd");
            }

            problem = ParseRange(fromDate, toDate, out DateTime from, out DateTime to);
            if (problem != null) return problem;
            if (intervalMinutes < _policy.MinIntervalMinutes || intervalMinutes > _policy.MaxIntervalMinutes)
            {
                return Unavailable($"the length must be between {_policy.MinIntervalMinutes} and {_policy.MaxIntervalMinutes} " +
                                   "minutes — ask the user how long each slot should take");
            }

            // WHO is optional. Working out a timetable — fit this many slots of this length into
            // office hours from this date, skipping weekends and never crossing lunch — needs only
            // the record's own timing. Checking diaries makes that timetable better; it is not what
            // makes it possible. A screen that cannot name its people still gets an answer, and is
            // told plainly that nobody's availability went into it.
            string panelNote = LoadPanel(keys, out List<Panelist> panel);

            problem = LoadApplicants(keys, out List<Applicant> applicants);
            if (problem != null) return problem;

            // Nobody reachable means nothing to ask Microsoft. Skip the call entirely rather than
            // sending an empty request — no token, no traffic, nothing leaves the server.
            if (panel.Any(p => p.Error == null))
            {
                problem = await FetchBusyAsync(panel, from, to);
                if (problem != null) return problem;
            }

            var reachable = panel.Where(p => p.Error == null).ToList();
            bool calendarsChecked = reachable.Count > 0;
            int totalMinutes = applicants.Count * intervalMinutes;

            // ---- daily capacity -------------------------------------------------------------
            // Before any calendar is consulted: can this many interviews fit in a working day AT
            // ALL? Nobody's diary changes the answer, so a full scan would only produce an empty
            // result the user cannot interpret. Answer it here, with the arithmetic done, and say
            // what the options are. This ADVISES ONLY — it never changes the record.
            int longestRun = LongestRunMinutes();
            if (totalMinutes > longestRun)
            {
                int perSitting = longestRun / intervalMinutes;          // slots that DO fit in one run
                int sittings = perSitting > 0
                    ? (applicants.Count + perSitting - 1) / perSitting
                    : 0;
                int granularity = _policy.SlotGranularityMinutes;
                int fittingInterval = (longestRun / applicants.Count) / granularity * granularity;   // round down

                var capacity = new JObject
                {
                    ["Status"] = "MAX_DAILY_CAPACITY",
                    ["SlotCount"] = applicants.Count,
                    ["IntervalMinutes"] = intervalMinutes,
                    ["TotalMinutes"] = totalMinutes,
                    ["WorkingDay"] = DayShapeText(),
                    ["LunchBreak"] = LunchText(),
                    ["LongestRunMinutes"] = longestRun,
                    ["SettingsWarning"] = SettingsWarning(),
                    ["MaxSlotsPerDay"] = perSitting,
                    ["DaysNeeded"] = sittings,
                    ["IntervalThatWouldFitInOneDay"] = fittingInterval >= granularity ? (JToken)fittingInterval : null
                };
                capacity["Instruction"] =
                    $"STOP — this exceeds what one day can hold. {applicants.Count} x {intervalMinutes} minutes " +
                    $"is {totalMinutes} minutes, but the working day runs {DayShapeText()}" +
                    (_policy.LunchBlocked ? $" with lunch kept free {LunchText()}" : "") +
                    $", so the longest unbroken run is {longestRun} minutes. " +
                    "Tell the user that plainly, then offer the options below and ask which they want. " +
                    (perSitting > 0
                        ? $"OPTION 1 - split across days: {perSitting} fit in one run, so this needs about {sittings} days. " +
                          "Say you can schedule the first day now and the rest afterwards. "
                        : "") +
                    (fittingInterval >= granularity
                        ? $"OPTION 2 - shorten each one: at {fittingInterval} minutes each, all {applicants.Count} would fit in one run. " +
                          $"If the user agrees, call SuggestMeetingTimes again with intervalMinutes={fittingInterval}. "
                        : "") +
                    "OPTION 3 - book fewer of them on this record. " +
                    "Do NOT change anything on the form, do NOT call any tool that writes to the record, and do NOT " +
                    "invent times — this is advice only, the user decides.";

                Log($"capacity stop: {applicants.Count} x {intervalMinutes} = {totalMinutes} > {longestRun}");
                return capacity.ToString();
            }

            // ONLY a stretch where the WHOLE reachable panel is free is ever offered — an interview
            // is not a real option if an interviewer cannot attend, so a "best effort" time would
            // just be a trap. Where a day has no such stretch, the closest attempt is remembered as
            // a NEAR MISS: not a bookable option, purely so the agent can say WHO is blocking the
            // day instead of an unhelpful "nothing available".
            var windows = new List<DateTime>();
            var nearMisses = new List<Tuple<DateTime, List<Panelist>>>();

            // The company's own closed days, read BEFORE the scan so one can never be offered. Every
            // day dropped this way is remembered and named in the reply — a day silently jumped
            // looks like a bug, and "why did it skip Thursday?" is a fair question.
            Dictionary<DateTime, Holiday> holidays = LoadHolidays(from, to, out bool holidaysChecked);
            var skippedHolidays = new List<string>();

            // Who clashes with a proposed stretch. Kept per-PERSON rather than merged into one busy
            // list, because naming the blocker is the whole value of a near miss.
            List<Panelist> ClashingWith(DateTime start, DateTime end)
                => reachable.Where(p => p.Busy.Any(b => b.Start < end && start < b.End)).ToList();

            // One window per day, scanned in order, so the choices are meaningfully different days.
            // Runs never straddle lunch — the scan only ever walks inside the day's segments.
            for (DateTime day = from.Date; day <= to.Date && windows.Count < MaxWindowsReturned; day = day.AddDays(1))
            {
                if (!_policy.WorkingDays.Contains(day.DayOfWeek)) continue;

                Holiday holiday;
                if (holidays.TryGetValue(day.Date, out holiday) && holiday.FullDay)
                {
                    skippedHolidays.Add($"{day:yyyy-MM-dd} ({holiday.Desc})");
                    continue;
                }

                DateTime? clear = null;
                Tuple<DateTime, List<Panelist>> nearest = null;

                foreach (var segment in DaySegments())
                {
                    DateTime earliest = day.AddMinutes(segment.Item1);
                    DateTime latestStart = day.AddMinutes(segment.Item2 - totalMinutes);

                    for (DateTime start = earliest; start <= latestStart; start = start.AddMinutes(SearchStepMinutes))
                    {
                        var clashing = ClashingWith(start, start.AddMinutes(totalMinutes));
                        if (clashing.Count == 0) { clear = start; break; }
                        if (nearest == null || clashing.Count < nearest.Item2.Count)
                        {
                            nearest = Tuple.Create(start, clashing);
                        }
                    }
                    if (clear.HasValue) break;
                }

                if (clear.HasValue) windows.Add(clear.Value);
                else if (nearest != null && nearMisses.Count < MaxWindowsReturned) nearMisses.Add(nearest);
            }

            var result = new JObject
            {
                ["SlotCount"] = applicants.Count,
                ["IntervalMinutes"] = intervalMinutes,
                ["TotalMinutes"] = totalMinutes,
                ["TimeZone"] = TimeZoneName,
                ["SearchedFrom"] = from.ToString("yyyy-MM-dd"),
                ["SearchedTo"] = to.ToString("yyyy-MM-dd"),
                ["WorkingDay"] = DayShapeText(),
                ["LunchBreak"] = _policy.LunchBlocked ? LunchText() + " (kept free)" : "none",
                ["WorkingDays"] = WorkingDaysText(),
                ["DefaultsUsed"] = defaultsUsed.Count == 0 ? null : string.Join("; ", defaultsUsed) +
                                   " — tell the user which dates were searched and where the values came from, " +
                                   "and that they can ask for a different range or a different length.",
                ["SettingsWarning"] = SettingsWarning(),
                ["PublicHolidaysChecked"] = holidaysChecked,
                ["CalendarsChecked"] = calendarsChecked,
                ["AttendeesChecked"] = new JArray(reachable.Select(p => (JToken)p.Name)),
                ["AttendeesUnavailable"] = new JArray(panel.Where(p => p.Error != null)
                    .Select(p => (JToken)($"{p.Name} ({p.Error})")))
            };

            // Days the office is closed, named rather than silently missing from the list. Also the
            // one place a user learns the tool knows about their holidays at all.
            if (skippedHolidays.Count > 0)
            {
                result["HolidaysSkipped"] = new JArray(skippedHolidays.Select(h => (JToken)h));
            }

            // A day only PART of which is off is still offered — the record does not say which half
            // is free — so the warning has to travel with the window the user might pick.
            var halfDays = windows
                .Where(w => holidays.ContainsKey(w.Date) && !holidays[w.Date].FullDay)
                .Select(w => (JToken)$"{w:yyyy-MM-dd} — {holidays[w.Date].Desc} (a half day off)")
                .ToList();
            if (halfDays.Count > 0)
            {
                result["HalfDayWarning"] = new JArray(halfDays);
            }

            // Why no diary was consulted — a missing setting, a wrong column, or simply a screen
            // that does not record who is involved. Said out loud either way, so a timetable is
            // never mistaken for one that dodges people's meetings.
            if (!calendarsChecked)
            {
                result["NoCalendarReason"] = panelNote ?? (panel.Count == 0
                    ? "this record does not say who must attend"
                    : "nobody listed has an email address on record");
            }

            // Each window carries the fully computed proposal — including every applicant's slot.
            // The whole set is ALSO stored server-side (see the notepad above): the propose tool
            // fetches a window by its start time, so the model never transports or edits times.
            var windowsPayload = new JArray(windows.Select(start => (JToken)new JObject
            {
                ["WindowStart"] = start.ToString("yyyy-MM-dd HH:mm"),
                ["WindowEnd"] = start.AddMinutes(totalMinutes).ToString("yyyy-MM-dd HH:mm"),
                ["AllAttendeesFree"] = true,
                ["BeforeRecordStart"] = recStart.HasValue && start.Date < recStart.Value.Date,
                ["Proposal"] = new JObject
                {
                    ["ScrnId"] = _scrnId,
                    ["StartDate"] = start.ToString("yyyy-MM-dd"),
                    ["StartTime"] = start.ToString("HH:mm"),
                    ["IntervalMinutes"] = intervalMinutes,
                    ["Slots"] = new JArray(applicants.Select((a, i) => (JToken)new JObject
                    {
                        ["LINE_NO"] = a.LineNo,
                        ["Name"] = a.Name,
                        ["SlotDate"] = start.AddMinutes(i * intervalMinutes).ToString("yyyy-MM-dd"),
                        ["SlotTime"] = start.AddMinutes(i * intervalMinutes).ToString("HH:mm")
                    }))
                }
            }));

            // Near misses are DIAGNOSIS, never an offer: they carry no Proposal and are deliberately
            // kept out of the stored suggestions, so the confirm tool cannot reach one even if the
            // model tried to pass it.
            if (nearMisses.Count > 0)
            {
                result["NearMisses"] = new JArray(nearMisses.Select(n => (JToken)new JObject
                {
                    ["Start"] = n.Item1.ToString("yyyy-MM-dd HH:mm"),
                    ["End"] = n.Item1.AddMinutes(totalMinutes).ToString("yyyy-MM-dd HH:mm"),
                    ["BlockedBy"] = new JArray(n.Item2.Select(p => (JToken)(
                        string.IsNullOrWhiteSpace(p.Role) ? p.Name : $"{p.Name} ({p.Role})")))
                }));
            }
            result["Windows"] = windowsPayload;
            if (recStart.HasValue && recStart.Value.Date > DateTime.Today)
            {
                result["RecordStartDate"] = recStart.Value.ToString("yyyy-MM-dd");
            }

            if (windows.Count > 0)
            {
                // Keyed on the SESSION's company, exactly as ProposeScheduleUpdate looks it up.
                // Reading it out of the record's keys instead would silently diverge on any screen
                // that is not keyed by company, and the symptom is invisible: suggestions store
                // fine, then propose reports there are none and the model quietly re-suggests.
                StoreSuggestions(_compCode, _userId, _scrnId, _scrnParam, new JObject
                {
                    ["Keys"] = JObject.FromObject(keys),
                    ["IntervalMinutes"] = intervalMinutes,
                    ["Windows"] = windowsPayload
                });
            }

            if (windows.Count == 0)
            {
                result["Instruction"] = nearMisses.Count > 0
                    ? $"There is NO time between {from:yyyy-MM-dd} and {to:yyyy-MM-dd} when everyone is free for " +
                      $"{totalMinutes} minutes. Say those dates, then use NearMisses to explain WHY: each one is a time " +
                      "that would have worked except for the people in its BlockedBy list — name them. These are NOT " +
                      "options: never offer one as a time, and never suggest going ahead without someone. Offer to look " +
                      "further ahead (call again with a later toDate), or to use a shorter slot so a smaller gap " +
                      "fits. Do not invent a time."
                    : $"The dates searched ({from:yyyy-MM-dd} to {to:yyyy-MM-dd}) contain no bookable " +
                      $"working days — bookings are only made {WorkingDaysText()}" +
                      (skippedHolidays.Count > 0
                          ? ", and the rest are company holidays: " + string.Join(", ", skippedHolidays)
                          : "") +
                      ". Say exactly that, naming any holidays, and offer to search a " +
                      "different range. Do not invent a time.";
            }
            else
            {
                result["Instruction"] = "Present these windows exactly as returned (dates, times and " +
                    "per-row slot times), and say which dates were searched (SearchedFrom to SearchedTo). " +
                    (calendarsChecked
                        ? "Every window listed has EVERYONE free for the entire stretch — that is the only kind " +
                          "of window offered. If NearMisses is present, those are days that ALMOST worked; mention them " +
                          "only to explain who was busy, and never offer one as a time. "
                        // Without diaries these are just free office-hours slots. The user must not
                        // read them as times that avoid people's existing meetings — say it plainly
                        // and up front, not as a footnote after the times.
                        : "IMPORTANT: NOBODY'S CALENDAR WAS CHECKED — see NoCalendarReason. These are simply times " +
                          "that fit inside working hours; they may well clash with existing meetings. Say that FIRST, " +
                          "before listing any time, and suggest the user confirms with the people involved. ") +
                    "Name anyone under AttendeesUnavailable and say their " +
                    "availability was NOT considered. Never offer a time that is not in Windows. " +
                    "If HolidaysSkipped is present, those working days were passed over because the company is " +
                    "closed — mention them briefly so the user can see why a date is missing, and never offer one. " +
                    "If HalfDayWarning is present, say beside that window that it falls on a half day off. " +
                    "If RecordStartDate is present, windows flagged BeforeRecordStart are EARLIER than " +
                    "the Start Date typed on the record — offer them as sooner-than-planned options, " +
                    "mention the record's date, and let the user decide. " +
                    "Mention that the user can ask you to look further ahead if none of these suit. " +
                    (_scheduleWriteAvailable
                        ? "End by reminding the user that if they pick a window, you can write the schedule " +
                          $"into this record and send the {_policy.AttendeeNoun}' Outlook invites — nothing to type on the form."
                        // The write tools are NOT registered for this agent — never offer a button
                        // that is not there.
                        : "End by saying the user can enter their chosen times on the record themselves — " +
                          "you cannot write to the record for this agent.");
            }
            return result.ToString();
        }

        // ---------------------------------------------------------------- record context

        private string ValidateContext(out Dictionary<string, string> keys)
        {
            keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (string.IsNullOrWhiteSpace(_scrnId))
            {
                return Unavailable("the user does not have a record screen open — the people and timing are read from the open record");
            }

            string[] names = _scrnKeys.Split(',');
            string[] values = _scrnParam.Split(',');
            for (int i = 0; i < names.Length && i < values.Length; i++)
            {
                string name = names[i].Trim();
                if (name.Length == 0 || keys.ContainsKey(name)) continue;
                string val = values[i].Replace("%comma%", ",");   // Screen.cs escapes commas in PARAM
                // Never let the browser pick the company.
                if (string.Equals(name, "COMP_CODE", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(_compCode))
                {
                    val = _compCode;
                }
                keys[name] = val;
            }

            // The session's company is seeded whether or not the screen happens to be keyed on it,
            // so every read below is company-scoped even on screens keyed by something else.
            if (!_compCode.IsEmpty()) keys["COMP_CODE"] = _compCode;

            // WHICH keys a record needs is the screen's own business — recruitment's five-name set
            // fits under a tenth of this system's screens — so completeness is checked where the
            // screen's declaration is to hand, against the columns actually being read.
            if (keys.Count == 0)
            {
                return Unavailable("the open record could not be identified — the page supplied no key values");
            }
            return null;
        }

        private string ParseRange(string fromDate, string toDate, out DateTime from, out DateTime to)
        {
            from = default(DateTime);
            to = default(DateTime);
            if (!DateTime.TryParse(fromDate, out from) || !DateTime.TryParse(toDate, out to))
            {
                return Unavailable("the date range could not be understood — pass dates as yyyy-MM-dd");
            }
            from = from.Date;
            to = to.Date;
            if (to < from) { var t = from; from = to; to = t; }
            if (from < DateTime.Today)
            {
                return Unavailable("the date range starts in the past — ask the user for a future range");
            }
            if ((to - from).TotalDays > MaxRangeDays)
            {
                return Unavailable($"the date range is longer than {MaxRangeDays} days — narrow it down first");
            }
            return null;
        }

        private class Panelist
        {
            public string Name;
            public string Email;
            public string Role;
            public string Error;                        // null = calendar read OK
            public List<BusyBlock> Busy = new List<BusyBlock>();
        }

        private class BusyBlock { public DateTime Start; public DateTime End; }

        private class Applicant { public string LineNo; public string Name; }

        // Whose calendars matter. The people come from wherever the agent's settings point — a grid
        // of attendees, or a single field naming one person — and the SAME resolution serves the
        // invites, so availability can never be computed for one group and meetings sent to another.
        // Whose calendars matter — WHEN the record can say. It often cannot, and that is not an
        // error: most screens carry a date and a length but no list of people with mailboxes on
        // them. So this reports what it found and never refuses. An empty panel means the timetable
        // is worked out from office hours alone, which is still a real answer.
        private string LoadPanel(Dictionary<string, string> keys, out List<Panelist> panel)
        {
            panel = new List<Panelist>();

            List<Attendee> people = RecordPeople.Resolve(_db, Binding(), _scrnId, keys, _compCode, out string problem);
            if (people == null) return problem;      // a NOTE for the caller, not a refusal

            panel = people.Select(a => new Panelist
            {
                Name = a.Name,
                Email = a.Email,
                Role = a.Role,
                Error = a.Problem            // null = this one's calendar can be read
            }).ToList();

            if (panel.Count > MaxPanelists)
            {
                // Too many to check is a reason to skip the diaries, not to withhold the timetable.
                string note = $"this record lists {panel.Count} people who must attend, more than the {MaxPanelists} " +
                              "this can check, so no calendars were consulted";
                panel = new List<Panelist>();
                return note;
            }
            return null;
        }

        // The rows that each need a slot of their own. Where the screen has no such list at all,
        // this is not an error: the booking is simply one slot, which is what "is she free on
        // Thursday, block an hour" looks like on a screen with no grid.
        private string LoadApplicants(Dictionary<string, string> keys, out List<Applicant> applicants)
        {
            applicants = new List<Applicant>();

            List<RecordPeople.QueueRow> rows = RecordPeople.ResolveQueue(
                _db, Binding(), _scrnId, keys, _compCode, out bool declared, out string problem);
            if (rows == null) return Unavailable(problem);

            if (!declared)
            {
                // One booking. The empty LINE_NO says "there is no row this belongs to", which is
                // what the schedule write reads to mean header-only. Named rather than left blank
                // so the model presents "one booking" instead of an unnamed person.
                applicants.Add(new Applicant { LineNo = "", Name = "the " + _policy.EventNoun });
                return null;
            }

            applicants = rows.Select(r => new Applicant { LineNo = r.LineNo, Name = r.Name }).ToList();
            return null;
        }

        // The interview record's own timing fields — the defaults for a suggestion, so the user is
        // not asked in chat for things they already typed on the form.
        // The record's own start date and slot length, read from whichever columns the agent's
        // settings name. Both are conveniences, not requirements: anything missing here is simply
        // asked of the user in chat, which is why nothing in this method refuses.
        private void LoadHeaderTiming(Dictionary<string, string> keys, out DateTime? startDate, out int intervalMinutes)
        {
            startDate = null;
            intervalMinutes = 0;

            ScreenFieldBinding cfg = Binding();
            if (cfg == null) return;

            var cols = new List<string>();
            if (SafeName(cfg.StartDateField)) cols.Add(cfg.StartDateField);
            foreach (string f in new[] { cfg.IntervalDaysField, cfg.IntervalHoursField, cfg.IntervalMinutesField })
            {
                if (SafeName(f) && !cols.Contains(f, StringComparer.OrdinalIgnoreCase)) cols.Add(f);
            }
            if (cols.Count == 0) return;

            try
            {
                JObject screen = _db.GetARow(_db.SqlExpr(
                    "SELECT BASE_VIEW, FIELD_KEYS FROM %<:DBOWNER>SV_EPF_SCRN WHERE SCRN_ID = %s", _scrnId));
                string view = (screen?["BASE_VIEW"]).ToStr().Trim();
                if (!SafeName(view)) { Log("header timing: screen '" + _scrnId + "' has no usable base view"); return; }

                // Only ask for columns the view actually has. A field can be ticked on a screen
                // without being a column of that screen's own record — a quarter of this system's
                // screen fields are exactly that — and an Invalid-column-name error here would
                // surface to the user as "the record's interval is empty", sending them off to
                // re-enter data that is already there.
                var have = (_db.GetRows(_db.SqlExpr(
                        "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_NAME = %s", view)) ?? new JArray())
                    .OfType<JObject>().Select(r => r["COLUMN_NAME"].ToStr().Trim()).ToList();

                var read = cols.Where(c => have.Contains(c, StringComparer.OrdinalIgnoreCase)).ToList();
                var absent = cols.Except(read, StringComparer.OrdinalIgnoreCase).ToList();
                if (absent.Count > 0)
                {
                    Log($"header timing: '{view}' has no column {string.Join(", ", absent)} — those notes name " +
                        "fields that are not on this screen's own record");
                }
                if (read.Count == 0) return;

                string filterProblem = RecordPeople.BuildKeyFilter(_db, (screen["FIELD_KEYS"]).ToStr(), keys, _compCode,
                                                                   have, out string where, out List<object> args);
                if (filterProblem != null) { Log("header timing: " + filterProblem); return; }

                JObject row = _db.GetARow(_db.SqlExpr(
                    $"SELECT {string.Join(", ", read)} FROM %<:DBOWNER>{view} WHERE {where}", args.ToArray()));
                if (row == null) return;

                DateTime sd;
                if (SafeName(cfg.StartDateField) && read.Contains(cfg.StartDateField, StringComparer.OrdinalIgnoreCase) &&
                    DateTime.TryParse(row[cfg.StartDateField].ToStr(), out sd))
                {
                    startDate = sd.Date;
                }

                int Part(string field, int multiplier)
                    => SafeName(field) && read.Contains(field, StringComparer.OrdinalIgnoreCase)
                        ? row[field].ToInt() * multiplier : 0;

                intervalMinutes = Part(cfg.IntervalDaysField, 1440)
                                + Part(cfg.IntervalHoursField, 60)
                                + Part(cfg.IntervalMinutesField, 1);
            }
            catch (Exception ex)
            {
                Log("header timing read failed (defaults unavailable): " + ex.Message);
            }
        }

        // ---------------------------------------------------------------- public holidays

        // The one thing Microsoft cannot tell us. Outlook knows meetings; only this database knows
        // the office is shut on Hari Raya. The days live in the leave module's vacation table, one
        // set per leave SCHEME, so a company usually has several overlapping lists.
        //
        // Rules, and why:
        //  * ANY scheme declaring a full day off blocks that day for everybody. Over-blocking costs
        //    one candidate day and is visible (every skipped day is named in the reply); missing one
        //    books an interview on a public holiday, which nobody discovers until the day.
        //  * Only rows the table marks as a WHOLE day off block. Half days are reported, never
        //    blocked: the table records how MUCH of the day is off, not which half, so refusing the
        //    morning would be a guess. Rows worth nothing (SEL_VALUE 0 — this database has a scheme
        //    with a "test" entry on New Year's Day) are not days off at all and are ignored.
        //  * Unreadable — a site without the leave module, no rights, no such view — means holidays
        //    were NOT checked, said plainly in the result. Never claim to have avoided them.
        // Short on purpose. The list changes about once a year, so a long cache would be free —
        // but the moment it matters is the DAY someone types next year's holidays in, and waiting
        // until tomorrow to notice looks exactly like the feature not working. An hour costs one
        // small query per company-year per hour.
        private const int HolidayCacheHours = 1;
        private static readonly object _holidayLock = new object();
        private static readonly Dictionary<string, Tuple<DateTime, JArray>> _holidayStore =
            new Dictionary<string, Tuple<DateTime, JArray>>();

        private class Holiday { public string Desc; public bool FullDay; }

        // One company-year per read, cached: a suggestion call walks a week or two and would
        // otherwise hit the table once per search.
        private JArray HolidayRowsForYear(int year)
        {
            string key = _compCode + "|" + year;
            lock (_holidayLock)
            {
                Tuple<DateTime, JArray> hit;
                if (_holidayStore.TryGetValue(key, out hit) &&
                    (DateTime.UtcNow - hit.Item1).TotalHours <= HolidayCacheHours)
                {
                    return hit.Item2;
                }
            }

            // Grouped in SQL so one date carries one answer however many schemes declare it, and a
            // date any scheme calls a whole day off comes back as a whole day off. Dated by
            // VCTN_DATE rather than VCTN_YR so a search across new year cannot fall down the gap.
            JArray rows = _db.GetRows(_db.SqlExpr(
                "SELECT CONVERT(varchar(10), VCTN_DATE, 120) AS D, MIN(VCTN_DESC) AS DESCR, " +
                "       MAX(CASE WHEN ISNULL(SEL_VALUE, 1) >= 1 THEN 1 ELSE 0 END) AS FULLDAY " +
                "FROM %<:DBOWNER>SV_LEV_MF_VACATION " +
                "WHERE COMP_CODE = %s AND VCTN_TYPE = 'HOL' AND ISNULL(SEL_VALUE, 1) >= 0.5 " +
                "  AND VCTN_DATE >= %s AND VCTN_DATE < %s " +
                "GROUP BY CONVERT(varchar(10), VCTN_DATE, 120)",
                _compCode, year + "-01-01", (year + 1) + "-01-01")) ?? new JArray();

            lock (_holidayLock)
            {
                _holidayStore[key] = Tuple.Create(DateTime.UtcNow, rows);
            }
            Log($"public holidays {year} for {_compCode}: {rows.Count} day(s)");
            return rows;
        }

        private Dictionary<DateTime, Holiday> LoadHolidays(DateTime from, DateTime to, out bool checkedOk)
        {
            var map = new Dictionary<DateTime, Holiday>();
            checkedOk = false;
            if (_compCode.IsEmpty()) return map;

            try
            {
                for (int year = from.Year; year <= to.Year; year++)
                {
                    foreach (JObject r in HolidayRowsForYear(year).OfType<JObject>())
                    {
                        DateTime d;
                        if (!DateTime.TryParse(r["D"].ToStr(), out d)) continue;

                        string desc = r["DESCR"].ToStr().Trim();
                        bool full = r["FULLDAY"].ToInt() == 1;

                        Holiday existing;
                        if (map.TryGetValue(d.Date, out existing))
                        {
                            if (full) existing.FullDay = true;
                            continue;
                        }
                        map[d.Date] = new Holiday
                        {
                            Desc = desc.Length > 0 ? desc : "company holiday",
                            FullDay = full
                        };
                    }
                }
                checkedOk = true;
            }
            catch (Exception ex)
            {
                map.Clear();
                Log("public holidays could not be read (" + ex.Message + ") — none will be skipped");
            }
            return map;
        }

        // ---------------------------------------------------------------- Microsoft Graph

        // Fills each panelist's Busy list, or sets that panelist's Error. Returns a whole-call
        // problem string only when NOTHING could be attempted (missing config, token failure,
        // network down) — one bad mailbox must never sink the rest of the panel.
        private async Task<string> FetchBusyAsync(List<Panelist> panel, DateTime from, DateTime to)
        {
            string tenant = ApiSetting.GraphTenantId;
            string clientId = ApiSetting.GraphClientId;
            string secret = ApiSetting.GraphClientSecret;
            if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret))
            {
                // Split audience: the user hears plain words + a code; the setting names go to the
                // log, where the person who can actually fix them is looking.
                Log("calendar not configured: Graph:TenantId / Graph:ClientId / Graph:ClientSecret missing in appSettings");
                return Unavailable("the calendar service is not connected for this company — " +
                                   "an administrator needs to set it up (code CAL-CFG-01)");
            }

            var candidates = panel.Where(p => p.Error == null).ToList();
            if (candidates.Count == 0)
            {
                return null;    // every panelist already failed locally (no email); per-person errors stand
            }

            string token;
            try
            {
                token = await GetAppTokenAsync(tenant, clientId, secret);
            }
            catch (Exception ex)
            {
                Log("token acquisition failed: " + ex.Message);
                return Unavailable("the calendar service could not be reached just now — " +
                                   "suggest trying again shortly (code CAL-CFG-02)");
            }

            // getSchedule answers for many mailboxes in one call, but the URL must be addressed to
            // SOME real mailbox. Test panels contain invalid addresses, and an invalid ANCHOR fails
            // the whole call with 404 ErrorInvalidUser (seen live 2026-08-05) — unlike an invalid
            // entry in the schedules list, which only fails per-schedule. So: try each candidate as
            // the anchor in turn, marking failed anchors "mailbox not found" and moving on.
            HttpResponseMessage response = null;
            string content = null;

            while (true)
            {
                var anchors = panel.Where(p => p.Error == null).ToList();
                if (anchors.Count == 0)
                {
                    return null;    // every panelist turned out invalid; per-person errors tell the story
                }

                var body = new JObject
                {
                    ["schedules"] = new JArray(anchors.Select(p => (JToken)p.Email)),
                    ["startTime"] = new JObject { ["dateTime"] = from.ToString("yyyy-MM-dd") + "T00:00:00", ["timeZone"] = TimeZoneName },
                    ["endTime"] = new JObject { ["dateTime"] = to.AddDays(1).ToString("yyyy-MM-dd") + "T00:00:00", ["timeZone"] = TimeZoneName },
                    ["availabilityViewInterval"] = 30
                };

                var request = new HttpRequestMessage(HttpMethod.Post,
                    $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(anchors[0].Email)}/calendar/getSchedule");
                request.Headers.Add("Authorization", "Bearer " + token);
                request.Headers.Add("Prefer", $"outlook.timezone=\"{TimeZoneName}\"");
                request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

                try
                {
                    response = await _http.SendAsync(request);
                    content = await response.Content.ReadAsStringAsync();
                }
                catch (Exception ex)
                {
                    Log("getSchedule call failed: " + ex.Message);
                    return Unavailable("the calendar service could not be reached just now — " +
                                       "suggest trying again shortly (code CAL-NET-01)");
                }

                if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // The anchor mailbox does not exist in this tenant. Blame the anchor, not the call.
                    Log($"anchor {anchors[0].Email} invalid (404) — trying next panelist as anchor");
                    anchors[0].Error = "mailbox not found in Microsoft 365";
                    continue;
                }
                break;
            }

            candidates = panel.Where(p => p.Error == null).ToList();

            if (!response.IsSuccessStatusCode)
            {
                Log($"getSchedule HTTP {(int)response.StatusCode}: {Truncate(content, 500)}");
                return Unavailable("the calendar service returned an error — suggest trying again shortly " +
                                   $"(code CAL-GRAPH-{(int)response.StatusCode})");
            }

            JArray schedules;
            try { schedules = JObject.Parse(content)["value"] as JArray ?? new JArray(); }
            catch { return Unavailable("Microsoft's calendar reply could not be read"); }

            // Graph returns one entry per requested schedule, in request order; match by scheduleId
            // when present, position otherwise.
            for (int i = 0; i < candidates.Count; i++)
            {
                var p = candidates[i];
                JObject entry = schedules.OfType<JObject>().FirstOrDefault(s =>
                                    string.Equals(s["scheduleId"].ToStr(), p.Email, StringComparison.OrdinalIgnoreCase))
                                ?? (i < schedules.Count ? schedules[i] as JObject : null);

                if (entry == null || entry["error"] != null)
                {
                    string msg = entry?["error"]?["message"]?.ToStr();
                    p.Error = "calendar unavailable" + (string.IsNullOrWhiteSpace(msg) ? "" : $" ({Truncate(msg, 80)})");
                    Log($"schedule for {p.Email}: {p.Error}");
                    continue;
                }

                foreach (JObject item in (entry["scheduleItems"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    // Anything not explicitly free blocks the slot (busy, tentative, oof, workingElsewhere).
                    if (string.Equals(item["status"].ToStr(), "free", StringComparison.OrdinalIgnoreCase)) continue;

                    DateTime bs, be;
                    if (DateTime.TryParse(item["start"]?["dateTime"].ToStr(), out bs) &&
                        DateTime.TryParse(item["end"]?["dateTime"].ToStr(), out be))
                    {
                        p.Busy.Add(new BusyBlock { Start = bs, End = be });
                    }
                }
                Log($"schedule for {p.Email}: {p.Busy.Count} busy block(s)");
            }
            return null;
        }

        private static async Task<string> GetAppTokenAsync(string tenant, string clientId, string secret)
        {
            lock (_tokenLock)
            {
                if (_cachedToken != null && DateTime.UtcNow < _cachedTokenExpiryUtc.AddMinutes(-2))
                {
                    return _cachedToken;
                }
            }

            // Same shape as MicrosoftAuthService.RequestAccessTokenAsync, but client-credentials.
            var form = new Dictionary<string, string>
            {
                { "grant_type", "client_credentials" },
                { "client_id", clientId },
                { "client_secret", secret },
                { "scope", "https://graph.microsoft.com/.default" }
            };

            var response = await _http.PostAsync(
                $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/token",
                new FormUrlEncodedContent(form));
            string content = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                JObject err = null;
                try { err = JObject.Parse(content); } catch { }
                string desc = err?["error_description"]?.ToStr();
                throw new Exception(string.IsNullOrWhiteSpace(desc)
                    ? $"token endpoint returned HTTP {(int)response.StatusCode}"
                    : desc.Split('\r', '\n')[0]);
            }

            JObject tok = JObject.Parse(content);
            string token = tok["access_token"].ToStr();
            int expiresIn = tok["expires_in"].ToInt();

            lock (_tokenLock)
            {
                _cachedToken = token;
                _cachedTokenExpiryUtc = DateTime.UtcNow.AddSeconds(expiresIn > 0 ? expiresIn : 3600);
            }
            return token;
        }

        // ---------------------------------------------------------------- invites

        // Creates a real Outlook meeting in the ORGANISER's mailbox with the panel as attendees —
        // Outlook then delivers the invitations, blocks the slots, and tracks accept/decline.
        // Called by the schedule confirm AFTER the record write has succeeded: a mail failure must
        // never un-schedule an interview, so problems return as a string the caller relays as a
        // warning (null = created). Requires the Azure app to hold Calendars.ReadWrite.
        internal static async Task<string> CreateInviteAsync(string organizerEmail, string subject, string bodyText,
            DateTime start, DateTime end, List<KeyValuePair<string, string>> attendees,
            string timeZoneName = "Singapore Standard Time")
        {
            string tenant = ApiSetting.GraphTenantId;
            string clientId = ApiSetting.GraphClientId;
            string secret = ApiSetting.GraphClientSecret;
            if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(secret))
            {
                return "Microsoft calendar access is not configured on the server";
            }

            string token;
            try { token = await GetAppTokenAsync(tenant, clientId, secret).ConfigureAwait(false); }
            catch (Exception ex) { return "could not sign in to Microsoft (" + ex.Message + ")"; }

            var body = new JObject
            {
                ["subject"] = subject,
                ["body"] = new JObject { ["contentType"] = "text", ["content"] = bodyText },
                ["start"] = new JObject { ["dateTime"] = start.ToString("yyyy-MM-ddTHH:mm:00"), ["timeZone"] = timeZoneName },
                ["end"] = new JObject { ["dateTime"] = end.ToString("yyyy-MM-ddTHH:mm:00"), ["timeZone"] = timeZoneName },
                ["attendees"] = new JArray(attendees.Select(a => (JToken)new JObject
                {
                    ["type"] = "required",
                    ["emailAddress"] = new JObject { ["address"] = a.Value, ["name"] = a.Key }
                }))
            };

            var request = new HttpRequestMessage(HttpMethod.Post,
                $"https://graph.microsoft.com/v1.0/users/{Uri.EscapeDataString(organizerEmail)}/events");
            request.Headers.Add("Authorization", "Bearer " + token);
            request.Content = new StringContent(body.ToString(Formatting.None), Encoding.UTF8, "application/json");

            try
            {
                HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(false);
                string content = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    Log($"createEvent HTTP {(int)response.StatusCode}: {Truncate(content, 400)}");
                    string msg = null;
                    try { msg = JObject.Parse(content)?["error"]?["message"]?.ToStr(); } catch { }
                    if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    {
                        return $"the organiser's mailbox '{organizerEmail}' was not found in Microsoft 365";
                    }
                    if ((int)response.StatusCode == 403)
                    {
                        return "the Azure app lacks permission to create calendar events (Calendars.ReadWrite + admin consent)";
                    }
                    return $"Microsoft rejected the invite (HTTP {(int)response.StatusCode}" +
                           (string.IsNullOrWhiteSpace(msg) ? ")" : ": " + Truncate(msg, 100) + ")");
                }
                Log($"invite created in {organizerEmail}: {subject} @ {start:yyyy-MM-dd HH:mm}");
                return null;
            }
            catch (Exception ex)
            {
                return "Microsoft's calendar service could not be reached (" + ex.Message + ")";
            }
        }

        // ---------------------------------------------------------------- helpers

        private static string Truncate(string s, int max)
            => string.IsNullOrEmpty(s) || s.Length <= max ? s : s.Substring(0, max) + "...";

        private static string Unavailable(string reason)
        {
            return "CALENDAR_UNAVAILABLE: " + reason + ". Tell the user plainly; do NOT guess " +
                   "availability or invent times.";
        }
    }

    // ===================== per-agent calendar settings =====================
    // The scheduling policy, one instance per agent. The admin types it in PLAIN ENGLISH (or JSON)
    // into the CALENDAR row's FILTER_HINT — "Office hours 9:00 to 18:00. Lunch 12:00 to 13:00.
    // Monday to Friday." — and AzureOpenAIService.ResolveCalendarPolicyAsync converts the text to
    // the JSON this class parses (simple patterns deterministically via TryParseText, the rest by
    // one cached model call). Every default below is exactly the value that used to be a compiled
    // constant, so an agent with no settings behaves identically to the pre-config build.
    //
    // The VALUES are configurable; the RULES are not: everyone-must-be-free, and a run of slots
    // fitting inside one continuous stretch, stay in code (settled 17-Aug-2026 policy — partial
    // availability was built and reverted). Lunch may be switched off per agent, but when blocked
    // it is uncrossable.
    //
    // A broken or unclear setting sets Problem, and every tool refuses naming it — the calendar
    // must never silently schedule on hours the admin did not set.
    public class CalendarPolicy
    {
        // Rides in the settings-resolution cache key so parser/vocabulary edits invalidate
        // previously cached conversions by themselves (same idea as ScreenFieldConfig.VocabVersion).
        public const string Version = "p1";

        public string TimeZoneName = "Singapore Standard Time";
        public int WorkStartMinutes = 9 * 60 + 30;     // 09:30
        public int WorkEndMinutes = 17 * 60 + 30;      // 17:30
        public bool LunchBlocked = true;
        public int LunchStartMinutes = 12 * 60;        // 12:00
        public int LunchEndMinutes = 14 * 60;          // 14:00
        public int SearchStepMinutes = 30;
        public int SlotGranularityMinutes = 5;
        public int MaxWindowsReturned = 3;
        public int MaxRangeDays = 14;
        public int DefaultSearchDays = 7;
        public int MaxPanelists = 15;
        public int MinIntervalMinutes = 5;
        public int MaxIntervalMinutes = 480;
        public bool SameDayBooking = false;            // false = searches start no earlier than tomorrow
        public HashSet<DayOfWeek> WorkingDays = new HashSet<DayOfWeek>
            { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
        public string EventNoun = "booking";           // what the agent calls the thing being scheduled
        public string AttendeeNoun = "attendees";      // what the agent calls the people who must be free

        // Non-null = part of the box could not be applied and the standard value is in use for
        // it. NOT fatal: the settings that DID parse are kept, and every tool discloses this.
        public string Warning;

        internal string Describe()
            => (Warning != null ? "WARN(" + Warning + ") " : "") +
               $"{WorkStartMinutes / 60:00}:{WorkStartMinutes % 60:00}-{WorkEndMinutes / 60:00}:{WorkEndMinutes % 60:00} " +
               $"lunch={(LunchBlocked ? $"{LunchStartMinutes / 60:00}:{LunchStartMinutes % 60:00}-{LunchEndMinutes / 60:00}:{LunchEndMinutes % 60:00}" : "off")} " +
               $"days={WorkingDaysText()} sameday={SameDayBooking} ahead={DefaultSearchDays} noun={EventNoun}/{AttendeeNoun}";

        // The working days as prose. A contiguous Monday-first run reads as "Monday to Friday";
        // anything else is listed. Composed here so config and the agent's sentences cannot drift.
        public string WorkingDaysText()
        {
            var ordered = WorkingDays.OrderBy(d => ((int)d + 6) % 7).ToList();   // Monday-first
            if (ordered.Count == 0) return "no days";
            if (ordered.Count == 1) return ordered[0].ToString();
            bool contiguous = true;
            for (int i = 1; i < ordered.Count; i++)
            {
                if (((int)ordered[i] + 6) % 7 != ((int)ordered[i - 1] + 6) % 7 + 1) { contiguous = false; break; }
            }
            return contiguous
                ? $"{ordered.First()} to {ordered.Last()}"
                : string.Join(", ", ordered.Select(d => d.ToString()));
        }

        // Public so the system-prompt builder can quote policy times without owning a formatter.
        public static string Hhmm(int minutesFromMidnight)
            => $"{minutesFromMidnight / 60:00}:{minutesFromMidnight % 60:00}";

        private static string Normalize(string s)
            => Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");

        // ---- JSON -> policy ----
        // Tolerates the platform's usual encodings (HTML-encoded quotes, double-encoded strings),
        // exactly like FormActionPlugin's params parsing. Null/empty = pure defaults, no Problem.
        public static CalendarPolicy Parse(string json)
        {
            var p = new CalendarPolicy();
            if (string.IsNullOrWhiteSpace(json)) return p;

            string raw = json.Trim();
            if (raw.Contains("&quot;") || raw.Contains("&#")) raw = System.Net.WebUtility.HtmlDecode(raw);

            JToken token;
            try
            {
                token = JToken.Parse(raw);
                if (token is JValue v && v.Type == JTokenType.String) token = JToken.Parse(v.ToString());
            }
            catch (Exception ex)
            {
                // Unreadable box = every setting falls back to standard, said out loud.
                p.Warning = "the settings are not valid JSON (" + ex.Message + ")";
                return p;
            }

            var o = token as JObject;
            if (o == null)
            {
                p.Warning = "the settings must be a JSON object";
                return p;
            }

            p.ApplyJson(o);
            p.Validate();   // always: a bad KEY must not stop the impossible-PAIR checks
            return p;
        }

        // Which keys this class understands — also used by the resolver to decide whether a JSON
        // object found in FILTER_HINT is calendar settings or field bindings.
        private static readonly HashSet<string> KnownKeys = new HashSet<string>
        {
            "timezone", "workstart", "workend", "lunchblocked", "allowlunchcrossing", "lunchstart",
            "lunchend", "workingdays", "earlieststart", "samedaybooking", "defaultsearchdays",
            "maxrangedays", "searchstepminutes", "slotgranularityminutes", "maxwindows",
            "maxattendees", "maxpanelists", "minintervalminutes", "maxintervalminutes",
            "eventnoun", "attendeenoun", "problem"
        };

        public static bool HasSettingsKeys(JObject o)
            => o != null && o.Properties().Any(pr => KnownKeys.Contains(Normalize(pr.Name)));

        private void ApplyJson(JObject o)
        {
            foreach (JProperty prop in o.Properties())
            {
                string key = Normalize(prop.Name);
                string val = prop.Value?.ToString() ?? "";
                int? mins;
                switch (key)
                {
                    case "timezone":
                        try { TimeZoneInfo.FindSystemTimeZoneById(val.Trim()); TimeZoneName = val.Trim(); }
                        catch { Fail($"'{prop.Name}': unknown time zone '{val}'"); }
                        break;
                    case "workstart":
                        if ((mins = ClockToMinutes(val)).HasValue) WorkStartMinutes = mins.Value;
                        else Fail($"'{prop.Name}': '{val}' is not a time"); break;
                    case "workend":
                        if ((mins = ClockToMinutes(val)).HasValue) WorkEndMinutes = mins.Value;
                        else Fail($"'{prop.Name}': '{val}' is not a time"); break;
                    case "lunchstart":
                        if ((mins = ClockToMinutes(val)).HasValue) LunchStartMinutes = mins.Value;
                        else Fail($"'{prop.Name}': '{val}' is not a time"); break;
                    case "lunchend":
                        if ((mins = ClockToMinutes(val)).HasValue) LunchEndMinutes = mins.Value;
                        else Fail($"'{prop.Name}': '{val}' is not a time"); break;
                    case "lunchblocked": LunchBlocked = AsBool(val); break;
                    case "allowlunchcrossing":
                        // Crossing a BLOCKED lunch is contradictory (a run is one continuous
                        // stretch by record shape), so "may cross lunch" means "lunch not blocked".
                        if (AsBool(val)) LunchBlocked = false;
                        break;
                    case "workingdays":
                        var days = ParseDays(prop.Value);
                        if (days == null || days.Count == 0) Fail($"'{prop.Name}': no recognisable day names in '{val}'");
                        else WorkingDays = days;
                        break;
                    case "earlieststart":
                        string es = Normalize(val);
                        if (es == "today") SameDayBooking = true;
                        else if (es == "tomorrow") SameDayBooking = false;
                        else Fail($"'{prop.Name}': use 'today' or 'tomorrow', not '{val}'");
                        break;
                    case "samedaybooking": SameDayBooking = AsBool(val); break;
                    case "defaultsearchdays": SetInt(val, prop.Name, 1, 60, v2 => DefaultSearchDays = v2); break;
                    case "maxrangedays": SetInt(val, prop.Name, 1, 60, v2 => MaxRangeDays = v2); break;
                    case "searchstepminutes": SetInt(val, prop.Name, 5, 240, v2 => SearchStepMinutes = v2); break;
                    case "slotgranularityminutes": SetInt(val, prop.Name, 1, 120, v2 => SlotGranularityMinutes = v2); break;
                    case "maxwindows": SetInt(val, prop.Name, 1, 10, v2 => MaxWindowsReturned = v2); break;
                    case "maxattendees":
                    case "maxpanelists": SetInt(val, prop.Name, 1, 100, v2 => MaxPanelists = v2); break;
                    case "minintervalminutes": SetInt(val, prop.Name, 1, 1440, v2 => MinIntervalMinutes = v2); break;
                    case "maxintervalminutes": SetInt(val, prop.Name, 1, 1440, v2 => MaxIntervalMinutes = v2); break;
                    case "eventnoun":
                        if (val.Trim().Length > 0 && val.Trim().Length <= 40) EventNoun = val.Trim();
                        else Fail($"'{prop.Name}': give a short word or phrase"); break;
                    case "attendeenoun":
                        if (val.Trim().Length > 0 && val.Trim().Length <= 40) AttendeeNoun = val.Trim();
                        else Fail($"'{prop.Name}': give a short word or phrase"); break;
                    case "problem":
                        // Carried in by the resolver when the plain-English conversion failed.
                        if (val.Trim().Length > 0) Fail(val.Trim());
                        break;
                    default:
                        // An unknown key must be HEARD, not skipped — a typo'd setting that
                        // silently does nothing looks exactly like a working one.
                        Fail($"unknown setting '{prop.Name}'");
                        break;
                }
            }
        }

        // Each impossible pair costs only ITSELF: the setting goes back to the standard value and
        // the warning says what was read. Nothing returns early — a box with two faults reports
        // both, rather than sending the admin round the loop once per mistake. A warning must
        // also say what was READ, not merely that it is wrong: "the working day ends before it
        // starts" sent an admin hunting through a sentence that looked perfectly fine to them.
        private void Validate()
        {
            if (WorkEndMinutes <= WorkStartMinutes)
            {
                Fail($"the working day was read as {Hhmm(WorkStartMinutes)} to {Hhmm(WorkEndMinutes)}, which ends " +
                     "before it starts — write the end time as 24-hour (\"18:00\") or with pm (\"6pm\")");
                WorkStartMinutes = 9 * 60 + 30;
                WorkEndMinutes = 17 * 60 + 30;
            }
            if (LunchBlocked && LunchEndMinutes <= LunchStartMinutes)
            {
                Fail($"lunch was read as {Hhmm(LunchStartMinutes)} to {Hhmm(LunchEndMinutes)}, which ends before " +
                     "it starts — write the end time as 24-hour (\"13:00\") or with pm (\"1pm\")");
                LunchStartMinutes = 12 * 60;
                LunchEndMinutes = 14 * 60;
            }
            // Lunch outside the working day cannot be "kept free" and would silently shorten
            // nothing — say so rather than leave the admin wondering why it had no effect.
            if (LunchBlocked && (LunchStartMinutes >= WorkEndMinutes || LunchEndMinutes <= WorkStartMinutes))
            {
                Fail($"lunch ({Hhmm(LunchStartMinutes)}-{Hhmm(LunchEndMinutes)}) falls outside the working day " +
                     $"({Hhmm(WorkStartMinutes)}-{Hhmm(WorkEndMinutes)}), so it protects nothing");
            }
            if (MinIntervalMinutes > MaxIntervalMinutes)
            {
                Fail($"the shortest slot ({MinIntervalMinutes} min) is longer than the longest ({MaxIntervalMinutes} min)");
                MinIntervalMinutes = 5;
                MaxIntervalMinutes = 480;
            }
            if (DefaultSearchDays > MaxRangeDays) DefaultSearchDays = MaxRangeDays;   // keep the invariant, harmlessly
            if (WorkingDays.Count == 0)
            {
                Fail("no working days could be read");
                WorkingDays = new HashSet<DayOfWeek>
                    { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };
            }
        }

        private void Fail(string what)
            => Warning = Warning == null ? what : Warning + "; " + what;

        private void SetInt(string val, string key, int min, int max, Action<int> set)
        {
            int v;
            if (int.TryParse((val ?? "").Trim(), out v) && v >= min && v <= max) set(v);
            else Fail($"'{key}': '{val}' must be a number between {min} and {max}");
        }

        private static bool AsBool(string val)
        {
            string v = Normalize(val);
            return v == "true" || v == "1" || v == "yes" || v == "y" || v == "on";
        }

        // "9", "09:30", "9.30", "5pm", "5.30 pm" -> minutes from midnight, or null.
        public static int? ClockToMinutes(string text)
        {
            Match m = Regex.Match((text ?? "").Trim(), @"^(\d{1,2})(?:[:.](\d{2}))?\s*(am|pm)?$", RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            int h = int.Parse(m.Groups[1].Value);
            int mm = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
            string ampm = m.Groups[3].Value.ToLowerInvariant();
            if (h > 24 || mm > 59) return null;
            if (ampm == "pm" && h < 12) h += 12;
            if (ampm == "am" && h == 12) h = 0;
            return h > 24 ? (int?)null : h * 60 + mm;
        }

        private static readonly Dictionary<string, DayOfWeek> DayNames = new Dictionary<string, DayOfWeek>
        {
            ["mon"] = DayOfWeek.Monday, ["tue"] = DayOfWeek.Tuesday, ["wed"] = DayOfWeek.Wednesday,
            ["thu"] = DayOfWeek.Thursday, ["fri"] = DayOfWeek.Friday, ["sat"] = DayOfWeek.Saturday,
            ["sun"] = DayOfWeek.Sunday
        };

        private static DayOfWeek? DayFor(string token)
        {
            string t = Normalize(token);
            if (t.Length < 3) return null;
            DayOfWeek d;
            return DayNames.TryGetValue(t.Substring(0, 3), out d) ? d : (DayOfWeek?)null;
        }

        private static HashSet<DayOfWeek> ParseDays(JToken value)
        {
            var tokens = value is JArray arr
                ? arr.Select(t => t.ToString())
                : (value?.ToString() ?? "").Split(',', '/', ' ').AsEnumerable();
            var set = new HashSet<DayOfWeek>();
            foreach (string t in tokens)
            {
                DayOfWeek? d = DayFor(t);
                if (d.HasValue) set.Add(d.Value);
            }
            return set;
        }

        // ---- plain English -> settings JSON (the deterministic pass) ----
        // Handles the phrasings the settings box suggests. Clauses nothing here recognises come
        // back in `unrecognized`, and the caller decides whether to hand them to the model — so
        // ordinary configs never need a model call at all.
        private const string TIME = @"(\d{1,2}(?:[:.]\d{2})?\s*(?:am|pm)?)";

        // "Office hours 9 to 6" and "lunch 12 to 1" are how people write office hours; read
        // literally they are 09:00-06:00 and 12:00-01:00, which are not times of day at all —
        // they are the 12-hour clock with the pm left off. So the afternoon reading is applied
        // ONLY where the literal one is impossible (the end is not after the start), the end was
        // written WITHOUT am/pm, and adding twelve hours actually fixes it. An explicit "06:00"
        // or "6am" is left exactly as typed and still refuses, because there the admin said
        // something specific and being wrong about it must be visible.
        private static string PmWhenTheLiteralReadingIsImpossible(string startText, string endText)
        {
            string end = (endText ?? "").Trim();
            int? start = ClockToMinutes(startText);
            int? finish = ClockToMinutes(end);
            if (!start.HasValue || !finish.HasValue || finish.Value > start.Value) return end;
            if (Regex.IsMatch(end, "[ap]m", RegexOptions.IgnoreCase)) return end;

            int hour = finish.Value / 60;
            if (hour < 1 || hour > 11) return end;
            int afternoon = finish.Value + 12 * 60;
            return afternoon > start.Value ? Hhmm(afternoon) : end;
        }

        public static JObject TryParseText(string text, out List<string> unrecognized)
        {
            var settings = new JObject();
            unrecognized = new List<string>();
            foreach (string rawClause in (text ?? "").Split('.', ';', '\n'))
            {
                string clause = rawClause.Trim();
                if (clause.Length == 0) continue;
                bool matched = false;

                Match m = Regex.Match(clause, @"(?:office|work(?:ing)?)\s*hours?\s*(?:are|is|:|=)?\s*(?:from\s*)?" +
                                              TIME + @"\s*(?:to|until|till|-|–|—)\s*" + TIME, RegexOptions.IgnoreCase);
                if (m.Success && ClockToMinutes(m.Groups[1].Value).HasValue && ClockToMinutes(m.Groups[2].Value).HasValue)
                {
                    settings["workStart"] = m.Groups[1].Value.Trim();
                    settings["workEnd"] = PmWhenTheLiteralReadingIsImpossible(m.Groups[1].Value, m.Groups[2].Value);
                    matched = true;
                }

                if (Regex.IsMatch(clause, @"\bno\s+lunch\b|lunch\s+(?:is\s+)?not\s+(?:blocked|protected)|" +
                                          @"(?:meetings?|bookings?)\s+(?:can|may)\s+cross\s+lunch", RegexOptions.IgnoreCase))
                {
                    settings["lunchBlocked"] = false;
                    matched = true;
                }
                else
                {
                    m = Regex.Match(clause, @"\blunch(?:\s*(?:break|hour|time))?\s*(?:is|:|=)?\s*(?:from\s*)?" +
                                            TIME + @"\s*(?:to|until|till|-|–|—)\s*" + TIME, RegexOptions.IgnoreCase);
                    if (m.Success)
                    {
                        settings["lunchStart"] = m.Groups[1].Value.Trim();
                        settings["lunchEnd"] = PmWhenTheLiteralReadingIsImpossible(m.Groups[1].Value, m.Groups[2].Value);
                        settings["lunchBlocked"] = true;
                        matched = true;
                    }
                }

                m = Regex.Match(clause, @"\b(mon|tue|wed|thu|fri|sat|sun)[a-z]*\s*(?:to|through|until|-|–|—)\s*" +
                                        @"(mon|tue|wed|thu|fri|sat|sun)[a-z]*\b", RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    DayOfWeek? d1 = DayFor(m.Groups[1].Value), d2 = DayFor(m.Groups[2].Value);
                    if (d1.HasValue && d2.HasValue)
                    {
                        var list = new JArray();
                        int start = ((int)d1.Value + 6) % 7, end = ((int)d2.Value + 6) % 7;
                        for (int i = start; ; i = (i + 1) % 7)
                        {
                            list.Add(((DayOfWeek)((i + 1) % 7)).ToString().Substring(0, 3));
                            if (i == end) break;
                        }
                        settings["workingDays"] = list;
                        matched = true;
                    }
                }

                if (Regex.IsMatch(clause, @"same[-\s]?day\s+booking[s]?\s*(?:is|are)?\s*(?:allowed|ok(?:ay)?|fine|yes|permitted)",
                                  RegexOptions.IgnoreCase))
                {
                    settings["sameDayBooking"] = true;
                    matched = true;
                }
                else if (Regex.IsMatch(clause, @"\bno\s+same[-\s]?day\b", RegexOptions.IgnoreCase))
                {
                    settings["sameDayBooking"] = false;
                    matched = true;
                }

                m = Regex.Match(clause, @"(?:look|search)(?:ing)?\s*(?:ahead|forward)?\s*(?:up\s*to\s*)?(\d+)\s*(day|week)s?",
                                RegexOptions.IgnoreCase);
                if (m.Success)
                {
                    int n = int.Parse(m.Groups[1].Value) * (m.Groups[2].Value.ToLowerInvariant().StartsWith("w") ? 7 : 1);
                    settings["defaultSearchDays"] = n;
                    matched = true;
                }

                m = Regex.Match(clause, @"call\s+(?:it|each\s+one|the\s+event|this|these)\s+(?:an?\s+)?([a-z][a-z\s]{0,30}?)\s*$",
                                RegexOptions.IgnoreCase);
                if (m.Success) { settings["eventNoun"] = m.Groups[1].Value.Trim(); matched = true; }

                m = Regex.Match(clause, @"call\s+(?:the\s+(?:people|attendees)|them)\s+(?:the\s+)?([a-z][a-z\s]{0,30}?)\s*$",
                                RegexOptions.IgnoreCase);
                if (m.Success) { settings["attendeeNoun"] = m.Groups[1].Value.Trim(); matched = true; }

                m = Regex.Match(clause, @"time\s*zone\s*(?:is|:|=)?\s*(.+)$", RegexOptions.IgnoreCase);
                if (m.Success) { settings["timeZone"] = m.Groups[1].Value.Trim(); matched = true; }

                m = Regex.Match(clause, @"(?:max(?:imum)?|up\s+to)\s*(\d+)\s*(?:attendees|people|panel(?:ists)?)",
                                RegexOptions.IgnoreCase);
                if (m.Success) { settings["maxAttendees"] = int.Parse(m.Groups[1].Value); matched = true; }

                if (!matched) unrecognized.Add(clause);
            }
            return settings;
        }
    }
}