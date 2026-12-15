using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace MecWise.Blazor.Api.Services.ChatApp.ViewBuilder
{
    /// <summary>
    /// The design on each admin's View Builder map (4-Dec-2026). The map reports its plan after every change (AI_VIEW_DEF_BLZ.MapPlan);
    /// when the user then chats with the View Builder agent FROM that screen (the chat names the screen on every turn), the agent is
    /// given this plan, so a change asked of AI Pal starts from the map as it is - the user's own changes included - and not from the
    /// agent's last draft. Memory only, per company and user; known plan fields only (no layout, never rows); older than a day = gone.
    /// </summary>
    public static class ViewMapStore
    {
        sealed class Entry { public string Plan; public DateTime At; }

        static readonly ConcurrentDictionary<string, Entry> Maps = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);
        // the agent's newest shown draft per user (the plan its card carries, which lands on the map): what the map is compared with
        static readonly ConcurrentDictionary<string, Entry> Drafts = new ConcurrentDictionary<string, Entry>(StringComparer.Ordinal);
        static readonly TimeSpan MaxAge = TimeSpan.FromHours(24);
        const int MaxLength = 100000;

        static string Key(string compCode, string userId) { return (compCode ?? "").Trim().ToUpperInvariant() + "|" + (userId ?? "").Trim().ToUpperInvariant(); }

        /// <summary>The map's plan now. Empty, unreadable or too large = nothing on the map.</summary>
        public static void Put(string compCode, string userId, string planJson)
        {
            string key = Key(compCode, userId);
            ViewPlan plan = null;
            if (!string.IsNullOrWhiteSpace(planJson) && planJson.Length <= MaxLength)
            {
                string err;
                plan = ViewPlan.Parse(planJson, out err);
            }
            Entry gone;
            if (plan == null || string.IsNullOrWhiteSpace(plan.Base)) { Maps.TryRemove(key, out gone); return; }
            Maps[key] = new Entry { Plan = plan.ToJson(), At = DateTime.UtcNow };
            if (Maps.Count > 500)
                foreach (var kv in Maps.ToArray())
                    if (DateTime.UtcNow - kv.Value.At > MaxAge) Maps.TryRemove(kv.Key, out gone);
        }

        /// <summary>The plan the user's map reported last (known fields, one line of JSON), or null.</summary>
        public static string Get(string compCode, string userId)
        {
            Entry e;
            if (!Maps.TryGetValue(Key(compCode, userId), out e) || e == null) return null;
            return DateTime.UtcNow - e.At > MaxAge ? null : e.Plan;
        }

        /// <summary>The agent's newest shown draft for this user (DraftView, when its card is made).</summary>
        public static void PutDraft(string compCode, string userId, string planJson)
        {
            if (string.IsNullOrWhiteSpace(planJson) || planJson.Length > MaxLength) return;
            Drafts[Key(compCode, userId)] = new Entry { Plan = planJson, At = DateTime.UtcNow };
        }

        /// <summary>The agent's newest shown draft for this user (one line of JSON), or null.</summary>
        public static string GetDraft(string compCode, string userId)
        {
            Entry e;
            if (!Drafts.TryGetValue(Key(compCode, userId), out e) || e == null) return null;
            return DateTime.UtcNow - e.At > MaxAge ? null : e.Plan;
        }

        /// <summary>The plan of the newest draft card among the agent's messages (oldest first), or null. A card carries the plan
        /// the program checked, HTML-encoded, in data-aipal-plan.</summary>
        public static string LastDraftPlan(IEnumerable<string> agentMessages)
        {
            string last = null;
            foreach (string m in agentMessages ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrEmpty(m) || m.IndexOf("data-aipal-plan=", StringComparison.Ordinal) < 0) continue;
                var hits = Regex.Matches(m, "data-aipal-plan=\"([^\"]*)\"");
                if (hits.Count > 0) last = WebUtility.HtmlDecode(hits[hits.Count - 1].Groups[1].Value);
            }
            return last;
        }

        /// <summary>One difference between two plans. Kind: table+ table- col+ col- cap filter+ filter- join. Value: the new caption
        /// or join type. Text: in plain words, for the agent.</summary>
        public sealed class Change { public string Kind, Key, Value, Text; }

        // a calculated column (7-Dec-2026) is known by its name: it has no table or column of its own
        static string ColKey(ViewColumn c) { return c.Calc != null ? ("CALC|" + (c.WantAlias ?? "")).ToUpperInvariant() : ((c.Table ?? "") + "." + (c.Column ?? "") + "|" + (c.Agg ?? "") + "|" + (c.Part ?? "")).ToUpperInvariant(); }
        static string ColName(ViewColumn c) { return c.Calc != null ? "the calculated column " + c.WantAlias : (c.Column == "*" ? "the row count" : c.Column) + (string.IsNullOrEmpty(c.Agg) ? "" : " (" + c.Agg + ")"); }
        // what the user would call a column in their message: a calculated column by its name (it has no column of its own)
        static string Named(ViewColumn c) { return c.Calc != null ? c.WantAlias : c.Column; }
        static string FilterKey(ViewFilter f) { return ((f.Table ?? "") + "." + (f.Column ?? "") + "|" + (f.Op ?? "") + "|" + (f.Value ?? "")).ToUpperInvariant(); }
        static string FilterName(ViewFilter f) { return f.Column + " " + f.Op + (string.IsNullOrEmpty(f.Value) ? "" : " " + f.Value); }

        /// <summary>What changed from plan a to plan b, in plain words (at most 12). Plans of two different designs (another first
        /// table) are not compared: nothing comes back.</summary>
        public static List<Change> Diff(ViewPlan a, ViewPlan b)
        {
            var list = new List<Change>();
            if (a == null || b == null || !string.Equals(a.Base, b.Base, StringComparison.OrdinalIgnoreCase)) return list;
            var ta = new HashSet<string>(a.Tables().Where(t => !string.IsNullOrEmpty(t)), StringComparer.OrdinalIgnoreCase);
            var tb = new HashSet<string>(b.Tables().Where(t => !string.IsNullOrEmpty(t)), StringComparer.OrdinalIgnoreCase);
            foreach (var t in tb.Where(t => !ta.Contains(t))) list.Add(new Change { Kind = "table+", Key = t.ToUpperInvariant(), Text = "added the table " + t });
            foreach (var t in ta.Where(t => !tb.Contains(t))) list.Add(new Change { Kind = "table-", Key = t.ToUpperInvariant(), Text = "took the table " + t + " off" });
            var ca = a.Columns.GroupBy(ColKey).ToDictionary(g => g.Key, g => g.First());
            var cb = b.Columns.GroupBy(ColKey).ToDictionary(g => g.Key, g => g.First());
            foreach (var kv in cb.Where(kv => !ca.ContainsKey(kv.Key))) list.Add(new Change { Kind = "col+", Key = kv.Key, Text = "added " + ColName(kv.Value) });
            foreach (var kv in ca.Where(kv => !cb.ContainsKey(kv.Key))) list.Add(new Change { Kind = "col-", Key = kv.Key, Text = "dropped " + ColName(kv.Value) });
            foreach (var kv in cb.Where(kv => ca.ContainsKey(kv.Key)))
            {
                string was = (ca[kv.Key].Caption ?? "").Trim(), now = (kv.Value.Caption ?? "").Trim();
                if (now.Length > 0 && !string.Equals(was, now, StringComparison.Ordinal))
                    list.Add(new Change { Kind = "cap", Key = kv.Key, Value = now, Text = "captioned " + ColName(kv.Value) + " \"" + now + "\"" });
            }
            var fa = new HashSet<string>(a.Filters.Select(FilterKey));
            var fb = new HashSet<string>(b.Filters.Select(FilterKey));
            foreach (var f in b.Filters.Where(f => !fa.Contains(FilterKey(f)))) list.Add(new Change { Kind = "filter+", Key = FilterKey(f), Text = "added the rule " + FilterName(f) });
            foreach (var f in a.Filters.Where(f => !fb.Contains(FilterKey(f)))) list.Add(new Change { Kind = "filter-", Key = FilterKey(f), Text = "dropped the rule " + FilterName(f) });
            foreach (var jb in b.Joins)
            {
                var ja = a.Joins.FirstOrDefault(x => string.Equals(x.Table, jb.Table, StringComparison.OrdinalIgnoreCase));
                string type = string.IsNullOrEmpty(jb.Type) ? "LEFT" : jb.Type.ToUpperInvariant();
                if (ja != null && !string.Equals(string.IsNullOrEmpty(ja.Type) ? "LEFT" : ja.Type.ToUpperInvariant(), type, StringComparison.Ordinal))
                    list.Add(new Change { Kind = "join", Key = (jb.Table ?? "").ToUpperInvariant(), Value = type, Text = "made the join to " + jb.Table + " " + type });
            }
            return list.Take(12).ToList();
        }

        /// <summary>The user's own changes (Diff of the agent's last draft -> the map) that a new plan takes back.</summary>
        public static List<Change> Undone(List<Change> mine, ViewPlan next)
        {
            var back = new List<Change>();
            if (mine == null || mine.Count == 0 || next == null) return back;
            var tables = new HashSet<string>(next.Tables().Where(t => !string.IsNullOrEmpty(t)), StringComparer.OrdinalIgnoreCase);
            var cols = next.Columns.GroupBy(ColKey).ToDictionary(g => g.Key, g => g.First());
            var filters = new HashSet<string>(next.Filters.Select(FilterKey));
            foreach (var c in mine)
            {
                bool undone;
                switch (c.Kind)
                {
                    case "table+": undone = !tables.Contains(c.Key); break;
                    case "table-": undone = tables.Contains(c.Key); break;
                    case "col+": undone = !cols.ContainsKey(c.Key); break;
                    case "col-": undone = cols.ContainsKey(c.Key); break;
                    case "cap": undone = cols.ContainsKey(c.Key) && !string.Equals((cols[c.Key].Caption ?? "").Trim(), c.Value, StringComparison.Ordinal); break;
                    case "filter+": undone = !filters.Contains(c.Key); break;
                    case "filter-": undone = filters.Contains(c.Key); break;
                    case "join":
                        undone = next.Joins.Any(j => string.Equals(j.Table, c.Key, StringComparison.OrdinalIgnoreCase)
                                                     && !string.Equals(string.IsNullOrEmpty(j.Type) ? "LEFT" : j.Type.ToUpperInvariant(), c.Value, StringComparison.Ordinal));
                        break;
                    default: undone = false; break;
                }
                if (undone) back.Add(c);
            }
            return back;
        }

        /// <summary>The user's own changes on the map stay in a new plan of the same design (4-Dec-2026): what the new plan takes back
        /// is put back by the program - unless the user's message names that column or rule (then they asked for it). Tables added or
        /// taken off by hand are left to the agent (their joins are its to make). Changes the plan in place; returns what was put back.</summary>
        public static List<string> Reapply(List<Change> mine, ViewPlan next, ViewPlan map, string userPrompt)
        {
            var back = new List<string>();
            if (mine == null || mine.Count == 0 || next == null || map == null || !string.Equals(next.Base, map.Base, StringComparison.OrdinalIgnoreCase)) return back;
            var tables = new HashSet<string>(next.Tables().Where(t => !string.IsNullOrEmpty(t)), StringComparer.OrdinalIgnoreCase);
            foreach (var c in Undone(mine, next))
            {
                switch (c.Kind)
                {
                    case "col-":       // dropped by hand, back in the plan
                    {
                        var col = next.Columns.FirstOrDefault(x => ColKey(x) == c.Key);
                        if (col == null || Asked(userPrompt, Named(col), col.Caption, map, next)) break;
                        next.Columns.RemoveAll(x => ColKey(x) == c.Key);
                        back.Add(c.Text);
                        break;
                    }
                    case "col+":       // added by hand, missing from the plan
                    {
                        var col = map.Columns.FirstOrDefault(x => ColKey(x) == c.Key);
                        if (col == null || (!string.IsNullOrEmpty(col.Table) && !tables.Contains(col.Table)) || Asked(userPrompt, Named(col), col.Caption, map, next)) break;
                        next.Columns.Add(col);
                        back.Add(c.Text);
                        break;
                    }
                    case "cap":        // captioned by hand, the plan has another caption
                    {
                        var col = next.Columns.FirstOrDefault(x => ColKey(x) == c.Key);
                        if (col == null || Asked(userPrompt, Named(col), col.Caption, map, next)) break;
                        col.Caption = c.Value;
                        back.Add(c.Text);
                        break;
                    }
                    case "filter-":    // rule dropped by hand, back in the plan
                    {
                        var f = next.Filters.FirstOrDefault(x => FilterKey(x) == c.Key);
                        if (f == null || Asked(userPrompt, f.Column, null, map, next)) break;
                        next.Filters.RemoveAll(x => FilterKey(x) == c.Key);
                        back.Add(c.Text);
                        break;
                    }
                    case "filter+":    // rule added by hand, missing from the plan
                    {
                        var f = map.Filters.FirstOrDefault(x => FilterKey(x) == c.Key);
                        if (f == null || (!string.IsNullOrEmpty(f.Table) && !tables.Contains(f.Table)) || Asked(userPrompt, f.Column, null, map, next)) break;
                        next.Filters.Add(f);
                        back.Add(c.Text);
                        break;
                    }
                    case "join":       // join type switched by hand
                    {
                        var j = next.Joins.FirstOrDefault(x => string.Equals(x.Table, c.Key, StringComparison.OrdinalIgnoreCase));
                        if (j == null || Asked(userPrompt, j.Table, null, map, next)) break;
                        j.Type = c.Value;
                        back.Add(c.Text);
                        break;
                    }
                }
            }
            return back;
        }

        /// <summary>Does the user's message name this column or rule: its name, or a word of its caption that no other column of the
        /// design has ("balance" for the balance, not "leave" when three columns are about leave)?</summary>
        static bool Asked(string prompt, string column, string caption, ViewPlan a, ViewPlan b)
        {
            string p = " " + Regex.Replace((prompt ?? "").ToUpperInvariant(), "<[^>]+>", " ") + " ";
            if (p.Trim().Length == 0) return false;
            string col = (column ?? "").Trim().ToUpperInvariant();
            if (col.Length > 1 && col != "*" && Regex.IsMatch(p, "(?<![A-Z0-9_])" + Regex.Escape(col) + "(?![A-Z0-9_])")) return true;
            var others = new HashSet<string>(StringComparer.Ordinal);
            foreach (var plan in new[] { a, b })
                if (plan != null)
                    foreach (var c in plan.Columns)
                        if (!string.Equals(c.Column, column, StringComparison.OrdinalIgnoreCase))
                            foreach (var w in Words((c.Column ?? "").Replace('_', ' ') + " " + (c.Caption ?? ""))) others.Add(w);
            foreach (var w in Words(caption).Distinct())
                if (w.Length >= 4 && !others.Contains(w) && Regex.IsMatch(p, "(?<![A-Z0-9])" + Regex.Escape(w))) return true;
            return false;
        }

        static IEnumerable<string> Words(string s) { return Regex.Split((s ?? "").ToUpperInvariant(), "[^A-Z0-9]+").Where(w => w.Length > 0); }
    }
}
