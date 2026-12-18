using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using MecWise.Blazor.Api.Services.ChatApp.Dashboard;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

// The Dashboard counter against the PC test database: safety, company lock, read-only, filters, saved cards, timing.
// Names and counts only are printed.
class Program
{
    const string Cn = @"Data Source=DESKTOP-9KCFIUQ\SQL2025;Initial Catalog=MecWiseHRV68_STD;Integrated Security=SSPI";
    const string Div = "AV_SV_RPT_DIVERSITY";
    static int fails = 0, passes = 0;
    static void Check(bool ok, string what) { Console.WriteLine((ok ? "PASS  " : "FAIL  ") + what); if (ok) passes++; else fails++; }

    static long Scalar(string sql)
    {
        using (var c = new SqlConnection(Cn))
        using (var cmd = new SqlCommand(sql, c) { CommandTimeout = 300 })
        {
            c.Open();
            object o = cmd.ExecuteScalar();
            return o == null || o is DBNull ? -1 : Convert.ToInt64(o);
        }
    }

    // ---------- balances (14-Dec-2026): a marked balance counts each one's latest record, not every record added up ----------
    // The marks go in through DashboardGate.BalanceMarks (the AI_VIEW_BALANCE table is not on the database until the deploy).
    // Every number is compared with SQL written here on its own (ROW_NUMBER, newest first).
    static double Dbl(string sql)
    {
        using (var c = new SqlConnection(Cn))
        using (var cmd = new SqlCommand(sql, c) { CommandTimeout = 300 })
        {
            c.Open();
            object o = cmd.ExecuteScalar();
            return o == null || o is DBNull ? double.NaN : Convert.ToDouble(o);
        }
    }
    static double BoxV(JObject r, string label) { var b = r["boxes"].FirstOrDefault(x => (string)x["label"] == label); return b == null || b["value"] == null ? double.NaN : (double)b["value"]; }
    static double BarV(JObject r, string chart, string key) { var c = r["charts"].FirstOrDefault(x => (string)x["id"] == chart); var d = c == null ? null : c["data"]?.FirstOrDefault(x => (string)x["key"] == key); return d == null ? double.NaN : (double)d["v"]; }
    static bool Near(double a, double b) { return Math.Abs(a - b) < 0.01; }

