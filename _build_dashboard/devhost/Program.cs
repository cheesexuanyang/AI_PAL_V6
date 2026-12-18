using System;
using System.IO;
using MecWise.Blazor.Api.Services.ChatApp.Dashboard;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;

// Dashboard dev host: the drawing script's test page, answered by the real counter. Development only (this PC, test DB).
string cn = Environment.GetEnvironmentVariable("DASH_CN")
            ?? @"Data Source=DESKTOP-9KCFIUQ\SQL2025;Initial Catalog=MecWiseHRV68_STD;Integrated Security=SSPI";
string comp = Environment.GetEnvironmentVariable("DASH_COMP") ?? "SDA";
string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", ".."));
string web = Path.Combine(root, "wwwroot");
// the drawing script itself, served as it is from where the site keeps it (step 3 moved it next to Form.io)
string script = Path.GetFullPath(Path.Combine(root, "..", "..", "MecWise.Blazor_V6.8", "Client", "MecWise.Blazor.WebAssembly", "wwwroot", "lib", "viewdashboard"));

// step 4: the screen script, served as it is from the site's user-include folder; the drawing also at the site's own path
string include = Path.GetFullPath(Path.Combine(root, "..", "..", "MecWise.Blazor_V6.8", "Client", "MecWise.Blazor.WebAssembly", "wwwroot", "js", "user-include"));

// no View Builder list (15-Dec-2026): NO_VIEW_LIST=1 makes the dashboard look at the database itself, as on the dev site
if (Environment.GetEnvironmentVariable("NO_VIEW_LIST") == "1") { DashboardGate.IgnoreViewList = true; Console.WriteLine("No View Builder list: the dashboard reads the database itself"); }
// "Make my own chart" (14-Dec-2026): DASH_MARKS=1 gives the two marked views their year and unit marks before the table has them
if (Environment.GetEnvironmentVariable("DASH_MARKS") == "1")
    DashboardGate.BalanceMarks = new System.Collections.Generic.Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["SV_LEV_EMPE_ETLMT_DETL_DESC"] = new[] { "BF_AMT, CURR_YR_LEAV_AMT, LEAV_ETD, LEAV_UTD, LEAV_ADJ, LEAV_ADJ_SRVC_YR, LEAV_BAL, YR1_BF, YR2_BF, RSRV_NUM_1, RSRV_NUM_2, RSRV_NUM_3, FULL_YR_ETLMT, PREV_ETLMT, BF_EXPIRY_DAYS, LEAV_BAL_YR, LEAV_BAL_ETD, POST_PERD, POST_PERD_ETLMT, POST_PERD_MP1, POST_PERD_ETLMT_MP1, POST_PERD_MP2, POST_PERD_ETLMT_MP2, DAYS_PER_WEEK, ACC_UTD, CALC_ETLMT, CALC_YR1_BF, CALC_YR2_BF, CALC_LEAV_ETD, BF_FORFEIT, WTHHLD_MTHS, SUB_LEAV_USED, APLN_BAL",
                                                  "EMPE_ID, LEAV_TYPE", "EFF_DATE_FR, SRL_NO, LINE_NO", "EFF_DATE_FR", "EFF_DATE_TO", "LEAV_TYPE_UOM" },
        ["SV_CLM_TRNS_MOBILE_DETL"] = new[] { "CLM_ETLMT, CLMD_AMT, CLM_PEND, CLM_BAL_AMT", "EMPE_ID", "EVT_DATE, RUN_NO, LINE_NO", "EVT_DATE", "", "" }
    };

var app = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, WebRootPath = web }).Build();
app.Urls.Add("http://localhost:5198");
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(script), RequestPath = "/web" });
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(script), RequestPath = "/lib/viewdashboard" });
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(include), RequestPath = "/js/user-include" });

