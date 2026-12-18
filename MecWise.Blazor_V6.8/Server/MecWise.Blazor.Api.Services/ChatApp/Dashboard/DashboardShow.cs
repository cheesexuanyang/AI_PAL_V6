using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ChatApp.Dashboard
{
    /// <summary>
    /// A screen's dashboard (step 4, 10-Dec-2026). In: { screen, field, filters }. The screen field must be a Dashboard item made by the
    /// Form Builder (EPF_SCRN_FIELDS: LITERAL with CLS_CTRL clsViewDashboard); its CTRL_PROP names the view and whether the program
    /// picks the charts. A designed dashboard is the one saved with the form's item (DDM_FORMS_FIELDS, latest save). The reader never
    /// names a view or a design, so anyone who may open the screen may see its counts (whole company, counts only, never rows).
    /// The program's picks are kept for 10 minutes per company and view, so a click does not pick again.
    /// </summary>
    public static class DashboardShow
    {
        static readonly Regex Id = new Regex(@"^[A-Za-z0-9_\-]{1,100}$");
        static readonly ConcurrentDictionary<string, Tuple<DateTime, JObject>> Picks = new ConcurrentDictionary<string, Tuple<DateTime, JObject>>();
        static readonly TimeSpan Keep = TimeSpan.FromMinutes(10);

        /// <param name="open">Ad Hoc (10-Dec-2026), for a dashboard set to follow the query open on the screen: { type, id } of that query
        /// and { params: { PARAM_ID: value } } (the filter boxes as the screen holds them).</param>
        /// <param name="mayUse">Whether the reader may run a query of this module (its access rights), for the Ad Hoc dashboard.</param>
        /// <param name="wait">The reader pressed "Keep waiting": the count may take DashboardCounter.WaitSeconds.</param>
        /// <param name="slider">The slider (17-Dec-2026): the reader's { col, min, max, below }, used only when the form's item has the
        /// slider switched on (V6Slider Y); its columns and starting column come from the item (V6SliderColumns, V6SliderStartsOn).</param>
        public static JObject Run(string connectionString, string compCode, string screen, string field, JToken filters, JObject open = null, Func<string, bool> mayUse = null, bool wait = false, JToken slider = null)
        {
            if (string.IsNullOrWhiteSpace(compCode)) return Fail("No company: sign in again.");
            if (screen == null || field == null || !Id.IsMatch(screen) || !Id.IsMatch(field)) return Fail("The screen or the dashboard's name is not valid.");
            string view, picks, from;
            JObject design = null, sl = null;
            bool formView = false;
            try
            {
                using (var db = new DashDb(connectionString) { Timeout = 10 })
                {
                    var f = db.Rows("SELECT CTRL_PROP_0 FROM EPF_SCRN_FIELDS WHERE SCRN_ID = @s AND FIELD_ID = @f AND CTRL_TYPE = 'LITERAL' AND CLS_CTRL = 'clsViewDashboard'",
                                    DashDb.P("@s", screen, "@f", field));
                    if (f.Count == 0) return Fail("The screen " + screen + " has no dashboard " + field + ". Save the form again in the Form Builder.");
                    var x = XDocument.Parse(Convert.ToString(f[0][0])).Root;
                    view = ((string)x.Element("V6View") ?? "").Trim();
                    picks = ((string)x.Element("V6UseProgramPicks") ?? "Y").Trim();
                    from = ((string)x.Element("V6ViewFrom") ?? "").Trim();
                    sl = SliderAsk(x, slider);
                    if (from == "query") return Query(db, connectionString, compCode, filters, open, mayUse, wait, sl);
                    // 18-Dec-2026: an empty View is this form's own view - the screen's Base View - so the dashboard follows the form
                    formView = view.Length == 0;
                    if (formView)
                    {
                        var bv = db.Rows("SELECT TOP 1 BASE_VIEW FROM EPF_SCRN WHERE SCRN_ID = @s", DashDb.P("@s", screen));
                        view = bv.Count > 0 ? Convert.ToString(bv[0][0]).Trim() : "";
                    }
                    if (view.Length == 0) return Fail("The dashboard has no view yet: pick one in its settings in the Form Builder.");
                    if (picks == "N") design = SavedDesign(db, screen, field, formView ? "" : view, view);
                }
            }
            catch (Exception e)
            {
                return Fail("The dashboard's settings could not be read: " + e.Message);
            }

            var res = Count(connectionString, compCode, view, design, Clicks(filters), null, null, wait, sl);
            // the form's view that can't be used: why, in the words of the Form Builder's red message (the counter's own safety check -
            // the view is opened once per ask)
            if (formView && (bool?)res["refused"] == true)
                return Fail("This form's view, " + view + ", can't be used: " + Why(view, Convert.ToString(res["error"])) + " Pick another view in the dashboard's settings in the Form Builder.");
            return res;
        }

        /// <summary>The slider's request for the counter (17-Dec-2026): the item's columns and starting column with the reader's column
        /// and range; null when the item has no slider (V6Slider is not Y - forms saved before the slider have none).</summary>
        static JObject SliderAsk(XElement x, JToken reader)
        {
            if (!string.Equals(((string)x.Element("V6Slider") ?? "").Trim(), "Y", StringComparison.OrdinalIgnoreCase)) return null;
            var cols = ((string)x.Element("V6SliderColumns") ?? "").Split(',').Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
            var ask = new JObject { ["cols"] = new JArray(cols.Cast<object>().ToArray()), ["start"] = ((string)x.Element("V6SliderStartsOn") ?? "").Trim() };
            if (reader is JObject r)
                foreach (var k in new[] { "col", "min", "max", "below" })
                    if (r[k] != null && r[k].Type != JTokenType.Null && r[k].Type != JTokenType.Object && r[k].Type != JTokenType.Array) ask[k] = r[k];
            return ask;
        }

        // ---------- Ad Hoc: the query open on the screen ----------
        /// <summary>The dashboard of an Ad Hoc query by itself ({ type, id, params }), as a screen set to follow the query gets it (tests).</summary>
        public static JObject ForQuery(string connectionString, string compCode, JObject open, JToken filters, Func<string, bool> mayUse, bool wait = false, JObject slider = null)
        {
            if (string.IsNullOrWhiteSpace(compCode)) return Fail("No company: sign in again.");
            try { using (var db = new DashDb(connectionString) { Timeout = 10 }) return Query(db, connectionString, compCode, filters, open, mayUse, wait, slider); }
            catch (Exception e) { return Fail("The query could not be read: " + e.Message); }
        }

        static JObject Query(DashDb db, string cn, string comp, JToken filters, JObject open, Func<string, bool> mayUse, bool wait, JObject slider)
        {
            string type = DashCond.Str(open == null ? null : open["type"]), id = DashCond.Str(open == null ? null : open["id"]);
            if (id.Length == 0) return NoDash("Open a query first: this dashboard shows the query open on the screen.");
            if (!Id.IsMatch(id)) return Fail("The query's name is not valid.");
            if (!string.Equals(type, "BRWS", StringComparison.OrdinalIgnoreCase)) return NoDash("This is an older kind of query (V5), so it has no dashboard.");
            var q = db.Rows("SELECT TOP 1 QUERY_TITLE, QUERY_ENABLED, MDULE_ID, BRWS_ID FROM DDM_QUERY WHERE QUERY_ID = @q", DashDb.P("@q", id));
            if (q.Count == 0) return Fail("There is no query " + id + ".");
            string title = Convert.ToString(q[0][0]).Trim(), module = Convert.ToString(q[0][2]).Trim(), brws = Convert.ToString(q[0][3]).Trim();
            if (!string.Equals(Convert.ToString(q[0][1]).Trim(), "Y", StringComparison.OrdinalIgnoreCase)) return NoDash("The query " + title + " is switched off.");
            if (mayUse != null && !mayUse(module)) return Fail("You do not have access to the query " + title + ", so its dashboard cannot be shown.");
            var b = db.Rows("SELECT TOP 1 BRWS_SQL FROM EPF_BRWS WHERE BRWS_ID = @b", DashDb.P("@b", brws));
            if (b.Count == 0) return NoDash("The query " + title + " has no SQL.");
            var shape = DashboardQuery.Parse(Convert.ToString(b[0][0]));
            if (shape.View == null) return NoDash(shape.NoDashboard);
            var prompts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var defaults = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in db.Rows("SELECT PARAM_ID, PARAM_PROMPT, PARAM_DEF_VALUE FROM DDM_QUERY_PARAM WHERE QUERY_ID = @q", DashDb.P("@q", id)))
            {
                prompts[Convert.ToString(p[0]).Trim()] = Convert.ToString(p[1]).Trim();
                defaults[Convert.ToString(p[0]).Trim()] = Convert.ToString(p[2]).Trim();
            }
            var notes = new List<string>();
            var conds = shape.Conditions(open["params"] as JObject, prompts, defaults, notes);
            // the query's conditions filter every chart (the counter takes at most 6 conditions a filter)
            var all = Clicks(filters);
            for (int i = 0; i < conds.Count; i += 6)
                all.Add(new JObject { ["chart"] = DashboardCounter.EveryChart, ["where"] = new JArray(conds.Skip(i).Take(6).Cast<object>().ToArray()) });
            // the slider of an Ad Hoc dashboard: the program picks its columns from the query's (the item's columns name no view)
            if (slider != null) { slider["cols"] = new JArray(); slider["start"] = ""; }
            var res = Count(cn, comp, shape.View, null, all, shape.Columns == null ? null : new JArray(shape.Columns.Cast<object>().ToArray()), "q:" + id, wait, slider);
            if ((bool?)res["ok"] != true) return res;
            res["query"] = title;
            if (conds.Count > 0 && res["rows"] != null && (long)res["rows"] < 2 && res["empty"] == null && res["one"] == null)
            {
                long n = (long)res["rows"];
                return new JObject { ["ok"] = true, ["view"] = res["view"], ["query"] = title, ["rowsAll"] = res["rowsAll"], [n == 0 ? "empty" : "one"] = true,
                    ["message"] = n == 0 ? "The query's filter boxes leave no rows." : "The query's filter boxes leave one row: a dashboard needs more than one." };
            }
            if (notes.Count > 0) { var arr = res["notes"] as JArray ?? new JArray(); foreach (var n in notes) arr.Insert(0, n); res["notes"] = arr; }
            return res;
        }

        /// <summary>The reader's clicks only: a filter on every chart comes from the query, never from the screen.</summary>
        static JArray Clicks(JToken filters)
        {
            var arr = new JArray();
            if (filters is JArray a)
                foreach (var f in a) if (!(f is JObject o) || DashCond.Str(o["chart"]) != DashboardCounter.EveryChart) arr.Add(f);
            return arr;
        }

        static JObject NoDash(string why) { return new JObject { ["ok"] = false, ["noDashboard"] = true, ["title"] = "This query has no dashboard", ["error"] = why }; }

        /// <summary>The counts for a screen's view: the saved design, or the program's picks (kept 10 minutes per company and view, and
        /// per Ad Hoc query when it shows only some of the view's columns).</summary>
        public static JObject Count(string connectionString, string compCode, string view, JObject design, JToken filters, JArray columns = null, string tag = null, bool wait = false, JObject slider = null)
        {
            string key = compCode.ToUpperInvariant() + "|" + view.ToUpperInvariant() + (tag == null ? "" : "|" + tag);
            bool fromPicks = false;
            if (design == null)
            {
                Tuple<DateTime, JObject> hit;
                if (Picks.TryGetValue(key, out hit) && DateTime.UtcNow - hit.Item1 < Keep) { design = hit.Item2; fromPicks = true; }
            }
            var req = new JObject { ["view"] = view, ["filters"] = filters != null && filters.Type == JTokenType.Array ? filters : new JArray() };
            if (design != null) req["dashboard"] = design;
            if (columns != null) req["columns"] = columns;
            if (wait) req["wait"] = true;
            if (slider != null) req["slider"] = slider;
            var res = DashboardCounter.Run(connectionString, compCode, req, null);
            if (fromPicks) res["by"] = "program";
            if (design == null && (bool?)res["ok"] == true && res["dashboard"] is JObject card)
            {
                Picks[key] = Tuple.Create(DateTime.UtcNow, card);
                if (Picks.Count > 500) foreach (var old in Picks.Where(p => DateTime.UtcNow - p.Value.Item1 >= Keep).Select(p => p.Key).ToList()) Picks.TryRemove(old, out _);
            }
            return res;
        }

        /// <summary>The design saved with the form's item (the screen is made from it on the same Save), for the screen's view; null when
        /// there is none. DDM_FORMS_FIELDS is large (every form's items, hundreds of MB) and keyed by project + form + item, so the form's
        /// project comes from DDM_FORMS first and each read is a key lookup. A form copied into another project: the newest save.
        /// 18-Dec-2026: itemView is the item's View as saved ("" = this form's view), used the view the screen counts; a design made for
        /// another view (the form's Base View changed since, or a design kept by mistake when the View changed) is not used: the program
        /// picks instead.</summary>
        public static JObject SavedDesign(DashDb db, string screen, string field, string view) { return SavedDesign(db, screen, field, view, view); }

        public static JObject SavedDesign(DashDb db, string screen, string field, string itemView, string used)
        {
            JObject best = null; DateTime bestAt = DateTime.MinValue;
            foreach (var p in db.Rows("SELECT PROJ_CODE FROM DDM_FORMS WHERE FORM_ID = @s", DashDb.P("@s", screen)))
            {
                foreach (var d in db.Rows("SELECT CTRL_PROP, TIME_LOG FROM DDM_FORMS_FIELDS WHERE PROJ_CODE = @p AND FORM_ID = @s AND FIELD_TYPE = 'epfDashboardField'",
                                          DashDb.P("@p", Convert.ToString(p[0]), "@s", screen)))
                {
                    var item = JObject.Parse(Convert.ToString(d[0]));
                    if (!string.Equals(Convert.ToString(item["name"]).Replace("-", "_"), field, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.Equals(Convert.ToString(item["view"]).Trim(), itemView, StringComparison.OrdinalIgnoreCase)) continue;
                    DateTime at = d[1] is DateTime t ? t : DateTime.MinValue;
                    if (best == null || at > bestAt) { best = item["dashboard"] as JObject; bestAt = at; }
                }
            }
            string made = best == null ? "" : Convert.ToString(best["view"]).Trim();
            if (made.Length > 0 && !string.Equals(made, used, StringComparison.OrdinalIgnoreCase)) return null;
            return best;
        }

        /// <summary>The safety check's reason said about "it" (this form's view), the same words as the Form Builder's red message
        /// (epfDashWhy): "SV_X has no company column ... It is not offered." -> "it has no company column ...".</summary>
        internal static string Why(string view, string error)
        {
            string r = Regex.Replace(error ?? "", @"\s*It is not offered\.?$", "");
            r = Regex.Replace(r, @", so it is not offered for dashboards\.?$", ".");
            if (r.StartsWith(view + " ", StringComparison.OrdinalIgnoreCase)) r = "it " + r.Substring(view.Length + 1);
            else if (r.StartsWith(view + "'s ", StringComparison.OrdinalIgnoreCase)) r = "its " + r.Substring(view.Length + 3);
            else if (r.StartsWith("There is no view called", StringComparison.Ordinal)) r = "there is no view with that name in the database.";
            return r;
        }

        static JObject Fail(string error) { return new JObject { ["ok"] = false, ["error"] = error }; }
    }
}