    // the leave view's figures for a period (as docs\sql\AI_VIEW_BALANCE.sql marks them): every number but the serial and line numbers
    const string LevBal = "BF_AMT, CURR_YR_LEAV_AMT, LEAV_ETD, LEAV_UTD, LEAV_ADJ, LEAV_ADJ_SRVC_YR, LEAV_BAL, YR1_BF, YR2_BF, RSRV_NUM_1, RSRV_NUM_2, RSRV_NUM_3, " +
        "FULL_YR_ETLMT, PREV_ETLMT, BF_EXPIRY_DAYS, LEAV_BAL_YR, LEAV_BAL_ETD, POST_PERD, POST_PERD_ETLMT, POST_PERD_MP1, POST_PERD_ETLMT_MP1, POST_PERD_MP2, " +
        "POST_PERD_ETLMT_MP2, DAYS_PER_WEEK, ACC_UTD, CALC_ETLMT, CALC_YR1_BF, CALC_YR2_BF, CALC_LEAV_ETD, BF_FORFEIT, WTHHLD_MTHS, SUB_LEAV_USED, APLN_BAL";
    static int BalanceChecks()
    {
        const string Lev = "SV_LEV_EMPE_ETLMT_DETL_DESC", Mob = "SV_CLM_TRNS_MOBILE_DETL";
        var marks = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Lev] = new[] { LevBal, "EMPE_ID, LEAV_TYPE", "EFF_DATE_FR, SRL_NO, LINE_NO" },
            [Mob] = new[] { "CLM_ETLMT, CLMD_AMT, CLM_PEND, CLM_BAL_AMT", "EMPE_ID", "EVT_DATE, RUN_NO, LINE_NO" }
        };
        string latestLev = "(SELECT *, ROW_NUMBER() OVER (PARTITION BY EMPE_ID, LEAV_TYPE ORDER BY EFF_DATE_FR DESC, SRL_NO DESC, LINE_NO DESC) rn FROM dbo." + Lev + " WHERE COMP_CODE = N'SDA') t WHERE rn = 1";
        string latestMob = "(SELECT *, ROW_NUMBER() OVER (PARTITION BY EMPE_ID ORDER BY EVT_DATE DESC, RUN_NO DESC, LINE_NO DESC) rn FROM dbo." + Mob + " WHERE COMP_CODE = N'SDA') t WHERE rn = 1";
        var levCard = JObject.Parse(@"{ ""version"": 1,
            ""boxes"": [ { ""label"": ""Total balance"", ""sum"": ""LEAV_BAL"" }, { ""label"": ""Average balance"", ""average"": ""LEAV_BAL"" }, { ""label"": ""Records"", ""count"": ""rows"" } ],
            ""rows"": [ [ { ""id"": ""c1"", ""chart"": ""barsAcross"", ""by"": ""LEAV_DESC"", ""sum"": ""LEAV_BAL"", ""title"": ""Balance by leave"", ""width"": 6 },
                          { ""id"": ""c2"", ""chart"": ""barsAcross"", ""by"": ""LEAV_DESC"", ""count"": ""rows"", ""title"": ""Records by leave"", ""width"": 6 } ] ] }");
        var mobCard = JObject.Parse(@"{ ""version"": 1,
            ""boxes"": [ { ""label"": ""Total balance"", ""sum"": ""CLM_BAL_AMT"" }, { ""label"": ""Total claimed"", ""sum"": ""CLM_AMT"" } ],
            ""rows"": [ [ { ""id"": ""c1"", ""chart"": ""barsAcross"", ""by"": ""TYPE_SERVICE"", ""count"": ""rows"", ""title"": ""Lines by service"", ""width"": 6 } ] ] }");

        double sqlAll = Dbl("SELECT SUM(LEAV_BAL) FROM dbo." + Lev + " WHERE COMP_CODE = N'SDA'");
        double sqlLatest = Dbl("SELECT SUM(LEAV_BAL) FROM " + latestLev);
        double sqlAvg = Dbl("SELECT AVG(CONVERT(float, LEAV_BAL)) FROM " + latestLev);
        double sqlAL = Dbl("SELECT SUM(LEAV_BAL) FROM " + latestLev + " AND LEAV_DESC = N'Annual Leave'");
        double sqlRows = Dbl("SELECT COUNT(*) FROM dbo." + Lev + " WHERE COMP_CODE = N'SDA'");
        double sqlALrows = Dbl("SELECT COUNT(*) FROM dbo." + Lev + " WHERE COMP_CODE = N'SDA' AND LEAV_DESC = N'Annual Leave'");

        // 1. not marked: as before (every record added up)
        DashboardGate.BalanceMarks = new Dictionary<string, string[]>();
        var before = Run(Lev, "SDA", levCard);
        Check((bool)before["ok"] && Near(BoxV(before, "Total balance"), sqlAll) && !before["notes"].Any(n => ((string)n).Contains("balance")),
              "B-1 not marked: the total adds every record, as before (" + BoxV(before, "Total balance") + " = SQL " + sqlAll + "), no note");

        // 2. marked: each employee's latest record per leave type
        DashboardGate.BalanceMarks = marks;
        var log = new List<string>();
        var after = Run(Lev, "SDA", levCard, null, log);
        Check((bool)after["ok"] && Near(BoxV(after, "Total balance"), sqlLatest), "B-2 marked: Total balance = the latest record per employee + leave type (" + BoxV(after, "Total balance") + " = SQL " + sqlLatest + "; every record: " + sqlAll + ")");
        Check(Near(BarV(after, "c1", "Annual Leave"), sqlAL), "B-3 Annual Leave bar = " + BarV(after, "c1", "Annual Leave") + " (SQL " + sqlAL + "; adding every record gave " + BarV(before, "c1", "Annual Leave") + ")");
        Check(Math.Abs(BoxV(after, "Average balance") - sqlAvg) < 0.05, "B-4 Average balance = the average of the latest records (" + BoxV(after, "Average balance") + " vs SQL " + Math.Round(sqlAvg, 2) + ")");
        Check(Near(BoxV(after, "Records"), sqlRows) && Near(BarV(after, "c2", "Annual Leave"), sqlALrows), "B-5 counting records is unchanged (" + BoxV(after, "Records") + " rows, Annual Leave " + BarV(after, "c2", "Annual Leave") + " = SQL " + sqlALrows + ")");
        var note = after["notes"].Select(n => (string)n).FirstOrDefault(n => n.Contains("is a balance") || n.Contains("are balances")) ?? "";
        Check(note.Length > 0 && note.Contains("latest record per"), "B-6 the dashboard says why: " + note);
        Check(log.Any(s => s.Contains("ROW_NUMBER() OVER (PARTITION BY [COMP_CODE], [EMPE_ID], [LEAV_TYPE] ORDER BY [EFF_DATE_FR] DESC")) && log.All(s => s.TrimStart().StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase) && s.IndexOf(';') < 0),
              "B-7 the copy keeps the balance on the latest record (ROW_NUMBER per company, employee, leave type); every statement is still one SELECT");

        // 3. a click on Annual Leave: the box follows
        var bar = after["charts"].First(c => (string)c["id"] == "c1")["data"].First(d => (string)d["key"] == "Annual Leave");
        var click = Run(Lev, "SDA", levCard, new JArray(new JObject { ["chart"] = "c1", ["where"] = bar["where"] }));
        Check(Near(BoxV(click, "Total balance"), sqlAL), "B-8 clicking Annual Leave: Total balance " + BoxV(click, "Total balance") + " (SQL " + sqlAL + ")");

        // 4. no copy (a view over 15,000 rows is read straight): the same numbers
        DashboardPicker.CopyUpTo = 0;
        var noCopy = Run(Lev, "SDA", levCard);
        DashboardPicker.CopyUpTo = 15000;
        Check((bool)noCopy["ok"] && Near(BoxV(noCopy, "Total balance"), sqlLatest) && Near(BarV(noCopy, "c1", "Annual Leave"), sqlAL), "B-9 read straight from the view (no copy): the same " + BoxV(noCopy, "Total balance") + " / " + BarV(noCopy, "c1", "Annual Leave"));

        // 5. the program's picks and the Add a chart list still work on a marked view (big-view sample path too)
        var picks = Run(Lev, "SDA");
        double sqlApln = Dbl("SELECT SUM(APLN_BAL) FROM " + latestLev);
        var aplnBox = picks["boxes"].FirstOrDefault(x => ((string)x["label"]).Contains("Application Balance"));
        Check(aplnBox != null && Near((double)aplnBox["value"], sqlApln), "B-10a the program's own \"Total Application Balance\" box = " + (aplnBox == null ? "-" : (string)aplnBox["value"]) + " (SQL latest " + sqlApln + "; every record " + Dbl("SELECT SUM(APLN_BAL) FROM dbo." + Lev + " WHERE COMP_CODE = N'SDA'") + ")");
        Check((bool)picks["ok"] && picks["charts"].Count() > 0, "B-10 the program's picks on the marked view: " + picks["boxes"].Count() + " boxes, " + picks["charts"].Count() + " charts; boxes " +
              string.Join(" | ", picks["boxes"].Select(b => b["label"] + " " + (b["text"] ?? b["value"]))) + "; note: " + (picks["notes"].Select(n => (string)n).FirstOrDefault() ?? "-"));
        DashboardPicker.SampleAbove = 1000;
        var sampled = Run(Lev, "SDA");
        DashboardPicker.SampleAbove = 15000;
        Check((bool)sampled["ok"], "B-11 picks from a sample (as a big view would) still work: " + sampled["charts"].Count() + " charts");
        var more = DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = Lev, ["suggestOnly"] = true }, null);
        Check((bool)more["ok"] && more["more"].Count() > 0, "B-12 the Add a chart list still works: " + more["more"].Count() + " charts");

        // 6. mobile claims: the balance is each employee's latest claim; the claim amount still adds up
        double mBal = Dbl("SELECT SUM(CLM_BAL_AMT) FROM " + latestMob), mAll = Dbl("SELECT SUM(CLM_BAL_AMT) FROM dbo." + Mob + " WHERE COMP_CODE = N'SDA'"), mAmt = Dbl("SELECT SUM(CLM_AMT) FROM dbo." + Mob + " WHERE COMP_CODE = N'SDA'");
        var mob = Run(Mob, "SDA", mobCard);
        Check((bool)mob["ok"] && Near(BoxV(mob, "Total balance"), mBal) && Near(BoxV(mob, "Total claimed"), mAmt),
              "B-13 mobile: Total balance " + BoxV(mob, "Total balance") + " (SQL latest " + mBal + "; every line " + mAll + "), Total claimed " + BoxV(mob, "Total claimed") + " (SQL " + mAmt + ", still added up)");

        // 7. a mark naming a column the view does not have is not used (the view is read as before)
        DashboardGate.BalanceMarks = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { [Lev] = new[] { "LEAV_BAL", "EMPE_ID, NO_SUCH_COL", "EFF_DATE_FR" } };
        var bad = Run(Lev, "SDA", levCard);
        Check((bool)bad["ok"] && Near(BoxV(bad, "Total balance"), sqlAll), "B-14 a mark naming a column the view does not have is ignored: " + BoxV(bad, "Total balance"));
        DashboardGate.BalanceMarks = null;

        // 8. the marks from the table itself: before the deploy there is no table (read as before); after it, the table's marks
        bool table = Dbl("SELECT CASE WHEN OBJECT_ID(N'dbo.AI_VIEW_BALANCE') IS NULL THEN 0 ELSE 1 END") == 1;
        var plain = Run(Lev, "SDA", levCard);
        var plainMob = Run(Mob, "SDA", mobCard);
        if (!table) Check((bool)plain["ok"] && Near(BoxV(plain, "Total balance"), sqlAll), "B-15 without the AI_VIEW_BALANCE table the view reads as before: " + BoxV(plain, "Total balance"));
        else Check((bool)plain["ok"] && Near(BoxV(plain, "Total balance"), sqlLatest) && Near(BarV(plain, "c1", "Annual Leave"), sqlAL) && Near(BoxV(plainMob, "Total balance"), mBal),
                   "B-15 the marks read from the AI_VIEW_BALANCE table: leave " + BoxV(plain, "Total balance") + " / Annual Leave " + BarV(plain, "c1", "Annual Leave") + ", mobile balance " + BoxV(plainMob, "Total balance"));
        Console.WriteLine(passes + "/" + (passes + fails) + " checks passed");
        return fails;
    }

    // ---------- "Make my own chart" (14-Dec-2026): the boxes -> the program's chart, its numbers = SQL written here on its own ----------
    static JObject Own(string view, string ownJson, List<string> log = null)
    {
        return DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = view, ["own"] = JObject.Parse(ownJson) }, log);
    }
    static JObject Pv(JObject r) { return r["charts"] == null ? null : (JObject)r["charts"].FirstOrDefault(); }
    static string Notes(JObject r) { return string.Join(" | ", (r["notes"] as JArray ?? new JArray()).Select(n => (string)n)); }
    static double DataSum(JObject c) { return c == null || c["data"] == null ? double.NaN : c["data"].Sum(d => (double)d["v"]); }
    static double Step(double p90) { if (!(p90 > 0)) return 0; double raw = p90 / 5, e = Math.Pow(10, Math.Floor(Math.Log10(raw))), m = raw / e; return (m <= 1 ? 1 : m <= 2 ? 2 : m <= 2.5 ? 2.5 : m <= 5 ? 5 : 10) * e; }
    // ---------- the slider (17-Dec-2026): every number against SQL written here on its own ----------
    static JObject Sl(string view, JObject slider, JObject dashboard = null, JArray filters = null)
    {
        var req = new JObject { ["view"] = view };
        if (slider != null) req["slider"] = slider;
        if (dashboard != null) req["dashboard"] = dashboard;
        if (filters != null) req["filters"] = filters;
        return DashboardCounter.Run(Cn, "SDA", req, null);
    }
    static long Sum(JToken counts, int from = 0, int to = int.MaxValue)
    {
        long s = 0; int i = 0;
        foreach (var c in (JArray)counts) { if (i >= from && i < to) s += (long)c; i++; }
        return s;
    }
    static int SliderChecks()
    {
        const string P = "SV_EMPE_PROFILE", W = " FROM dbo.SV_EMPE_PROFILE WHERE COMP_CODE = 'SDA'";
        long all = Scalar("SELECT COUNT(*)" + W);
        var none = Sl(P, null);
        Check((bool)none["ok"] && none["slider"] == null, "SL-0 no slider asked (every form saved before): no slider in the answer");

        // 1. the program's picks
        var a = Sl(P, new JObject());
        var s = (JObject)a["slider"];
        var cols = ((JArray)s["cols"]).Select(c => (string)c["col"]).ToList();
        Console.WriteLine("      picks: " + string.Join(", ", ((JArray)s["cols"]).Select(c => c["col"] + " (" + c["caption"] + ", " + c["kind"] + ")")) + "; " + a["ms"] + " ms vs " + none["ms"] + " ms without");
        Check((bool)a["ok"] && cols.Count >= 1 && cols.Count <= 4 && (string)s["col"] == cols[0] && s["range"] == null && (long)a["rows"] == all, "SL-1 the program picks 1-4 columns and opens on the first, full range (" + a["rows"] + " of " + all + ")");
        bool filled = cols.All(c =>
        {
            string kind = (string)((JArray)s["cols"]).First(x => (string)x["col"] == c)["kind"];
            long n = Scalar("SELECT COUNT(*)" + W + " AND " + c + " IS NOT NULL" + (kind == "number" ? " AND " + c + " <> 0" : ""));
            return n >= 0.3 * all && (kind == "date" || kind == "number");
        });
        Check(filled, "SL-2 each pick is a date or a number that at least 30% of the records have (a number: other than 0)");
        var line = ((JArray)a["dashboard"]["rows"]).SelectMany(r => r).FirstOrDefault(c => (string)c["chart"] == "line");
        Check(line == null || cols[0] == (string)line["by"], "SL-3 the line chart's date comes first (" + (line == null ? "no line chart" : (string)line["by"]) + ")");
        Check(Sum(s["counts"]) + (long)s["blank"] == all && (long)s["all"] == all && (long)s["total"] == all,
              "SL-4 the little bars + the blanks = every record (" + Sum(s["counts"]) + " + " + s["blank"] + " = " + all + "); all and total " + s["all"] + "/" + s["total"]);

        // 2. the designer's columns, Employee Commencing Date by year
        const string J = "EMPE_CMMC_DATE";
        var des = new JObject { ["cols"] = new JArray("EMPE_CMMC_DATE", "EMPE_END_DATE", "EMPE_AGE"), ["start"] = "EMPE_CMMC_DATE" };
        var b = Sl(P, des);
        var bs = (JObject)b["slider"];
        long y0 = Scalar("SELECT YEAR(MIN(" + J + "))" + W), y1 = Scalar("SELECT YEAR(MAX(" + J + "))" + W), blankJ = Scalar("SELECT COUNT(*)" + W + " AND " + J + " IS NULL");
        Check(((JArray)bs["cols"]).Count == 3 && (string)bs["col"] == J && (string)bs["unit"] == "year" && (long)bs["blank"] == blankJ &&
              ((bool)bs["foldLo"] || (long)(double)bs["lo"] == y0) && ((bool)bs["foldHi"] || (long)(double)bs["hi"] == y1) &&
              (string)bs["first"] == Scalar("SELECT CONVERT(int, CONVERT(char(8), MIN(" + J + "), 112))" + W).ToString().Insert(4, "-").Insert(7, "-"),
              "SL-5 the designer's 3 columns; " + J + " by year " + bs["lo"] + (((bool)bs["foldLo"]) ? " (folded)" : "") + " - " + bs["hi"] + (((bool)bs["foldHi"]) ? " (folded)" : "") +
              " (SQL " + y0 + "-" + y1 + "), " + blankJ + " blank, first " + bs["first"]);
        // the bars per year against SQL
        double lo = (double)bs["lo"]; var counts = (JArray)bs["counts"]; bool barsOk = true;
        for (int i = 1; i < counts.Count - 1; i++)
        {
            long yr = (long)lo + i;
            if ((long)counts[i] != Scalar("SELECT COUNT(*)" + W + " AND YEAR(" + J + ") = " + yr)) { barsOk = false; Console.WriteLine("      year " + yr + ": " + counts[i]); }
        }
        Check(barsOk, "SL-6 the little bars match SQL year by year (" + counts.Count + " years)");

        // 3. the ranges people send
        var r1 = Sl(P, new JObject(des) { ["col"] = J, ["min"] = "2015-01-01", ["below"] = "2023-01-01" });
        long q1 = Scalar("SELECT COUNT(*)" + W + " AND " + J + " >= '2015-01-01' AND " + J + " < '2023-01-01'");
        Check((bool)r1["ok"] && (long)r1["rows"] == q1 && r1["slider"]["range"] != null && (long)r1["slider"]["total"] == all, "SL-7 2015 - 2022: " + r1["rows"] + " (SQL " + q1 + "; the prototype said 120); total before the slider " + r1["slider"]["total"]);
        Check(r1["slider"]["counts"].ToString(Formatting.None) == bs["counts"].ToString(Formatting.None), "SL-8 the little bars do not follow the slider (same as at full range)");
        var r2 = Sl(P, new JObject(des) { ["col"] = J, ["min"] = "2025-04-01", ["max"] = "2026-03-31" });
        long q2 = Scalar("SELECT COUNT(*)" + W + " AND " + J + " >= '2025-04-01' AND " + J + " < '2026-04-01'");
        Check((bool)r2["ok"] && (long)r2["rows"] == q2, "SL-9 typed 1 Apr 2025 - 31 Mar 2026 (the last day counts): " + r2["rows"] + " (SQL " + q2 + "; prototype 12)");
        var r3 = Sl(P, new JObject(des) { ["col"] = "EMPE_END_DATE", ["min"] = "1900-01-01" });
        long q3 = Scalar("SELECT COUNT(*)" + W + " AND EMPE_END_DATE IS NOT NULL");
        Check((bool)r3["ok"] && (long)r3["rows"] == q3 && (string)r3["slider"]["col"] == "EMPE_END_DATE", "SL-10 blanks are left out while narrowed: " + r3["rows"] + " with an end date (SQL " + q3 + ")");
        var r4 = Sl(P, new JObject(des) { ["col"] = "EMPE_AGE", ["min"] = 21, ["below"] = 36 });
        long q4 = Scalar("SELECT COUNT(*)" + W + " AND EMPE_AGE >= 21 AND EMPE_AGE < 36");
        var s4 = (JObject)r4["slider"];
        long bars4 = 0; double lo4 = (double)s4["lo"], st4 = (double)s4["step"]; int k4 = 0;
        foreach (var c in (JArray)s4["counts"]) { double v = lo4 + k4 * st4; if (v >= 21 && v < 36) bars4 += (long)c; k4++; }
        Check((bool)r4["ok"] && (long)r4["rows"] == q4 && (string)s4["unit"] == "num" && (bars4 == q4 || st4 != 1),
              "SL-11 Age 21 up to 36: " + r4["rows"] + " (SQL " + q4 + "); the little bars 21-35 add up to " + bars4 + "; steps of " + st4 + " from " + lo4 + (((bool)s4["foldHi"]) ? " (top folded)" : ""));
        // a click with the slider: the bars follow the click, the range and the click both count
        var ch = ((JArray)a["charts"]).First(c => c["data"] != null && !(bool)(c["personal"] ?? false) && c["data"].Count() > 1);
        var click = new JArray(new JObject { ["chart"] = ch["id"], ["where"] = ch["data"][0]["where"] });
        var c0 = Sl(P, new JObject(des), (JObject)a["dashboard"], click);
        var c1 = Sl(P, new JObject(des) { ["col"] = J, ["min"] = "2015-01-01", ["below"] = "2023-01-01" }, (JObject)a["dashboard"], click);
        var cs = (JObject)c0["slider"]; int i15 = (int)(2015 - (double)cs["lo"]), i23 = (int)(2023 - (double)cs["lo"]);
        Check((bool)c1["ok"] && (long)c1["rows"] < (long)r1["rows"] && (long)c1["rows"] == Sum(cs["counts"], i15, i23) && (long)c1["slider"]["total"] == (long)c0["rows"] && (long)cs["all"] == all,
              "SL-12 click " + ch["title"] + " = " + ch["data"][0]["label"] + " with 2015 - 2022: " + c1["rows"] + " = the clicked bars 2015-2022 (" + Sum(cs["counts"], i15, i23) + "); total " + c1["slider"]["total"] + " = the click alone (" + c0["rows"] + ")");
        // the number boxes follow the slider
        var rowBox1 = ((JArray)r1["boxes"]).FirstOrDefault(x => (string)x["count"] == "rows" && x["where"] == null);
        Check(rowBox1 == null || (long)(double)rowBox1["value"] == q1, "SL-13 the row box counts the slider's range (" + (rowBox1 == null ? "no row box" : rowBox1["label"] + " " + rowBox1["value"]) + ")");

        // 4. what is refused or left out
        var e1 = Sl(P, new JObject(des) { ["col"] = J, ["min"] = "2015-13-01" });
        var e2 = Sl(P, new JObject(des) { ["col"] = J, ["max"] = "2020-01-01", ["below"] = "2021-01-01" });
        var e3 = Sl(P, new JObject(des) { ["col"] = J, ["min"] = "1800-01-01" });
        var e4 = Sl(P, new JObject(des) { ["col"] = "EMPE_AGE", ["min"] = "abc" });
        var e5 = Sl(P, new JObject(des) { ["col"] = J, ["min"] = "2022-01-01", ["max"] = "2015-01-01" });
        Check(new[] { e1, e2, e3, e4, e5 }.All(e => !(bool)e["ok"] && ((string)e["error"]).StartsWith("The slider's range cannot be used")),
              "SL-14 bad ranges are refused: " + string.Join(" | ", new[] { e1, e2, e3, e4, e5 }.Select(e => ((string)e["error"]).Replace("The slider's range cannot be used: ", ""))));
        var n1 = Sl(P, new JObject { ["cols"] = new JArray(J), ["start"] = J, ["col"] = "EMPE_AGE", ["min"] = 30 });
        Check((bool)n1["ok"] && (long)n1["rows"] == all && (string)n1["slider"]["col"] == J && n1["slider"]["range"] == null, "SL-15 a column the designer did not offer: its range is not applied (" + n1["rows"] + " rows)");

        JObject list;
        { var req = new JObject { ["view"] = P, ["sliderList"] = true }; list = (JObject)DashboardCounter.Run(Cn, "SDA", req, null)["slider"]; }
        var notOff = (JArray)list["notOffered"]; var offered = (JArray)list["offered"];
        Console.WriteLine("      offered " + offered.Count + ": " + string.Join(", ", offered.Select(o => o["col"] + " " + o["has"] + (((long)o["zeros"]) > 0 ? "/" + o["zeros"] + " zeros" : "") + ((bool)o["pick"] ? " *" : ""))));
        Console.WriteLine("      not offered " + notOff.Count + ": " + string.Join("; ", notOff.Select(o => o["col"] + " (" + o["why"] + ")")));
        long hasJ = Scalar("SELECT COUNT(*)" + W + " AND " + J + " IS NOT NULL");
        Check(offered.Any(o => (string)o["col"] == J && (long)o["has"] == hasJ) && ((JArray)list["picks"]).Select(x => (string)x).SequenceEqual(cols) && (long)list["rows"] == all,
              "SL-16 the Form Builder's list: " + J + " has " + hasJ + " (SQL), the program's picks are marked and match SL-1, " + list["rows"] + " rows");
        var bad = notOff.Select(o => (string)o["col"]).ToList();
        var nb = Sl(P, new JObject { ["cols"] = new JArray(bad.Concat(new[] { J }).Cast<object>().ToArray()) });
        var left = ((JArray)nb["slider"]["cols"]).Select(c => (string)c["col"]).ToList();
        var sens = notOff.Where(o => ((string)o["why"]).StartsWith("sensitive") || (string)o["why"] == "personal").Select(o => (string)o["col"]).ToList();
        Check((bool)nb["ok"] && sens.Count > 0 && !left.Intersect(sens).Any() && left.Count <= 8, "SL-17 the designer names the " + bad.Count + " columns not offered: the sensitive or personal ones (" + string.Join(", ", sens) + ") are never used; at most 8 kept: " +
              string.Join(", ", ((JArray)nb["slider"]["cols"]).Select(c => (string)c["col"])));

        // 5. Ad Hoc: the program picks from the query's columns; months for "this year" queries
        Func<string, bool> any = m => true;
        Func<string, JObject, JObject> q = (id, sl) => DashboardShow.ForQuery(Cn, "SDA", new JObject { ["type"] = "BRWS", ["id"] = id, ["params"] = new JObject() }, null, any, false, sl);
        var med = q("2612000022", new JObject { ["cols"] = new JArray("EMPE_AGE") });
        var ms = (JObject)med["slider"];
        Console.WriteLine("      medical query: " + med["view"] + ", picks " + (ms == null ? "none" : string.Join(", ", ((JArray)ms["cols"]).Select(c => c["col"] + " (" + c["caption"] + ")"))) + " " + med["error"]);
        Check((bool)med["ok"] && ms != null && !((JArray)ms["cols"]).Any(c => (string)c["col"] == "EMPE_AGE") && ((JArray)ms["cols"]).All(c => ((string)c["caption"]).Any(char.IsLower)),
              "SL-18 an Ad Hoc query: the program picks (the item's columns are not used), names in capitals shown as words");
        var mcols = ((JArray)ms["cols"]).Select(c => (string)c["col"]).ToList();
        string days = mcols.FirstOrDefault(c => c == "CUR_APLN_AMT");
        if (days != null)
        {
            var d5 = q("2612000022", new JObject { ["col"] = days, ["min"] = 5 });
            long qd = Scalar("SELECT COUNT(*) FROM dbo.AV_SV_RPT_MEDICAL_LEAVE WHERE COMP_CODE = 'SDA' AND CUR_APLN_AMT >= 5");
            Check((bool)d5["ok"] && (long)d5["rows"] == qd, "SL-19 medical Days 5 and above: " + d5["rows"] + " (SQL " + qd + "; prototype 7)");
        }
        else Check(false, "SL-19 the medical query's Days (CUR_APLN_AMT) is not among the picks: " + string.Join(", ", mcols));
        var app = q("2612000017", new JObject());
        var aps = (JObject)app["slider"];
        Check((bool)app["ok"] && aps != null && (string)aps["unit"] == "month", "SL-20 this year's leave applications: steps of a month (" + (aps == null ? "-" : aps["col"] + " " + aps["unit"] + " " + aps["lo"] + "-" + aps["hi"]) + ")");
        if (aps != null)
        {
            string ac = (string)aps["col"];
            var fj = q("2612000017", new JObject { ["col"] = ac, ["min"] = "2026-02-01", ["below"] = "2026-07-01" });
            var jn = q("2612000017", new JObject { ["col"] = ac, ["min"] = "2026-06-01", ["below"] = "2026-07-01" });
            string AW = " FROM dbo.AV_THIS_YEAR_S_LEAVE_APPLICATIONS_BY_LEAVE WHERE COMP_CODE = 'SDA' AND " + ac;
            long qfj = Scalar("SELECT COUNT(*)" + AW + " >= '2026-02-01' AND " + ac + " < '2026-07-01'"), qjn = Scalar("SELECT COUNT(*)" + AW + " >= '2026-06-01' AND " + ac + " < '2026-07-01'");
            Check((bool)fj["ok"] && (long)fj["rows"] == qfj && (long)jn["rows"] == qjn, "SL-21 Feb - Jun 2026: " + fj["rows"] + " (SQL " + qfj + "; prototype 117), June only " + jn["rows"] + " (SQL " + qjn + "; prototype 45)");
        }

        // 6. the item's settings as the server reads them (DashboardShow.SliderAsk, the XML the Engine writes)
        var ask = typeof(DashboardShow).GetMethod("SliderAsk", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var x1 = System.Xml.Linq.XDocument.Parse("<CONTROL><V6View>SV_EMPE_PROFILE</V6View><V6Slider>Y</V6Slider><V6SliderColumns>EMPE_CMMC_DATE, EMPE_AGE</V6SliderColumns><V6SliderStartsOn>EMPE_AGE</V6SliderStartsOn></CONTROL>").Root;
        var x0 = System.Xml.Linq.XDocument.Parse("<CONTROL><V6View>SV_EMPE_PROFILE</V6View></CONTROL>").Root;
        var k1 = (JObject)ask.Invoke(null, new object[] { x1, JObject.Parse("{\"col\":\"EMPE_AGE\",\"min\":30,\"max\":{\"x\":1},\"cols\":[\"HACK\"]}") });
        var k0 = (JObject)ask.Invoke(null, new object[] { x0, JObject.Parse("{\"col\":\"EMPE_AGE\",\"min\":30}") });
        Check(k0 == null && k1 != null && k1["cols"].ToString(Formatting.None) == "[\"EMPE_CMMC_DATE\",\"EMPE_AGE\"]" && (string)k1["start"] == "EMPE_AGE" && (string)k1["col"] == "EMPE_AGE" &&
              (long)k1["min"] == 30 && k1["max"] == null,
              "SL-22 the item's settings: no V6Slider = no slider; the reader sends only col/min/max/below as plain values (the columns come from the item): " + k1.ToString(Formatting.None));
        return fails == 0 ? 0 : 1;
    }

    static int OwnChecks()
    {
        const string Lev = "SV_LEV_EMPE_ETLMT_DETL_DESC", Mob = "SV_CLM_TRNS_MOBILE_DETL";
        // the marks as the table will hold them after the deploy: balances (as today) + the year and unit marks
        DashboardGate.BalanceMarks = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            [Lev] = new[] { LevBal, "EMPE_ID, LEAV_TYPE", "EFF_DATE_FR, SRL_NO, LINE_NO", "EFF_DATE_FR", "EFF_DATE_TO", "LEAV_TYPE_UOM" },
            [Mob] = new[] { "CLM_ETLMT, CLMD_AMT, CLM_PEND, CLM_BAL_AMT", "EMPE_ID", "EVT_DATE, RUN_NO, LINE_NO", "EVT_DATE", "", "" }
        };
        Func<string, string> latestLev = w => "(SELECT *, ROW_NUMBER() OVER (PARTITION BY EMPE_ID, LEAV_TYPE ORDER BY EFF_DATE_FR DESC, SRL_NO DESC, LINE_NO DESC) rn FROM dbo." + Lev +
                                               " WHERE COMP_CODE = N'SDA'" + (w.Length > 0 ? " AND " + w : "") + ") t WHERE rn = 1";
        Func<string, string> latestMob = w => "(SELECT *, ROW_NUMBER() OVER (PARTITION BY EMPE_ID ORDER BY EVT_DATE DESC, RUN_NO DESC, LINE_NO DESC) rn FROM dbo." + Mob +
                                               " WHERE COMP_CODE = N'SDA'" + (w.Length > 0 ? " AND " + w : "") + ") t WHERE rn = 1";
        const string In2025 = "EFF_DATE_FR < '2026-01-01' AND (EFF_DATE_TO IS NULL OR EFF_DATE_TO >= '2025-01-01')", Day = "LTRIM(RTRIM(LEAV_TYPE_UOM)) = N'DAY'";

        // 1. the boxes' choices
        var sw = Stopwatch.StartNew();
        var cols = DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = Lev, ["suggestOnly"] = true, ["ownColumns"] = true }, null);
        var own = cols["own"] as JObject;
        Func<string, string, bool> listed = (list, col) => own != null && own[list] is JArray a && a.Any(x => (string)x["col"] == col);
        Check(own != null && (string)own["people"]?["col"] == "EMPE_ID" && listed("numbers", "LEAV_BAL") && own["numbers"].First(x => (string)x["col"] == "LEAV_BAL")["balance"].Value<bool>() &&
              listed("words", "LEAV_SCHM") && listed("words", "LEAV_TYPE_UOM") && listed("dates", "EFF_DATE_FR") && (string)own["yearKind"] == "period" &&
              own["years"].Any(y => (string)y["v"] == "EFF_DATE_FR|2025" && (string)y["name"] == "in force in 2025") && (string)own["unit"]?["col"] == "LEAV_TYPE_UOM",
              "O-1 the boxes' choices (" + sw.ElapsedMilliseconds + " ms, with the Add a chart list): employees by EMPE_ID; " + (own == null ? "-" : own["numbers"].Count() + " numbers, " + own["words"].Count() + " words (" +
              string.Join(", ", own["words"].Select(x => (string)x["col"])) + "), " + own["dates"].Count() + " dates, " + own["years"].Count() + " years from \"" + own["years"].First()["name"] + "\""));
        Check(own != null && !own["words"].Concat(own["numbers"]).Any(x => (string)x["col"] == "EMPE_ID" || (string)x["col"] == "SRL_NO"),
              "O-1b the employee column and serial numbers are not offered as columns");
        var vals = DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = Lev, ["ownValues"] = "LEAV_TYPE_UOM" }, null);
        double sqlDayRows = Dbl("SELECT COUNT(*) FROM dbo." + Lev + " WHERE COMP_CODE = N'SDA' AND " + Day);
        var dayV = vals["values"]?.FirstOrDefault(x => (string)x["v"] == "DAY");
        Check(dayV != null && Near((double)dayV["n"], sqlDayRows) && vals["values"].Any(x => (string)x["v"] == "HOUR"), "O-2 Only where's values: DAY " + dayV?["n"] + " records (SQL " + sqlDayRows + "), HOUR too");

        // 2. the mock-up's example: Total Balance by Leave Scheme, in force in 2025, only DAY
        var log = new List<string>();
        sw.Restart();
        var r1 = Own(Lev, @"{ m: 'sum:LEAV_BAL', people: 'EMPE_ID', by: 'LEAV_SCHM', byKind: 'word', year: 'EFF_DATE_FR|2025', oc: 'LEAV_TYPE_UOM', ov: 'DAY' }", log);
        long ms1 = sw.ElapsedMilliseconds;
        var c1 = Pv(r1);
        double sql1 = Dbl("SELECT SUM(LEAV_BAL) FROM " + latestLev(In2025 + " AND " + Day));
        double sql14 = Dbl("SELECT SUM(LEAV_BAL) FROM " + latestLev(In2025 + " AND " + Day) + " AND LEAV_SCHM = N'14DAYSAL'");
        Check(c1 != null && (string)c1["chart"] == "barsAcross" && Near((double)c1["total"], sql1) && Near(DataSum(c1), sql1),
              "O-3 the mock-up's example: " + c1?["chart"] + " \"" + c1?["title"] + "\" total " + c1?["total"] + " = SQL " + sql1 + " (the mock-up showed 136,137; " + ms1 + " ms, " + r1["reads"] + " reads)");
        Check(Near(BarV(r1, "pv", "14DAYSAL"), sql14), "O-4 its 14DAYSAL bar " + BarV(r1, "pv", "14DAYSAL") + " = SQL " + sql14);
        Check(Notes(r1).Contains("latest record per Leave") && Notes(r1).Contains("in force in 2025") && ((string)c1?["title"] ?? "").StartsWith("In force in 2025: total"),
              "O-5 says why: " + Notes(r1));
        Check(log.All(s => s.TrimStart().StartsWith("SELECT ", StringComparison.OrdinalIgnoreCase) && s.IndexOf(';') < 0) && log.Any(s => s.Contains("ROW_NUMBER()") && s.Contains("[EFF_DATE_TO] IS NULL OR")),
              "O-6 only reads (" + log.Count + " SELECTs); the year is applied before each latest record is found");
        // the same without "only DAY": the units are mixed -> a note
        var r1b = Own(Lev, @"{ m: 'sum:LEAV_BAL', people: 'EMPE_ID', by: 'LEAV_SCHM', byKind: 'word', year: 'EFF_DATE_FR|2025' }");
        Check(Notes(r1b).Contains("mix") && Notes(r1b).Contains("DAY") && Notes(r1b).Contains("HOUR"), "O-7 days and hours mixed: " + Notes(r1b).Split('|').Last().Trim());

        // 3. an average: bars, no share of a total, "All others" = the average of their records together
        var r2 = Own(Lev, @"{ m: 'avg:LEAV_BAL', people: 'EMPE_ID', by: 'LEAV_DESC', byKind: 'word' }");
        var c2 = Pv(r2);
        string firstKey = (string)c2?["data"]?[0]?["key"] ?? "";
        double sqlAvgAL = Dbl("SELECT AVG(CONVERT(float, LEAV_BAL)) FROM " + latestLev("") + " AND LTRIM(RTRIM(LEAV_DESC)) = N'" + firstKey.Replace("'", "''") + "'");
        var oth = c2?["data"]?.FirstOrDefault(d => (string)d["key"] == "␟all-others");
        double sqlOth = double.NaN;
        if (oth != null)
        {
            var top = c2["data"].Where(d => (string)d["key"] != "␟all-others").Select(d => "N'" + ((string)d["key"]).Replace("'", "''") + "'");
            sqlOth = Dbl("SELECT AVG(CONVERT(float, LEAV_BAL)) FROM " + latestLev("") + " AND ISNULL(LTRIM(RTRIM(LEAV_DESC)), N'') NOT IN (" + string.Join(", ", top) + ") AND LEAV_DESC IS NOT NULL");
        }
        Console.WriteLine("  avg labels: " + string.Join(" / ", (c2?["data"] ?? new JArray()).Select(d => (string)d["key"] + "=" + d["v"])));
        Check(c2 != null && (string)c2["chart"] == "barsAcross" && (string)c2["average"] == "LEAV_BAL" && (double)c2["total"] == 0 && Math.Abs(BarV(r2, "pv", firstKey) - sqlAvgAL) < 0.005 &&
              (oth == null || Math.Abs((double)oth["v"] - sqlOth) < 0.005),
              "O-8 Average balance by leave: " + firstKey + " " + Math.Round(BarV(r2, "pv", firstKey), 3) + " = SQL " + Math.Round(sqlAvgAL, 3) + "; All others " + (oth == null ? "none" : Math.Round((double)oth["v"], 3) + " = SQL " + Math.Round(sqlOth, 3)));

        // 4. a number in bands: records by balance (employees -> records, with a note)
        var r3 = Own(Lev, @"{ m: 'emp', people: 'EMPE_ID', by: 'LEAV_BAL', byKind: 'num' }");
        var c3 = Pv(r3);
        double p90 = Dbl("SELECT v FROM (SELECT CONVERT(float, LEAV_BAL) v, ROW_NUMBER() OVER (ORDER BY LEAV_BAL) - 1 rn, COUNT(*) OVER () n FROM " + latestLev("") + " AND LEAV_BAL > 0) x WHERE rn = n * 9 / 10");
        double st = Step(p90);
        double sqlB3 = Dbl("SELECT COUNT(*) FROM " + latestLev("") + " AND LEAV_BAL > 0 AND LEAV_BAL <= " + st.ToString("R", CultureInfo.InvariantCulture));
        double sqlBall = Dbl("SELECT COUNT(*) FROM " + latestLev("") + " AND LEAV_BAL IS NOT NULL");
        var b3 = c3?["data"]?.FirstOrDefault(d => ((string)d["key"]).StartsWith("3. "));
        Check(c3 != null && (string)c3["chart"] == "bars" && (bool)c3["ordered"] && c3["bands"]?.First()?.ToString() == "LEAV_BAL" && b3 != null && Near((double)b3["v"], sqlB3) && Near(DataSum(c3), sqlBall) &&
              Notes(r3).Contains("count records"),
              "O-9 bands: step " + st + " (90th percentile " + p90 + "), \"" + b3?["label"] + "\" " + b3?["v"] + " = SQL " + sqlB3 + ", all bands " + DataSum(c3) + " = SQL " + sqlBall + "; labels " +
              string.Join(" / ", (c3?["data"] ?? new JArray()).Select(d => (string)d["label"])));
        // a click on a band filters as the band says
        var savedBands = new JObject { ["version"] = 1, ["boxes"] = new JArray(new JObject { ["label"] = "Records", ["count"] = "rows" }), ["rows"] = new JArray { new JArray { ((JObject)r3["dashboard"]["rows"][0][0]).DeepClone() } } };
        var click3 = Run(Lev, "SDA", savedBands, new JArray(new JObject { ["chart"] = "pv", ["where"] = b3?["where"] }));
        if (!(bool)click3["ok"]) Console.WriteLine("  click3: " + click3["error"] + " | where " + b3?["where"]?.ToString(Formatting.None));
        Check((bool)click3["ok"] && Near(BoxV(click3, "Records"), sqlB3), "O-10 clicking \"" + b3?["label"] + "\": Records " + BoxV(click3, "Records") + " (SQL " + sqlB3 + ")");

        // 5. two words: the one with more values makes the bars; few values across -> stacked
        var r4 = Own(Lev, @"{ m: 'rows', people: 'EMPE_ID', by: 'LEAV_TYPE_UOM', byKind: 'word', split: 'LEAV_SCHM', splitKind: 'word' }");
        var c4 = Pv(r4);
        double sql4 = Dbl("SELECT COUNT(*) FROM dbo." + Lev + " WHERE COMP_CODE = N'SDA' AND LEAV_SCHM = N'14DAYSAL' AND " + Day);
        var g4 = c4?["groups"]?.FirstOrDefault(g => (string)g["key"] == "14DAYSAL");
        int dayIx = c4?["series"] == null ? -1 : c4["series"].Select(s => (string)s["key"]).ToList().IndexOf("DAY");
        Check(c4 != null && (string)c4["chart"] == "stackedBars" && (string)c4["by"] == "LEAV_SCHM" && (string)c4["split"] == "LEAV_TYPE_UOM" && g4 != null && dayIx >= 0 &&
              Near((double)c4["cells"][c4["groups"].ToList().IndexOf(g4)][dayIx], sql4) && Notes(r4).Contains("has more values"),
              "O-11 two words swapped (" + Notes(r4) + "): " + c4?["chart"] + ", 14DAYSAL x DAY " + (g4 == null || dayIx < 0 ? "-" : (string)c4["cells"][c4["groups"].ToList().IndexOf(g4)][dayIx]) + " = SQL " + sql4);
        var r5 = Own(Lev, @"{ m: 'avg:LEAV_BAL', people: 'EMPE_ID', by: 'LEAV_TYPE_UOM', byKind: 'word', split: 'LEAV_SCHM', splitKind: 'word' }");
        Check((string)Pv(r5)?["chart"] == "heatmap" && Notes(r5).Contains("Averages cannot be stacked"), "O-12 an average of two columns is a heatmap: " + Notes(r5));

        // 6. a date: a line, one point per year; a balance per year = each one's latest record in that year
        var r6 = Own(Lev, @"{ m: 'sum:LEAV_BAL', people: 'EMPE_ID', by: 'EFF_DATE_FR', byKind: 'date', split: 'LEAV_SCHM', year: 'EFF_DATE_FR|2025' }");
        var c6 = Pv(r6);
        double sql6 = Dbl("SELECT SUM(LEAV_BAL) FROM (SELECT *, ROW_NUMBER() OVER (PARTITION BY EMPE_ID, LEAV_TYPE, YEAR(EFF_DATE_FR) ORDER BY EFF_DATE_FR DESC, SRL_NO DESC, LINE_NO DESC) rn FROM dbo." + Lev +
                          " WHERE COMP_CODE = N'SDA') t WHERE rn = 1 AND YEAR(EFF_DATE_FR) = 2024");
        var p6 = c6?["points"]?.FirstOrDefault(p => (string)p["label"] == "2024");
        Check(c6 != null && (string)c6["chart"] == "line" && c6["split"] == null && (c6["where"] == null || !c6["where"].Any()) && p6 != null && Near((double)p6["v"], sql6) && Notes(r6).Contains("in each year"),
              "O-13 a date makes a line (split and year left out): 2024 = " + p6?["v"] + " (SQL latest per employee, leave type and year " + sql6 + ")");

        // 7. the claims view: its date mark makes the year ("<date> in 2022"); amounts add up, balances do not
        var r7 = Own(Mob, @"{ m: 'sum:CLM_AMT', people: 'EMPE_ID', by: 'TYPE_SERVICE', byKind: 'word', year: 'EVT_DATE|2022' }");
        double sql7 = Dbl("SELECT SUM(CLM_AMT) FROM dbo." + Mob + " WHERE COMP_CODE = N'SDA' AND EVT_DATE >= '2022-01-01' AND EVT_DATE < '2023-01-01'");
        var c7 = Pv(r7);
        Check(c7 != null && Near((double)c7["total"], sql7) && ((string)c7["title"]).Contains(" in 2022: total") && !Notes(r7).Contains("balance"),
              "O-14 claims in 2022: \"" + c7?["title"] + "\" " + c7?["total"] + " = SQL " + sql7 + " (added up: not a balance)");
        var r8 = Own(Mob, @"{ m: 'sum:CLM_BAL_AMT', people: 'EMPE_ID', by: 'TYPE_SERVICE', byKind: 'word' }");
        double sql8 = Dbl("SELECT SUM(CLM_BAL_AMT) FROM " + latestMob(""));
        Check(Pv(r8) != null && Near((double)Pv(r8)["total"], sql8) && Notes(r8).Contains("is a balance"), "O-15 the claims balance: " + Pv(r8)?["total"] + " = SQL latest per employee " + sql8 + "; " + Notes(r8));

        // 8. nothing to show; overlaps; a saved own chart is an ordinary chart
        var r9 = Own(Lev, @"{ m: 'rows', people: 'EMPE_ID', by: 'LEAV_SCHM', oc: 'LEAV_DESC', ov: 'No such leave' }");
        Check((bool)r9["ok"] && r9["own"]?["message"] != null && ((string)r9["own"]["message"]).StartsWith("There are no records where"), "O-16 nothing matches: \"" + r9["own"]?["message"] + "\"");
        var r10 = Own(Lev, @"{ m: 'emp', people: 'EMPE_ID', by: 'LEAV_TYPE_UOM', byKind: 'word' }");
        Check((string)Pv(r10)?["chart"] == "barsAcross" && Notes(r10).Contains("more than one group"), "O-17 employees in both DAY and HOUR leave: bars, not a donut (" + Notes(r10) + ")");
        var r11 = Own(Lev, @"{ m: 'rows', people: 'EMPE_ID', by: 'LEAV_TYPE_UOM', byKind: 'word' }");
        Check((string)Pv(r11)?["chart"] == "donut", "O-18 records by unit (2 values, no overlap): a donut");
        var saved1 = new JObject { ["version"] = 1, ["boxes"] = new JArray(), ["rows"] = new JArray { new JArray { ((JObject)r1["dashboard"]["rows"][0][0]).DeepClone() } } };
        var again = Run(Lev, "SDA", saved1);
        var ca = Pv(again);
        var bar14 = ca?["data"]?.FirstOrDefault(d => (string)d["key"] == "14DAYSAL");
        var clicked = Run(Lev, "SDA", saved1, new JArray(new JObject { ["chart"] = "pv", ["where"] = bar14?["where"] }));
        Check((bool)again["ok"] && Near((double)ca["total"], sql1) && (bool)clicked["ok"], "O-19 saved with the form, it counts the same (" + ca?["total"] + ") and its bars can be clicked (" + (clicked["error"] ?? "ok") + ")");
        DashboardGate.BalanceMarks = null;
        Console.WriteLine(passes + "/" + (passes + fails) + " checks passed");
        return fails;
    }

    // ---------- no View Builder list (15-Dec-2026): the dashboard looks at the database itself, and must treat views as the list does ----------
    static string State(DashColumn c) { return c.LeftOut != null ? "out: " + c.LeftOut : c.Personal ? "personal" : "used"; }

    static int NoListChecks(int sample)
    {
        JObject listed, plain; long msList, msPlain;
        var sw = Stopwatch.StartNew();
        using (var db = new DashDb(Cn)) listed = DashboardGate.ViewChoices(db, "SDA");
        msList = sw.ElapsedMilliseconds;
        DashboardGate.IgnoreViewList = true;
        sw.Restart();
        using (var db = new DashDb(Cn)) plain = DashboardGate.ViewChoices(db, "SDA");
        msPlain = sw.ElapsedMilliseconds;
        DashboardGate.IgnoreViewList = false;
        var a = ((JArray)listed["list"]).Select(l => (string)l[0]).ToList();
        var b = ((JArray)plain["list"]).Select(l => (string)l[0]).ToList();
        var onlyList = a.Except(b, StringComparer.OrdinalIgnoreCase).ToList(); var onlyDb = b.Except(a, StringComparer.OrdinalIgnoreCase).ToList();
        Check((string)listed["from"] == "list" && (string)plain["from"] == "database" && b.Count > 0 && onlyList.Count <= a.Count / 50,
              "N-1 the View box list from the database itself: " + b.Count + " views (" + msPlain + " ms) vs the View Builder's list " + a.Count + " (" + msList + " ms); only in the list " +
              onlyList.Count + " (" + string.Join(", ", onlyList.Take(4)) + "), only from the database " + onlyDb.Count + " (" + string.Join(", ", onlyDb.Take(4)) + ")");
        var capA = ((JArray)listed["list"]).ToDictionary(l => (string)l[0], l => (string)l[1], StringComparer.OrdinalIgnoreCase);
        var capDiff = ((JArray)plain["list"]).Where(l => capA.ContainsKey((string)l[0]) && capA[(string)l[0]] != (string)l[1]).Select(l => (string)l[0] + ": \"" + capA[(string)l[0]] + "\" / \"" + (string)l[1] + "\"").ToList();
        Check(capDiff.Count <= b.Count / 20, "N-2 view captions the same for " + (b.Count - capDiff.Count) + " of " + b.Count + (capDiff.Count > 0 ? "; e.g. " + string.Join(" | ", capDiff.Take(3)) : ""));

        // a spread of the list's views + the ones saved dashboards and the tests use
        var must = new[] { "RV_PAY_SLIP", "SV_EMPE_PROFILE", "SV_LEV_EMPE_ETLMT_DETL_DESC", "SV_CLM_TRNS_MOBILE_DETL", "SV_MF_CARD", "QV_CLM_TRNS_PTY_CASH" };
        var views = must.Concat(Enumerable.Range(0, sample).Select(i => a[(int)((long)i * a.Count / sample)])).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int opened = 0, refusedDiff = 0, cols = 0, same = 0, capSame = 0, capCols = 0;
        var unsafeCols = new List<string>(); var newlyChecked = new List<string>(); var stricter = new List<string>(); var capEx = new List<string>(); var refusals = new List<string>();
        sw.Restart();
        foreach (var v in views)
        {
            DashView x, y; string ex, ey;
            using (var db = new DashDb(Cn)) x = DashboardGate.Open(db, Cn, "SDA", v, out ex);
            DashboardGate.IgnoreViewList = true;
            using (var db = new DashDb(Cn)) y = DashboardGate.Open(db, Cn, "SDA", v, out ey);
            DashboardGate.IgnoreViewList = false;
            if ((x == null) != (y == null)) { refusedDiff++; refusals.Add(v + ": " + (ex ?? "opens") + " / " + (ey ?? "opens")); continue; }
            if (x == null) continue;
            opened++;
            foreach (var c in x.Columns)
            {
                if (string.Equals(c.Name, "COMP_CODE", StringComparison.OrdinalIgnoreCase)) continue;
                var d = y.Columns.First(z => z.Name == c.Name);
                cols++;
                string s1 = State(c), s2 = State(d);
                if (s1 == s2) same++;
                else if (s1.StartsWith("out: not in the View Builder's list")) newlyChecked.Add(v + "." + c.Name + " -> " + s2);
                else if (s2 == "used" || (s2 == "personal" && s1.StartsWith("out:"))) unsafeCols.Add(v + "." + c.Name + " list: " + s1 + " / database: " + s2);
                else stricter.Add(v + "." + c.Name + " list: " + s1 + " / database: " + s2);
                if (s1 == "used" && s2 == "used") { capCols++; if (c.Caption == d.Caption) capSame++; else if (capEx.Count < 4) capEx.Add(v + "." + c.Name + ": \"" + c.Caption + "\" / \"" + d.Caption + "\""); }
            }
        }
        long msOpen = sw.ElapsedMilliseconds;
        Check(refusedDiff == 0, "N-3 " + views.Count + " views opened both ways (" + msOpen / Math.Max(1, views.Count) + " ms a view for both): " + opened + " open, the same views refused either way" +
              (refusals.Count > 0 ? "; differ: " + string.Join(" | ", refusals.Take(4)) : ""));
        Check(unsafeCols.Count == 0, "N-4 SAFETY: no column the list leaves out is shown when the database is read itself (" + cols + " columns, " + same + " treated the same)" +
              (unsafeCols.Count > 0 ? "; SHOWN: " + string.Join(" | ", unsafeCols.Take(6)) : ""));
        Console.WriteLine("      stricter from the database (left out there, shown with the list): " + stricter.Count + (stricter.Count > 0 ? " e.g. " + string.Join(" | ", stricter.Take(4)) : ""));
        Console.WriteLine("      added to the view after the list was built (left out by the list as not checked; the rules check them now): " + newlyChecked.Count + (newlyChecked.Count > 0 ? " e.g. " + string.Join(" | ", newlyChecked.Take(4)) : ""));
        Check(capCols > 0 && capSame >= capCols * 95 / 100, "N-5 column captions the same for " + capSame + " of " + capCols + " shown columns" + (capEx.Count > 0 ? "; e.g. " + string.Join(" | ", capEx) : ""));

        // the pay slip view: its pay columns stay out
        DashView ps; string pe;
        DashboardGate.IgnoreViewList = true;
        using (var db = new DashDb(Cn)) ps = DashboardGate.Open(db, Cn, "SDA", "RV_PAY_SLIP", out pe);
        DashboardGate.IgnoreViewList = false;
        var payOut = ps == null ? new List<DashColumn>() : ps.Columns.Where(c => c.LeftOut != null && c.LeftOut.Contains("pay")).ToList();
        var payShown = ps == null ? new List<DashColumn>() : ps.Columns.Where(c => c.LeftOut == null && System.Text.RegularExpressions.Regex.IsMatch(c.Name, "SAL|WAGE|GROSS|NET_PAY|BASIC|BONUS|ALLOW|CPF", System.Text.RegularExpressions.RegexOptions.IgnoreCase)).ToList();
        Check(ps != null && payOut.Count > 0 && payShown.Count == 0, "N-6 pay slip view read from the database itself: " + payOut.Count + " pay columns left out (" + string.Join(", ", payOut.Take(6).Select(c => c.Name)) + "), none shown" +
              (payShown.Count > 0 ? "; SHOWN: " + string.Join(", ", payShown.Select(c => c.Name)) : "") + (pe != null ? " | " + pe : ""));

        // whole dashboards: the program's picks and the own-chart window the same both ways
        foreach (var v in new[] { "SV_LEV_EMPE_ETLMT_DETL_DESC", "SV_CLM_TRNS_MOBILE_DETL", "SV_EMPE_PROFILE" })
        {
            var r1 = DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = v, ["suggestOnly"] = true, ["ownColumns"] = true }, null);
            DashboardGate.IgnoreViewList = true;
            var r2 = DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = v, ["suggestOnly"] = true, ["ownColumns"] = true }, null);
            var d2 = Run(v, "SDA");
            DashboardGate.IgnoreViewList = false;
            var d1 = Run(v, "SDA");
            Func<JObject, string> strip = o => { var c = (JObject)o.DeepClone(); c.Remove("source"); c.Remove("ms"); c.Remove("timing"); c.Remove("reads"); return c.ToString(Formatting.None); };
            bool sameDash = (bool)d1["ok"] && (bool)d2["ok"] && strip(d1) == strip(d2);
            bool sameOwn = (bool)r1["ok"] && (bool)r2["ok"] && JToken.DeepEquals(r1["own"], r2["own"]);
            if (Environment.GetEnvironmentVariable("NOLIST_DUMP") is string dump) { File.WriteAllText(Path.Combine(dump, v + "_list.json"), strip(d1)); File.WriteAllText(Path.Combine(dump, v + "_db.json"), strip(d2));
                File.WriteAllText(Path.Combine(dump, v + "_own_list.json"), r1["own"]?.ToString() ?? ""); File.WriteAllText(Path.Combine(dump, v + "_own_db.json"), r2["own"]?.ToString() ?? ""); }
            Check(sameDash && sameOwn && (string)d2["source"] == "database", "N-7 " + v + ": the dashboard and the own-chart lists are the same from the database itself (" + d2["charts"]?.Count() + " charts, " +
                  r2["own"]?["numbers"]?.Count() + " numbers, " + r2["own"]?["words"]?.Count() + " words)" + (sameDash ? "" : " DASHBOARD DIFFERS") + (sameOwn ? "" : " OWN LISTS DIFFER") + " source " + d2["source"]);
        }
        Console.WriteLine(passes + "/" + (passes + fails) + " checks passed");
        return fails;
    }

    static JObject Run(string view, string comp, JObject dashboard = null, JArray filters = null, List<string> log = null)
    {
        var req = new JObject { ["view"] = view };
        if (dashboard != null) req["dashboard"] = dashboard;
        if (filters != null) req["filters"] = filters;
        return DashboardCounter.Run(Cn, comp, req, log);
    }

    static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "checks";
        // the prototype comparison: race off (the prototype has no race rule; race has its own checks)
        // ... and the picks from all rows (the prototype looked at every row; big views pick from a sample since 10 Dec)
        if (mode == "export") { DashboardGate.CountPersonal = false; DashboardPicker.SampleAbove = long.MaxValue; Export(args[1], args[2], args[3]); return 0; }
        if (mode == "summary") { DashboardGate.CountPersonal = false; DashboardPicker.SampleAbove = long.MaxValue; File.WriteAllText(args[3], Summary(args[1], args[2]).ToString(Formatting.Indented)); Console.WriteLine("summary written"); return 0; }
        if (mode == "samplecmp") return SampleCompare(args[1], args.Length > 2 ? args[2] : "SDA");
        if (mode == "copycmp") return CopyCompare(args[1], args.Length > 2 ? args[2] : "SDA");
        if (mode == "wait") return WaitChecks();
        if (mode == "balance") return BalanceChecks();
        if (mode == "own") return OwnChecks();
        if (mode == "slider") { int rc = SliderChecks(); Console.WriteLine(passes + " passed, " + fails + " failed"); return rc; }
        if (mode == "nolist") return NoListChecks(args.Length > 1 ? int.Parse(args[1]) : 150);
        // the Form Builder's View list (10 Dec): written to a file (names only) for the browser test, and checked
        if (mode == "listviews")
        {
            var sw = Stopwatch.StartNew();
            JObject r;
            using (var db = new DashDb(Cn)) r = DashboardGate.ViewChoices(db, args.Length > 2 ? args[2] : "SDA");
            long ms = sw.ElapsedMilliseconds;
            File.WriteAllText(args[1], r.ToString(Formatting.None));
            var pub = (JArray)r["published"]; var list = (JArray)r["list"];
            Check((bool)r["ok"] && pub.Count >= 1 && list.Count > 1000, "L-1 the list: " + pub.Count + " published, " + list.Count + " from the View Builder's list, " + ms + " ms, " + new FileInfo(args[1]).Length / 1024 + " KB");
            // 14 Dec: AV_SV_RPT_DIVERSITY is no longer published - any published view, listed once
            Check(pub.Count > 0 && pub.All(p => !list.Any(l => string.Equals((string)l[0], (string)p["name"], StringComparison.OrdinalIgnoreCase))), "L-2 published views are listed once, at the top (" + string.Join(", ", pub.Select(p => (string)p["name"]).Take(3)) + "...)");
            Check(list.Any(l => (string)l[0] == "RV_PAY_SLIP") && list.Any(l => (string)l[0] == "SV_EMPE_PROFILE"), "L-3 the views used by saved dashboards (pay slips, employee profile) are on the list");
            // 14 Dec, the pick list: descriptions ride along - published VIEW_DESC, list [name, caption, purpose]
            int pubDesc = pub.Count(p => ((string)p["desc"] ?? "").Length > 0), withPurpose = list.Count(l => l.Count() == 3 && ((string)l[2]).Length > 0);
            Check(pub.All(p => p["desc"] != null) && pubDesc == pub.Count, "L-4a every published view carries its description (" + pubDesc + "/" + pub.Count + "): " + (string)pub[0]["desc"]);
            Check(list.All(l => l.Count() == 3) && withPurpose > 50 && ((string)list.First(l => (string)l[0] == "SV_EMPE_PROFILE")[2]).StartsWith("Employee master record"), "L-4b every list row is [name, caption, purpose]; " + withPurpose + " carry a purpose line (SV_EMPE_PROFILE's starts 'Employee master record')");
            if (args.Length > 3 && File.Exists(args[3]))
            {   // the same names and descriptions as the mock-up's list, read straight from the database (picklist_mock\views.json)
                var mock = JArray.Parse(File.ReadAllText(args[3]));
                var mine = pub.Select(p => (string)p["name"] + "|" + (string)p["desc"]).Concat(list.Select(l => (string)l[0] + "|" + (string)l[1] + "|" + (string)l[2])).ToList();
                var theirs = mock.Select(m => (int)m[3] == 1 ? (string)m[0] + "|" + (string)m[1] : (string)m[0] + "|" + (string)m[1] + "|" + (string)m[2]).ToList();
                var diff = mine.Except(theirs, StringComparer.OrdinalIgnoreCase).Concat(theirs.Except(mine, StringComparer.OrdinalIgnoreCase)).ToList(); int caseOnly = mine.Except(theirs).Count();
                Check(diff.Count == 0 && mine.Count == theirs.Count, "L-4c the list = the mock-up's list read from the database (" + mine.Count + " vs " + theirs.Count + ", " + diff.Count + " differ; " + caseOnly + " differ only in capitals - the mock-up tidied captions with Python, the server with C#)" + (diff.Count > 0 ? ": " + string.Join(" ; ", diff.Take(3)) : ""));
            }
            // every listed view opens through the gate the same way typing it did: a sample of 30
            var rnd = new Random(10); int opened = 0, tried = 0;
            using (var db = new DashDb(Cn))
                foreach (var l in list.OrderBy(x => rnd.Next()).Take(30))
                {
                    tried++; string err;
                    var v = DashboardGate.Open(db, Cn, "SDA", (string)l[0], out err);
                    if (v != null || (err != null && err.Contains("no columns a dashboard can count"))) opened++;
                    else Console.WriteLine("      " + l[0] + ": " + err);
                }
            Check(opened == tried, "L-5 30 listed views picked at random pass the gate as typed views do (" + opened + "/" + tried + ")");
            Console.WriteLine(passes + "/" + (passes + fails) + " checks passed");
            return fails;
        }
        if (mode == "copydiff")
        {
            // where two answers differ: from the view twice (is it steady?), then view vs copy
            Func<JToken, Dictionary<string, string>> flat = t => { var d = new Dictionary<string, string>(); foreach (var v in t.SelectTokens("$..*").Where(x => !(x is JContainer))) d[v.Path] = v.ToString(Formatting.None); return d; };
            Action<string, JObject, JObject> show = (label, x, y) =>
            {
                x.Remove("ms"); x.Remove("reads"); y.Remove("ms"); y.Remove("reads");
                var fx = flat(x); var fy = flat(y);
                var keys = fx.Keys.Union(fy.Keys).Where(k => !fx.ContainsKey(k) || !fy.ContainsKey(k) || fx[k] != fy[k]).ToList();
                Console.WriteLine(label + ": " + keys.Count + " differences");
                foreach (var k in keys.Take(12)) Console.WriteLine("   " + k + ": " + (fx.ContainsKey(k) ? fx[k] : "-") + "  |  " + (fy.ContainsKey(k) ? fy[k] : "-"));
            };
            DashboardCounter.TimeoutSeconds = 60;
            DashboardPicker.CopyUpTo = 0;
            var v1 = Run(args[1], "SDA"); var v2 = Run(args[1], "SDA");
            DashboardPicker.CopyUpTo = 15000;
            var c1 = Run(args[1], "SDA");
            show("view vs view", (JObject)v1.DeepClone(), (JObject)v2.DeepClone());
            show("view vs copy", (JObject)v1.DeepClone(), (JObject)c1.DeepClone());
            return 0;
        }
        if (mode == "run") { Console.WriteLine(Run(args[1], args[2]).ToString(Formatting.Indented)); return 0; }
        // any request from a file (a card, suggestOnly ...): counter raw <comp> <request.json> <answer.json> (11 Dec, AI mock-up data)
        if (mode == "raw") { File.WriteAllText(args[3], DashboardCounter.Run(Cn, args[1], File.ReadAllText(args[2])).ToString(Formatting.None)); Console.WriteLine("written " + args[3]); return 0; }
        if (mode == "show") return ShowChecks();
        if (mode == "adhoc") return AdhocChecks();
        // a slow view: how long the program's picks take without the limit, then how long counting a saved design takes with it
        if (mode == "picktime")
        {
            DashboardCounter.TimeoutSeconds = 300;
            var log1 = new List<string>(); var ms1 = new List<long>();
            var p = DashboardCounter.Run(Cn, args[2], new JObject { ["view"] = args[1] }, log1, ms1);
            Console.WriteLine("picks + counts, no limit: ok=" + p["ok"] + " " + p["ms"] + " ms, " + log1.Count + " reads, " + ((JArray)p["charts"] ?? new JArray()).Count + " charts " + (p["error"] ?? ""));
            for (int i = 0; i < Math.Min(log1.Count, ms1.Count); i++) Console.WriteLine("  " + ms1[i].ToString().PadLeft(6) + " ms  " + log1[i].Substring(0, Math.Min(110, log1[i].Length)).Replace("\r", " ").Replace("\n", " "));
            if (p["dashboard"] == null) return 1;
            DashboardCounter.TimeoutSeconds = 30;
            var log2 = new List<string>(); var ms2 = new List<long>();
            var c = DashboardCounter.Run(Cn, args[2], new JObject { ["view"] = args[1], ["dashboard"] = p["dashboard"] }, log2, ms2);
            Console.WriteLine("the same charts as a saved design, 30 s limit: ok=" + c["ok"] + " " + c["ms"] + " ms, " + log2.Count + " reads " + (c["error"] ?? ""));
            for (int i = 0; i < Math.Min(log2.Count, ms2.Count); i++) Console.WriteLine("  " + ms2[i].ToString().PadLeft(6) + " ms  " + log2[i].Substring(0, Math.Min(110, log2[i].Length)).Replace("\r", " ").Replace("\n", " "));
            var ch = ((JArray)c["charts"] ?? new JArray()).FirstOrDefault(x => x["data"] != null && x["click"]?.Value<bool?>() != false);
            if (ch != null)
            {
                var f = DashboardCounter.Run(Cn, args[2], new JObject { ["view"] = args[1], ["dashboard"] = p["dashboard"], ["filters"] = new JArray(new JObject { ["chart"] = ch["id"], ["where"] = ch["data"][0]["where"] }) }, null);
                Console.WriteLine("one click (" + ch["title"] + "): ok=" + f["ok"] + " " + f["ms"] + " ms " + (f["error"] ?? ""));
            }
            return 0;
        }
        if (mode == "charts")   // 15 Dec: the program's charts for one view - titles, then labels and counts in the order drawn
        {
            var r = DashboardCounter.Run(Cn, args.Length > 2 ? args[2] : "SDA", new JObject { ["view"] = args[1] }, new List<string>(), new List<long>());
            Console.WriteLine("ok=" + r["ok"] + " rows=" + r["rowsAll"] + " " + (r["error"] ?? ""));
            foreach (var ch in (r["charts"] as JArray) ?? new JArray())
            {
                IEnumerable<JToken> items = ch["data"] ?? ch["points"] ?? ch["groups"] ?? new JArray();
                Console.WriteLine("- " + ch["chart"] + " | " + ch["title"] + (ch["ordered"] != null ? " | ordered=" + ch["ordered"] : "") + (ch["hidden"] != null ? " | hidden" : ""));
                Console.WriteLine("    " + string.Join("  ;  ", items.Select(d => d["label"] + " = " + (d["v"] ?? d["total"]))));
            }
            return 0;
        }
        if (mode == "sweep") return Sweep(args[1], args[2], args.Length > 3 ? args[3] : "SDA", args.Length > 4 ? int.Parse(args[4]) : 10);
        if (mode == "profile")
        {
            for (int pass = 0; pass < 2; pass++)
            {
                var log = new List<string>(); var ms = new List<long>();
                var r = DashboardCounter.Run(Cn, args[2], new JObject { ["view"] = args[1] }, log, ms);
                Console.WriteLine("pass " + (pass + 1) + ": " + r["ms"] + " ms total, " + log.Count + " reads");
                for (int i = 0; i < log.Count; i++)
                    if (ms[i] >= 100) Console.WriteLine("  " + ms[i].ToString().PadLeft(6) + " ms  " + log[i].Substring(0, Math.Min(150, log[i].Length)).Replace("\r", " ").Replace("\n", " "));
            }
            return 0;
        }
        return Checks(args.Length > 1 ? args[1] : null);
    }

    // ---------------------------------------------------------------- slow views: counting from a copy vs from the view (10 Dec)
    // For each view of the list: the program's picks and counts, and one click, read from the view (CopyUpTo = 0, as before) and from
    // the one-time copy (CopyUpTo = 15,000, as now), both with the site's 30 s limit. Every answer must be the same apart from the
    // time taken. Names and counts only.
    static int CopyCompare(string viewsFile, string comp)
    {
        int same = 0, fixedN = 0, worse = 0, differ = 0, bothSlow = 0, refused = 0;
        DashboardCounter.TimeoutSeconds = 30;
        // numbers to 10 significant digits: adding the same decimals in another order changes the last digits (two reads of the pay
        // slips' own view differ there too); nothing shown on a dashboard has that many
        Func<JObject, string> norm = r =>
        {
            var c = (JObject)r.DeepClone(); c.Remove("ms"); c.Remove("reads");
            foreach (var f in c.SelectTokens("$..*").OfType<JValue>().Where(x => x.Type == JTokenType.Float).ToList())
                f.Value = double.Parse(((double)f).ToString("G10", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            return c.ToString(Formatting.None);
        };
        foreach (var line in File.ReadAllLines(viewsFile))
        {
            string view = line.Split('\t', '|')[0].Trim();
            if (view.Length == 0 || view.StartsWith("#")) continue;
            DashboardPicker.CopyUpTo = 0;
            var sw = Stopwatch.StartNew();
            var a = Run(view, comp);
            long msA = sw.ElapsedMilliseconds;
            DashboardPicker.CopyUpTo = 15000;
            sw.Restart();
            var b = Run(view, comp);
            long msB = sw.ElapsedMilliseconds;
            bool okA = (bool?)a["ok"] == true, okB = (bool?)b["ok"] == true;
            string head = view + " (" + (b["rowsAll"] ?? a["rowsAll"] ?? "?") + " rows): view " + msA + " ms, copy " + msB + " ms";
            if (!okA && !okB)
            {
                if ((bool?)a["slow"] == true || ((string)a["error"] ?? "").Contains("longer than")) { bothSlow++; Console.WriteLine("SLOW  " + head + " | both stopped"); }
                else if (norm(a) == norm(b)) { refused++; Console.WriteLine("SAME- " + head + " | both refused: " + a["error"]); }
                else { differ++; Console.WriteLine("DIFF  " + head + " | refused differently: " + a["error"] + " / " + b["error"]); }
                continue;
            }
            if (!okA && okB) { fixedN++; Console.WriteLine("FIXED " + head + " | the view alone: " + ((string)a["error"] ?? "").Split('.')[0]); continue; }
            if (okA && !okB) { worse++; Console.WriteLine("WORSE " + head + " | copy: " + b["error"]); continue; }
            bool eq = norm(a) == norm(b);
            // one click: the first clickable chart's first bar, both ways
            string clickNote = "";
            var ch = ((JArray)a["charts"] ?? new JArray()).FirstOrDefault(x => x["data"] is JArray d && d.Count > 0 && d[0]["where"] != null && x["click"]?.Value<bool?>() != false);
            if (eq && ch != null)
            {
                var filters = new JArray(new JObject { ["chart"] = ch["id"], ["where"] = ch["data"][0]["where"] });
                DashboardPicker.CopyUpTo = 0;
                var fa = Run(view, comp, (JObject)a["dashboard"], filters);
                DashboardPicker.CopyUpTo = 15000;
                var fb = Run(view, comp, (JObject)a["dashboard"], filters);
                bool feq = norm(fa) == norm(fb);
                eq = eq && feq;
                clickNote = " | click " + (feq ? "same" : "DIFFERENT") + " (" + fa["ms"] + " / " + fb["ms"] + " ms)";
            }
            if (eq) { same++; Console.WriteLine("SAME  " + head + " | " + ((JArray)a["charts"] ?? new JArray()).Count + " charts" + clickNote); }
            else { differ++; Console.WriteLine("DIFF  " + head + clickNote); }
        }
        Console.WriteLine();
        Console.WriteLine(same + " same, " + refused + " refused the same way, " + fixedN + " fixed by the copy, " + bothSlow + " still too slow, " + worse + " worse, " + differ + " different");
        return worse + differ > 0 ? 1 : 0;
    }

    // ---------------------------------------------------------------- "Keep waiting" (10 Dec)
    static int WaitChecks()
    {
        const string Slow = "SV_GET_EMPE_APVR";
        // force the first try to stop: a 1 s limit on the approver view (626 rows; one read of it takes about 11 s)
        DashboardCounter.TimeoutSeconds = 1; DashboardPicker.CopyUpTo = 15000;
        var first = Run(Slow, "SDA");
        Check((bool?)first["ok"] == false && (bool?)first["slow"] == true && (string)first["title"] == "This dashboard is taking a while" && first["waited"] == null &&
              ((string)first["error"]).Contains("Keep waiting") && ((string)first["error"]).Contains("3 minutes"),
              "W-1 the first try stops at the limit: 'taking a while' + Keep waiting, up to 3 minutes (" + first["error"] + ")");
        var sw = Stopwatch.StartNew();
        var waited = DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = Slow, ["wait"] = true }, null);
        Check((bool?)waited["ok"] == true && ((JArray)waited["charts"]).Count > 0, "W-2 Keep waiting: counted with the longer limit (" + sw.ElapsedMilliseconds + " ms, " + ((JArray)waited["charts"] ?? new JArray()).Count + " charts)");
        DashboardCounter.WaitSeconds = 1;
        var gaveUp = DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = Slow, ["wait"] = true }, null);
        Check((bool?)gaveUp["ok"] == false && (bool?)gaveUp["waited"] == true && ((string)gaveUp["error"]).Contains("took longer than") && gaveUp["title"] == null,
              "W-3 still too slow after waiting: stops for good, no second Keep waiting (" + gaveUp["error"] + ")");
        DashboardCounter.WaitSeconds = 180; DashboardCounter.TimeoutSeconds = 30;
        sw.Restart();
        var normal = Run(Slow, "SDA");
        Check((bool?)normal["ok"] == true, "W-4 the approver view within the usual 30 s, from the copy (" + sw.ElapsedMilliseconds + " ms, " + normal["reads"] + " reads)");
        var chk = DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = Slow, ["checkOnly"] = true }, null);
        Check((bool?)chk["ok"] == true && (long)chk["rowsAll"] == (long)normal["rowsAll"], "W-5 the Form Builder's View box check makes no copy and counts the same rows (" + chk["rowsAll"] + ", " + chk["reads"] + " reads)");
        Console.WriteLine(passes + "/" + (passes + fails) + " checks passed");
        return fails;
    }

    // ---------------------------------------------------------------- big views: picks from a sample vs from every row
    // For each view of the list with more than SampleAbove rows for the company: the program's picks made from the sample (the 30 s
    // limit, as on the site) and from every row (no sample, 120 s); which charts and boxes differ. Names and counts only.
    static int SampleCompare(string viewsFile, string comp)
    {
        Func<JToken, List<string>> sig = card => card == null ? new List<string>() :
            ((JArray)card["rows"]).SelectMany(r => (JArray)r).Select(c => (string)c["chart"] + ":" + c["by"] + (c["split"] != null ? "x" + c["split"] : "") + (c["per"] != null ? "/" + c["per"] : "") +
                (c["sum"] != null ? " sum " + c["sum"] : "") + (c["countDistinct"] != null ? " people " + c["countDistinct"] : "")).OrderBy(s => s).ToList();
        Func<JToken, List<string>> box = card => card == null ? new List<string>() : ((JArray)card["boxes"] ?? new JArray()).Select(b => (string)b["label"]).OrderBy(s => s).ToList();
        int big = 0, same = 0, close = 0, differ = 0, failed = 0;
        foreach (var line in File.ReadAllLines(viewsFile))
        {
            string view = line.Split('\t', '|')[0].Trim();
            if (view.Length == 0 || view.StartsWith("#")) continue;
            DashboardPicker.SampleAbove = 15000; DashboardCounter.TimeoutSeconds = 30;
            var chk = DashboardCounter.Run(Cn, comp, new JObject { ["view"] = view, ["checkOnly"] = true }, null);
            if (chk["ok"] == null || !(bool)chk["ok"] || (long)chk["rowsAll"] <= 15000) continue;
            big++;
            var sw = Stopwatch.StartNew();
            var s = DashboardCounter.Run(Cn, comp, new JObject { ["view"] = view }, null);
            long msS = sw.ElapsedMilliseconds;
            DashboardPicker.SampleAbove = long.MaxValue; DashboardCounter.TimeoutSeconds = 120;
            sw.Restart();
            var f = DashboardCounter.Run(Cn, comp, new JObject { ["view"] = view }, null);
            long msF = sw.ElapsedMilliseconds;
            string head = view + " (" + chk["rowsAll"] + " rows): sample " + (bool)s["ok"] + " " + msS + " ms | every row " + (bool)f["ok"] + " " + msF + " ms";
            if (!(bool)s["ok"] || !(bool)f["ok"]) { failed++; Console.WriteLine("??    " + head + " | " + (s["error"] ?? f["error"])); continue; }
            var a = sig(s["dashboard"]); var b = sig(f["dashboard"]);
            var onlyS = a.Except(b).ToList(); var onlyF = b.Except(a).ToList();
            bool boxesSame = box(s["dashboard"]).SequenceEqual(box(f["dashboard"]));
            if (onlyS.Count == 0 && onlyF.Count == 0 && boxesSame) { same++; Console.WriteLine("SAME  " + head + " | " + a.Count + " charts"); }
            else
            {
                if (onlyS.Count + onlyF.Count <= 2) close++; else differ++;
                Console.WriteLine((onlyS.Count + onlyF.Count <= 2 ? "CLOSE " : "DIFF  ") + head + " | " + a.Count + " vs " + b.Count + " charts; sample only: " + string.Join(", ", onlyS) +
                                  " | every row only: " + string.Join(", ", onlyF) + (boxesSame ? "" : " | boxes differ"));
            }
        }
        Console.WriteLine();
        Console.WriteLine(big + " big views: " + same + " same picks, " + close + " one chart different, " + differ + " more different, " + failed + " could not be compared");
        return 0;
    }

    // ---------------------------------------------------------------- Ad Hoc: the dashboard of the query open on the screen
    static int AdhocChecks()
    {
        // reading SQL templates (no database)
        var a = DashboardQuery.Parse("SELECT COMP_CODE, EMPE_ID, FAM_NAME, EMPE_RACE, EMPE_SEX FROM %<:DBOWNER>SV_EMPE_PROFILE WHERE COMP_CODE = %<=:COMP_CODE> AND EMPE_ID LIKE %<=EMPE_ID> ORDER BY EMPE_ID");
        Check(a.View == "SV_EMPE_PROFILE" && a.Columns.Count == 5 && a.Conds.Count == 1 && a.Conds[0].Col == "EMPE_ID" && a.Conds[0].Op == "LIKE" && a.Conds[0].Param == "EMPE_ID" && a.Unfollowed.Count == 0,
              "AQ-1 a one-view query: its view, its 5 columns, the company lock skipped, the Employee ID box as a condition");
        var f = DashboardQuery.Parse("SELECT COMP_CODE, EMPE_ID FROM CF_LEV_EMPE_ETLMT_DETL(%<=:COMP_CODE>,N'%',%<=EMPE_ID>) WHERE COMP_CODE = %<=:COMP_CODE>");
        Check(f.View == null && f.NoDashboard.Contains("function"), "AQ-2 a query that reads a function: no dashboard (" + f.NoDashboard + ")");
        var j = DashboardQuery.Parse("SELECT a.X FROM V1 a JOIN V2 b ON a.K = b.K WHERE a.COMP_CODE = %<=:COMP_CODE>");
        Check(j.View == null && j.NoDashboard.Contains("joins"), "AQ-3 a join: no dashboard");
        var s = DashboardQuery.Parse("SELECT X FROM V WHERE COMP_CODE = %<=:COMP_CODE> AND EMPE_ID = %<=:EMPE_ID>");
        Check(s.View == null && s.NoDashboard.Contains("signed in"), "AQ-4 rows narrowed by who is signed in: no dashboard");
        var g = DashboardQuery.Parse("SELECT DEPT, COUNT(*) N FROM V WHERE COMP_CODE = %<=:COMP_CODE> GROUP BY DEPT");
        Check(g.View == null, "AQ-5 a grouped query: no dashboard (" + g.NoDashboard + ")");
        var l = DashboardQuery.Parse("SELECT * FROM %<:DBOWNER>V WHERE COMP_CODE = %<=:COMP_CODE> AND UOM = N'DAY' AND (IS_RESIGNED = %<=EMPE_TYPE> OR %<=EMPE_TYPE> = N'ALL')");
        var notes = new List<string>();
        var conds = l.Conditions(JObject.Parse("{\"EMPE_TYPE\":\"Y\"}"), new Dictionary<string, string> { ["EMPE_TYPE"] = "Is Resigned" }, new Dictionary<string, string> { ["EMPE_TYPE"] = "ALL" }, notes);
        var notes2 = new List<string>();
        l.Conditions(JObject.Parse("{\"EMPE_TYPE\":\"ALL\"}"), null, new Dictionary<string, string> { ["EMPE_TYPE"] = "ALL" }, notes2);
        Check(l.Columns == null && conds.Count == 1 && (string)conds[0]["col"] == "UOM" && (string)conds[0]["eq"] == "DAY" && notes.Count == 1 && notes[0].Contains("Is Resigned") && notes2.Count == 0,
              "AQ-6 SELECT *: all columns; a fixed value is a condition; a box used in an OR: a note when set, none at its default (" + string.Join(" / ", notes) + ")");
        var n3 = new List<string>();
        var c3 = a.Conditions(JObject.Parse("{\"EMPE_ID\":\"00%\"}"), new Dictionary<string, string> { ["EMPE_ID"] = "Employee ID" }, null, n3);
        var c4 = a.Conditions(JObject.Parse("{\"EMPE_ID\":\"0000001\"}"), null, null, new List<string>());
        var c5 = a.Conditions(JObject.Parse("{\"EMPE_ID\":\"%\"}"), null, null, new List<string>());
        Check(c3.Count == 0 && n3.Count == 1 && n3[0].Contains("pattern") && c4.Count == 1 && (string)c4[0]["eq"] == "0000001" && c5.Count == 0,
              "AQ-7 the Employee ID box: a pattern = note, one value = a condition, % = nothing");
        var o = DashboardQuery.Parse("SELECT X FROM V WHERE COMP_CODE = %<=:COMP_CODE> AND A = N'1' OR B = N'2'");
        Check(o.View == "V" && o.Conds.Count == 0 && o.Unfollowed.Count == 1, "AQ-8 an OR outside brackets: nothing taken alone, a note");

        // the four real queries on this PC (the reader may run everything)
        Func<string, bool> any = m => true;
        Func<string, JObject, JObject> run = (id, p) => DashboardShow.ForQuery(Cn, "SDA", new JObject { ["type"] = "BRWS", ["id"] = id, ["params"] = p ?? new JObject() }, null, any);
        var div = run("2612000014", null);
        Check((bool)div["ok"] && (long)div["rowsAll"] == 959 && ((JArray)div["charts"]).Count > 3 && (string)div["query"] == "SV_RPT_DIVERSITY", "AQ-9 the published diversity query: " + ((JArray)div["charts"] ?? new JArray()).Count + " charts of " + div["view"] + " " + div["error"]);
        var prof = run("2609000001", JObject.Parse("{\"EMPE_ID\":\"%\"}"));
        var pch = (JArray)prof["charts"] ?? new JArray();
        var profCols = pch.Select(c => (string)c["by"]).Concat(pch.Where(c => c["split"] != null).Select(c => (string)c["split"])).Distinct().ToList();
        Check((bool)prof["ok"] && profCols.Count > 0 && profCols.All(c => new[] { "EMPE_ID", "FAM_NAME", "EMPE_RACE", "EMPE_SEX" }.Contains(c)), "AQ-10 Employee Profile Testing: only its own columns are charted (" + string.Join(", ", profCols) + ") " + prof["error"]);
        var one = run("2609000001", JObject.Parse("{\"EMPE_ID\":\"0000001\"}"));
        Check((bool)one["ok"] && one["one"] != null && ((string)one["message"]).Contains("filter boxes"), "AQ-11 Employee ID = one employee: \"" + (one["message"] ?? one["error"]) + "\"");
        var pat = run("2609000001", JObject.Parse("{\"EMPE_ID\":\"00%\"}"));
        Check((bool)pat["ok"] && pat["notes"] is JArray pn && pn.Any(x => ((string)x).Contains("pattern")) && (long)pat["rows"] == (long)pat["rowsAll"], "AQ-12 a pattern: every row counted, with a note");
        var lev = run("2610000009", null);
        Check(!(bool)lev["ok"] && lev["noDashboard"] != null && ((string)lev["error"]).Contains("function"), "AQ-13 Leave Status Enquiry: no dashboard - " + lev["error"]);
        var none = run("9999999999", null);
        Check(!(bool)none["ok"] && none["noDashboard"] == null, "AQ-14 an unknown query: refused - " + none["error"]);
        var denied = DashboardShow.ForQuery(Cn, "SDA", new JObject { ["type"] = "BRWS", ["id"] = "2612000014" }, null, m => false);
        Check(!(bool)denied["ok"] && ((string)denied["error"]).Contains("access"), "AQ-15 no rights to the query's module: refused - " + denied["error"]);
        var v5 = DashboardShow.ForQuery(Cn, "SDA", new JObject { ["type"] = "ADHOC", ["id"] = "2612000014" }, null, any);
        Check(!(bool)v5["ok"] && v5["noDashboard"] != null, "AQ-16 an old V5 query: no dashboard");
        var sneaky = DashboardShow.ForQuery(Cn, "SDA", new JObject { ["type"] = "BRWS", ["id"] = "2612000014" },
            new JArray(new JObject { ["chart"] = "*", ["where"] = new JArray(new JObject { ["col"] = "GENDER_DESC", ["eq"] = "Male" }) }), any);
        Check((bool)sneaky["ok"] && (long)sneaky["rows"] == 959, "AQ-17 a filter on every chart sent by the screen is ignored (only the query makes those): " + sneaky["rows"] + " rows");
        var other = DashboardShow.ForQuery(Cn, "GSS", new JObject { ["type"] = "BRWS", ["id"] = "2612000014" }, null, any);
        Check(!(bool)other["ok"], "AQ-18 another company: the published view is not theirs - " + other["error"]);

        Console.WriteLine(); Console.WriteLine(passes + " passed, " + fails + " failed");
        return fails == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- step 4: a screen's dashboard (DashboardShow)
    static int ShowChecks()
    {
        var bad = DashboardShow.Run(Cn, "SDA", "TEST_SYNC; DROP", "x", null);
        Check(!(bool)bad["ok"] && ((string)bad["error"]).Contains("not valid"), "SH-1 a screen name with SQL in it is refused: " + bad["error"]);
        var noCo = DashboardShow.Run(Cn, "", "TEST_SYNC", "x", null);
        Check(!(bool)noCo["ok"], "SH-2 no company -> refused: " + noCo["error"]);
        var none = DashboardShow.Run(Cn, "SDA", "TEST_SYNC", "no_such_item", null);
        Check(!(bool)none["ok"] && ((string)none["error"]).Contains("has no dashboard"), "SH-3 a screen item that is not a dashboard: " + none["error"]);

        // the saved design of TEST_SYNC (the user's Save, 9 Dec), counted as the screen will
        JObject design, wrongView;
        var sw = Stopwatch.StartNew();
        using (var db = new DashDb(Cn)) { design = DashboardShow.SavedDesign(db, "TEST_SYNC", "dashboard_eav7ze", "SV_MF_CARD"); wrongView = DashboardShow.SavedDesign(db, "TEST_SYNC", "dashboard_eav7ze", "AV_SV_RPT_DIVERSITY"); }
        Check(design != null && wrongView == null && sw.ElapsedMilliseconds < 2000, "SH-4a the form's saved design is found by key (" + sw.ElapsedMilliseconds + " ms), and not for another view");
        int designed = ((JArray)design["rows"]).Sum(r => ((JArray)r).Count);
        var saved = DashboardShow.Count(Cn, "SDA", "SV_MF_CARD", design, null);
        int got = ((JArray)saved["charts"] ?? new JArray()).Count;
        Check((bool)saved["ok"] && (string)saved["by"] == "saved" && got == designed, "SH-4 the saved design is what is counted: " + got + " of " + designed + " charts, by " + saved["by"] + " (" + saved["ms"] + " ms)");

        // the program's picks: picked once, then kept
        var p1 = DashboardShow.Count(Cn, "SDA", "AV_SV_RPT_DIVERSITY", null, null);
        var p2 = DashboardShow.Count(Cn, "SDA", "AV_SV_RPT_DIVERSITY", null, null);
        Check((bool)p1["ok"] && (string)p1["by"] == "program" && (string)p2["by"] == "program" && (long)p2["reads"] < (long)p1["reads"] &&
              p1["dashboard"].ToString(Formatting.None) == p2["dashboard"].ToString(Formatting.None),
              "SH-5 the program's picks are kept: same charts, second time " + p2["reads"] + " reads (" + p2["ms"] + " ms) vs " + p1["reads"] + " (" + p1["ms"] + " ms)");
        var ch = ((JArray)p2["charts"]).First(c => c["data"] != null && !(bool)(c["personal"] ?? false));
        var where = ch["data"][0]["where"];
        var f = DashboardShow.Count(Cn, "SDA", "AV_SV_RPT_DIVERSITY", null, new JArray(new JObject { ["chart"] = ch["id"], ["where"] = where }));
        Check((bool)f["ok"] && (long)f["rows"] < (long)f["rowsAll"] && (long)f["rows"] > 0, "SH-6 a click on " + ch["title"] + " filters the kept picks: " + f["rows"] + " of " + f["rowsAll"] + " rows");
        // the screen's number boxes against direct counts in the database (TEST_SYNC's design: Records, Employees)
        long recs = Scalar("SELECT COUNT(*) FROM dbo.SV_MF_CARD WHERE COMP_CODE = 'SDA'"), emps = Scalar("SELECT COUNT(DISTINCT EMPE_ID) FROM dbo.SV_MF_CARD WHERE COMP_CODE = 'SDA'");
        var bx = (JArray)saved["boxes"];
        Check(bx != null && (long)saved["rowsAll"] == recs && bx.Any(b => (string)b["label"] == "Records" && (long)(double)b["value"] == recs) && bx.Any(b => (string)b["label"] == "Employees" && (long)(double)b["value"] == emps),
              "SH-8 TEST_SYNC's boxes match the database: " + recs + " records, " + emps + " employees (" + string.Join(" | ", bx.Select(b => b["label"] + " " + b["value"])) + ")");
        var other = DashboardShow.Count(Cn, "GSS", "AV_SV_RPT_DIVERSITY", null, null);
        Check(!(bool)other["ok"], "SH-7 another company does not get the kept picks or the view: " + other["error"]);

        Console.WriteLine(); Console.WriteLine(passes + " passed, " + fails + " failed");
        return fails == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- checks
    static int Checks(string only)
    {
        // 1. the safety check: which views are allowed
        var d = Run(Div, "SDA");
        Check((bool)d["ok"] && (string)d["source"] == "published", "the published view is allowed for its company (" + (d["error"] ?? d["source"]) + ")");
        long sda = Scalar("SELECT COUNT(*) FROM dbo.AV_SV_RPT_DIVERSITY WHERE COMP_CODE = 'SDA'");
        Check((long)d["rowsAll"] == sda, "it counts all " + sda + " SDA rows (" + d["rowsAll"] + ")");
        var gss = Run(Div, "GSS");
        Check(!(bool)gss["ok"] && ((string)gss["error"]).Contains("not one of the views offered"), "the same view is refused for another company: " + gss["error"]);
        var tbl = Run("EMPE_PROFILE", "SDA");
        Check(!(bool)tbl["ok"] && ((string)tbl["error"]).Contains("a table"), "a table is refused: " + tbl["error"]);
        var inj = Run("SV_EMPE_PROFILE; DROP TABLE X", "SDA");
        Check(!(bool)inj["ok"] && ((string)inj["error"]).Contains("not a view name"), "a name with SQL in it is refused: " + inj["error"]);
        var none = Run("NO_SUCH_VIEW_X", "SDA");
        Check(!(bool)none["ok"] && ((string)none["error"]).StartsWith("There is no view"), "an unknown name is refused: " + none["error"]);
        var hist = Run("BV_PRFM_TMPL_ASSIGN", "SDA");
        Check(!(bool)hist["ok"] && ((string)hist["error"]).Contains("history copy"), "a history copy is refused: " + hist["error"]);
        var noComp = Run("aaa_Attendance", "SDA");
        Check(!(bool)noComp["ok"] && ((string)noComp["error"]).Contains("no company column"), "a view without COMP_CODE is refused: " + noComp["error"]);
        var noCo = DashboardCounter.Run(Cn, "", new JObject { ["view"] = Div }, null);
        Check(!(bool)noCo["ok"], "no company -> refused: " + noCo["error"]);

        // 2. sensitive columns are left out (race: counted on its own chart only, the user's yes 9 Dec - see 2b)
        var left = ((JArray)d["leftOut"]).Select(x => (string)x["col"]).ToList();
        Check(left.Count == 1 && left[0] == "BIRTH_DATE", "diversity: date of birth is left out, race is kept for its own chart (" +
              string.Join(", ", ((JArray)d["leftOut"]).Select(x => x["col"] + " = " + x["why"])) + ")");
        string card = d["dashboard"].ToString(Formatting.None) + d["charts"].ToString(Formatting.None) + d["boxes"].ToString(Formatting.None);
        Check(!card.Contains("BIRTH_DATE"), "diversity: nothing uses date of birth");
        var prof = Run("SV_EMPE_PROFILE", "SDA");
        var sens = new List<string>(); var raceCols = new List<string>();
        using (var c = new SqlConnection(Cn))
        using (var cmd = new SqlCommand("SELECT COL_NAME, SENS_REASON FROM dbo.AI_VIEW_CATALOG_COL WHERE OBJ_NAME = 'SV_EMPE_PROFILE' AND IS_SENSITIVE = 1", c))
        {
            c.Open();
            using (var rd = cmd.ExecuteReader())
                while (rd.Read()) (rd.GetString(1) == "personal" ? raceCols : sens).Add(rd.GetString(0));
        }
        var pleft = new HashSet<string>(((JArray)prof["leftOut"]).Select(x => (string)x["col"]));
        string pcard = prof["dashboard"].ToString(Formatting.None);
        Check((bool)prof["ok"] && sens.All(pleft.Contains) && !sens.Any(s => pcard.Contains("\"" + s + "\"")),
              "employee profile: all " + sens.Count + " sensitive columns left out and unused (" + string.Join(", ", sens.Take(6)) + "...); personal kept for their own charts: " + string.Join(", ", raceCols));
        var sensFilter = Run(Div, "SDA", (JObject)d["dashboard"], new JArray(new JObject { ["chart"] = "p4", ["where"] = new JArray(new JObject { ["col"] = "BIRTH_DATE", ["year"] = 1980 }) }));
        Check(!(bool)sensFilter["ok"] && ((string)sensFilter["error"]).Contains("sensitive"), "a filter on a sensitive column is refused: " + sensFilter["error"]);
        var sensCard = (JObject)d["dashboard"].DeepClone();
        ((JArray)sensCard["rows"])[0][0]["by"] = "BIRTH_DATE";
        var sc = Run(Div, "SDA", sensCard);
        Check((bool)sc["ok"] && ((JArray)sc["notes"]).Any(n => ((string)n).Contains("BIRTH_DATE") && ((string)n).Contains("sensitive")),
              "a saved chart on a sensitive column is left out: " + ((JArray)sc["notes"]).FirstOrDefault());

        // 2b. race: its own chart, whole company only, groups under 5 people in "All others", nothing clickable
        var raceCharts = d["charts"].Where(c => ((string)c["by"]).Contains("RACE")).ToList();
        string[] oneCol = { "bars", "barsAcross", "donut", "pie", "treemap" };
        Check(raceCharts.Count >= 1 && raceCharts.All(c => oneCol.Contains((string)c["chart"]) && (bool?)c["click"] == false),
              "race has its own chart, not clickable: " + string.Join(", ", raceCharts.Select(c => c["id"] + " " + c["title"])));
        Check(!d["boxes"].ToString(Formatting.None).Contains("RACE") && !d["charts"].Any(c => c["split"] != null && (((string)c["by"]).Contains("RACE") || ((string)c["split"]).Contains("RACE"))),
              "race is in no box and no two-column chart");
        if (raceCharts.Count > 0)
        {
            var rc = raceCharts[0]; string rcol = (string)rc["by"];
            var sizes = new Dictionary<string, long>();
            using (var c = new SqlConnection(Cn))
            using (var cmd = new SqlCommand("SELECT ISNULL(NULLIF(LTRIM(RTRIM([" + rcol + "])), ''), '(Blank)'), COUNT(*) FROM dbo.AV_SV_RPT_DIVERSITY WHERE COMP_CODE = 'SDA' GROUP BY ISNULL(NULLIF(LTRIM(RTRIM([" + rcol + "])), ''), '(Blank)')", c))
            { c.Open(); using (var rd = cmd.ExecuteReader()) while (rd.Read()) sizes[rd.GetString(0)] = rd.GetInt32(1); }
            var small = sizes.Where(p => p.Value < 5).Select(p => p.Key).ToList();
            var shown = rc["data"].Where(g => (string)g["key"] != DashboardCounter.Others).ToList();
            Check(small.Count > 0 && shown.All(g => sizes[(string)g["key"]] >= 5 && (long)g["v"] >= 5) && !small.Any(k => shown.Any(g => (string)g["key"] == k)),
                  small.Count + " race groups have fewer than 5 people (" + string.Join(", ", small.Take(8)) + "...): none is shown on its own");
            Check(rc["data"].Sum(g => (long)g["v"]) == sda, "the race chart still adds up to all " + sda + " employees");
            Check(rc["data"].All(g => g["where"] == null || g["where"].Type == JTokenType.Null), "no race bar hands out a filter");
            var rfil = Run(Div, "SDA", (JObject)d["dashboard"], new JArray(new JObject { ["chart"] = rc["id"], ["where"] = new JArray(new JObject { ["col"] = rcol, ["eq"] = "01" }) }));
            Check(!(bool)rfil["ok"] && ((string)rfil["error"]).Contains("is personal"), "a filter on race is refused: " + rfil["error"]);
            var gch = d["charts"].First(c => (string)c["by"] == "GENDER_DESC");
            var aside = Run(Div, "SDA", (JObject)d["dashboard"], new JArray(new JObject { ["chart"] = gch["id"], ["where"] = gch["data"][0]["where"] }));
            var rAside = aside["charts"].First(c => (string)c["id"] == (string)rc["id"]);
            Check((bool)aside["ok"] && (bool?)rAside["stepsAside"] == true && rAside["data"] == null, "clicking another chart: the race chart steps aside (" + rAside["note"] + ")");
            var rcard = (JObject)d["dashboard"].DeepClone();
            ((JArray)rcard["boxes"]).Add(new JObject { ["label"] = "Biggest race", ["largest"] = rcol });
            ((JArray)((JArray)rcard["rows"])[0]).Add(new JObject { ["chart"] = "stackedBars", ["by"] = "AGE_BAND", ["split"] = rcol, ["title"] = "Race in each age band" });
            foreach (var row in (JArray)rcard["rows"]) foreach (var ch in (JArray)row) if ((string)ch["id"] == (string)rc["id"]) ch["where"] = new JArray(new JObject { ["col"] = "GENDER_DESC", ["eq"] = "Male" });
            var rr = Run(Div, "SDA", rcard);
            var rnotes = ((JArray)rr["notes"]).Select(n => (string)n).Where(n => n.Contains("is personal")).ToList();
            Check((bool)rr["ok"] && rnotes.Count == 3, "a saved race box, race in a two-column chart and a race chart with a condition are all left out: " + string.Join(" | ", rnotes));
        }

        // 3. company lock and read-only: every read of the view has the company lock; only SELECTs
        var log = new List<string>();
        var lev = Run("SV_LEV_EMPE_PROFILE", "GSS", null, null, log);
        long gssRows = Scalar("SELECT COUNT(*) FROM dbo.SV_LEV_EMPE_PROFILE WHERE COMP_CODE = 'GSS'");
        Check((bool)lev["ok"] && (long)lev["rowsAll"] == gssRows, "another company counts only its own rows (" + lev["rowsAll"] + " = " + gssRows + ")" + (lev["error"] != null ? " - " + lev["error"] : ""));
        var reads = log.Where(s => s.Contains("FROM dbo.[SV_LEV_EMPE_PROFILE]")).ToList();
        Check(reads.Count > 3 && reads.All(s => s.Contains("[COMP_CODE] = @")), "all " + reads.Count + " reads of the view carry the company lock");
        Check(log.All(s => s.TrimStart().StartsWith("SELECT ") && !s.Contains(";")), "all " + log.Count + " statements are single SELECTs");
        bool refused = false;
        try { using (var db = new DashDb(Cn)) db.Rows("DELETE FROM dbo.AI_VIEW_DEF WHERE 1 = 0", null); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused, "the runner refuses a statement that is not a SELECT");
        log.Clear();
        Run(Div, "SDA", null, null, log);
        Check(log.All(s => !s.Contains("'SDA'")), "the company is always a parameter, never written into the SQL");

        // 4. empty and one-record views
        var empty = Run("SV_LEV_EMPE_PROFILE", "ZZZZ");
        Check((bool)empty["ok"] && (bool?)empty["empty"] == true && empty["charts"] == null, "no rows for the company -> " + empty["message"]);
        var one = Run("SV_MF_COMP", "SDA");
        Check((bool)one["ok"] && (bool?)one["one"] == true && one["charts"] == null, "one row -> " + one["message"]);

        // 5. what the program picked for the diversity view, and every number against plain SQL
        Console.WriteLine("  diversity: " + d["boxes"].Count() + " boxes, " + d["charts"].Count() + " charts, " + d["ms"] + " ms, " + d["reads"] + " reads");
        foreach (var b in d["boxes"]) Console.WriteLine("    box  " + b["label"] + " = " + (b["text"] ?? b["value"]) + (b["sub"] != null ? "  (" + b["sub"] + ")" : ""));
        foreach (var ch in d["charts"]) Console.WriteLine("    " + ch["id"] + "   " + ch["chart"] + " w" + ch["width"] + "  " + ch["title"] + (ch["hidden"] != null ? "  HIDDEN" : ""));
        var gender = d["charts"].FirstOrDefault(c => (string)c["by"] == "GENDER_DESC");
        if (gender != null)
        {
            long female = Scalar("SELECT COUNT(*) FROM dbo.AV_SV_RPT_DIVERSITY WHERE COMP_CODE = 'SDA' AND GENDER_DESC = 'Female'");
            var fem = gender["data"].FirstOrDefault(g => (string)g["key"] == "Female");
            Check(fem != null && (long)fem["v"] == female, "Female = " + female + " as plain SQL counts it (" + (fem == null ? "missing" : fem["v"].ToString()) + ")");
            var blankGender = gender["data"].Where(g => (string)g["key"] != "Female" && (string)g["key"] != "Male" && (string)g["key"] != DashboardCounter.Others).Select(g => (string)g["key"]).ToList();
            Check(blankGender.Any(k => k == "1" || k == "2" || k == "#"), "a blank description shows its code (" + string.Join(", ", blankGender) + ")");
        }
        long dateTotal = 0;
        var line = d["charts"].FirstOrDefault(c => (string)c["chart"] == "line");
        if (line != null)
        {
            dateTotal = line["points"].Sum(p => (long)p["v"]) + (long)line["out"];
            long withDate = Scalar("SELECT COUNT(*) FROM dbo.AV_SV_RPT_DIVERSITY WHERE COMP_CODE = 'SDA' AND " + (string)line["by"] + " IS NOT NULL");
            Check(dateTotal == withDate, "the line's points (+ dates left out) add up to the rows with a date: " + dateTotal + " = " + withDate);
        }

        // 6. a click filters the other charts and the boxes, not its own chart
        var first = d["charts"].First(c => c["data"] != null && (string)c["count"] == "rows");
        var bar = first["data"][0];
        var clicked = Run(Div, "SDA", (JObject)d["dashboard"], new JArray(new JObject { ["chart"] = first["id"], ["where"] = bar["where"] }));
        Check((bool)clicked["ok"] && (long)clicked["rows"] == (long)bar["v"], "clicking “" + bar["label"] + "” (" + bar["v"] + ") leaves " + clicked["rows"] + " rows in the boxes");
        var same = clicked["charts"].First(c => (string)c["id"] == (string)first["id"]);
        Check(JToken.DeepEquals(same["data"], first["data"]), "the clicked chart keeps all its bars");
        var other = clicked["charts"].FirstOrDefault(c => (string)c["id"] != (string)first["id"] && c["data"] != null && (string)c["count"] == "rows");
        if (other != null) Check(other["data"].Sum(g => (long)g["v"]) == (long)bar["v"], "another chart now adds up to the clicked bar: " + other["data"].Sum(g => (long)g["v"]));
        var otherBar = first["data"].FirstOrDefault(g => (string)g["key"] == DashboardCounter.Others);
        if (otherBar != null)
        {
            var oc = Run(Div, "SDA", (JObject)d["dashboard"], new JArray(new JObject { ["chart"] = first["id"], ["where"] = otherBar["where"] }));
            Check((long)oc["rows"] == (long)otherBar["v"], "clicking “All others” leaves its " + otherBar["v"] + " rows (" + oc["rows"] + ")");
        }
        var notMine = Run(Div, "SDA", (JObject)d["dashboard"], new JArray(new JObject { ["chart"] = first["id"], ["where"] = new JArray(new JObject { ["col"] = "EMPE_NAME", ["eq"] = "x" }) }));
        Check(!(bool)notMine["ok"] && ((string)notMine["error"]).Contains("only use the columns of its chart"), "a filter on a column the chart does not show is refused: " + notMine["error"]);
        var noChart = Run(Div, "SDA", (JObject)d["dashboard"], new JArray(new JObject { ["chart"] = "p99", ["where"] = bar["where"] }));
        Check(!(bool)noChart["ok"], "a filter for a chart not on the dashboard is refused: " + noChart["error"]);
        var w = (JArray)bar["where"].DeepClone();
        w[0]["eq"] = "x' OR 1=1 --";
        var injF = Run(Div, "SDA", (JObject)d["dashboard"], new JArray(new JObject { ["chart"] = first["id"], ["where"] = w }));
        Check((bool)injF["ok"] && (long)injF["rows"] == 0, "a filter value with SQL in it is only a value: 0 rows");

        // 7. the saved card counts the same, and what cannot be counted any more is left out with a note
        var again = Run(Div, "SDA", (JObject)d["dashboard"]);
        Check((string)again["by"] == "saved" && JToken.DeepEquals(again["boxes"], d["boxes"]) && JToken.DeepEquals(again["charts"], d["charts"]), "the saved card gives the same numbers, without picking again (" + again["reads"] + " reads vs " + d["reads"] + ")");
        var broken = (JObject)d["dashboard"].DeepClone();
        ((JArray)broken["rows"])[0][0]["by"] = "NO_SUCH_COL";
        ((JArray)((JArray)broken["rows"])[0]).Add(new JObject { ["chart"] = "waterfall", ["by"] = "AGE", ["title"] = "How it adds up" });
        ((JArray)broken["boxes"]).Add(new JObject { ["label"] = "Old box", ["sum"] = "GONE_COL" });
        var br = Run(Div, "SDA", broken);
        var notes = ((JArray)br["notes"]).Select(n => (string)n).ToList();
        Check((bool)br["ok"] && notes.Any(n => n.Contains("NO_SUCH_COL")) && notes.Any(n => n.Contains("waterfall")) && notes.Any(n => n.Contains("Old box")) && br["charts"].Count() == d["charts"].Count() - 1,
              "a gone column, an AI-only chart and a gone box are left out with notes: " + string.Join(" | ", notes));
        var lone = (JObject)d["dashboard"].DeepClone();
        ((JArray)lone["rows"])[0][0]["where"] = new JArray(new JObject { ["col"] = (string)((JArray)lone["rows"])[0][0]["by"], ["eq"] = (string)first["data"][0]["key"] });
        var lr = Run(Div, "SDA", lone);
        Check((bool)lr["ok"] && lr["charts"].Any(c => c["hidden"] != null), "a chart with one value left is hidden with a note: " + lr["notes"].FirstOrDefault());

        // 7b. the Design window's "Add a chart" list
        var sug = DashboardCounter.Run(Cn, "SDA", new JObject { ["view"] = Div, ["dashboard"] = d["dashboard"], ["suggestOnly"] = true }, null);
        var more = (JArray)sug["more"];
        var onCardBy = d["dashboard"]["rows"].SelectMany(r => r).Select(c => (string)c["by"]).ToList();
        Check((bool)sug["ok"] && more.Count > 0 && more.Count <= 14 && sug["charts"] == null, "“Add a chart” offers " + more.Count + " charts (nothing counted): " + string.Join("; ", more.Take(5).Select(c => c["title"])) + "...");
        Check(more.Where(c => c["split"] == null && c["sum"] == null).All(c => !onCardBy.Contains((string)c["by"])), "one-column suggestions are for columns not on the dashboard yet");
        var persCols = ((JArray)d["personal"]).Select(x => (string)x).ToList();
        Check(!more.Any(c => c["split"] != null && (persCols.Contains((string)c["by"]) || persCols.Contains((string)c["split"]))) && !more.Any(c => c["sum"] != null && persCols.Contains((string)c["by"])),
              "no suggestion puts a personal column in a two-column chart or a total");
        var plus = (JObject)d["dashboard"].DeepClone();
        ((JArray)plus["rows"]).Add(new JArray(more[0].DeepClone()));
        var pr = Run(Div, "SDA", plus);
        var added = pr["charts"].LastOrDefault();
        Check((bool)pr["ok"] && pr["charts"].Count() == d["charts"].Count() + 1 && added != null && !string.IsNullOrEmpty((string)added["id"]) && (string)added["title"] == (string)more[0]["title"],
              "a suggested chart added to the design is counted (" + (added == null ? "-" : added["id"] + " " + added["title"]) + ")");

        // 8. other views and timing
        foreach (var v in new[] { "SV_LEV_EMPE_ETLMT_DETL_DESC", "SV_EMPE_PROFILE", "BV_LEV_EMPE_ETLMT_APLN_SUM", "SV_PAYR_PYMT_EMPE_TRNS_ALL" })
        {
            var sw = Stopwatch.StartNew();
            var r = Run(v, "SDA");
            Check((bool)r["ok"], v + ": " + (r["ok"].Value<bool>() ? r["rowsAll"] + " rows, " + r["boxes"].Count() + " boxes, " + r["charts"].Count() + " charts, " + r["ms"] + " ms, " + r["reads"] + " reads, " + ((JArray)r["leftOut"]).Count + " columns left out" : (string)r["error"]));
            if ((bool)r["ok"])
            {
                var pers = ((JArray)r["personal"]).Select(p => (string)p).ToList();
                string[] oneKinds = { "bars", "barsAcross", "donut", "pie", "treemap" };
                var onPers = r["charts"].Where(c => pers.Contains((string)c["by"])).ToList();
                bool okPers = onPers.All(c => oneKinds.Contains((string)c["chart"]) && (bool?)c["click"] == false
                                             && c["data"].Where(g => (string)g["key"] != DashboardCounter.Others).All(g => (long)g["v"] >= 5 && (g["where"] == null || g["where"].Type == JTokenType.Null)))
                              && !r["charts"].Any(c => c["split"] != null && (pers.Contains((string)c["by"]) || pers.Contains((string)c["split"])))
                              && !pers.Any(p => r["boxes"].ToString(Formatting.None).Contains("\"" + p + "\""));
                Check(okPers, v + ": personal columns (" + (pers.Count == 0 ? "none" : string.Join(", ", pers)) + ") only on their own unclickable chart, every group shown >= 5 (" +
                              string.Join("; ", onPers.Select(c => c["title"])) + ")");
                foreach (var b in r["boxes"]) Console.WriteLine("    box  " + b["label"] + " = " + (b["text"] ?? b["value"]));
                foreach (var ch in r["charts"]) Console.WriteLine("    " + ch["id"] + "   " + ch["chart"] + " w" + ch["width"] + "  " + ch["title"] + (ch["hidden"] != null ? "  HIDDEN" : ""));
                var saved = Run(v, "SDA", (JObject)r["dashboard"]);
                Console.WriteLine("    opening it again with the saved card: " + saved["ms"] + " ms, " + saved["reads"] + " reads");
            }
        }
        {
            var sw = Stopwatch.StartNew();
            var big = Run("SV_TMS_TIME_IN_OUT_STAT", "SDA");
            Console.WriteLine("  biggest view SV_TMS_TIME_IN_OUT_STAT: " + ((bool)big["ok"] ? big["rowsAll"] + " rows, " + big["ms"] + " ms, " + big["reads"] + " reads" : "refused/stopped after " + sw.ElapsedMilliseconds + " ms: " + big["error"]));
            Check((bool)big["ok"] || ((string)big["error"]).Contains("took longer than"), "the biggest view either counts or stops cleanly with a plain message");
        }

        Console.WriteLine();
        Console.WriteLine(passes + " passed, " + fails + " failed");
        return fails == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------- many views at once (names and counts only)
    /// <summary>Runs the counter on every view in a list ("NAME|why" per line), 4 at a time, 10 s each, checks every answer, writes one
    /// line per view to outFile and prints a summary.</summary>
    static int Sweep(string listFile, string outFile, string comp, int seconds)
    {
        DashboardCounter.TimeoutSeconds = seconds;
        var items = File.ReadAllLines(listFile).Select(l => l.Trim()).Where(l => l.Contains("|")).Select(l => l.Split('|')).ToList();
        var results = new System.Collections.Concurrent.ConcurrentBag<JObject>();
        var all = Stopwatch.StartNew();
        int done = 0;
        System.Threading.Tasks.Parallel.ForEach(items, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = 4 }, it =>
        {
            var sw = Stopwatch.StartNew();
            JObject r;
            try { r = Run(it[0], comp); } catch (Exception e) { r = new JObject { ["ok"] = false, ["error"] = "HARNESS: " + e.Message }; }
            var o = new JObject { ["view"] = it[0], ["why"] = it[1], ["ms"] = sw.ElapsedMilliseconds };
            string err = (string)r["error"] ?? "";
            o["status"] = (bool)r["ok"] ? ((bool?)r["empty"] == true ? "empty" : (bool?)r["one"] == true ? "one" : "ok")
                        : err.Contains("took longer than") ? "slow" : err.StartsWith("The dashboard could not be counted") || err.StartsWith("HARNESS") ? "crash" : "refused";
            if (err.Length > 0) o["error"] = err;
            if ((string)o["status"] == "ok")
            {
                o["rows"] = r["rowsAll"]; o["boxes"] = r["boxes"].Count(); o["charts"] = r["charts"].Count(c => c["hidden"] == null);
                o["hidden"] = r["charts"].Count(c => c["hidden"] != null); o["personal"] = r["personal"].Count(); o["leftOut"] = r["leftOut"].Count();
                o["kinds"] = string.Join(",", r["charts"].Where(c => c["hidden"] == null).Select(c => (string)c["chart"]));
                o["issues"] = new JArray(Problems(r).Cast<object>().ToArray());
            }
            results.Add(o);
            int n = System.Threading.Interlocked.Increment(ref done);
            if (n % 10 == 0) Console.WriteLine("  " + n + " of " + items.Count + " (" + all.Elapsed.TotalSeconds.ToString("0") + " s)");
        });
        var list = results.OrderBy(o => (string)o["view"]).ToList();
        File.WriteAllLines(outFile, list.Select(o => o.ToString(Formatting.None)));
        Console.WriteLine();
        Console.WriteLine(items.Count + " views in " + all.Elapsed.TotalSeconds.ToString("0") + " s");
        foreach (var g in list.GroupBy(o => (string)o["status"]).OrderByDescending(g => g.Count()))
            Console.WriteLine("  " + g.Key.PadRight(8) + g.Count() + (g.Key == "ok" ? "  (" + g.Count(o => (string)o["why"] == "used") + " likely-used, " + g.Count(o => (string)o["why"] == "random") + " random)" : ""));
        var oks = list.Where(o => (string)o["status"] == "ok").ToList();
        if (oks.Count > 0)
        {
            var ms = oks.Select(o => (long)o["ms"]).OrderBy(x => x).ToList();
            Console.WriteLine("  time (ok views): half under " + (ms[ms.Count / 2] / 1000.0).ToString("0.0") + " s, 9 in 10 under " + (ms[(int)(ms.Count * 0.9)] / 1000.0).ToString("0.0") + " s, slowest " + (ms.Last() / 1000.0).ToString("0.0") + " s");
            Console.WriteLine("  charts per dashboard: " + string.Join(", ", oks.GroupBy(o => (int)o["charts"]).OrderBy(g => g.Key).Select(g => g.Key + " charts x" + g.Count())));
            Console.WriteLine("  personal columns found on " + oks.Count(o => (int)o["personal"] > 0) + " views");
        }
        foreach (var g in list.Where(o => (string)o["status"] == "crash" || (string)o["status"] == "refused" || (string)o["status"] == "slow").GroupBy(o => System.Text.RegularExpressions.Regex.Replace((string)o["error"], @"\b[A-Z][A-Z0-9_]{3,}\b", "X")).OrderByDescending(g => g.Count()))
            Console.WriteLine("  " + (string)g.First()["status"] + " x" + g.Count() + ": " + g.Key.Substring(0, Math.Min(150, g.Key.Length)) + "  e.g. " + string.Join(", ", g.Take(3).Select(o => o["view"])));
        var withIssues = oks.Where(o => o["issues"].Any()).ToList();
        Console.WriteLine("  answers with a problem: " + withIssues.Count);
        foreach (var o in withIssues.Take(25)) Console.WriteLine("    " + o["view"] + ": " + string.Join(" | ", o["issues"].Select(x => (string)x).Take(3)));
        return 0;
    }

    /// <summary>What must be true of any answer with nothing clicked: count charts add up to all the rows, groups of personal charts
    /// have 5 or more, rows of the layout are 12 wide, no chart is drawn from one value.</summary>
    static List<string> Problems(JObject r)
    {
        var p = new List<string>();
        long all = (long)r["rowsAll"];
        foreach (var b in r["boxes"])
            if ((string)b["count"] == "rows" && b["where"] == null && (long)b["value"] != all) p.Add("box " + b["label"] + " = " + b["value"] + ", not " + all);
        var shown = r["charts"].Where(c => c["hidden"] == null).ToList();
        foreach (var row in shown.GroupBy(c => (int)c["row"]).OrderBy(g => g.Key).ToList())
        {
            int w = row.Sum(c => (int)c["width"]);
            bool last = row.Key == shown.Max(c => (int)c["row"]);
            if (w > 12 || (!last && w != 12)) p.Add("row " + row.Key + " is " + w + " wide");
        }
        foreach (var c in shown)
        {
            string id = (string)c["id"] + " " + (string)c["chart"];
            bool count = (string)c["count"] == "rows" && c["where"] == null;
            if (c["data"] != null)
            {
                if (count && (long)c["data"].Sum(g => (double)g["v"]) != all) p.Add(id + " adds up to " + c["data"].Sum(g => (double)g["v"]) + ", not " + all);
                if (c["data"].Count() < 2) p.Add(id + " has " + c["data"].Count() + " bar");
                if (c["click"] != null && !(bool)c["click"] && c["data"].Any(g => (string)g["key"] != DashboardCounter.Others && (double)g["v"] < 5)) p.Add(id + " (personal) shows a group under 5");
                if ((string)c["count"] != null && c["data"].Any(g => (double)g["v"] < 0)) p.Add(id + " has a negative count");
                if (((string)c["chart"] == "donut" || (string)c["chart"] == "pie") && c["data"].Sum(g => (double)g["v"]) > (double)c["total"] + 1e-9)
                    p.Add(id + " slices add up to " + c["data"].Sum(g => (double)g["v"]) + ", more than the whole (" + c["total"] + ")");
            }
            if (c["cells"] != null && count && (long)c["cells"].SelectMany(x => x).Sum(v => (double)v) != all) p.Add(id + " cells add up to " + c["cells"].SelectMany(x => x).Sum(v => (double)v) + ", not " + all);
            if (c["points"] != null)
            {
                if (count && c["points"].Sum(x => (double)x["v"]) + (long)c["out"] > all) p.Add(id + " has more points than rows");
                if (c["points"].Count() < 2) p.Add(id + " has " + c["points"].Count() + " point");
            }
            if (c["bins"] != null && (long)c["bins"].Sum(x => (double)x["v"]) != (long)c["n"]) p.Add(id + " ranges add up to " + c["bins"].Sum(x => (double)x["v"]) + ", not " + c["n"]);
        }
        var pers = r["personal"].Select(x => (string)x).ToList();
        if (pers.Any(x => r["boxes"].ToString(Formatting.None).Contains("\"" + x + "\""))) p.Add("a box uses a personal column");
        if (shown.Any(c => c["split"] != null && (pers.Contains((string)c["by"]) || pers.Contains((string)c["split"])))) p.Add("a two-column chart uses a personal column");
        return p;
    }

    // ---------------------------------------------------------------- the prototype comparison
    /// <summary>The view's usable columns and rows (this company), for the prototype's rules to run on.</summary>
    static void Export(string view, string comp, string outFile)
    {
        DashView v; string err;
        var roles = new Dictionary<string, string>();
        using (var db = new DashDb(Cn))
        {
            v = DashboardGate.Open(db, Cn, comp, view, out err);
            if (v == null) { Console.WriteLine(err); return; }
            DashboardPicker.Pick(db, v, comp, 0, roles);
        }
        var cols = v.Columns.Where(c => c.Usable).ToList();
        // the server's role of each column after its first look: the prototype's own rules run, then take these (the server adds
        // rules for views and has no number formats); differences outside the server's own rules are reported by the comparison
        var meta = new JArray(cols.Select(c =>
        {
            string[] r = roles[c.Name].Split('|');
            return (object)new JObject
            {
                ["name"] = c.Name, ["caption"] = c.Caption, ["type"] = c.Kind, ["fmt"] = r.Contains("measure") ? "#,##0.0" : null,
                ["forceRole"] = r[0], ["serverRule"] = r.Length > 1 && r[1] != "measure" ? r[1] : null
            };
        }).ToArray());
        var rows = new JArray();
        using (var c = new SqlConnection(Cn))
        using (var cmd = new SqlCommand("SELECT " + string.Join(", ", cols.Select(x => "[" + x.Name + "]")) + " FROM dbo.[" + v.Name + "] WHERE COMP_CODE = @c", c) { CommandTimeout = 300 })
        {
            cmd.Parameters.AddWithValue("@c", comp);
            c.Open();
            using (var rd = cmd.ExecuteReader())
                while (rd.Read())
                {
                    var o = new JObject();
                    for (int i = 0; i < cols.Count; i++)
                    {
                        object x = rd.GetValue(i);
                        if (x is DBNull) o[cols[i].Name] = null;
                        else if (x is string s) o[cols[i].Name] = s.Trim();
                        else if (x is DateTime dt) o[cols[i].Name] = dt.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
                        else if (x is DateTimeOffset dto) o[cols[i].Name] = dto.DateTime.ToString("yyyy-MM-ddTHH:mm:ss.fff", CultureInfo.InvariantCulture);
                        else if (x is bool bb) o[cols[i].Name] = bb ? 1 : 0;
                        else o[cols[i].Name] = Convert.ToDouble(x, CultureInfo.InvariantCulture);
                    }
                    rows.Add(o);
                }
        }
        string who; roles.TryGetValue("@who", out who);
        File.WriteAllText(outFile, new JObject { ["cols"] = meta, ["who"] = who, ["rows"] = rows }.ToString(Formatting.None));
        Console.WriteLine("exported " + rows.Count + " rows, " + cols.Count + " columns");
    }

    /// <summary>The counter's answers in the comparison's shape: the program's picks, then every chart clicked on its first point
    /// (and its "All others" point when it has one).</summary>
    static JObject Summary(string view, string comp)
    {
        var d = Run(view, comp);
        if (!(bool)d["ok"]) return new JObject { ["error"] = d["error"] };
        var clicks = new JArray();
        foreach (var ch in d["charts"].Where(c => c["hidden"] == null))
        {
            var pts = new List<Tuple<string, JToken>>();
            if (ch["data"] != null)
            {
                pts.Add(Tuple.Create((string)ch["data"][0]["key"], ch["data"][0]["where"]));
                var o = ch["data"].FirstOrDefault(g => (string)g["key"] == DashboardCounter.Others);
                if (o != null) pts.Add(Tuple.Create(DashboardCounter.Others, o["where"]));
            }
            else if (ch["groups"] != null && ch["groups"].Any())
            {
                var w = new JArray(ch["groups"][0]["where"].Concat(ch["series"][0]["where"]));
                pts.Add(Tuple.Create((string)ch["groups"][0]["key"] + "␞" + (string)ch["series"][0]["key"], (JToken)w));
            }
            else if (ch["points"] != null && ch["points"].Any()) pts.Add(Tuple.Create(ch["points"][0]["key"].ToString(), ch["points"][0]["where"]));
            else if (ch["bins"] != null && ch["bins"].Any()) pts.Add(Tuple.Create((string)ch["bins"][0]["key"], ch["bins"][0]["where"]));
            foreach (var p in pts)
            {
                var r = Run(view, comp, (JObject)d["dashboard"], new JArray(new JObject { ["chart"] = ch["id"], ["where"] = p.Item2 }));
                clicks.Add(new JObject { ["chart"] = ch["id"], ["key"] = p.Item1, ["result"] = (bool)r["ok"] ? Shape(r) : new JObject { ["error"] = r["error"] } });
            }
        }
        return new JObject { ["base"] = Shape(d), ["clicks"] = clicks };
    }

    static JObject Shape(JObject r)
    {
        var boxes = new JArray(r["boxes"].Select(b => (object)new JObject { ["label"] = b["label"], ["value"] = b["text"] ?? b["value"] }).ToArray());
        var charts = new JArray();
        foreach (var c in r["charts"])
        {
            var o = new JObject
            {
                ["id"] = c["id"], ["chart"] = c["chart"], ["by"] = c["by"], ["split"] = c["split"], ["per"] = c["per"],
                ["agg"] = c["sum"] != null ? "sum:" + c["sum"] : c["countDistinct"] != null ? "distinct:" + c["countDistinct"] : c["chart"].ToString() == "spread" ? null : "count",
                ["title"] = c["title"], ["why"] = c["why"], ["width"] = c["width"], ["hidden"] = c["hidden"] != null
            };
            if (c["data"] != null) o["data"] = new JArray(c["data"].Select(g => (object)new JArray(g["label"], g["v"])).ToArray());
            if (c["groups"] != null)
            {
                o["groups"] = new JArray(c["groups"].Select(g => (object)new JArray(g["label"], g["total"])).ToArray());
                o["series"] = new JArray(c["series"].Select(g => (object)g["label"]).ToArray());
                o["cells"] = c["cells"];
            }
            if (c["points"] != null) { o["points"] = new JArray(c["points"].Select(g => (object)new JArray(g["label"], g["v"])).ToArray()); o["out"] = c["out"]; }
            if (c["bins"] != null) o["bins"] = new JArray(c["bins"].Select(g => (object)new JArray(g["label"], g["v"])).ToArray());
            charts.Add(o);
        }
        return new JObject { ["rows"] = r["rows"], ["boxes"] = boxes, ["charts"] = charts };
    }
}