// step 4: a screen's dashboard ({ screen, field, filters }), as Agent/DashboardShow answers it. Test items: "designed" = TEST_SYNC's
// saved design (read from the form, as the server does); "picks" = the program's picks on the diversity view; any other name goes
// to DashboardShow.Run itself (the real screen lookup).
app.MapPost("/api/show", async (HttpRequest req) =>
{
    var body = Newtonsoft.Json.Linq.JObject.Parse(await new StreamReader(req.Body).ReadToEndAsync());
    string field = (string)body["field"];
    Newtonsoft.Json.Linq.JObject res;
    // the slider (17-Dec-2026): what DashboardShow.SliderAsk makes from an item with Slider on - the item's columns and starting column
    // (test items below) with the reader's column and range
    Func<string[], string, Newtonsoft.Json.Linq.JObject> slider = (cols, start) =>
    {
        var a = new Newtonsoft.Json.Linq.JObject { ["cols"] = new Newtonsoft.Json.Linq.JArray(cols), ["start"] = start };
        if (body["slider"] is Newtonsoft.Json.Linq.JObject r)
            foreach (var k in new[] { "col", "min", "max", "below" })
                if (r[k] != null && r[k].Type != Newtonsoft.Json.Linq.JTokenType.Null && r[k].Type != Newtonsoft.Json.Linq.JTokenType.Object && r[k].Type != Newtonsoft.Json.Linq.JTokenType.Array) a[k] = r[k];
        return a;
    };
    if (body["query"] is Newtonsoft.Json.Linq.JObject q)     // Ad Hoc: a dashboard that follows the query on the screen (the reader may run any query here)
        res = DashboardShow.ForQuery(cn, comp, new Newtonsoft.Json.Linq.JObject { ["type"] = q["type"], ["id"] = q["id"], ["params"] = body["params"] }, body["filters"], m => true,
                                     false, field == "noslider" ? null : slider(new string[0], ""));
    else if (field == "slider")      // the prototype's staff form: Employee Commencing Date, End Date and Age, opening on the first
        res = DashboardShow.Count(cn, comp, "SV_EMPE_PROFILE", null, body["filters"], null, null, false, slider(new[] { "EMPE_CMMC_DATE", "EMPE_END_DATE", "EMPE_AGE" }, "EMPE_CMMC_DATE"));
    else if (field == "sliderpicks")  // no columns picked: the program picks
        res = DashboardShow.Count(cn, comp, "SV_EMPE_PROFILE", null, body["filters"], null, null, false, slider(new string[0], ""));
    else if (field == "sliderone")    // one column only
        res = DashboardShow.Count(cn, comp, "SV_EMPE_PROFILE", null, body["filters"], null, null, false, slider(new[] { "EMPE_AGE" }, ""));
    else if (field == "designed")
    {
        Newtonsoft.Json.Linq.JObject design;
        using (var db = new DashDb(cn) { Timeout = 60 }) design = DashboardShow.SavedDesign(db, "TEST_SYNC", "dashboard_eav7ze", "SV_MF_CARD");
        res = DashboardShow.Count(cn, comp, "SV_MF_CARD", design, body["filters"]);
    }
    else if (field.StartsWith("picks")) res = DashboardShow.Count(cn, comp, "AV_SV_RPT_DIVERSITY", null, body["filters"]);
    else res = DashboardShow.Run(cn, comp, (string)body["screen"], field, body["filters"]);
    return Results.Text(res.ToString(Newtonsoft.Json.Formatting.None), "application/json");
});

// { view, dashboard, filters } -> the counter's answer. ?comp= tries another company (test only).
app.MapPost("/api/dashboard", async (HttpRequest req) =>
{
    string body = await new StreamReader(req.Body).ReadToEndAsync();
    string c = req.Query["comp"];
    var res = DashboardCounter.Run(cn, string.IsNullOrWhiteSpace(c) ? comp : c, body);
    return Results.Text(res.ToString(Newtonsoft.Json.Formatting.None), "application/json");
});

Console.WriteLine("Dashboard dev host on http://localhost:5198/ (company " + comp + ")");
app.Run();
