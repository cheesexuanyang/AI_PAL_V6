using System;
using System.Collections;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml;
using DevExpress.XtraPrinting;
using DevExpress.XtraPrinting.Shape;
using DevExpress.XtraReports.UI;
using Newtonsoft.Json;
using Formatting = Newtonsoft.Json.Formatting;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.ReportDesign
{
    /// <summary>
    /// The house style a Report Design row keeps (AGENTIC_AI_DETL.RPT_SETTINGS, written by the agent screen's panel):
    /// main colour, font, logo and "anything else" in the admin's own words.
    /// </summary>
    public sealed class ReportStyle
    {
        public const string Format = "mecwise-report-settings/1";
        public string MainColour = "#1F4A9A";
        public string Font = "Tahoma";
        public byte[] Logo;
        public string LogoName;
        public string ExtraWishes = "";
        /// <summary>A design template saved as the house style (the chat's Save as house style, or the panel): page 1 as a
        /// JPEG, and who saved it when. When there is one, its look replaces the main colour and font; the logo stays.</summary>
        public byte[] TemplateJpeg;
        public string TemplateName;
        public string TemplateBy;
        public string TemplateOn;
        /// <summary>The preset look every chat starts with (5-Nov-2026, ReportLooks.Keys); a chat can pick its own. A saved
        /// design template wins over it (the user's rule).</summary>
        public string Look = ReportLooks.Default;

        /// <summary>The settings from the row's JSON, or null when the text isn't the panel's.</summary>
        public static ReportStyle FromSettingsJson(string json)
        {
            try
            {
                JObject s = JObject.Parse(json ?? "");
                if ((string)s["format"] != Format) return null;
                var style = new ReportStyle();
                string colour = ((string)s["mainColour"] ?? "").Trim();
                if (Regex.IsMatch(colour, "^#[0-9A-Fa-f]{6}$")) style.MainColour = colour.ToUpperInvariant();
                string font = ((string)s["font"] ?? "").Trim();
                if (font.Length > 0) style.Font = font;
                JObject logo = s["logo"] as JObject;
                Match m = Regex.Match((string)logo?["data"] ?? "", "^data:image/(png|jpeg);base64,([A-Za-z0-9+/=]+)$");
                if (m.Success)
                {
                    style.Logo = Convert.FromBase64String(m.Groups[2].Value);
                    style.LogoName = (string)logo["name"] ?? "logo";
                }
                style.ExtraWishes = ((string)s["extraWishes"] ?? "").Trim();
                style.Look = ReportLooks.Normalise((string)s["look"]) ?? ReportLooks.Default;
                JObject tpl = s["template"] as JObject;
                Match t = Regex.Match((string)tpl?["image"] ?? "", "^data:image/(png|jpeg);base64,([A-Za-z0-9+/=]+)$");
                if (t.Success)
                {
                    style.TemplateJpeg = Convert.FromBase64String(t.Groups[2].Value);
                    style.TemplateName = ((string)tpl["name"] ?? "").Trim();
                    if (style.TemplateName.Length == 0) style.TemplateName = "the saved design";
                    style.TemplateBy = ((string)tpl["by"] ?? "").Trim();
                    style.TemplateOn = ((string)tpl["on"] ?? "").Trim();
                }
                return style;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>
    /// The preset looks (5-Nov-2026, the user's request 3, "several preset templates to pick from"). A look is a fixed
    /// recipe of instructions - the HOUSE STYLE block of the designer's instructions; the AI still decides per report
    /// which items are the header, the column titles and the totals, and the program still keeps the data safe. Every
    /// colour comes from the main colour (the user: a fixed slate bar "looks weird" with green): the dark bar is a deep
    /// shade of it, the pale bands and stripes are tints of it; only greys, white and near-black are fixed. The default
    /// look is the agent's setting (ReportStyle.Look); a chat can pick its own; a saved design template wins over both.
    /// Also draws the settings' example pictures without the AI: the change lists the AI made for 3 example reports when
    /// the looks were prototyped (ReportLookExamples.json), applied again with the colours and the font swapped.
    /// </summary>
    public static class ReportLooks
    {
        public const string Default = "classic";
        public static readonly string[] Keys = { "classic", "minimal", "banded", "soft" };

        /// <summary>The look's key ("Soft", "soft look" -> "soft"), or null when it isn't one.</summary>
        public static string Normalise(string look)
        {
            string k = Regex.Replace((look ?? "").Trim().ToLowerInvariant(), @"^the\s+|\s+look$", "").Trim();
            return Keys.Contains(k) ? k : null;
        }

        public static string Name(string look)
        {
            string k = Normalise(look) ?? Default;
            return char.ToUpperInvariant(k[0]) + k.Substring(1);
        }

        /// <summary>The look in plain words, as the settings and the chat show it.</summary>
        public static string Describe(string look)
        {
            switch (Normalise(look))
            {
                case "minimal": return "No filled bars: bold column titles with one thin line under them, white space, a line above the totals.";
                case "banded": return "A band in your main colour across the top, a dark bar behind the column titles, light stripes, totals in a band of your main colour.";
                case "soft": return "Nothing dark: column titles on a pale tint of your colour, light stripes, pale totals.";
                default: return "White header, a dark bar behind the column titles, thin row lines, pale totals.";
            }
        }

        /// <summary>The HOUSE STYLE block of the designer's instructions for a look, its colours worked out from the main
        /// colour. Classic is the house style the agent had before the looks (28-Oct-2026), only its bar and totals
        /// colours now follow the main colour; the other three are the prototype's recipes (4-Nov-2026).</summary>
        public static string Recipe(string look, string mainColour)
        {
            string main = Hex6(mainColour) ?? "#1F4A9A";
            string shade = Shade(main);
            string on = TextOn(main);
            string onWord = on == "#FFFFFF" ? "white" : "near-black";
            const string font = "- One font for the whole report: op font.\n";
            const string header = "- A white header. The report title (usually the biggest text near the top, often filled by a script) in the main colour, bold, " +
                                  "about 2 pt bigger, left-aligned. The company name dark and plain. Page number, print date and time small and grey (#6B7280).\n";
            // Every look (5-Nov-2026, after RPA_PAYR_COMMIT): section captions aren't column titles, a dark fill covers one row
            // at most, and one line per edge - a box's outline and an item's border a few units apart read as a double line.
            string pale = Tint(main, 0.94, 0.55);
            const string end = "{SECTION}" +
                               "- A dark fill only ever covers ONE row (a row of column titles, or the top band): never a box, a group of fields or rows " +
                               "of values. To mark a box, colour only its caption row - never the whole box.\n" +
                               "- One line per edge: where an item's border runs along a box's outline or a line, drop the item's border (style borders " +
                               "none); never two lines side by side, and lines that should meet must meet exactly.\n" +
                               "- Op logo when the settings have a logo and the report has no picture of its own.\n" +
                               "{BOXES}" +
                               "- Numbers and amounts right-aligned, text left-aligned; a column title has the same left edge (right edge for numbers) as " +
                               "the values under it. Line up items that are almost aligned (alignTops, alignLefts).\n" +
                               "- Values stacked in one column of a row (a description with its dates and amounts under it) keep one alignment: never send " +
                               "the numbers to the column's far edge, away from their text.\n" +
                               "- Neighbouring columns never touch: a right-aligned column next to a left-aligned one needs a clear gap between their texts.\n" +
                               "- The rows of a list stay apart: when the original draws boxes or lines round each row, keep a thin line under each row (op " +
                               "rowLines) or the look's stripes. No white backgrounds on list items: they hide the lines and stripes.\n" +
                               "- Follow the extra wishes from the settings.\n";
            string section = "- Section captions (a caption over a box or a group of fields, like \"Allowance :\" - not a list's column titles): bold in " +
                             "the main colour, ";
            switch (Normalise(look))
            {
                case "minimal":
                    return "HOUSE STYLE - the MINIMAL look (for the first version; keep it in later versions unless the user asks otherwise):\n" + font + header +
                           "- NO filled bars, bands or stripes anywhere: lines and white space only.\n" +
                           "- Column titles (the captions above list columns) bold and dark (#1F2937) on white, with ONE thin line in the main colour (" + main +
                           ") right under them: op line in their band, just below them and as wide as they spread, thickness 1.\n" +
                           "- No lines between list rows - unless the original draws boxes or lines round each row: then one thin light line under each " +
                           "row (op rowLines, colour #D5DBE5).\n" +
                           "- Totals bold, with one thin dark line (#1F2937) just above each total line (op line, its y a little above the totals' top).\n" +
                           "- Existing separator lines light grey: op recolourLines, colour #D5DBE5.\n" +
                           end.Replace("{SECTION}", section + "no fill.\n")
                              .Replace("{BOXES}", "- Drop heavy boxes around every cell (style borders none); keep borders that frame a form, in light grey (#D5DBE5).\n");
                case "banded":
                    return "HOUSE STYLE - the BANDED look (for the first version; keep it in later versions unless the user asks otherwise):\n" + font +
                           "- A band across the top of the page in the main colour: op bar with the ids of the top band's header items (title, company name, dates, " +
                           "page number, its picture or logo - the band holds it whole), background " + main + ", colour " + on + ". The title bold and about 3 pt bigger.\n" +
                           "- Column titles (the captions above list columns) in white bold on a dark bar in a deep shade of the main colour: op bar with their ids, " +
                           "background " + shade + ", colour #FFFFFF.\n" +
                           "- Light stripes on the list rows: op rowStripes, background " + Tint(main, 0.97, 0.40) + ".\n" +
                           "- Totals in " + onWord + " bold on a band in the main colour: op totalBand with the totals and their caption, background " + main +
                           ", colour " + on + ".\n" +
                           "- Existing separator lines in the main colour: op recolourLines.\n" +
                           end.Replace("{SECTION}", section + "on a pale tint of it (op bar with their ids, background " + pale + ", colour " + main + ") - never the dark bar.\n")
                              .Replace("{BOXES}", "- Drop heavy boxes around every cell where the bars and stripes replace them (style borders none); keep borders that frame a form.\n");
                case "soft":
                    return "HOUSE STYLE - the SOFT look (for the first version; keep it in later versions unless the user asks otherwise):\n" + font + header +
                           "- Nothing dark: column titles (the captions above list columns) bold in the main colour on a pale tint of it: op bar with their ids, " +
                           "background " + Tint(main, 0.925, 0.45) + ", colour " + main + ".\n" +
                           "- Light stripes on the list rows: op rowStripes, background " + Tint(main, 0.975, 0.35) + ".\n" +
                           "- Totals bold in the main colour on a pale band: op totalBand with the totals and their caption, background " + Tint(main, 0.95, 0.45) +
                           ", colour " + main + ".\n" +
                           "- Existing separator lines light: op recolourLines, colour #D5DBE5.\n" +
                           end.Replace("{SECTION}", section + "on the pale tint, like the column titles (op bar with their ids, background " + Tint(main, 0.925, 0.45) +
                                                    ", colour " + main + ").\n")
                              .Replace("{BOXES}", "- Drop heavy boxes around every cell where the bar and the stripes replace them (style borders none); keep borders that frame a form, in light grey.\n");
                default:
                    return "HOUSE STYLE - the CLASSIC look (for the first version; keep it in later versions unless the user asks otherwise):\n" + font + header +
                           "- Column titles (the captions above list columns) in white bold on a dark bar in a deep shade of the main colour: op bar with their ids, " +
                           "background " + shade + ", colour #FFFFFF.\n" +
                           "- Thin light lines between list rows: op rowLines, colour #D5DBE5 (or op rowStripes when the user wants stripes).\n" +
                           "- Totals: a pale band in a tint of the main colour behind each total line (op totalBand with the totals and their caption, background " +
                           Tint(main, 0.94, 0.55) + ") and the totals bold.\n" +
                           "- Existing separator lines in the main colour: op recolourLines.\n" +
                           end.Replace("{SECTION}", section + "on a pale tint of it (op bar with their ids, background " + pale + ", colour " + main + ") - never the dark bar.\n")
                              .Replace("{BOXES}", "- Drop heavy boxes around every cell where the bar and the row lines replace them (style borders none); keep borders that frame a form.\n");
            }
        }

        /// <summary>The dark bar's colour: a deep shade of the main colour (navy #1F3864 -> about the old slate #2E3A4F).</summary>
        public static string Shade(string mainColour)
        {
            return Tint(mainColour, 0.25, 0.30);
        }

        /// <summary>The main colour's hue at the given lightness (0-1), its saturation at most maxS.</summary>
        public static string Tint(string mainColour, double light, double maxS)
        {
            double h, s, l;
            ToHsl(Hex6(mainColour) ?? "#1F4A9A", out h, out s, out l);
            return FromHsl(h, Math.Min(s, maxS), light);
        }

        /// <summary>White, or near-black on a light fill (a light main colour across the top would hide white text).</summary>
        public static string TextOn(string fillColour)
        {
            string hex = Hex6(fillColour) ?? "#000000";
            Func<int, double> lin = v => { double c = v / 255.0; return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); };
            int r = Convert.ToInt32(hex.Substring(1, 2), 16), g = Convert.ToInt32(hex.Substring(3, 2), 16), b = Convert.ToInt32(hex.Substring(5, 2), 16);
            double lum = 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b);
            return lum > 0.35 ? "#1F2937" : "#FFFFFF";
        }

        static string Hex6(string colour)
        {
            string c = (colour ?? "").Trim();
            return Regex.IsMatch(c, "^#[0-9A-Fa-f]{6}$") ? c.ToUpperInvariant() : null;
        }

        static void ToHsl(string hex, out double h, out double s, out double l)
        {
            double r = Convert.ToInt32(hex.Substring(1, 2), 16) / 255.0, g = Convert.ToInt32(hex.Substring(3, 2), 16) / 255.0,
                   b = Convert.ToInt32(hex.Substring(5, 2), 16) / 255.0;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), d = max - min;
            h = 0;
            s = 0;
            l = (max + min) / 2;
            if (d <= 0) return;
            s = d / (1 - Math.Abs(2 * l - 1));
            h = max == r ? ((g - b) / d) % 6 : max == g ? (b - r) / d + 2 : (r - g) / d + 4;
            h *= 60;
            if (h < 0) h += 360;
        }

        static string FromHsl(double h, double s, double l)
        {
            double c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs((h / 60) % 2 - 1)), m = l - c / 2;
            double[] rgb = h < 60 ? new[] { c, x, 0.0 } : h < 120 ? new[] { x, c, 0.0 } : h < 180 ? new[] { 0.0, c, x }
                         : h < 240 ? new[] { 0.0, x, c } : h < 300 ? new[] { x, 0.0, c } : new[] { c, 0.0, x };
            Func<double, string> to = v => ((int)Math.Round(Math.Max(0, Math.Min(1, v + m)) * 255)).ToString("X2");
            return "#" + to(rgb[0]) + to(rgb[1]) + to(rgb[2]);
        }

        // ------------------------------------------------------------------------------------------------ the settings' examples

        /// <summary>An example report the settings show each look on.</summary>
        public sealed class Example
        {
            public string Name;      // the report's file name without .repx
            public string Label;     // what the settings' tab says
            public string Hash;      // ReportDesigner.ContentHash of the site's file the change lists were made for
            public List<string> Subs = new List<string>();
        }

        /// <summary>The example reports, in the settings' order; empty when the examples file can't be read.</summary>
        public static List<Example> Examples
        {
            get { return Data().Examples; }
        }

        private sealed class ExampleData
        {
            public string MadeColour = "#1F3864";
            public string MadeFont = "Calibri";
            public List<Example> Examples = new List<Example>();
            public Dictionary<string, string> SubHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, JArray> Ops = new Dictionary<string, JArray>(StringComparer.OrdinalIgnoreCase);   // "report/look"
        }

        private static ExampleData _data;
        private static readonly object _dataGate = new object();
        private static readonly Dictionary<string, byte[]> _drawn = new Dictionary<string, byte[]>();
        private const int MaxDrawn = 120;

        // The examples file built into this DLL (ReportLookExamples.json), read once.
        private static ExampleData Data()
        {
            lock (_dataGate)
            {
                if (_data != null) return _data;
                var d = new ExampleData();
                try
                {
                    Assembly asm = typeof(ReportLooks).Assembly;
                    string res = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("ReportLookExamples.json", StringComparison.OrdinalIgnoreCase));
                    using (Stream st = res == null ? null : asm.GetManifestResourceStream(res))
                    using (var rd = st == null ? null : new StreamReader(st, Encoding.UTF8))
                    {
                        JObject j = rd == null ? null : JObject.Parse(rd.ReadToEnd());
                        if (j != null)
                        {
                            d.MadeColour = (string)j["made"]?["mainColour"] ?? d.MadeColour;
                            d.MadeFont = (string)j["made"]?["font"] ?? d.MadeFont;
                            foreach (JObject r in j["reports"] as JArray ?? new JArray())
                            {
                                d.Examples.Add(new Example
                                {
                                    Name = (string)r["name"], Label = (string)r["label"], Hash = (string)r["hash"],
                                    Subs = (r["subs"] as JArray ?? new JArray()).Select(t => (string)t).ToList()
                                });
                            }
                            foreach (JProperty p in (j["subs"] as JObject ?? new JObject()).Properties()) d.SubHashes[p.Name] = (string)p.Value;
                            foreach (JProperty p in (j["ops"] as JObject ?? new JObject()).Properties()) d.Ops[p.Name] = Expand(p.Value as JArray);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine("ReportLooks: the examples file could not be read: " + ex.Message);
                }
                return _data = d;
            }
        }

        // The file keeps the change lists short (no empty fields); ApplyOps reads every field of the AI's schema.
        private static JArray Expand(JArray ops)
        {
            var list = new JArray();
            string[] fields = ((JObject)ReportDesigner.OperationsSchema()["properties"]["ops"]["items"]["properties"]).Properties().Select(p => p.Name).ToArray();
            foreach (JObject o in (ops ?? new JArray()).OfType<JObject>())
            {
                var full = new JObject();
                foreach (string f in fields) full[f] = o[f] != null ? o[f].DeepClone() : (f == "ids" ? (JToken)new JArray() : JValue.CreateNull());
                list.Add(full);
            }
            return list;
        }

        /// <summary>
        /// One example report in a look, in the given main colour, font and logo, as a JPEG (small = for the look cards):
        /// the AI's change list for it applied again to the site's own copy of the report with the colours swapped, no AI.
        /// Null with a plain-words reason when it can't be drawn (the report isn't on this server, or isn't the copy the
        /// change lists were made for). The PaySlip shows its sub-reports inside, in the same look. Kept for next time.
        /// </summary>
        public static byte[] DrawExample(string look, string report, ReportStyle style, bool small, out string problem)
        {
            problem = null;
            string k = Normalise(look);
            ExampleData d = Data();
            Example ex = d.Examples.FirstOrDefault(e => string.Equals(e.Name, report, StringComparison.OrdinalIgnoreCase));
            if (k == null || ex == null)
            {
                problem = "there is no such example";
                return null;
            }
            style = style ?? new ReportStyle();
            string key = string.Join("|", k, ex.Name, style.MainColour, style.Font, style.Logo == null ? "-" : ReportDesigner.ContentHash(style.Logo), small ? "s" : "p");
            lock (_drawn)
            {
                byte[] hit;
                if (_drawn.TryGetValue(key, out hit)) return hit;
            }
            List<string> folders = ReportDesigner.SiteReportFolders();
            byte[] original = SiteCopy(folders, ex.Name, ex.Hash);
            if (original == null)
            {
                problem = "the example report " + ex.Name + " isn't on this server";
                return null;
            }
            var subs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (string sub in ex.Subs)
            {
                string hash;
                byte[] sb = d.SubHashes.TryGetValue(sub, out hash) ? SiteCopy(folders, sub, hash) : null;
                JArray subOps;
                if (sb == null || !d.Ops.TryGetValue(sub + "/" + k, out subOps)) continue;   // its box stays empty
                XtraReport sw = ReportDesigner.LoadSiteCopy(sb);
                ReportDesigner.ApplyOps(sw, Recolour(subOps, d, style), style);
                subs[sub] = ReportDesigner.Save(sw);
            }
            JArray ops;
            if (!d.Ops.TryGetValue(ex.Name + "/" + k, out ops))
            {
                problem = "the example has no " + k + " look";
                return null;
            }
            ops = Recolour(ops, d, style);
            if (style.Logo != null) ops.Add(Expand(new JArray(new JObject { ["op"] = "logo" }))[0]);
            XtraReport work = ReportDesigner.LoadSiteCopy(original);
            ReportDesigner.ApplyOps(work, ops, style);
            int pages;
            byte[] png = ReportDesigner.RenderPreview(ReportDesigner.Open(ReportDesigner.Save(work), null), out pages, 110,
                subs.Count == 0 ? null : (Func<string, XtraReport>)(box => { byte[] b; return subs.TryGetValue(box ?? "", out b) ? ReportDesigner.Open(b, null) : null; }));
            byte[] jpeg = ReportDesigner.ToJpeg(png, small ? 700 : 1400);
            lock (_drawn)
            {
                if (_drawn.Count >= MaxDrawn) _drawn.Clear();
                _drawn[key] = jpeg;
            }
            return jpeg;
        }

        // The report's file in the site's report folders, when it is the copy the change lists were made for.
        private static byte[] SiteCopy(List<string> folders, string name, string hash)
        {
            foreach (string folder in folders)
            {
                try
                {
                    string path = Path.Combine(folder, name + ".repx");
                    if (!File.Exists(path)) continue;
                    byte[] bytes = File.ReadAllBytes(path);
                    if (ReportDesigner.ContentHash(bytes) == hash) return bytes;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    // the next folder
                }
            }
            return null;
        }

        // A change list made in the examples' colour and font, in another: the main colour, the prototype's fixed bar and
        // tint colours (the colours worked out from the new main colour instead, as Recipe gives them), and any other
        // colour of the main colour's hue (the AI's own pale or dark blues) turned to the new hue; greys, white and black stay.
        private static JArray Recolour(JArray ops, ExampleData d, ReportStyle style)
        {
            string made = d.MadeColour, main = Hex6(style.MainColour) ?? made;
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [made] = main,
                ["#2E3A4F"] = Shade(main),
                ["#E7EEFA"] = Tint(main, 0.94, 0.55),
                ["#E3EAF5"] = Tint(main, 0.925, 0.45),
                ["#EAF0F8"] = Tint(main, 0.95, 0.45),
                ["#F3F6FB"] = Tint(main, 0.97, 0.40),
                ["#F5F7FB"] = Tint(main, 0.975, 0.35)
            };
            double mh, ms, ml, nh, ns, nl;
            ToHsl(made, out mh, out ms, out ml);
            ToHsl(main, out nh, out ns, out nl);
            var copy = (JArray)ops.DeepClone();
            foreach (JObject o in copy.OfType<JObject>())
            {
                if ((string)o["op"] == "font") o["font"] = style.Font;
                foreach (string f in new[] { "colour", "background", "borderColour" })
                {
                    string v = Hex6((string)o[f]), to;
                    if (v == null) continue;
                    if (map.TryGetValue(v, out to))
                    {
                        o[f] = to;
                        continue;
                    }
                    double h, s, l;
                    ToHsl(v, out h, out s, out l);
                    double gap = Math.Abs(h - mh);
                    if (s >= 0.12 && Math.Min(gap, 360 - gap) <= 40) o[f] = FromHsl(nh, Math.Min(1, ms > 0 ? s * ns / ms : s), l);
                }
            }
            return copy;
        }
    }

    /// <summary>A report this skill won't open; the message is plain words for the chat.</summary>
    public sealed class ReportRefusedException : Exception
    {
        public ReportRefusedException(string message) : base(message) { }
    }

    /// <summary>What applying a change list did: notes for the reply, and the operations actually used.</summary>
    public sealed class ApplyOutcome
    {
        public List<string> Warnings = new List<string>();
        // What the program tidied itself after the list (a gap between columns, a stack's alignment, row lines the
        // original had): for the log only - nothing for the AI to undo or the user to read.
        public List<string> Tidied = new List<string>();
        public bool LogoAdded;
        public bool LogoKept;
        // Where the summary boxes and charts were laid out across (report units in their band: left, right) when the change
        // list put them in slots, else null - the picture editor measures their places against it (RenderParts).
        public float[] SlotArea;
        // The items the user's columns operation hid (1-Dec-2026, hiding a column on the picture): not printed, never removed -
        // the integrity check lets exactly these be hidden (ReportDesigner.HiddenSnapKeys), and pills skip them.
        internal readonly HashSet<XRControl> Hidden = new HashSet<XRControl>();
        // A list of boxes side by side with columns hidden: the list as the columns operation found it (with every column), so
        // the picture editor still knows its columns - with some hidden it may no longer look like a list (RenderParts).
        internal ReportDesigner.LabelListShape HiddenLabelList;
    }

    /// <summary>
    /// Opens, describes, restyles, checks, saves and draws a MecWise DevExpress report (.repx), for the Report Design
    /// skill. Built from the 28-Oct-2026 quick check (5 reports, both file styles, DevExpress 9.1-21.1 layouts): every
    /// restyle there kept every field, name, text, binding, script and parameter, and the saved files open in both of the
    /// site's report engines (22.2 here, 21.1 in the Toolkit) - provided the margins are whole numbers (RoundMargins).
    /// </summary>
    /// <remarks>
    /// The AI never edits the file. It returns a list of operations (see OperationsSchema); this class applies them to
    /// the ORIGINAL report every time (so versions never drift), refuses anything that would change what the report shows
    /// (Snapshot/Compare), and puts back any move that would make two items overlap.
    /// </remarks>
    public static class ReportDesigner
    {
        // ------------------------------------------------------------------------------------------------ loading

        /// <summary>
        /// Opens a report from its bytes. XML layouts always open (nothing in them runs while we use them: the preview
        /// removes the report's scripts first). Anything else is the old code style - C# that DevExpress compiles and RUNS
        /// when the file opens - and opens only when it is the same as a report already in one of the site's report
        /// folders, code the site already runs (the user's choice, 28-Oct-2026). Throws ReportRefusedException otherwise.
        /// </summary>
        public static XtraReport Open(byte[] repx, IEnumerable<string> trustedFolders)
        {
            if (repx == null || repx.Length == 0) throw new ReportRefusedException("the file is empty");
            if (!IsXmlLayout(repx) && TrustedCopyOf(repx, trustedFolders) == null)
            {
                throw new ReportRefusedException("it's in the old code format, which runs code when it opens, and it isn't the same as any report " +
                                                 "in the site's Reports folder. Put it in the Reports folder first, or save it in the newer XML format, then upload it again");
            }
            return Load(repx);
        }

        /// <summary>
        /// The site's own report folders: the API's (XTRA_REPORT_FOLDER) and the Toolkit's Reports - from the site's
        /// TOOLKIT_FOLDER setting, else next to the site (the usual layout) - when there.
        /// </summary>
        public static List<string> SiteReportFolders()
        {
            var folders = new List<string>();
            string api = System.Configuration.ConfigurationManager.AppSettings["XTRA_REPORT_FOLDER"];
            if (!string.IsNullOrWhiteSpace(api)) folders.Add(api.Trim());
            string root = System.Web.Hosting.HostingEnvironment.ApplicationPhysicalPath ?? AppDomain.CurrentDomain.BaseDirectory;
            string toolkit = System.Configuration.ConfigurationManager.AppSettings["TOOLKIT_FOLDER"];
            folders.Add(string.IsNullOrWhiteSpace(toolkit) ? Path.Combine(root, @"..\..\MecWise.Toolkit\Reports")
                                                           : Path.Combine(Path.Combine(root, toolkit.Trim()), "Reports"));
            return folders.Select(f => { try { return Path.GetFullPath(f).TrimEnd('\\'); } catch { return null; } })
                          .Where(f => f != null && Directory.Exists(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>True when the file is an XML layout (root element XtraReportsLayoutSerializer). Anything else counts as code.</summary>
        public static bool IsXmlLayout(byte[] repx)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                IgnoreComments = true, IgnoreWhitespace = true, IgnoreProcessingInstructions = true
            };
            try
            {
                using (var ms = new MemoryStream(repx))
                using (XmlReader x = XmlReader.Create(ms, settings))
                {
                    return x.MoveToContent() == XmlNodeType.Element && x.LocalName == "XtraReportsLayoutSerializer";
                }
            }
            catch (XmlException)
            {
                return false;
            }
        }

        /// <summary>The path of a report in the given folders with the same content (line endings aside), or null.</summary>
        public static string TrustedCopyOf(byte[] repx, IEnumerable<string> folders)
        {
            string want = ContentHash(repx);
            lock (_known)
            {
                foreach (string folder in folders ?? Enumerable.Empty<string>())
                {
                    foreach (KeyValuePair<string, Known> f in KnownFiles(folder))
                    {
                        if (f.Value.Hash == want) return f.Key;
                    }
                }
            }
            return null;
        }

        /// <summary>
        /// The other reports in a folder that print this sub-report - their code loads it, a box links to it, or a box has its
        /// name (see SubReportLinks) - by file name; the report named in except is left out.
        /// </summary>
        public static List<string> ReportsUsing(string folder, string subFile, string except)
        {
            string box = Path.GetFileNameWithoutExtension(subFile ?? "");
            lock (_known)
            {
                return KnownFiles(folder)
                    .Where(f => !string.Equals(Path.GetFileName(f.Key), except, StringComparison.OrdinalIgnoreCase) &&
                                (f.Value.Subs.Contains(subFile, StringComparer.OrdinalIgnoreCase) || f.Value.Boxes.Contains(box, StringComparer.OrdinalIgnoreCase)))
                    .Select(f => Path.GetFileName(f.Key)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            }
        }

        // The report files of a folder, by path; a file is read again only when new or changed (each folder is ~100 MB).
        // Under _known.
        static List<KeyValuePair<string, Known>> KnownFiles(string folder)
        {
            var list = new List<KeyValuePair<string, Known>>();
            string[] paths;
            try { paths = Directory.GetFiles(folder, "*.repx"); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return list; }
            foreach (string path in paths)
            {
                var info = new FileInfo(path);
                Known k;
                if (!_known.TryGetValue(path, out k) || k.Length != info.Length || k.Written != info.LastWriteTimeUtc)
                {
                    try
                    {
                        byte[] bytes = File.ReadAllBytes(path);
                        k = new Known { Length = info.Length, Written = info.LastWriteTimeUtc, Hash = ContentHash(bytes) };
                        string text = FileText(bytes);
                        k.Subs.AddRange(LoadedFiles(text).Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase));
                        k.Boxes.AddRange(BoxNames(text));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { continue; }
                    _known[path] = k;
                }
                list.Add(new KeyValuePair<string, Known>(path, k));
            }
            return list;
        }

        // A report file: its content hash, the sub-report files it names and its sub-report boxes.
        sealed class Known
        {
            public long Length;
            public DateTime Written;
            public string Hash;
            public List<string> Subs = new List<string>();
            public List<string> Boxes = new List<string>();
        }
        static readonly Dictionary<string, Known> _known = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase);

        /// <summary>A sub-report a report prints: the box it prints in (null when the file is named without one) and its file.</summary>
        public sealed class SubReportLink
        {
            public string Box;
            public string File;
        }

        /// <summary>
        /// The sub-reports a report prints, as far as its own file says (4-Nov-2026): a file its code loads into a box -
        /// X.ReportSource = rpt.LoadSubReport("file.repx"), which the site's print code loads from the report folder; a
        /// box's own file link (ReportSourceUrl); or a box named like a report file there (PaySlip's box subPaySlipPymt
        /// prints subPaySlipPymt.repx - the program that prints it fills the box). Code that picks one of two files (If ...
        /// Else) gives both. exists: whether the report folder has a file of that name. File names only, never folders.
        /// </summary>
        public static List<SubReportLink> SubReportLinks(byte[] repx, XtraReport r, Func<string, bool> exists)
        {
            var links = new List<SubReportLink>();
            Action<string, string> add = (box, file) =>
            {
                if (file != null && !links.Any(l => string.Equals(l.Box, box, StringComparison.OrdinalIgnoreCase) && string.Equals(l.File, file, StringComparison.OrdinalIgnoreCase)))
                {
                    links.Add(new SubReportLink { Box = box, File = file });
                }
            };
            foreach (KeyValuePair<string, string> m in LoadedFiles(FileText(repx))) add(m.Key, m.Value);
            foreach (XRSubreport sr in AllNonBand(r).OfType<XRSubreport>())
            {
                string file = SubFileName(sr.ReportSourceUrl);
                if (file == null && !links.Any(l => string.Equals(l.Box, sr.Name, StringComparison.OrdinalIgnoreCase)) &&
                    !string.IsNullOrEmpty(sr.Name) && exists != null && exists(sr.Name + ".repx"))
                {
                    file = sr.Name + ".repx";
                }
                add(sr.Name, file);
            }
            return links;
        }

        // A report file as text: the code of an old code-style report is only there, and an XML layout escapes its script.
        static string FileText(byte[] repx)
        {
            return System.Net.WebUtility.HtmlDecode(Encoding.UTF8.GetString(repx ?? new byte[0]));
        }

        // The files a report's code loads, with the box each goes into (null when not said): rpt.LoadSubReport("file.repx")
        // and box.ReportSourceUrl = "file.repx" (an XML layout's ReportSourceUrl="file.repx"). The patterns start at the
        // call itself and the box is read from the few characters before it: a pattern that started with the box's name
        // took minutes over pictures kept inside report files (long runs of letters, 4-Nov-2026).
        static IEnumerable<KeyValuePair<string, string>> LoadedFiles(string text)
        {
            foreach (Match m in LoadSub.Matches(text))
            {
                string file = SubFileName(m.Groups[1].Value);
                if (file != null) yield return new KeyValuePair<string, string>(BoxBefore(text, m.Index, LoadSubBox), file);
            }
            foreach (Match m in SourceUrl.Matches(text))
            {
                string file = SubFileName(m.Groups[1].Value);
                if (file != null) yield return new KeyValuePair<string, string>(BoxBefore(text, m.Index, SourceUrlBox), file);
            }
        }
        static readonly Regex LoadSub = new Regex(@"LoadSubReport\s*\(\s*""([^""]+)""", RegexOptions.IgnoreCase);
        static readonly Regex SourceUrl = new Regex(@"ReportSourceUrl\s*=\s*""([^""]+)""", RegexOptions.IgnoreCase);
        static readonly Regex LoadSubBox = new Regex(@"\b(\w+)\s*\.\s*ReportSource\s*=\s*(?:\w+\s*\.\s*)?$", RegexOptions.IgnoreCase);
        static readonly Regex SourceUrlBox = new Regex(@"\b(\w+)\s*\.\s*$", RegexOptions.IgnoreCase);

        // The box named just before a call (within 120 characters), or null.
        static string BoxBefore(string text, int at, Regex box)
        {
            int from = Math.Max(0, at - 120);
            Match m = box.Match(text.Substring(from, at - from));
            return m.Success ? m.Groups[1].Value : null;
        }

        // The names of a report file's sub-report boxes: the code style declares them ("XRSubreport name;"), an XML layout
        // lists them as items of that type.
        static IEnumerable<string> BoxNames(string text)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (text.IndexOf("XRSubreport", StringComparison.Ordinal) < 0) return names;
            if (text.IndexOf("XtraReportsLayoutSerializer", StringComparison.Ordinal) < 0)
            {
                foreach (Match m in Regex.Matches(text, @"\bXRSubreport\s+(\w+)\s*;")) names.Add(m.Groups[1].Value);
                return names;
            }
            foreach (Match m in Regex.Matches(text, @"<Item\d+\s[^>]*\bControlType=""[^""]*XRSubreport\b[^""]*""[^>]*>"))
            {
                Match n = Regex.Match(m.Value, @"\sName=""([^""]+)""");
                if (n.Success) names.Add(n.Groups[1].Value);
            }
            return names;
        }

        // A sub-report's file name as the code gives it, without any folder: "x.repx" (the ending added when left out), or
        // null for anything else (an ActiveReports .rpx, a name that isn't a file name).
        static string SubFileName(string given)
        {
            string n = (given ?? "").Trim().Replace('/', '\\');
            if (n.Length == 0) return null;
            try { n = Path.GetFileName(n); } catch (ArgumentException) { return null; }
            if (n.Length == 0 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            string ext = Path.GetExtension(n);
            if (string.IsNullOrEmpty(ext)) return n + ".repx";
            return string.Equals(ext, ".repx", StringComparison.OrdinalIgnoreCase) ? n : null;
        }

        // SHA-256 without a byte-order mark and with \r\n read as \n, so a copy that went through email or git still matches.
        internal static string ContentHash(byte[] bytes)
        {
            int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            var ms = new MemoryStream(bytes.Length);
            for (int i = start; i < bytes.Length; i++)
            {
                if (bytes[i] == (byte)'\r' && i + 1 < bytes.Length && bytes[i + 1] == (byte)'\n') continue;
                ms.WriteByte(bytes[i]);
            }
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(ms.GetBuffer(), 0, (int)ms.Length)).Replace("-", "");
            }
        }

        // Opens without the check above: only for bytes that passed it, or that this class wrote (always XML).
        /// <summary>A report file read from one of the site's report folders and checked against the copy expected there
        /// (ReportLooks' examples): the site already runs it, so it opens without searching the folders again.</summary>
        internal static XtraReport LoadSiteCopy(byte[] repx)
        {
            return Load(repx);
        }

        static XtraReport Load(byte[] repx)
        {
            string dir = Path.Combine(Path.GetTempPath(), "aipal-report-design");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, Guid.NewGuid().ToString("N") + ".repx");
            File.WriteAllBytes(path, repx);
            try
            {
                return XtraReport.FromFile(path, true);
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
        }

        /// <summary>The report as a .repx (XML) - margins rounded first: 22.2 turns 28 into 28.125 and 21.1 can't read it.</summary>
        public static byte[] Save(XtraReport r)
        {
            RoundMargins(r);
            using (var ms = new MemoryStream())
            {
                r.SaveLayoutToXml(ms);
                return WithOldFontNames(ms.ToArray());
            }
        }

        // DevExpress 22.2 writes a chart's fonts as DXFont="..."; the site prints with DevExpress 21.1 (MecWiseServices and the
        // report job engine), which reads only Font="..." - without it a chart printed on the site falls back to its default
        // fonts: big titles, plain labels (round 3 of the charts, 20-Nov-2026, checked with the site's own print code). So an item
        // with a DXFont and no Font gets the same font under the old name too; 22.2 reads the two as one. Nothing else has DXFont.
        static readonly Regex StartTag = new Regex(@"<[\w.:]+(?:\s+[\w.:-]+=""[^""]*"")*\s*/?>", RegexOptions.Compiled);

        static byte[] WithOldFontNames(byte[] layout)
        {
            bool bom = layout.Length >= 3 && layout[0] == 0xEF && layout[1] == 0xBB && layout[2] == 0xBF;
            string s = Encoding.UTF8.GetString(layout, bom ? 3 : 0, layout.Length - (bom ? 3 : 0));
            if (s.IndexOf(" DXFont=\"", StringComparison.Ordinal) < 0) return layout;
            string t = StartTag.Replace(s, m =>
            {
                string tag = m.Value;
                Match dx = Regex.Match(tag, @"\sDXFont=""([^""]*)""");
                if (!dx.Success || Regex.IsMatch(tag, @"\sFont=""")) return tag;
                int end = dx.Index + dx.Length;
                return tag.Substring(0, end) + " Font=\"" + dx.Groups[1].Value + "\"" + tag.Substring(end);
            });
            byte[] body = Encoding.UTF8.GetBytes(t);
            if (!bom) return body;
            var all = new byte[body.Length + 3];
            all[0] = 0xEF; all[1] = 0xBB; all[2] = 0xBF;
            Buffer.BlockCopy(body, 0, all, 3, body.Length);
            return all;
        }

        // ------------------------------------------------------------------------------------------------ what the AI sees

        /// <summary>
        /// The report as a list the AI can read: page width, bands, and every item with its id (the control's name), kind,
        /// position, size, font, colours, alignment, borders, its design text, and - for items a script fills in - the
        /// script's expression, so the AI can tell the title from the company name.
        /// </summary>
        public static JObject Outline(XtraReport r, ReportStyle style)
        {
            Dictionary<string, string> scripted = ScriptTexts(r.ScriptsSource);
            var bands = new JArray();
            foreach (Band b in AllBands(r))
            {
                var items = new JArray();
                foreach (XRControl c in BandControls(b))
                {
                    if (IsDeco(c)) continue;
                    RectangleF ab = AbsBounds(c);
                    string rhs;
                    scripted.TryGetValue(c.Name ?? "", out rhs);
                    var item = new JObject
                    {
                        ["id"] = c.Name ?? "",
                        ["kind"] = KindOf(c),
                        ["x"] = Math.Round(ab.X, 1),
                        ["y"] = Math.Round(ab.Y, 1),
                        ["w"] = Math.Round(ab.Width, 1),
                        ["h"] = Math.Round(ab.Height, 1)
                    };
                    if (c is XRLabel)
                    {
                        item["text"] = Short(c.Text, 50);
                        if (!string.IsNullOrEmpty(rhs)) item["filledBy"] = Short(rhs, 90);
                        item["data"] = !string.IsNullOrEmpty(rhs) || LooksLikeData(c);
                        string running = SummaryRunningOf((XRLabel)c);
                        if (running != "None") item["total"] = running;     // Report = a grand total (summaryBoxes)
                        item["font"] = FontText(c);
                        item["align"] = c.TextAlignment.ToString();
                    }
                    if (!IsNone(c.ForeColor)) item["colour"] = Hex(c.ForeColor);
                    if (!IsNone(c.BackColor)) item["background"] = Hex(c.BackColor);
                    // the lines as printed - an item can take them from its table or row without saying so itself
                    // (17-Nov-2026: COMP_GOAL_STAFF_CGK's value boxes read "no border" and printed in thick black boxes)
                    BorderSide drawn = DrawnBorders(c);
                    if (drawn != BorderSide.None)
                    {
                        item["borders"] = drawn.ToString();
                        string from = BordersFrom(c);
                        if (from != null) item["bordersFrom"] = from;
                        Color bc = DrawnBorderColour(c);
                        if (!IsNone(bc)) item["borderColour"] = Hex(bc);
                        float bw = DrawnBorderWidth(c);
                        if (bw > 0 && Math.Abs(bw - 1) > 0.01f) item["borderWidth"] = Math.Round(bw, 2);
                    }
                    var sr = c as XRSubreport;
                    if (sr != null && !string.IsNullOrEmpty(sr.ReportSourceUrl)) item["subReport"] = sr.ReportSourceUrl;
                    items.Add(item);
                }
                bands.Add(new JObject
                {
                    ["name"] = b.Name,
                    ["type"] = b.GetType().Name.Replace("Band", ""),
                    ["height"] = Math.Round(b.HeightF, 1),
                    ["items"] = items
                });
            }
            return new JObject
            {
                ["report"] = r.Name,
                ["units"] = r.ReportUnit == ReportUnit.HundredthsOfAnInch ? "1/100 inch" : r.ReportUnit.ToString(),
                ["usableWidth"] = Math.Round(UsableWidth(r), 1),
                ["landscape"] = r.Landscape,
                ["headerHasPicture"] = HasHeaderPicture(r),
                ["logoInSettings"] = style?.Logo != null,
                ["subReports"] = new JArray(SubReports(r).ToArray()),
                ["bands"] = bands
            };
        }

        static string KindOf(XRControl c)
        {
            if (c is XRTableCell) return "cell";
            if (c is XRLabel) return "label";
            if (c is XRLine) return "line";
            if (c is XRPictureBox) return "picture";
            if (c is XRShape) return "shape";
            if (c is XRSubreport) return "subreport";
            if (c is XRPageInfo) return "pageinfo";
            if (c is XRRichText) return "richtext";
            if (c is XRTable) return "table";
            if (c is XRTableRow) return "row";
            if (c is XRPanel) return "panel";
            return c.GetType().Name.Replace("XR", "").ToLowerInvariant();
        }

        // ------------------------------------------------------------------------------------------------ the lines as printed

        // An item's lines as the report library draws them (17-Nov-2026): its own borders, or - not set on the item itself - the
        // ones it takes from its table, row or style. The item's Borders property says "None" for both a box whose lines were
        // cleared and one that never had its own (which prints its table's lines): COMP_GOAL_STAFF_CGK's value boxes read
        // "no border" to the AI and printed in thick black boxes. The library's own calls tell them apart.
        static readonly Dictionary<Type, MethodInfo[]> _borderCalls = new Dictionary<Type, MethodInfo[]>();

        // GetEffectiveBorders, ShouldSerializeBorders, GetEffectiveBorderColor, GetEffectiveBorderWidth - the most derived ones
        // (a table cell has its own), null when the library has none
        static MethodInfo[] BorderCalls(Type t)
        {
            lock (_borderCalls)
            {
                MethodInfo[] calls;
                if (_borderCalls.TryGetValue(t, out calls)) return calls;
                Func<string, MethodInfo> find = name => t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(m => m.Name == name && m.GetParameters().Length == 0)
                    .OrderByDescending(m => Depth(m.DeclaringType)).FirstOrDefault();
                calls = new[] { find("GetEffectiveBorders"), find("ShouldSerializeBorders"), find("GetEffectiveBorderColor"), find("GetEffectiveBorderWidth") };
                _borderCalls[t] = calls;
                return calls;
            }
        }

        static int Depth(Type t)
        {
            int d = 0;
            for (Type x = t; x != null; x = x.BaseType) d++;
            return d;
        }

        static object BorderCall(XRControl c, int which)
        {
            try
            {
                MethodInfo m = BorderCalls(c.GetType())[which];
                return m?.Invoke(c, null);
            }
            catch
            {
                return null;
            }
        }

        /// <summary>The sides an item's lines are drawn on, as printed (its own, or taken from its table, row or style).</summary>
        static BorderSide DrawnBorders(XRControl c)
        {
            object v = BorderCall(c, 0);
            return v is BorderSide ? (BorderSide)v : c.Borders;
        }

        // Are the item's borders set on the item itself (else they come from its table, row or style)?
        static bool OwnBorders(XRControl c)
        {
            object v = BorderCall(c, 1);
            return !(v is bool) || (bool)v;
        }

        static Color DrawnBorderColour(XRControl c)
        {
            object v = BorderCall(c, 2);
            return v is Color ? (Color)v : c.BorderColor;
        }

        static float DrawnBorderWidth(XRControl c)
        {
            object v = BorderCall(c, 3);
            return v is float ? (float)v : c.BorderWidth;
        }

        // Where an item's printed lines come from when they aren't its own: "its table table1", "its row tableRow5", "the style
        // X"; null when they are its own (or there are none).
        static string BordersFrom(XRControl c)
        {
            if (OwnBorders(c) || DrawnBorders(c) == BorderSide.None) return null;
            for (XRControl p = c.Parent; p != null && !(p is Band); p = p.Parent)
            {
                if (OwnBorders(p) && p.Borders != BorderSide.None)
                {
                    return (p is XRTable ? "its table " : p is XRTableRow ? "its row " : p is XRPanel ? "its panel " : "") + p.Name;
                }
            }
            if (!string.IsNullOrEmpty(c.StyleName)) return "the style " + c.StyleName;
            return "its table";
        }

        /// <summary>
        /// Plain findings for the self-check (17-Nov-2026): a table where the change list changed or cleared the lines of some
        /// cells while others still print the original's lines, taken from the table and untouched - COMP_GOAL_STAFF_CGK's
        /// details block: the labels' lines cleared by their bar, the values still in the table's thick black boxes, half the
        /// block boxed. Cells given lines of their own (light boxes round the values, on purpose) are not "left behind".
        /// Never throws.
        /// </summary>
        public static List<string> LinesLeftBehind(byte[] repx, byte[] original, IEnumerable<string> trustedFolders)
        {
            var found = new List<string>();
            try
            {
                XtraReport was = Open(original, trustedFolders), now = Open(repx, trustedFolders);
                Func<XRControl, string> look = c => DrawnBorders(c) + "|" + Hex(DrawnBorderColour(c)) + "|" + Math.Round(DrawnBorderWidth(c), 2);
                var before = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (XRTableCell c in AllNonBand(was).OfType<XRTableCell>().Where(c => !string.IsNullOrEmpty(c.Name)))
                    before[c.Name] = look(c);
                foreach (XRTable t in AllNonBand(now).OfType<XRTable>().Where(t => t.Visible))
                {
                    List<XRTableCell> cells = t.Rows.Cast<XRTableRow>().SelectMany(r => r.Cells.Cast<XRTableCell>())
                                               .Where(c => c.Visible && !string.IsNullOrEmpty(c.Name) && !SpannedOver(c) && before.ContainsKey(c.Name)).ToList();
                    List<XRTableCell> changed = cells.Where(c => look(c) != before[c.Name]).ToList();
                    List<XRTableCell> left = cells.Where(c => !OwnBorders(c) && DrawnBorders(c) != BorderSide.None && look(c) == before[c.Name]).ToList();
                    if (changed.Count == 0 || left.Count == 0) continue;
                    XRTableCell first = left[0];
                    found.Add(t.Name + ": the lines of " + string.Join(", ", changed.Take(6).Select(c => c.Name)) + (changed.Count > 6 ? "..." : "") +
                              " were changed, but " + string.Join(", ", left.Take(6).Select(c => c.Name)) + (left.Count > 6 ? "..." : "") +
                              " still print the original's lines (" + Hex(DrawnBorderColour(first)) + ", " + Math.Round(DrawnBorderWidth(first), 1) +
                              " wide, drawn by " + (BordersFrom(first) ?? "its table") + ") - half of it boxed: give them the same treatment as the others " +
                              "(style op with borders on those cells, which overrides the table, or borders on the table), or a deliberate look of their " +
                              "own (e.g. thin light lines)");
                    if (found.Count >= 4) break;
                }
            }
            catch
            {
                // no finding rather than a wrong one
            }
            return found;
        }

        /// <summary>
        /// A report's title as a reader sees it first (17-Nov-2026: a sub-report named in the line under its main report's
        /// picture - "Company Objectives"): the top-most text of the first band that prints any, as the picture shows it (a
        /// title the report's script fills in gets its words from the script, as in the preview) - words, not a value bound to
        /// data, and not a column title in a table when there is a title above it. Null when there is none. Never throws.
        /// </summary>
        public static string FirstTitle(byte[] repx, IEnumerable<string> trustedFolders)
        {
            try
            {
                XtraReport r = Open(repx, trustedFolders);
                var words = new HashSet<XRControl>(AllNonBand(r).Where(c => c is XRLabel && !(c is XRRichText) && c.Visible && !IsDeco(c) &&
                                                                             c.DataBindings.Count == 0 && c.ExpressionBindings.Count == 0 &&
                                                                             SummaryRunningOf((XRLabel)c) == "None"));
                PrepareForPreview(r);
                Func<Band, int> order = b => b is ReportHeaderBand ? 0 : b is PageHeaderBand ? 1 : b is GroupHeaderBand ? 2 : b is DetailBand ? 3 : 9;
                // words a reader sees - not a placeholder: the item's own name ("deptLbl"), a field name ("nCurr_Pd_Amt"), "label3"
                Func<XRControl, bool> titled = c =>
                {
                    string t = CleanText(c.Text);
                    return words.Contains(c) && Regex.Matches(t, @"\p{L}").Count >= 4 && !string.Equals(t, c.Name, StringComparison.OrdinalIgnoreCase) &&
                           !Regex.IsMatch(t, @"^(txt|lbl|xrLabel|xrTableCell)\w*$|^(label|cell)\d+$", RegexOptions.IgnoreCase) &&
                           !Regex.IsMatch(t, @"^\[?[A-Za-z0-9]+(_[A-Za-z0-9]+)+\]?$") && !Regex.IsMatch(t, @"^[a-z]+[A-Z]\w*$");
                };
                foreach (Band b in AllBands(r).Where(b => order(b) < 9).OrderBy(order))
                {
                    XRControl first = BandControls(b).Where(titled)
                        .OrderBy(c => c is XRTableCell ? 1 : 0).ThenBy(c => AbsBounds(c).Top).ThenBy(c => AbsBounds(c).Left).FirstOrDefault();
                    if (first != null) return Short(CleanText(first.Text), 40);
                }
            }
            catch
            {
                // no title rather than a wrong one
            }
            return null;
        }

        /// <summary>The other .repx files the report pulls in while printing (its script's LoadSubReport calls, and fixed sources).</summary>
        public static List<string> SubReports(XtraReport r)
        {
            var names = new List<string>();
            foreach (Match m in Regex.Matches(r.ScriptsSource ?? "", @"LoadSubReport\s*\(\s*""([^""]+)""", RegexOptions.IgnoreCase))
            {
                names.Add(m.Groups[1].Value);
            }
            foreach (XRSubreport sr in AllNonBand(r).OfType<XRSubreport>())
            {
                if (!string.IsNullOrWhiteSpace(sr.ReportSourceUrl)) names.Add(Path.GetFileName(sr.ReportSourceUrl));
            }
            return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>A picture in the report or page header (a client's own logo): it is kept and no logo is added.</summary>
        public static bool HasHeaderPicture(XtraReport r)
        {
            return AllBands(r).Where(b => b is ReportHeaderBand || b is PageHeaderBand)
                              .SelectMany(b => BandControls(b)).OfType<XRPictureBox>().Any(p => !IsDeco(p));
        }

        // ------------------------------------------------------------------------------------------------ the AI's operations

        /// <summary>The strict JSON schema the AI answers in: a plain-words summary, a refusal (or null), and the operations.</summary>
        public static JObject OperationsSchema()
        {
            JObject str = new JObject { ["type"] = new JArray("string", "null") };
            JObject num = new JObject { ["type"] = new JArray("number", "null") };
            JObject boo = new JObject { ["type"] = new JArray("boolean", "null") };
            // a pill's colour rule: an exact value, or number limits (at least / below), and the colour by name
            var rule = new JObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JObject
                {
                    ["value"] = str.DeepClone(), ["atLeast"] = num.DeepClone(), ["below"] = num.DeepClone(),
                    ["colour"] = new JObject { ["type"] = "string", ["enum"] = new JArray(PillColourNames.Cast<object>().ToArray()) }
                },
                ["required"] = new JArray("value", "atLeast", "below", "colour")
            };
            var op = new JObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JObject
                {
                    ["op"] = new JObject { ["type"] = "string", ["enum"] = new JArray(OperationNames) },
                    ["ids"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" } },
                    ["band"] = str.DeepClone(), ["font"] = str.DeepClone(),
                    ["x"] = num.DeepClone(), ["y"] = num.DeepClone(), ["w"] = num.DeepClone(), ["h"] = num.DeepClone(),
                    ["size"] = num.DeepClone(), ["bold"] = boo.DeepClone(), ["italic"] = boo.DeepClone(),
                    ["colour"] = str.DeepClone(), ["background"] = str.DeepClone(),
                    ["align"] = new JObject { ["type"] = new JArray("string", "null"), ["enum"] = new JArray("left", "center", "right", null) },
                    ["valign"] = new JObject { ["type"] = new JArray("string", "null"), ["enum"] = new JArray("top", "middle", "bottom", null) },
                    ["borders"] = new JObject { ["type"] = new JArray("string", "null"), ["enum"] = new JArray("none", "bottom", "all", null) },
                    ["borderColour"] = str.DeepClone(),
                    ["thickness"] = num.DeepClone(),
                    // summaryBoxes: a caption per box; pills: the colour rules, and the colour when none matches
                    ["labels"] = new JObject { ["type"] = new JArray("array", "null"), ["items"] = new JObject { ["type"] = "string" } },
                    ["rules"] = new JObject { ["type"] = new JArray("array", "null"), ["items"] = rule },
                    ["otherwise"] = new JObject { ["type"] = new JArray("string", "null"), ["enum"] = new JArray(PillColourNames.Cast<object>().Concat(new object[] { null }).ToArray()) }
                }
            };
            op["required"] = new JArray(((JObject)op["properties"]).Properties().Select(p => p.Name).ToArray());
            return new JObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JObject
                {
                    ["summary"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" } },
                    ["refusal"] = str.DeepClone(),
                    ["ops"] = new JObject { ["type"] = "array", ["items"] = op },
                    // the whole report's new main colour, when the request changes it ("use green"): the charts in the main
                    // colour follow it (round 2 of the charts, 20-Nov-2026); else null
                    ["mainColour"] = str.DeepClone(),
                    // whether the request asks to change the look of the list's table, or of the whole report (3-Dec-2026): the
                    // table's look the user set on the picture gives way only then (the AI rewrites the whole change list for any
                    // request, and its table operations shift a little even when nobody asked)
                    ["tableChanged"] = new JObject { ["type"] = "boolean" }
                },
                ["required"] = new JArray("summary", "refusal", "ops", "mainColour", "tableChanged")
            };
        }

        static readonly string[] OperationNames =
            { "font", "style", "move", "resize", "alignTops", "alignLefts", "bandHeight", "bar", "line", "logo", "rowLines", "rowStripes", "recolourLines", "totalBand",
              "summaryBoxes", "pills", UserStyleOp };

        /// <summary>The operation the user's own changes on the picture become (6-Nov-2026, "Edit or ask on the picture"): like
        /// style, but applied after the bars, bands and row lines - they set the text colour and the borders of what they cover
        /// themselves, and would undo what the user picked.</summary>
        public const string UserStyleOp = "userStyle";

        /// <summary>The program's own mark on a change list (16-Nov-2026): the versions made from then on keep a gap between the
        /// texts of table columns side by side (RoomBetweenColumns). The program adds it to each new change list and leaves it
        /// out of what the AI is shown; the versions made before keep their look.</summary>
        public const string ColumnGapsOp = "columnGaps";

        /// <summary>A change list with the program's column-gap mark at its end (once).</summary>
        public static JArray WithColumnGaps(JArray ops)
        {
            var list = new JArray(WithoutColumnGaps(ops));
            list.Add(new JObject { ["op"] = ColumnGapsOp });
            return list;
        }

        /// <summary>The start of the warning when a change list's charts could not be drawn (ApplyOutcome.Warnings).</summary>
        public const string ChartsWarning = "the charts could not be drawn: ";

        /// <summary>A change list without the program's column-gap mark - as the AI is shown it, and as two lists are compared.</summary>
        public static JArray WithoutColumnGaps(JArray ops)
        {
            return new JArray((ops ?? new JArray()).Where(o => !(o is JObject) || (string)o["op"] != ColumnGapsOp).Select(o => o.DeepClone()));
        }

        // Operations that draw on top of the layout: run after every move and resize (see ApplyOps). summaryBoxes runs last
        // of all, after the logo.
        static bool IsDecoration(string kind)
        {
            return kind == "bar" || kind == "totalBand" || kind == "line" || kind == "rowLines" || kind == "rowStripes" || kind == "recolourLines" || kind == "pills";
        }

        /// <summary>
        /// Applies the AI's operations to a freshly opened ORIGINAL report. Unknown ids are skipped, numbers are kept inside
        /// the page, a move that makes two items overlap is put back, and "logo" runs last (it moves the top band's items
        /// down, so every other operation works in the outline's coordinates).
        /// Order, whatever order the list has: the layout (font, style, moves, resizes, band heights), then the put-back of
        /// overlapping moves, then the decoration (bars, bands, lines, row lines/stripes, line colours), then the logo - so a
        /// bar is fitted to its items where they finally stand. Drawn first, a bar stayed put while a later move took the
        /// column titles above it: white text on white (2-Nov-2026, with a design template). Each operation keeps its place
        /// in the list as n, so the decoration's names don't change.
        /// </summary>
        public static ApplyOutcome ApplyOps(XtraReport r, JArray ops, ReportStyle style)
        {
            var outcome = new ApplyOutcome();
            // lines a column bar took over and lines taken out of sight: recolourLines leaves them alone; and the boxes this
            // restyle drew (FillBox: an older box at the same place is the one that goes)
            var absorbed = new HashSet<XRControl>();
            float inch = r.Dpi;
            float width = Math.Max(UsableWidth(r), AllNonBand(r).Select(c => AbsBounds(c).Right).DefaultIfEmpty(0).Max());
            Dictionary<string, XRControl> byId = AllNonBand(r).Where(c => !string.IsNullOrEmpty(c.Name))
                                                              .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                                                              .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            Dictionary<XRControl, RectangleF> before = AllNonBand(r).ToDictionary(c => c, c => AbsBounds(c));
            // Bars across the page, row lines and stripes span the report's content: a sub-report's page is often far wider
            // than the box it prints in (RPA_PAYR_COMMIT_SUB: 8 inches, 3.6 of them used), and its row lines ran out of its
            // box and across the next one (5-Nov-2026).
            float contentRight = AllNonBand(r).Where(c => !IsDeco(c) && c.Visible).Select(c => AbsBounds(c).Right).DefaultIfEmpty(width).Max();
            float paint = contentRight < 0.9f * width ? contentRight : width;
            // what the change list names itself: an outline it moves or resizes is left to it (FollowFrames); the table cells it
            // resizes itself (PutBackSqueezedCells)
            var named = new HashSet<XRControl>((ops ?? new JArray()).OfType<JObject>()
                .SelectMany(o => (o["ids"] as JArray ?? new JArray()).Select(t => (string)t))
                .Where(id => !string.IsNullOrEmpty(id) && byId.ContainsKey(id)).Select(id => byId[id]));
            var resized = new HashSet<XRControl>((ops ?? new JArray()).OfType<JObject>().Where(o => (string)o["op"] == "resize")
                .SelectMany(o => (o["ids"] as JArray ?? new JArray()).Select(t => (string)t))
                .Where(id => !string.IsNullOrEmpty(id) && byId.ContainsKey(id)).Select(id => byId[id]));
            // the original's alignments and borders (AlignStacks, SpaceNeighbours), and the list rows it kept apart with
            // boxes or lines (KeepRowsApart)
            Dictionary<XRControl, TextAlignment> alignBefore = AllNonBand(r).Where(c => c is XRLabel).ToDictionary(c => c, c => c.TextAlignment);
            Dictionary<XRControl, BorderSide> bordersBefore = AllNonBand(r).ToDictionary(c => c, c => c.Borders);
            List<DetailBand> boxedRows = AllBands(r).OfType<DetailBand>().Where(db => IsListRow(r, db) && RowsApart(r, db)).ToList();
            bool wantLogo = false;
            int n = 0;
            JObject boxesOp = null;                 // summaryBoxes: after the logo (it takes the top band)
            List<XRControl> boxesItems = null;
            int boxesN = 0;
            // the user's changes on the picture: after everything that colours or frames items (see UserStyleOp)
            var userStyles = new List<KeyValuePair<List<XRControl>, JObject>>();
            // the widths asked for table cells, applied together per row (BalanceTableWidths)
            var cellWidths = new Dictionary<XRTableCell, float>();
            bool columnGaps = (ops ?? new JArray()).OfType<JObject>().Any(o => (string)o["op"] == ColumnGapsOp);
            // the table's look the user set on the picture (3-Dec-2026): its list found now, before anything moves or hides
            JObject tableOp = TableStyleOpIn(ops);
            TableItems tableItems = null;
            if (tableOp != null)
            {
                try
                {
                    tableItems = TableItemsOf(r);
                }
                catch
                {
                    tableItems = null;
                }
                if (tableItems == null) outcome.Warnings.Add("the table's look could not be changed: no list with column titles was found");
            }

            var numbered = (ops ?? new JArray()).OfType<JObject>().Select((o, i) => new KeyValuePair<int, JObject>(i + 1, o)).ToList();
            var layoutFirst = numbered.Where(kv => !IsDecoration((string)kv.Value["op"] ?? ""))
                                      .Concat(new[] { new KeyValuePair<int, JObject>(0, null) })          // 0 = put back overlapping moves here
                                      .Concat(numbered.Where(kv => IsDecoration((string)kv.Value["op"] ?? "")));
            foreach (KeyValuePair<int, JObject> step in layoutFirst)
            {
                if (step.Value == null)
                {
                    BalanceTableWidths(r, cellWidths, outcome);
                    PutBackOverlaps(r, before, outcome);
                    PutBackSqueezedCells(r, before, resized, outcome);
                    FollowFrames(r, before, named, width);
                    AlignStacks(r, alignBefore, outcome);
                    SpaceNeighbours(r, before, alignBefore, bordersBefore, outcome);
                    if (columnGaps) RoomBetweenColumns(r);
                    // the list's columns as the user left them on the picture (30-Nov-2026): after every width the change list
                    // asks for, before the bars, pills and row lines are drawn over them
                    JObject columnsOp = ColumnsOpIn(ops);
                    if (columnsOp != null)
                    {
                        try
                        {
                            ApplyColumns(r, columnsOp, outcome);
                        }
                        catch (Exception ex)
                        {
                            outcome.Warnings.Add("the list's columns could not be changed: " + ex.Message);
                        }
                    }
                    continue;
                }
                JObject op = step.Value;
                n = step.Key;
                string kind = (string)op["op"] ?? "";
                List<XRControl> items = ((op["ids"] as JArray) ?? new JArray()).Select(t => (string)t)
                    .Where(id => !string.IsNullOrEmpty(id))
                    .Select(id => { XRControl c; return byId.TryGetValue(id, out c) ? c : null; })
                    .Where(c => c != null).ToList();
                try
                {
                    switch (kind)
                    {
                        case "font":
                        {
                            string family = (string)op["font"] ?? style?.Font;
                            if (string.IsNullOrWhiteSpace(family)) break;
                            foreach (XRControl c in AllNonBand(r).ToList())
                            {
                                if (c is XRRichText || c is XRSubreport || IsDeco(c)) continue;
                                string from = FontFamily(c);
                                float k = Math.Min(1f, Math.Max(0.8f, CharWidth(from) / CharWidth(family)));   // never larger, at most 20% smaller
                                SetFont(c, family, Quarter(FontSize(c) * k), null, null);
                            }
                            break;
                        }
                        case "style":
                            foreach (XRControl c in items) Style(c, op);
                            break;
                        // A table cell's place follows the widths of the cells before it: it is never moved; its new width
                        // is applied with the rest of its row's (BalanceTableWidths).
                        case "move":
                            foreach (XRControl c in items.Where(c => !(c is XRTableCell))) MoveTo(c, Num(op["x"]), Num(op["y"]), width);
                            break;
                        case "resize":
                            foreach (XRControl c in items)
                            {
                                // A line asked to be nothing wide or high is taken out of sight: drawn in no colour, at its size,
                                // and no line colour brings it back (23-Nov-2026: the agent took the line over RPA-LV-EMPE-TRNS's
                                // "Total Applied" away this way, and the size floor in Resize left a short stub there, painted
                                // dark by recolourLines). It stays in the report: an item is never removed.
                                if (c is XRLine && ((Num(op["w"]) ?? 1) <= 0 || (Num(op["h"]) ?? 1) <= 0))
                                {
                                    c.ForeColor = Color.Transparent;
                                    absorbed.Add(c);
                                    continue;
                                }
                                var cell = c as XRTableCell;
                                if (cell != null && Num(op["w"]).HasValue)
                                {
                                    cellWidths[cell] = Num(op["w"]).Value;
                                    if (Num(op["h"]).HasValue) Resize(c, null, Num(op["h"]), width);
                                }
                                else Resize(c, Num(op["w"]), Num(op["h"]), width);
                            }
                            break;
                        case "alignTops":
                        {
                            float? y = Num(op["y"]) ?? (items.Count > 0 ? items.Min(c => AbsBounds(c).Top) : (float?)null);
                            foreach (XRControl c in items.Where(c => !(c is XRTableCell))) MoveTo(c, null, y, width);
                            break;
                        }
                        case "alignLefts":
                        {
                            float? x = Num(op["x"]) ?? (items.Count > 0 ? items.Min(c => AbsBounds(c).Left) : (float?)null);
                            foreach (XRControl c in items.Where(c => !(c is XRTableCell))) MoveTo(c, x, null, width);
                            break;
                        }
                        case "bandHeight":
                        {
                            Band b = AllBands(r).FirstOrDefault(x => string.Equals(x.Name, (string)op["band"], StringComparison.OrdinalIgnoreCase));
                            float? h = Num(op["h"]);
                            if (b != null && h.HasValue)
                            {
                                float lowest = BandControls(b).Select(c => AbsBounds(c).Bottom).DefaultIfEmpty(0).Max();
                                b.HeightF = Math.Max(lowest, Math.Min(h.Value, 20 * inch));
                            }
                            break;
                        }
                        case "bar":
                        case "totalBand":
                            Block(r, items, op, kind == "bar" ? "aiDeco_Bar" : "aiDeco_TotalBand", n, paint, kind == "bar" ? "#2E3A4F" : "#E7EEFA", absorbed);
                            break;
                        case "line":
                        {
                            Band b = AllBands(r).FirstOrDefault(bd => string.Equals(bd.Name, (string)op["band"], StringComparison.OrdinalIgnoreCase))
                                     ?? items.Select(c => c.Band).FirstOrDefault(bd => bd != null);
                            if (b == null) break;
                            float y = Num(op["y"]) ?? (items.Count > 0 ? items.Max(c => AbsBounds(c).Bottom) + 0.02f * inch : 0);
                            float x = Math.Max(0, Num(op["x"]) ?? 0);
                            float w = Math.Min(width - x, Num(op["w"]) ?? paint - x);
                            if (y + 0.03f * inch > b.HeightF) b.HeightF = y + 0.03f * inch;
                            var line = NewLine("aiDeco_Line" + n, Colour(op["colour"]) ?? Colour(style?.MainColour) ?? Color.Black,
                                               (int)Math.Max(1, Math.Min(4, Num(op["thickness"]) ?? 1)));
                            b.Controls.Add(line);
                            line.SizeF = new SizeF(Math.Max(1, w), 0.03f * inch);     // size first: see Rows
                            line.LocationF = new PointF(x, Math.Max(0, y));
                            break;
                        }
                        case "logo":
                            wantLogo = true;
                            break;
                        case "rowLines":
                        case "rowStripes":
                            Rows(r, kind == "rowStripes", Colour(op["colour"]) ?? Colour(op["background"]), paint, n);
                            break;
                        case "recolourLines":
                        {
                            Color? colour = Colour(op["colour"]);
                            if (!colour.HasValue) break;
                            foreach (XRLine l in AllNonBand(r).OfType<XRLine>().Where(l => !IsDeco(l) && !absorbed.Contains(l))) l.ForeColor = colour.Value;
                            break;
                        }
                        case "summaryBoxes":
                            boxesOp = op;
                            boxesItems = items;
                            boxesN = n;
                            break;
                        case "pills":
                            Pills(r, items, op, n, outcome);
                            break;
                        case UserStyleOp:
                            userStyles.Add(new KeyValuePair<List<XRControl>, JObject>(items, op));
                            break;
                    }
                }
                catch (Exception ex)
                {
                    outcome.Warnings.Add("one change (" + kind + ") could not be applied: " + ex.Message);
                }
            }
            KeepRowsApart(r, boxedRows, paint, outcome);
            if (columnGaps) RoomAboveAndBelow(r);
            // The charts of a report made from data (round 2 of the charts, 20-Nov-2026): the program's own operation, never
            // the AI's - after the layout and the decoration, so they move what they push down where it finally stands, and
            // before the user's changes on the picture, which may restyle the Charts caption.
            JObject chartsOp = (ops ?? new JArray()).OfType<JObject>().LastOrDefault(o => (string)o["op"] == DataReportBuilder.ChartsOpName);
            if (chartsOp != null && !IsBound(chartsOp))
            {
                try
                {
                    string problem = DataReportBuilder.SetCharts(r, chartsOp, style);
                    if (problem != null) outcome.Warnings.Add(ChartsWarning + problem);
                }
                catch (Exception ex)
                {
                    outcome.Warnings.Add(ChartsWarning + ex.Message);
                }
            }
            foreach (KeyValuePair<List<XRControl>, JObject> us in userStyles)
            {
                try
                {
                    foreach (XRControl c in us.Key) Style(c, us.Value);
                }
                catch (Exception ex)
                {
                    outcome.Warnings.Add("one of your changes on the picture could not be applied: " + ex.Message);
                }
            }
            // the table's look from the picture's Table tab: last of what colours or frames items, so it wins on the list
            if (tableOp != null && tableItems != null)
            {
                try
                {
                    ApplyTableStyle(r, tableOp, tableItems, style, absorbed);
                }
                catch (Exception ex)
                {
                    outcome.Warnings.Add("the table's look could not be changed: " + ex.Message);
                }
            }

            if (wantLogo)
            {
                if (HasHeaderPicture(r)) outcome.LogoKept = true;
                else if (style?.Logo != null) outcome.LogoAdded = AddLogo(r, style, width);
            }
            if (boxesOp != null)
            {
                try
                {
                    SummaryBoxes(r, boxesItems, boxesOp, style, boxesN, outcome);
                }
                catch (Exception ex)
                {
                    outcome.Warnings.Add("the summary boxes could not be added: " + ex.Message);
                }
            }
            // The charts of an uploaded report (round 3 of the charts, 20-Nov-2026): the program's own, at the top of page 1 -
            // after the logo and the summary boxes, which take the top band first (the charts go under the boxes).
            if (chartsOp != null && IsBound(chartsOp))
            {
                try
                {
                    BoundCharts(r, chartsOp, style, ops.IndexOf(chartsOp) + 1, outcome);
                }
                catch (Exception ex)
                {
                    outcome.Warnings.Add(ChartsWarning + ex.Message);
                }
            }
            // The boxes and charts where the user dragged them on the picture (slots, 30-Nov-2026): after everything that places
            // them.
            JObject slotsOp = SlotsOpIn(ops);
            if (slotsOp != null)
            {
                try
                {
                    ApplySlots(r, slotsOp, outcome);
                }
                catch (Exception ex)
                {
                    outcome.Warnings.Add("the boxes and charts could not be put where they were dragged: " + ex.Message);
                }
            }
            KeepMarksOffText(r, outcome);
            return outcome;
        }

        // Moves and resizes must not make two items overlap that didn't before: put such items back.
        static void PutBackOverlaps(XtraReport r, Dictionary<XRControl, RectangleF> before, ApplyOutcome outcome)
        {
            int putBack = 0;
            foreach (Band b in AllBands(r))
            {
                List<XRControl> placed = BandControls(b).Where(c => c.Parent is Band && !IsDeco(c) && before.ContainsKey(c) && !(c is XRLine)).ToList();
                foreach (XRControl c in placed)
                {
                    RectangleF now = AbsBounds(c);
                    if (now == before[c]) continue;
                    bool clash = placed.Any(o => o != c && Overlaps(now, AbsBounds(o)) && !Overlaps(before[c], before[o]));
                    if (clash)
                    {
                        c.LocationF = new PointF(before[c].X, before[c].Y);
                        c.SizeF = new SizeF(before[c].Width, before[c].Height);
                        putBack++;
                    }
                }
            }
            if (putBack > 0) outcome.Warnings.Add(putBack + " item(s) stayed where they were, because the new spot overlapped another item");
        }

        // Lines the change list drew across text (19-Nov-2026): copying a design template, the AI drew the template's short
        // coral dash before a heading right through the heading's first letter (the lightbulb's one-person page, both
        // headings), and the self-check didn't see it (a line hides too little of the text). A short line at the START of a
        // left-aligned text is a mark before it: the text makes room (more padding on its left), starting a little after the
        // mark, as the template has it, and the mark comes to the front. Any other line across text moves just below that
        // text, or just above; a line with no free spot (or a mark the text has no room to make way for) is left out and
        // said, so the self-check can try another place.
        static void KeepMarksOffText(XtraReport r, ApplyOutcome outcome)
        {
            float dpi = r.Dpi;
            int dropped = 0;
            foreach (Band b in AllBands(r).ToList())
            {
                // the "line" operation's lines only: row lines and the rule under the logo are placed by the program
                List<XRLine> marks = BandControls(b).OfType<XRLine>()
                                                    .Where(l => Regex.IsMatch(l.Name ?? "", @"^aiDeco_Line\d+$") && l.Parent is Band && l.LineDirection == LineDirection.Horizontal)
                                                    .ToList();
                if (marks.Count == 0) continue;
                List<XRControl> texts = BandControls(b).Where(c => c.Visible && HoldsText(c)).ToList();     // a summary box's words too
                foreach (XRLine mark in marks)
                {
                    RectangleF m = AbsBounds(mark);
                    List<XRControl> crossed = texts.Where(t => Hits(m, TextArea(t, dpi))).ToList();
                    if (crossed.Count == 0) continue;
                    XRControl first = crossed.Count == 1 ? crossed[0] : null;
                    bool before = first != null && m.Width <= 0.6f * dpi && Side(first.TextAlignment) == "left" &&
                                  m.Left <= AbsBounds(first).Left + PadSide(first, dpi, true) + 0.02f * dpi;
                    if (before)
                    {
                        // in front, too: a line is added last and the last of a band is drawn first - behind the text's own
                        // fill or a bar behind the heading, it wouldn't show, and the text would have made way for nothing
                        if (MakeRoom(first, m, dpi))
                        {
                            mark.BringToFront();
                            continue;
                        }
                    }
                    else
                    {
                        RectangleF span = crossed.Select(AbsBounds).Aggregate(RectangleF.Union);
                        float below = span.Bottom + 0.02f * dpi, above = span.Top - 0.02f * dpi - m.Height;
                        Func<float, bool> free = y => y >= 0 && !texts.Any(t => Hits(new RectangleF(m.Left, y, m.Width, m.Height), TextArea(t, dpi)));
                        float? to = free(below) && below + m.Height <= b.HeightF ? below
                                  : free(above) ? above
                                  : free(below) ? below : (float?)null;
                        if (to.HasValue)
                        {
                            if (to.Value + m.Height > b.HeightF) b.HeightF = to.Value + m.Height;
                            mark.TopF = to.Value;
                            continue;
                        }
                    }
                    b.Controls.Remove(mark);
                    mark.Dispose();
                    dropped++;
                }
            }
            if (dropped > 0) outcome.Warnings.Add(dropped + " line(s) drawn on top of text were left out: draw a line beside, above or below the text, never on it");
        }

        // A short mark before a left-aligned text: the text starts a little after it, if it still fits on its line (a bound
        // value isn't known: when at least half the item is left for it).
        static bool MakeRoom(XRControl t, RectangleF mark, float dpi)
        {
            RectangleF a = AbsBounds(t);
            float pad = mark.Right + 0.08f * dpi - a.Left;
            if (pad <= PadSide(t, dpi, true)) return true;
            float room = a.Width - pad - PadSide(t, dpi, false);
            string text = (t.Text ?? "").Trim();
            float need = text.Length > 0 && !IsBound(t) ? OneLineWidth(text, t, dpi) : 0;
            if (need > 0 ? room < need + 0.02f * dpi : room < 0.5f * a.Width) return false;
            SetPadSide(t, dpi, true, pad);
            return true;
        }

        // An item that shows text: a label or table cell with words or a value bound to it, or a page number.
        static bool HoldsText(XRControl c)
        {
            if (c is XRPageInfo) return true;
            return c is XRLabel && ((c.Text ?? "").Trim().Length > 0 || IsBound(c));
        }

        static bool IsBound(XRControl c)
        {
            return c.DataBindings.Count > 0 || c.ExpressionBindings.Count > 0 || c is XRPageInfo;
        }

        // Where an item's text is drawn: inside its padding; along the text's own width when it can be measured (a bound value:
        // all of it), placed as the text is aligned; as many lines high as it takes, at the top, middle or bottom.
        static RectangleF TextArea(XRControl t, float dpi)
        {
            RectangleF a = AbsBounds(t);
            PaddingInfo p = t.Padding;
            float pdpi = p.Dpi > 0 ? p.Dpi : dpi;
            float x = a.Left + p.Left * dpi / pdpi, w = Math.Max(1, a.Width - (p.Left + p.Right) * dpi / pdpi);
            float y = a.Top + p.Top * dpi / pdpi, h = Math.Max(1, a.Height - (p.Top + p.Bottom) * dpi / pdpi);
            string text = (t.Text ?? "").Trim();
            float tw = text.Length > 0 && !IsBound(t) ? OneLineWidth(text, t, dpi) : 0;
            int lines = 1;
            if (tw > 0 && tw < w)
            {
                string side = Side(t.TextAlignment);
                if (side == "right") x += w - tw;
                else if (side == "center") x += (w - tw) / 2;
                w = tw;
            }
            else if (tw > w && t is XRLabel && ((XRLabel)t).WordWrap) lines = (int)Math.Ceiling(tw / w);
            float th = lines * FontSize(t) * 1.25f / 72f * dpi;
            if (th > 0 && th < h)
            {
                string v = t.TextAlignment.ToString();
                if (v.StartsWith("Middle")) y += (h - th) / 2;
                else if (v.StartsWith("Bottom")) y += h - th;
                h = th;
            }
            return new RectangleF(x, y, w, h);
        }

        // Table columns resized by the change list (16-Nov-2026). A table row keeps its width, and setting one cell's width takes
        // the room from the NEXT cell: widening RPT-OVER-SUMMARY-CLM's narrow Type column squeezed Formula flat (put back), and
        // the moves the AI added to take the room from the wide Name column did nothing - a cell can't be moved. So the widths
        // asked for a row are applied together: the other columns keep their widths and shift along. When the widths asked for
        // don't add up to the row's width, a shortfall comes from the columns with the most room to spare (never narrower than a
        // caption's longest word, or 60% of their width) and a surplus goes back to the columns asked to be narrower; when there
        // isn't room enough, the widened columns get less (the outcome says so). Rows with the same columns - the column titles'
        // table and the values' table - change alike, so the columns stay lined up.
        static void BalanceTableWidths(XtraReport r, Dictionary<XRTableCell, float> wanted, ApplyOutcome outcome)
        {
            if (wanted.Count == 0) return;
            float tol = 0.03f * r.Dpi;
            List<XRTableRow> all = AllNonBand(r).OfType<XRTableRow>().Where(x => x.Cells.Count > 1).ToList();
            var done = new HashSet<XRTableRow>();
            foreach (XRTableRow row in wanted.Keys.Select(c => c.Parent as XRTableRow).Where(x => x != null && x.Cells.Count > 1).Distinct().ToList())
            {
                if (done.Contains(row)) continue;
                List<float> edges = Edges(row);
                List<XRTableRow> group = all.Where(x => !done.Contains(x) && SameEdges(Edges(x), edges, tol)).ToList();
                if (!group.Contains(row)) group.Add(row);
                foreach (XRTableRow g in group) done.Add(g);
                int n = row.Cells.Count;
                float[] was = row.Cells.Cast<XRTableCell>().Select(c => c.WidthF).ToArray();
                float total = was.Sum(), least = 0.15f * r.Dpi;
                var asked = new float?[n];
                foreach (XRTableRow g in group)
                {
                    for (int i = 0; i < n; i++)
                    {
                        float v;
                        if (asked[i] == null && wanted.TryGetValue((XRTableCell)g.Cells[i], out v)) asked[i] = Math.Max(least, Math.Min(v, total - least * (n - 1)));
                    }
                }
                if (asked.All(a => a == null)) continue;
                float[] now = was.Select((w, i) => asked[i] ?? w).ToArray();
                float diff = now.Sum() - total;
                if (diff > 0.5f)
                {
                    // a shortfall: from the columns with the most room, in every row of the group alike
                    float[] room = Enumerable.Range(0, n).Select(i => asked[i] != null ? 0f : group.Min(g => Room((XRTableCell)g.Cells[i], r.Dpi))).ToArray();
                    foreach (int i in Enumerable.Range(0, n).OrderByDescending(i => room[i]))
                    {
                        if (diff <= 0.5f) break;
                        float take = Math.Min(room[i], diff);
                        now[i] -= take;
                        diff -= take;
                    }
                    if (diff > 0.5f)
                    {
                        // not room enough: the columns asked to be wider get less, alike
                        float grown = Enumerable.Range(0, n).Where(i => asked[i] != null && now[i] > was[i]).Sum(i => now[i] - was[i]);
                        float keep = grown <= 0 ? 0 : Math.Max(0, grown - diff) / grown;
                        for (int i = 0; i < n; i++) if (asked[i] != null && now[i] > was[i]) now[i] = was[i] + (now[i] - was[i]) * keep;
                        outcome.Warnings.Add("the table columns " + string.Join(", ", Enumerable.Range(0, n).Where(i => asked[i] != null && now[i] > was[i] - 0.5f)
                                                                                       .Select(i => row.Cells[i].Name)) +
                                             " got only part of the extra width asked for: the other columns had no more room - make a column with clearly " +
                                             "spare room narrower by the same amount, or the text a little smaller");
                    }
                }
                else if (diff < -0.5f)
                {
                    // a surplus: the room a narrower column frees goes to the nearest column after it that wasn't given a width
                    // (else before it) - as the agent expects: it narrowed Name and set the next columns back to their own
                    // widths to pass the room along to Type (RPT-OVER-SUMMARY-CLM, 16-Nov-2026)
                    foreach (int i in Enumerable.Range(0, n).Where(i => asked[i] != null && now[i] < was[i]))
                    {
                        if (diff >= -0.5f) break;
                        int j = Enumerable.Range(i + 1, n - i - 1).Where(k => asked[k] == null).Select(k => (int?)k).FirstOrDefault()
                                ?? Enumerable.Range(0, i).Reverse().Where(k => asked[k] == null).Select(k => (int?)k).FirstOrDefault() ?? -1;
                        if (j < 0) break;
                        float give = Math.Min(was[i] - now[i], -diff);
                        now[j] += give;
                        diff += give;
                    }
                    if (diff < -0.5f) now[n - 1] -= diff;     // the rest to the last column
                }
                foreach (XRTableRow g in group) SetRowWidths(g, now);
            }
        }

        // A row's cell edges across the page: each cell's left and the last one's right.
        static List<float> Edges(XRTableRow row)
        {
            List<XRTableCell> cells = row.Cells.Cast<XRTableCell>().ToList();
            var edges = cells.Select(c => AbsBounds(c).Left).ToList();
            edges.Add(AbsBounds(cells[cells.Count - 1]).Right);
            return edges;
        }

        static bool SameEdges(List<float> a, List<float> b, float tol)
        {
            return a.Count == b.Count && a.Zip(b, (x, y) => Math.Abs(x - y) <= tol).All(ok => ok);
        }

        // How much narrower a cell can be: down to its caption's longest word (with a little padding) or 60% of its width,
        // whichever is wider; a value cell, whose real values aren't known here, down to 60%.
        static float Room(XRTableCell c, float dpi)
        {
            float need = 0.6f * c.WidthF;
            string text = (c.Text ?? "").Trim();
            if (text.Length > 0 && !LooksLikeData(c))
            {
                try
                {
                    object f = GetFont(c);
                    var style = (FontStyle)(Convert.ToInt32(f.GetType().GetProperty("Style").GetValue(f, null)) & 15);
                    using (var bmp = new Bitmap(1, 1))
                    using (Graphics g = Graphics.FromImage(bmp))
                    using (var font = new Font(FontFamily(c), FontSize(c), style, GraphicsUnit.Point))
                    {
                        g.PageUnit = GraphicsUnit.Inch;
                        float word = text.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                                         .Max(x => g.MeasureString(x, font, PointF.Empty, StringFormat.GenericTypographic).Width) * dpi;
                        PaddingInfo p = c.Padding;
                        float pdpi = p.Dpi > 0 ? p.Dpi : dpi;
                        need = Math.Max(need, word + (p.Left + p.Right) * dpi / pdpi + 0.03f * dpi);
                    }
                }
                catch
                {
                    // a font that can't be measured: keep the 60%
                }
            }
            return Math.Max(0, c.WidthF - need);
        }

        // A row's widths, left to right: each one sets the next, the last takes what is left.
        static void SetRowWidths(XRTableRow row, float[] widths)
        {
            List<XRTableCell> cells = row.Cells.Cast<XRTableCell>().ToList();
            for (int i = 0; i < cells.Count - 1 && i < widths.Length; i++) cells[i].WidthF = widths[i];
        }

        // A table row keeps its width, so a cell made wider takes its room from the next one: RPT-OVER-SUMMARY-CLM's "Hours" went
        // from 50 to 2 wide while the AI widened "Type" to stop its title breaking (5-Nov-2026), and every value broke over three
        // lines. A cell the change list did not resize itself, squeezed under 60% of its width: the row's widths go back as
        // they were, and the outcome says so (the self-check reads it).
        static void PutBackSqueezedCells(XtraReport r, Dictionary<XRControl, RectangleF> before, HashSet<XRControl> resized, ApplyOutcome outcome)
        {
            foreach (XRTableRow row in AllNonBand(r).OfType<XRTableRow>().ToList())
            {
                List<XRTableCell> cells = row.Cells.Cast<XRTableCell>().ToList();
                XRTableCell hurt = cells.FirstOrDefault(c => before.ContainsKey(c) && !resized.Contains(c) && c.WidthF < 0.6f * before[c].Width);
                if (hurt == null || cells.Any(c => !before.ContainsKey(c))) continue;
                // the widths back, left to right (each one sets the next; the last takes what is left)
                foreach (XRTableCell c in cells.Take(cells.Count - 1)) c.WidthF = before[c].Width;
                string wider = string.Join(", ", cells.Where(c => resized.Contains(c)).Select(c => c.Name));
                outcome.Warnings.Add("the column widths of the table row with " + string.Join(", ", cells.Take(4).Select(c => c.Name)) + (cells.Count > 4 ? "..." : "") +
                                     " stayed as they were: making " + (wider.Length > 0 ? wider : "a column") + " wider squeezed " + hurt.Name + " (" + Math.Round(before[hurt].Width) +
                                     " wide) to almost nothing - make a column with clearly spare room narrower by the same amount (resize both), or the title's text a little smaller");
            }
        }

        // Box outlines follow what they hold (5-Nov-2026): a rectangle shape drawn round items keeps them inside, with the room
        // it had round them, when the change list moves or resizes them - the AI moves the items and never the outline drawn
        // round them, and RPA_PAYR_COMMIT's boxes ended with captions and outlines no longer meeting. An outline the change
        // list names itself is left to it; it stays on the page.
        static void FollowFrames(XtraReport r, Dictionary<XRControl, RectangleF> before, HashSet<XRControl> named, float width)
        {
            float tol = 0.03f * r.Dpi;
            foreach (Band b in AllBands(r))
            {
                List<XRControl> placed = BandControls(b).Where(c => c.Parent is Band && !IsDeco(c) && before.ContainsKey(c)).ToList();
                foreach (XRShape s in placed.OfType<XRShape>().Where(s => s.Visible && !named.Contains(s)))
                {
                    RectangleF was = before[s];
                    List<XRControl> inside = placed.Where(c => c != s && !(c is XRShape) && Inside(before[c], was, tol)).ToList();
                    if (inside.Count == 0) continue;
                    RectangleF had = Union(inside.Select(c => before[c])), now = Union(inside.Select(c => AbsBounds(c)));
                    if (now == had) continue;
                    float left = Math.Max(0, had.Left - was.Left), top = Math.Max(0, had.Top - was.Top);
                    float right = Math.Max(0, was.Right - had.Right), bottom = Math.Max(0, was.Bottom - had.Bottom);
                    float x0 = Math.Max(0, now.Left - left), y0 = Math.Max(0, now.Top - top);
                    float x1 = Math.Min(width, now.Right + right), y1 = now.Bottom + bottom;
                    s.SizeF = new SizeF(Math.Max(1, x1 - x0), Math.Max(1, y1 - y0));     // size first: see Rows
                    s.LocationF = new PointF(x0, y0);
                    if (y1 > b.HeightF) b.HeightF = y1;
                }
            }
        }

        // a inside b, give or take tol at each edge
        static bool Inside(RectangleF a, RectangleF b, float tol)
        {
            return a.Left >= b.Left - tol && a.Right <= b.Right + tol && a.Top >= b.Top - tol && a.Bottom <= b.Bottom + tol;
        }

        static RectangleF Union(IEnumerable<RectangleF> all)
        {
            RectangleF u = RectangleF.Empty;
            bool first = true;
            foreach (RectangleF a in all)
            {
                u = first ? a : RectangleF.Union(u, a);
                first = false;
            }
            return u;
        }

        // Values stacked in one column keep one alignment (5-Nov-2026, RPA_DETAIL_VARIANCE): a description with its dates and
        // amounts under it, all centred in the original; "numbers right-aligned" sent the two amounts to the column's far edge,
        // away from the text they belong to. Items sharing a column (the same left edge and width) that all had one alignment
        // in the original and now have left and right both: the side most of them have wins (left on a tie). Table cells are
        // left alone.
        static void AlignStacks(XtraReport r, Dictionary<XRControl, TextAlignment> alignBefore, ApplyOutcome outcome)
        {
            float tol = 0.03f * r.Dpi;
            var aligned = new List<string>();
            foreach (Band b in AllBands(r))
            {
                List<XRControl> texts = BandControls(b).Where(c => c is XRLabel && !(c is XRTableCell) && !(c is XRRichText) && c.Visible && !IsDeco(c) &&
                                                                   alignBefore.ContainsKey(c)).ToList();
                var done = new HashSet<XRControl>();
                foreach (XRControl c in texts)
                {
                    if (done.Contains(c)) continue;
                    RectangleF cb = AbsBounds(c);
                    List<XRControl> stack = texts.Where(o => !done.Contains(o) && Math.Abs(AbsBounds(o).Left - cb.Left) <= tol &&
                                                             Math.Abs(AbsBounds(o).Width - cb.Width) <= tol).ToList();
                    foreach (XRControl o in stack) done.Add(o);
                    if (stack.Count < 2 || stack.Select(o => Side(alignBefore[o])).Distinct().Count() != 1) continue;
                    List<string> now = stack.Select(o => Side(o.TextAlignment)).ToList();
                    if (!now.Contains("left") || !now.Contains("right")) continue;
                    string side = now.Count(s => s == "right") > now.Count(s => s == "left") ? "right" : "left";
                    foreach (XRControl o in stack.Where(o => Side(o.TextAlignment) == (side == "left" ? "right" : "left")))
                    {
                        o.TextAlignment = Aligned(o.TextAlignment, side);
                        aligned.Add(o.Name);
                    }
                }
            }
            if (aligned.Count > 0) outcome.Tidied.Add("values stacked in one column keep one alignment: " + string.Join(", ", aligned.Take(8)) + (aligned.Count > 8 ? "..." : ""));
        }

        // left, center or right
        static string Side(TextAlignment a)
        {
            string v = a.ToString();
            return v.EndsWith("Right") ? "right" : v.EndsWith("Center") ? "center" : "left";
        }

        // Two columns side by side whose texts would touch (5-Nov-2026, RPA_DETAIL_VARIANCE): a right-aligned column right
        // before a left-aligned one, their boxes meeting - "1,250.50Monthly salary" once the boxes drawn round the cells were
        // gone. Where the restyle made such a pair (an alignment changed, a border between them dropped, a box moved or
        // resized), the two get a small gap inside their boxes (padding): 0.08 in at least between the texts. Nothing moves.
        static void SpaceNeighbours(XtraReport r, Dictionary<XRControl, RectangleF> before, Dictionary<XRControl, TextAlignment> alignBefore,
                                    Dictionary<XRControl, BorderSide> bordersBefore, ApplyOutcome outcome)
        {
            float dpi = r.Dpi, need = 0.08f * dpi;
            string script = r.ScriptsSource ?? "";
            var spaced = new List<string>();
            foreach (Band b in AllBands(r))
            {
                List<XRControl> texts = BandControls(b).Where(c => c is XRLabel && !(c is XRRichText) && c.Visible && !IsDeco(c) && before.ContainsKey(c) &&
                                                                   ((c.Text ?? "").Trim().Length > 0 || LooksLikeData(c) || FilledByScript(c, script))).ToList();
                foreach (XRControl a in texts.Where(c => Side(c.TextAlignment) == "right"))
                {
                    RectangleF ab = AbsBounds(a);
                    foreach (XRControl c in texts.Where(c => c != a && Side(c.TextAlignment) == "left"))
                    {
                        RectangleF cb = AbsBounds(c);
                        float gap = cb.Left - ab.Right;
                        if (gap < -1f || gap >= need) continue;
                        if (Math.Min(ab.Bottom, cb.Bottom) - Math.Max(ab.Top, cb.Top) < 0.5f * Math.Min(ab.Height, cb.Height)) continue;
                        if (!Restyled(a, before, alignBefore, bordersBefore) && !Restyled(c, before, alignBefore, bordersBefore)) continue;
                        float padA = PadSide(a, dpi, false), padC = PadSide(c, dpi, true);
                        float have = gap + padA + padC;
                        if (have >= need) continue;
                        float add = (need - have) / 2;
                        SetPadSide(a, dpi, false, padA + add);
                        SetPadSide(c, dpi, true, padC + add);
                        spaced.Add(a.Name + "|" + c.Name);
                    }
                }
            }
            if (spaced.Count > 0) outcome.Tidied.Add("a small gap between neighbouring columns whose texts met: " + string.Join(", ", spaced.Take(8)) + (spaced.Count > 8 ? "..." : ""));
        }

        // Did the change list touch this item's side alignment, its left or right border, or its place or size?
        static bool Restyled(XRControl c, Dictionary<XRControl, RectangleF> before, Dictionary<XRControl, TextAlignment> alignBefore,
                             Dictionary<XRControl, BorderSide> bordersBefore)
        {
            TextAlignment a;
            BorderSide s;
            RectangleF at;
            const BorderSide sides = BorderSide.Left | BorderSide.Right;
            return (alignBefore.TryGetValue(c, out a) && Side(a) != Side(c.TextAlignment)) ||
                   (bordersBefore.TryGetValue(c, out s) && (s & sides) != (c.Borders & sides)) ||
                   (before.TryGetValue(c, out at) && at != AbsBounds(c));
        }

        // An item's padding on one side (left, or right), in report units.
        static float PadSide(XRControl c, float dpi, bool left)
        {
            PaddingInfo p = c.Padding;
            float pdpi = p.Dpi > 0 ? p.Dpi : dpi;
            return (left ? p.Left : p.Right) * dpi / pdpi;
        }

        static void SetPadSide(XRControl c, float dpi, bool left, float value)
        {
            PaddingInfo p = c.Padding;
            float pdpi = p.Dpi > 0 ? p.Dpi : dpi;
            int v = (int)Math.Ceiling(value * pdpi / dpi - 0.01f);
            c.Padding = new PaddingInfo(left ? v : p.Left, left ? p.Right : v, p.Top, p.Bottom, pdpi);
        }

        // A list's row (5-Nov-2026): a short detail band always was one; a taller one when column titles above it stand over
        // its items, three or more side by side. RPA_DETAIL_VARIANCE's rows are 1.2 in tall (a description with its dates and
        // amounts stacked in one column), and with the old 0.8 in limit they got neither the row lines nor the stripes the
        // look asked for - the rows ran together. A form (PaySlip's whole slip in one band) has no such titles over it.
        static bool IsListRow(XtraReport r, DetailBand db)
        {
            if (!BandControls(db).Any()) return false;
            if (db.HeightF <= 0.8f * r.Dpi) return true;
            List<RectangleF> values = BandControls(db).Where(c => c is XRLabel && c.Visible && !IsDeco(c)).Select(AbsBounds).ToList();
            List<RectangleF> titles = AllBands(r).Where(b => (b is PageHeaderBand || b is GroupHeaderBand) && b.Parent == db.Parent)
                                                 .SelectMany(b => BandControls(b))
                                                 .Where(c => c is XRLabel && c.Visible && !IsDeco(c) && (c.Text ?? "").Trim().Length > 0 && !LooksLikeData(c))
                                                 .Select(AbsBounds).ToList();
            Func<RectangleF, RectangleF, bool> over = (t, v) => Math.Min(t.Right, v.Right) - Math.Max(t.Left, v.Left) >= 0.5f * Math.Min(t.Width, v.Width);
            // titles over values, as many side by side as there are (narrowest first: a section caption across the page, like
            // PRFM_REVW_EMPE_EXEC1_SECA2's "SECTION A", or a title over several columns doesn't hide the columns under it)
            int columns = 0;
            float right = float.MinValue;
            foreach (RectangleF t in titles.Where(t => values.Any(v => over(t, v))).OrderBy(t => t.Right))
            {
                if (t.Left < right - 1f) continue;
                columns++;
                right = t.Right;
            }
            return columns >= 3;
        }

        // Does a list row mark where it ends - a line, or the edge of its items' borders or of a box, along its top or bottom
        // under half its width or more - or has the restyle given it row lines or stripes?
        static bool RowsApart(XtraReport r, DetailBand db)
        {
            float tol = 0.04f * r.Dpi, thin = 0.1f * r.Dpi;
            List<XRControl> items = BandControls(db).Where(c => c.Visible).ToList();
            if (items.Any(c => (c.Name ?? "").StartsWith("aiDeco_RowLine") || (c.Name ?? "").StartsWith("aiDeco_RowStripe"))) return true;
            List<XRControl> own = items.Where(c => !IsDeco(c) && !(c is XRTable) && !(c is XRTableRow)).ToList();
            if (own.Count == 0) return false;
            float top = own.Min(c => AbsBounds(c).Top), bottom = own.Max(c => AbsBounds(c).Bottom);
            float left = own.Min(c => AbsBounds(c).Left), right = own.Max(c => AbsBounds(c).Right);
            var edges = new List<KeyValuePair<float, float>>();
            foreach (XRControl c in own)
            {
                RectangleF b = AbsBounds(c);
                bool edge;
                if (c is XRLine) edge = b.Height <= thin && b.Width > b.Height && (b.Top >= bottom - thin || b.Bottom <= top + thin);
                else
                {
                    BorderSide s = c is XRShape ? BorderSide.All : c.Borders;
                    edge = (s & BorderSide.Bottom) != 0 && b.Bottom >= bottom - tol || (s & BorderSide.Top) != 0 && b.Top <= top + tol;
                }
                if (edge) edges.Add(new KeyValuePair<float, float>(b.Left, b.Right));
            }
            return right > left && SpanOf(edges) >= 0.5f * (right - left);
        }

        // How much of the line the parts (from, to) cover together.
        static float SpanOf(IEnumerable<KeyValuePair<float, float>> parts)
        {
            float total = 0, end = float.MinValue;
            foreach (KeyValuePair<float, float> p in parts.OrderBy(p => p.Key))
            {
                float from = Math.Max(p.Key, end);
                if (p.Value > from) total += p.Value - from;
                end = Math.Max(end, p.Value);
            }
            return total;
        }

        // The rows of a list stay apart (5-Nov-2026): where the original marked each row's end with boxes or lines and the
        // restyle took them away without row lines or stripes of its own, every row gets a thin light line under it -
        // RPA_DETAIL_VARIANCE's tall rows (a description with its dates and amounts) ran together into one block.
        static void KeepRowsApart(XtraReport r, List<DetailBand> boxedRows, float width, ApplyOutcome outcome)
        {
            foreach (DetailBand db in boxedRows)
            {
                if (RowsApart(r, db)) continue;
                foreach (XRControl c in BandControls(db)) if (WhiteFill(c)) c.BackColor = Color.Transparent;
                RowLine(r, db, ColorTranslator.FromHtml("#D5DBE5"), width, "aiDeco_RowLineKept_" + db.Name);
                outcome.Tidied.Add("a thin line under each row of " + db.Name + ": the original marked where its rows end");
            }
        }

        // Table columns side by side keep a gap between their texts (16-Nov-2026, the user: "the columns are like almost
        // touching each other"): the room inside the right edge of one cell and inside the left edge of the next add up to at
        // least ColumnGap, about half on each side - a text that would come closer goes onto a second line, or the self-check
        // widens its column, instead of running up to its neighbour ("Lim Mei Ling" 5/100 in from "E010252"). Only the inner
        // edges between two cells; a row's outer edges stay as they were. Versions with ColumnGapsOp only.
        static void RoomBetweenColumns(XtraReport r)
        {
            float dpi = r.Dpi, gap = ColumnGap * dpi, half = gap / 2;
            foreach (XRTableRow row in AllNonBand(r).OfType<XRTableRow>().Where(x => x.Cells.Count >= 2))
            {
                List<XRTableCell> cells = row.Cells.Cast<XRTableCell>().Where(c => c.WidthF > 0).ToList();
                for (int i = 0; i + 1 < cells.Count; i++)
                {
                    XRTableCell a = cells[i], b = cells[i + 1];
                    float ar = PadSide(a, dpi, false), bl = PadSide(b, dpi, true);
                    if (ar + bl >= gap - 0.01f) continue;
                    float addA = Math.Max(0, half - ar), addB = Math.Max(0, half - bl);
                    if (ar >= half) addB = gap - ar - bl;          // one side has its half already: the other makes up the rest
                    else if (bl >= half) addA = gap - ar - bl;
                    if (addA > 0) SetPadSide(a, dpi, false, ar + addA);
                    if (addB > 0) SetPadSide(b, dpi, true, bl + addB);
                }
            }
        }

        // A value that grows its row onto two or more lines keeps a little room above and below it (16-Nov-2026: the row grew
        // exactly to "Tan Wei / Ming" and "Ming" sat on the row line). Only cells where one line still fits with that room,
        // so rows of one line keep their height.
        static void RoomAboveAndBelow(XtraReport r)
        {
            float dpi = r.Dpi, room = 0.03f * dpi;
            foreach (XRTableCell c in AllNonBand(r).OfType<XRTableCell>())
            {
                if (!c.Visible || !c.CanGrow || !c.WordWrap || !LooksLikeData(c) || SpannedOver(c)) continue;
                PaddingInfo p = c.Padding;
                float pdpi = p.Dpi > 0 ? p.Dpi : dpi;
                if (p.Top * dpi / pdpi >= room && p.Bottom * dpi / pdpi >= room) continue;
                float lineH = OneLineHeight(c, dpi);
                if (lineH <= 0 || c.HeightF < lineH + 2 * room + 1) continue;
                int v = (int)Math.Ceiling(room * pdpi / dpi - 0.01f);
                c.Padding = new PaddingInfo(p.Left, p.Right, Math.Max(p.Top, v), Math.Max(p.Bottom, v), pdpi);
            }
        }

        static void Style(XRControl c, JObject op)
        {
            float? size = Num(op["size"]);
            bool? bold = op["bold"]?.Type == JTokenType.Boolean ? (bool?)op["bold"] : null;
            bool? italic = op["italic"]?.Type == JTokenType.Boolean ? (bool?)op["italic"] : null;
            if ((size.HasValue || bold.HasValue || italic.HasValue) && !(c is XRRichText) && !(c is XRSubreport))
            {
                SetFont(c, null, size.HasValue ? Quarter(Math.Max(5f, Math.Min(28f, size.Value))) : (float?)null, bold, italic);
            }
            Color? fg = Colour(op["colour"]);
            if (fg.HasValue) c.ForeColor = fg.Value;
            Color? bg = Colour(op["background"]);
            if (bg.HasValue) c.BackColor = bg.Value;
            else if (string.Equals(((string)op["background"] ?? "").Trim(), "none", StringComparison.OrdinalIgnoreCase)) c.BackColor = Color.Transparent;
            string align = (string)op["align"];
            if (!string.IsNullOrEmpty(align)) c.TextAlignment = Aligned(c.TextAlignment, align);
            string valign = (string)op["valign"];
            if (!string.IsNullOrEmpty(valign)) c.TextAlignment = Vertical(c.TextAlignment, valign);
            string borders = (string)op["borders"];
            if (borders == "none") c.Borders = BorderSide.None;
            else if (borders == "bottom") c.Borders = BorderSide.Bottom;
            else if (borders == "all") c.Borders = BorderSide.All;
            Color? bc = Colour(op["borderColour"]);
            if (bc.HasValue) c.BorderColor = bc.Value;
        }

        // Left / centre / right, keeping the item's top / middle / bottom.
        static TextAlignment Aligned(TextAlignment now, string align)
        {
            string v = now.ToString();
            string vertical = v.StartsWith("Top") ? "Top" : v.StartsWith("Bottom") ? "Bottom" : "Middle";
            string horizontal = align == "left" ? "Left" : align == "right" ? "Right" : "Center";
            TextAlignment result;
            return Enum.TryParse(vertical + horizontal, out result) ? result : now;
        }

        // Top / middle / bottom, keeping the item's left / centre / right (3-Nov-2026: the AI centres titles in their bar
        // itself; before, it couldn't move text up or down at all).
        static TextAlignment Vertical(TextAlignment now, string valign)
        {
            string v = now.ToString();
            string horizontal = v.EndsWith("Left") ? "Left" : v.EndsWith("Right") ? "Right" : v.EndsWith("Justify") ? "Justify" : "Center";
            string vertical = valign == "top" ? "Top" : valign == "bottom" ? "Bottom" : "Middle";
            TextAlignment result;
            return Enum.TryParse(vertical + horizontal, out result) ? result : now;
        }

        static void MoveTo(XRControl c, float? x, float? y, float width)
        {
            RectangleF ab = AbsBounds(c);
            float offX = ab.X - c.LeftF, offY = ab.Y - c.TopF;     // where the parent puts it
            float nx = x.HasValue ? Math.Max(0, Math.Min(x.Value, width - ab.Width)) - offX : c.LeftF;
            float ny = y.HasValue ? Math.Max(0, y.Value) - offY : c.TopF;
            Band b = c.Band;
            if (b != null && c.Parent is Band && ny + c.HeightF > b.HeightF) b.HeightF = ny + c.HeightF;
            c.LocationF = new PointF(nx, ny);
        }

        static void Resize(XRControl c, float? w, float? h, float width)
        {
            RectangleF ab = AbsBounds(c);
            float nw = w.HasValue ? Math.Max(4, Math.Min(w.Value, width - ab.X)) : c.WidthF;
            float nh = h.HasValue ? Math.Max(4, h.Value) : c.HeightF;
            Band b = c.Band;
            if (b != null && c.Parent is Band && c.TopF + nh > b.HeightF) b.HeightF = c.TopF + nh;
            c.SizeF = new SizeF(nw, nh);
        }

        // A filled box behind the given items (the column titles' bar, or a total line's band): across the page for items
        // that stand in the band, inside the table cell or box for items that sit in one. Across the page it lay on top of
        // those: the engine draws a band's items from the top down, so a box starting lower than the table or box holding
        // the items came after them and hid both TOTAL rows and the YTD figures of PaySlip (3-Nov-2026). Table cells given
        // themselves are coloured.
        static void Block(XtraReport r, List<XRControl> items, JObject op, string name, int n, float width, string defaultColour, HashSet<XRControl> absorbed)
        {
            if (items.Count == 0) return;
            Band band = items[0].Band;
            Color fill = Colour(op["background"]) ?? Colour(defaultColour).Value;
            Color? text = Colour(op["colour"]);
            bool bar = name == "aiDeco_Bar";
            int k = 0;
            foreach (List<XRControl> these in items.Where(c => c.Band == band).GroupBy(c => c.Parent).Select(g => g.ToList()).ToList())
            {
                XRControl holder = these[0].Parent;
                bool cells = holder is XRTableRow || holder is XRTable;
                // In a band, items in different boxes drawn round them (the Allowance and Deduction captions) get a box each.
                List<List<XRControl>> parts = cells || !(holder is Band) ? new List<List<XRControl>> { these } : ByFrame(band, these, r.Dpi);
                foreach (List<XRControl> part in parts)
                {
                    k++;
                    if (cells) foreach (XRControl c in part) c.BackColor = fill;
                    else FillBox(r, band, holder, part, name + n + (k > 1 ? "_" + k : ""), width, fill, bar, absorbed);
                }
                foreach (XRControl c in these)
                {
                    if (!cells) c.BackColor = Color.Transparent;
                    if (text.HasValue) c.ForeColor = text.Value;
                    if (bar) c.Borders = BorderSide.None;
                }
            }
        }

        // Items standing in a band, by the box drawn round each (the smallest rectangle shape holding it, bigger than it),
        // those in no box together - in the order they come.
        static List<List<XRControl>> ByFrame(Band band, List<XRControl> these, float dpi)
        {
            float tol = 0.03f * dpi;
            List<XRShape> frames = BandControls(band).OfType<XRShape>().Where(s => !IsDeco(s) && s.Visible && s.Parent is Band).ToList();
            return these.GroupBy(c => FrameOf(AbsBounds(c), frames, tol)).Select(g => g.ToList()).ToList();
        }

        // The smallest box drawn round an area (bigger than it), or null.
        static XRShape FrameOf(RectangleF a, IEnumerable<XRShape> frames, float tol)
        {
            return frames.Where(s => { RectangleF f = AbsBounds(s); return Inside(a, f, tol) && f.Height > a.Height + tol; })
                         .OrderBy(s => s.WidthF * s.HeightF).FirstOrDefault();
        }

        // The box behind items that share a parent, in that parent: across the page in a band - across the box drawn round
        // them, when there is one - across the cell or box otherwise; or that cell or box coloured itself, when the items
        // are all it holds and they nearly fill it.
        static void FillBox(XtraReport r, Band band, XRControl holder, List<XRControl> these, string boxName, float width, Color fill, bool bar, HashSet<XRControl> absorbed)
        {
            bool inBand = holder is Band;
            IEnumerable<XRControl> around = inBand ? BandControls(band) : holder.Controls.Cast<XRControl>();
            Func<XRControl, RectangleF> at = c => inBand ? AbsBounds(c) : c.BoundsF;       // where it stands in the holder
            float y0 = these.Min(c => at(c).Top), y1 = these.Max(c => at(c).Bottom);
            float x0 = these.Min(c => at(c).Left), x1 = these.Max(c => at(c).Right);
            float tol = 0.03f * r.Dpi;
            if (bar)
            {
                // Old underlines right above or below the column titles would show as stray lines on the bar's
                // edge: the bar grows over them and they take its colour (an item can't be removed - the check
                // keeps every one).
                float reach = 0.15f * r.Dpi, thin = 0.1f * r.Dpi;
                foreach (XRLine l in around.OfType<XRLine>().Where(l => !IsDeco(l)).ToList())
                {
                    RectangleF lb = at(l);
                    if (lb.Height > thin || lb.Bottom < y0 - reach || lb.Top > y1 + reach || lb.Right < x0 || lb.Left > x1) continue;
                    y0 = Math.Min(y0, lb.Top);
                    y1 = Math.Max(y1, lb.Bottom);
                    l.ForeColor = fill;
                    absorbed.Add(l);
                }
            }
            // A filled shape already right behind them - about their height, across them - becomes the box instead of a
            // second one. A box drawn round them and more is not that: filling it coloured RPA_PAYR_COMMIT's whole
            // Allowance and Deduction boxes behind their captions, and the lists in them could no longer be read (5-Nov-2026).
            List<XRShape> shapes = around.OfType<XRShape>().Where(s =>
            {
                RectangleF f = at(s);
                return f.Top <= y0 + tol && f.Bottom >= y1 - tol && f.Height <= y1 - y0 + 0.15f * r.Dpi &&
                       Math.Min(f.Right, x1) - Math.Max(f.Left, x0) >= 0.5f * (x1 - x0);
            }).ToList();
            foreach (XRShape s in shapes) { s.FillColor = fill; s.ForeColor = fill; }
            if (shapes.Count > 0) return;
            if (!inBand && holder.HeightF <= y1 - y0 + 0.25f * r.Dpi &&
                holder.Controls.Cast<XRControl>().All(c => these.Contains(c) || c is XRLine || IsDeco(c) || !c.Visible))
            {
                holder.BackColor = fill;     // PaySlip's PAYMENT and DEDUCTION cells
                return;
            }
            // In a band: across the page, or across the box drawn round them (a caption at the top of its box: the strip
            // meets the box's outline at both sides).
            float left = 0, w = inBand ? width : holder.WidthF;
            XRShape frame = inBand ? FrameOf(RectangleF.FromLTRB(x0, y0, x1, y1), around.OfType<XRShape>().Where(s => !IsDeco(s) && s.Visible && s.Parent is Band), tol) : null;
            if (frame != null)
            {
                RectangleF fb = at(frame);
                left = fb.Left;
                w = fb.Width;
            }
            // A picture the strip would cut across is taken in whole: CLM-ETLMT-HIST's logo stuck out above the Banded look's
            // top band, which only spanned the texts beside it (5-Nov-2026).
            if (inBand)
            {
                foreach (XRPictureBox p in around.OfType<XRPictureBox>().Where(p => p.Visible))
                {
                    RectangleF pb = at(p);
                    bool cut = pb.Top < y0 - 0.5f && pb.Bottom > y0 + 0.5f || pb.Top < y1 - 0.5f && pb.Bottom > y1 + 0.5f;
                    if (!cut || pb.Right <= left || pb.Left >= left + w) continue;
                    y0 = Math.Min(y0, pb.Top);
                    y1 = Math.Max(y1, pb.Bottom);
                }
            }
            // A box an earlier restyle drew at the same place (a report the agent restyled once already, uploaded again,
            // 23-Nov-2026) goes: this one takes its place. Left there, it stayed in front of the new box (that one goes to the
            // back) - RPA-LV-EMPE-TRNS's white column titles stood on its old pale bar. The agent never sees those boxes (its
            // outline leaves the restyle's drawings out), and the check treats them as decoration (Compare).
            var place = new RectangleF(left, y0, Math.Max(1, w), Math.Max(1, y1 - y0));
            foreach (XRLabel old in holder.Controls.Cast<XRControl>().OfType<XRLabel>()
                         .Where(l => !absorbed.Contains(l) && Regex.IsMatch(l.Name ?? "", @"^aiDeco_(Bar|TotalBand)\d") && SamePlace(at(l), place)).ToList())
            {
                holder.Controls.Remove(old);
            }
            var box = new XRLabel { Name = boxName, Text = "", BackColor = fill, Borders = BorderSide.None, CanGrow = false, CanShrink = false };
            holder.Controls.Add(box);
            box.SizeF = new SizeF(Math.Max(1, w), Math.Max(1, y1 - y0));     // size first: see Rows
            box.LocationF = new PointF(left, y0);
            box.SendToBack();
            absorbed.Add(box);
        }

        // Two boxes at the same place: across at least half of the narrower one, and most of the lower one's height.
        static bool SamePlace(RectangleF a, RectangleF b)
        {
            float across = Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
            float down = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top);
            return across >= 0.5f * Math.Min(a.Width, b.Width) && down >= 0.6f * Math.Min(a.Height, b.Height);
        }

        // Thin lines under, or shading behind, every row of the list-style detail bands. A tall row keeps its items' borders
        // (inside it they frame its parts, not the row).
        static void Rows(XtraReport r, bool stripes, Color? colour, float width, int n)
        {
            float inch = r.Dpi;
            int i = 0;
            foreach (DetailBand db in AllBands(r).OfType<DetailBand>().ToList())
            {
                if (!IsListRow(r, db)) continue;   // a form, not a list row
                i++;
                bool tall = db.HeightF > 0.8f * inch;
                foreach (XRControl c in BandControls(db))
                {
                    if (WhiteFill(c)) c.BackColor = Color.Transparent;
                    if (!tall && c.Borders != BorderSide.None) c.Borders = BorderSide.Bottom;
                }
                if (stripes)
                {
                    string styleName = "aiEvenRow" + n;
                    if (r.StyleSheet[styleName] == null) r.StyleSheet.Add(new XRControlStyle { Name = styleName, BackColor = colour ?? ColorTranslator.FromHtml("#EEF2F8") });
                    var stripe = new XRLabel { Name = "aiDeco_RowStripe" + n + "_" + i, Text = "", Borders = BorderSide.None, CanGrow = false, CanShrink = false, EvenStyleName = styleName };
                    db.Controls.Add(stripe);
                    stripe.SizeF = new SizeF(width, db.HeightF);
                    stripe.LocationF = new PointF(0, 0);
                    stripe.AnchorVertical = VerticalAnchorStyles.Both;     // as tall as its row when the row grows (see RowLine)
                    stripe.SendToBack();
                }
                else RowLine(r, db, colour ?? ColorTranslator.FromHtml("#D5DBE5"), width, "aiDeco_RowLine" + n + "_" + i);
            }
        }

        // A white fill in a list row - a label's, a table's or a box's: on the white page it only hides the row lines and
        // stripes behind it.
        static bool WhiteFill(XRControl c)
        {
            return (c is XRLabel || c is XRTable || c is XRTableRow || c is XRPanel) && !IsDeco(c) && IsWhite(c.BackColor);
        }

        // A thin line along the bottom of a list row.
        static void RowLine(XtraReport r, DetailBand db, Color colour, float width, string name)
        {
            // Size first, then place: a new item is 23 high until sized, and placed at the row's bottom at that height it made
            // the band 20 taller for good - every list row of AD_EMPE_BANK got a gap (3-Nov-2026).
            float inch = r.Dpi;
            var line = NewLine(name, colour, 1);
            db.Controls.Add(line);
            line.SizeF = new SizeF(width, 0.03f * inch);
            line.LocationF = new PointF(0, Math.Max(0, db.HeightF - 0.03f * inch));
            // where a row grows (a name on two lines), the line goes down with the row's bottom - it stayed at the row's
            // first height and ran through "Ming" of "Tan Wei Ming" (16-Nov-2026)
            line.AnchorVertical = VerticalAnchorStyles.Bottom;
        }

        // The settings' logo at the top left of the top band, with a thin line in the main colour under it; the band grows
        // and its items move down to make room.
        static bool AddLogo(XtraReport r, ReportStyle style, float width)
        {
            float inch = r.Dpi;
            Band top = AllBands(r).FirstOrDefault(b => b is ReportHeaderBand && BandControls(b).Any())
                       ?? AllBands(r).FirstOrDefault(b => b is PageHeaderBand);
            if (top == null) return false;
            float gap = 0.10f * inch, logoH = 0.42f * inch, logoW = 1.45f * inch;
            float shift = logoH + gap * 2.2f;
            top.HeightF += shift;
            foreach (XRControl c in top.Controls.Cast<XRControl>().ToList()) c.TopF += shift;
            var pb = new XRPictureBox { Name = "aiDeco_Logo" };
            SetImage(pb, style.Logo);
            pb.Sizing = ImageSizeMode.ZoomImage;
            top.Controls.Add(pb);
            pb.LocationF = new PointF(0, gap);
            pb.SizeF = new SizeF(logoW, logoH);
            var rule = NewLine("aiDeco_TopRule", Colour(style.MainColour) ?? Color.Black, 2);
            top.Controls.Add(rule);
            rule.LocationF = new PointF(0, gap + logoH + gap * 0.5f);
            rule.SizeF = new SizeF(width, 0.05f * inch);
            return true;
        }

        static bool Overlaps(RectangleF a, RectangleF b)
        {
            RectangleF i = RectangleF.Intersect(a, b);
            return i.Width > 1.5f && i.Height > 1.5f && i.Width * i.Height > 0.1f * Math.Min(a.Width * a.Height, b.Width * b.Height);
        }

        // Average character width per em, roughly, so a font change doesn't make text spill out of its box.
        static float CharWidth(string family)
        {
            string f = (family ?? "").ToLowerInvariant();
            if (f.StartsWith("times")) return 0.45f;
            if (f.StartsWith("calibri") || f.StartsWith("candara")) return 0.44f;
            if (f.StartsWith("segoe") || f.StartsWith("arial") && !f.Contains("black")) return 0.50f;
            if (f.StartsWith("tahoma")) return 0.53f;
            if (f.StartsWith("verdana")) return 0.58f;
            if (f.StartsWith("georgia") || f.StartsWith("cambria")) return 0.50f;
            if (f.StartsWith("consolas") || f.StartsWith("courier")) return 0.55f;
            return 0.50f;
        }

        static float Quarter(float v) { return (float)Math.Round(v * 4) / 4; }

        static float? Num(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return null;
            float v;
            return float.TryParse(t.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && !float.IsNaN(v) && !float.IsInfinity(v) ? v : (float?)null;
        }

        static Color? Colour(JToken t) { return Colour((string)t); }
        static Color? Colour(string s)
        {
            return !string.IsNullOrEmpty(s) && Regex.IsMatch(s.Trim(), "^#[0-9A-Fa-f]{6}$") ? ColorTranslator.FromHtml(s.Trim()) : (Color?)null;
        }

        // ------------------------------------------------------------------------------------------------ summary boxes and pills

        // The pills' colours, by the names the AI picks from: the tag's fill, and the text on it.
        static readonly string[] PillColourNames = { "green", "amber", "red", "blue", "orange", "purple", "teal", "grey" };
        static readonly Dictionary<string, string[]> PillColours = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["green"] = new[] { "#D9F2E3", "#1E6B3A" }, ["amber"] = new[] { "#FCEFC7", "#8A5A00" }, ["red"] = new[] { "#F8D7DA", "#9B1C24" },
            ["blue"] = new[] { "#DCEBFA", "#1D4F8C" }, ["orange"] = new[] { "#FDE2CF", "#9A3B0B" }, ["purple"] = new[] { "#ECE7F8", "#4B3A8C" },
            ["teal"] = new[] { "#D5F0EE", "#0F5E5A" }, ["grey"] = new[] { "#EEF1F6", "#4B5563" }
        };

        /// <summary>The most summary boxes in one row (the user's rule, 6-Nov-2026: more get squashed).</summary>
        public const int MaxSummaryBoxes = 5;

        /// <summary>The report has a grand total a summary box can show (the chat offers "Add summary boxes" only then).</summary>
        public static bool HasReportTotals(XtraReport r)
        {
            string script = r.ScriptsSource ?? "";
            return AllNonBand(r).OfType<XRLabel>().Any(l => IsGrandTotal(l, script));
        }

        /// <summary>A version that already has summary boxes (the offer's button then stays away).</summary>
        public static bool HasSummaryBoxes(XtraReport r)
        {
            return AllNonBand(r).Any(c => (c.Name ?? "").StartsWith("aiDeco_BoxValue"));
        }

        /// <summary>
        /// The titles of a version's columns that hold short codes - "Type (ND/OT/RD/PH/TO)", "Pay/Deduct Indicator (P for
        /// Payment; D for Deduction)" - the ones pills suit (16-Nov-2026: the agent suggests them when the user picks "Add
        /// pills"). At most 4; empty when there are none. Never throws.
        /// </summary>
        public static List<string> CodeColumns(byte[] repx, IEnumerable<string> trustedFolders)
        {
            var found = new List<string>();
            try
            {
                if (repx == null) return found;
                XtraReport r = Open(repx, trustedFolders);
                var codes = new Regex(@"\((?:[A-Z]{1,4}/)+[A-Z]{1,4}\)|\b[A-Z]{1,3} for [A-Z][a-z]+");
                foreach (XRControl c in AllNonBand(r).Where(c => c is XRLabel && c.Visible && !IsDeco(c) && !LooksLikeData(c)))
                {
                    string t = Short(CleanText(c.Text), 50);
                    if (codes.IsMatch(CleanText(c.Text)) && !found.Contains(t)) found.Add(t);
                    if (found.Count >= 4) break;
                }
            }
            catch
            {
                // no suggestion rather than a wrong one
            }
            return found;
        }

        // A total over the whole report that nothing else fills: no script of its own, not set by the report's script (a box
        // copies its binding and summary, so it prints the same).
        static bool IsGrandTotal(XRLabel l, string script)
        {
            return !IsDeco(l) && l.Visible && SummaryRunningOf(l) == "Report" && string.IsNullOrEmpty(Scripts(l)) && !FilledByScript(l, script);
        }

        static bool IsDecoBand(Band b) { return (b.Name ?? "").StartsWith("aiDeco"); }

        // A band this restyle added keeps, in its Tag, the band its items came from (Snapshot reads them as still there).
        static string BandName(Band b)
        {
            string from = IsDecoBand(b) ? b.Tag as string : null;
            return string.IsNullOrEmpty(from) ? b.Name : from;
        }

        /// <summary>
        /// Summary boxes (6-Nov-2026, the boss's dashboard: prototype 53yTxKjXaopFV4xX4X3o5P): a row of rounded boxes across
        /// the top of page 1, one per grand total given (at most MaxSummaryBoxes), each a copy of that total - the same
        /// binding, summary and format, so it prints the real total - under a caption: the AI's when every word of it is
        /// already in the report, else the column title(s) over the total. The row sits between the title and the list's
        /// column titles and prints once: in the report header when the column titles are in the page header below the title;
        /// when the title and the column titles share the page header, the column titles (and what is below them) move to a
        /// group header that repeats on every page and the row goes in a group header printed once before it; column titles
        /// in the top margin move to a page header (the margin shrinks by as much). The bands added are "aiDeco_..." with the
        /// band their items came from in Tag (Snapshot). Runs after the logo, which takes the top band.
        /// </summary>
        static void SummaryBoxes(XtraReport r, List<XRControl> items, JObject op, ReportStyle style, int n, ApplyOutcome outcome)
        {
            float inch = r.Dpi;
            string script = r.ScriptsSource ?? "";
            var totals = new List<XRLabel>();
            foreach (XRControl c in items)
            {
                var l = c as XRLabel;
                if (l != null && IsGrandTotal(l, script)) { if (!totals.Contains(l)) totals.Add(l); }
                else outcome.Warnings.Add(c.Name + " got no summary box: it isn't one of the report's grand totals");
            }
            if (totals.Count > MaxSummaryBoxes)
            {
                outcome.Warnings.Add("only " + MaxSummaryBoxes + " summary boxes fit in a row: " + string.Join(", ", totals.Skip(MaxSummaryBoxes).Select(t => t.Name)) + " got none");
                totals = totals.Take(MaxSummaryBoxes).ToList();
            }
            if (totals.Count == 0)
            {
                outcome.Warnings.Add("no summary boxes: the report has no grand total to show in them");
                return;
            }

            // the captions, and where the list's column titles are
            List<string> asked = ((op["labels"] as JArray) ?? new JArray()).Select(t => t.Type == JTokenType.Null ? "" : (string)t).ToList();
            HashSet<string> words = ReportWords(r);
            var captions = new List<string>();
            var heads = new List<XRLabel>();            // each total's own column title
            var headRow = new List<XRLabel>();          // and the group titles over them
            for (int i = 0; i < totals.Count; i++)
            {
                List<XRLabel> over = ColumnTitles(r, totals[i]);
                if (over.Count > 0) heads.Add(over[over.Count - 1]);
                headRow.AddRange(over);
                string mine = i < asked.Count ? CleanText(asked[i]) : "";
                string titles = string.Join(" · ", over.Select(t => CleanText(t.Text)));
                bool ok = mine.Length > 0 && WordsOf(mine).All(word => words.Contains(word));
                if (mine.Length > 0 && !ok) outcome.Warnings.Add("the caption \"" + mine + "\" has words the report doesn't have: its column title is used instead");
                captions.Add(ok ? mine : titles);
            }
            float boxH = 0.56f * inch, padTop = 0.10f * inch, padBottom = 0.14f * inch, rowH = padTop + boxH + padBottom;
            float y0, x0, x1;
            Band target = TopRow(r, heads.Cast<XRControl>().ToList(), headRow.Cast<XRControl>().ToList(), rowH, "aiDeco_Boxes", n, out y0, out x0, out x1);
            int k = totals.Count;
            float gap = 0.12f * inch, w = (x1 - x0 - gap * (k - 1)) / k;
            string main = style?.MainColour ?? "#1F4A9A";
            Color fill = Colour(op["background"]) ?? ColorTranslator.FromHtml(ReportLooks.Tint(main, 0.975, 0.35));
            Color edge = ColorTranslator.FromHtml(ReportLooks.Tint(main, 0.86, 0.35));
            Color figures = Colour(op["colour"]) ?? Colour(main) ?? Color.Black;
            string family = !string.IsNullOrWhiteSpace(style?.Font) ? style.Font : FontFamily(totals[0]);
            float size = w >= 1.8f * inch ? 15 : w >= 1.4f * inch ? 13 : 11;
            target.HeightF = Math.Max(target.HeightF, y0 + rowH);
            for (int i = 0; i < k; i++)
            {
                float x = x0 + i * (w + gap), y = y0 + padTop, inset = 0.12f * inch;
                var cap = new XRLabel
                {
                    Name = "aiDeco_BoxCaption" + n + "_" + i, Text = captions[i].ToUpperInvariant(), BackColor = Color.Transparent, Borders = BorderSide.None,
                    ForeColor = ColorTranslator.FromHtml("#6B7280"), TextAlignment = TextAlignment.MiddleLeft, WordWrap = false, CanGrow = false, Padding = new PaddingInfo(0, 0, 0, 0)
                };
                var val = new XRLabel
                {
                    Name = "aiDeco_BoxValue" + n + "_" + i, Tag = totals[i].Name, BackColor = Color.Transparent, Borders = BorderSide.None, ForeColor = figures,
                    TextAlignment = TextAlignment.MiddleLeft, WordWrap = false, CanGrow = false, Padding = new PaddingInfo(0, 0, 0, 0)
                };
                CopyTotal(totals[i], val);
                var box = new XRShape
                {
                    Name = "aiDeco_Box" + n + "_" + i, Shape = new ShapeRectangle { Fillet = 14 }, FillColor = fill, ForeColor = edge, LineWidth = 1
                };
                SetFont(cap, family, FitSize(cap.Text, family, 7.5f, w - 2 * inset, inch), true, false);     // a long caption gets smaller, down to 6 pt
                SetFont(val, family, size, true, false);
                // sized and placed before they join the band: a band grows to fit an item at its starting size
                cap.SizeF = new SizeF(w - 2 * inset, 0.16f * inch);
                cap.LocationF = new PointF(x + inset, y + 0.07f * inch);
                val.SizeF = new SizeF(w - 2 * inset, 0.26f * inch);
                val.LocationF = new PointF(x + inset, y + 0.24f * inch);
                box.SizeF = new SizeF(w, boxH);
                box.LocationF = new PointF(x, y);
                target.Controls.Add(cap);
                target.Controls.Add(val);
                target.Controls.Add(box);          // the last of a band is drawn first: behind its texts
            }
            target.HeightF = Math.Max(target.HeightF, y0 + rowH);
        }

        /// <summary>
        /// Where a row printed ONCE at the top of page 1 goes - between the title and the list's column titles (the summary
        /// boxes' rule, 6-Nov-2026; the charts of an uploaded report use it too, 20-Nov-2026): heads are the column titles the
        /// row belongs over (headRow: those with the group titles over them); they tell the band of the list's header. In the
        /// report header when the column titles are in the page header below the title; when the title and the column titles
        /// share the page header, the column titles (and what is below them) move to a group header that repeats on every page
        /// and the row goes in a group header ("rowName" + n) printed once before it; column titles in the top margin move to a
        /// page header (the margin shrinks by as much). Room for rowH is made where needed (set the band's height after adding
        /// the row's items). y0: the row's top in the band; x0..x1: across the list (the page's width when it is much narrower).
        /// </summary>
        static Band TopRow(XtraReport r, List<XRControl> heads, List<XRControl> headRow, float rowH, string rowName, int n, out float y0, out float x0, out float x1)
        {
            float inch = r.Dpi;
            Band tb = heads.GroupBy(h => h.Band).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            if (tb != null && tb.Parent != r) tb = null;        // a nested list's: the row goes in the report header
            float yT = tb == null ? 0 : headRow.Where(h => h.Band == tb).Min(h => AbsBounds(h).Top);
            float tol = 0.06f * inch;
            // the header row starts with the highest item crossing its top (ORG. UNIT and S/N beside the group titles)
            for (bool higher = tb != null; higher;)
            {
                higher = false;
                foreach (XRControl c in tb.Controls.Cast<XRControl>().Where(c => !(c is Band) && c.Visible && !IsDeco(c)))
                {
                    if (c.TopF < yT - tol && c.BottomF > yT + tol) { yT = c.TopF; higher = true; }
                }
            }

            // across the list: from the leftmost to the rightmost of its header row (lines too) and rows - the page's width when
            // they are much narrower
            List<RectangleF> span = heads.Select(h => AbsBounds(h))
                .Concat(tb == null ? Enumerable.Empty<RectangleF>() : tb.Controls.Cast<XRControl>().Where(c => !(c is Band) && c.Visible && !IsDeco(c) && c.BottomF > yT + tol).Select(c => AbsBounds(c)))
                .Concat(r.Bands.OfType<DetailBand>().SelectMany(db => BandControls(db)).Where(c => c.Visible && !IsDeco(c) && !(c is XRLine)).Select(c => AbsBounds(c))).ToList();

            int maxLevel = r.Bands.OfType<GroupHeaderBand>().Select(g => g.Level).DefaultIfEmpty(-1).Max();
            Band target;
            bool pageHeaderHasContent = r.Bands.OfType<PageHeaderBand>().Any(ph => BandControls(ph).Any(c => c.Visible));
            if (tb is PageHeaderBand && tb.Controls.Cast<XRControl>().Any(c => !(c is Band) && !IsDeco(c) && c.Visible && c.BottomF <= yT + tol))
            {
                // the title and the column titles share the page header
                var titles = new GroupHeaderBand { Name = "aiDeco_Titles" + n, Level = maxLevel + 1, RepeatEveryPage = true, Tag = tb.Name };
                MoveBelow(r, tb, titles, yT, tol);
                target = new GroupHeaderBand { Name = rowName + n, Level = maxLevel + 2, HeightF = 0 };
                r.Bands.Add(target);
                y0 = 0;
            }
            else if (tb is TopMarginBand)
            {
                // column titles in the top margin print above every band
                Band to = r.Bands.OfType<PageHeaderBand>().Any()
                    ? (Band)new GroupHeaderBand { Name = "aiDeco_Titles" + n, Level = maxLevel + 1, RepeatEveryPage = true, Tag = tb.Name }
                    : new PageHeaderBand { Name = "aiDeco_PageHeader" + n, Tag = tb.Name };
                MoveBelow(r, tb, to, yT, tol);
                target = ReportHeaderOf(r, n);
                y0 = ContentBottom(target);
            }
            else if (tb is ReportHeaderBand)
            {
                // the column titles print once, in the report header: the row goes right above them
                tb.HeightF += rowH;
                foreach (XRControl c in tb.Controls.Cast<XRControl>().Where(c => !(c is Band) && c.TopF >= yT - tol).ToList()) c.TopF += rowH;
                target = tb;
                y0 = Math.Max(0, yT - tol);
            }
            else if (tb is GroupHeaderBand && pageHeaderHasContent)
            {
                // the column titles print with each group, under a title in the page header: a header printed once, before the first group
                target = new GroupHeaderBand { Name = rowName + n, Level = maxLevel + 1, HeightF = 0 };
                r.Bands.Add(target);
                y0 = 0;
            }
            else
            {
                target = ReportHeaderOf(r, n);
                y0 = ContentBottom(target);
            }

            float usable = UsableWidth(r);
            x0 = span.Count == 0 ? 0 : Math.Max(0, span.Min(b => b.Left));
            x1 = span.Count == 0 ? usable : Math.Min(usable, span.Max(b => b.Right));
            if (x1 - x0 < 0.5f * usable) { x0 = 0; x1 = usable; }
            return target;
        }

        // ------------------------------------------------------------------------------------------------ charts of an uploaded report
        // Round 3 of the charts (20-Nov-2026, the user's pick: uploaded reports get charts too, in the chat). The chat's "charts"
        // operation with bound: true - the program's own, never the AI's - puts charts at the top of page 1 that count columns
        // of the rows the report has when it PRINTS (DataReportBuilder.BoundChart: its script loads them from the database).
        // The chat's picture has made-up rows, so its charts count those.

        /// <summary>A column of an uploaded report a chart can count: the field as the site's printer binds it ("FIELD" of
        /// "TABLE.FIELD"), its column title, and whether "Add charts" offers it as a button (Suggest: codes and descriptions -
        /// not IDs, names, dates, numbers, contact details or remarks).</summary>
        public sealed class ChartColumn
        {
            public string Field;
            public string Title;
            /// <summary>The title as the report prints it (26-Nov-2026: the chat may write a shortened one out in full in Title).</summary>
            public string PrintedTitle;
            /// <summary>The report prints no title over it: Title is the field's own words ("Cust Code").</summary>
            public bool Untitled;
            public bool Suggest;
            internal XRLabel Item;
            internal List<XRControl> Titles = new List<XRControl>();
        }

        /// <summary>
        /// The columns of an uploaded report a chart can count: the fields printed in the main report's group headers and
        /// detail band (not a nested list's), bound straight to a field of the report's data - not filled by its script, not a
        /// calculated field, not a total - each once, top to bottom and left to right, with its column title.
        /// </summary>
        public static List<ChartColumn> ChartColumns(XtraReport r)
        {
            // a report template from the Adhoc Query (2-Dec-2026): its list is a nested band, not the main report's detail band
            if (IsQueryTemplate(r)) return TemplateListColumns(r);
            var list = new List<ChartColumn>();
            string script = r.ScriptsSource ?? "";
            string live = LiveScript(script);
            var calculated = new HashSet<string>(r.CalculatedFields.Cast<CalculatedField>().Select(f => f.Name ?? ""), StringComparer.OrdinalIgnoreCase);
            float row = 0.3f * r.Dpi;
            IEnumerable<Band> bands = r.Bands.OfType<GroupHeaderBand>().Where(g => !IsDecoBand(g)).OrderByDescending(g => g.Level).Cast<Band>()
                                       .Concat(r.Bands.OfType<DetailBand>());
            HashSet<XRControl> fieldLabels = FieldLabels(r);
            foreach (Band b in bands)
            {
                foreach (XRLabel l in BandControls(b).OfType<XRLabel>().Where(x => !IsDeco(x))
                                                     .OrderBy(x => Math.Round(AbsBounds(x).Top / row)).ThenBy(x => AbsBounds(x).Left).ToList())
                {
                    // what the item prints: its field - or, when the report's script writes its text, the one column of the rows
                    // the script shows there as it is (old reports: txtBankCD.text = Convert.ToString(GetCurrentColumnValue("BANK_CODE")));
                    // a value the script works out (lblSts = "Permanent" for NA) can't be counted
                    string field = FilledByScript(l, script) ? ScriptColumn(l.Name, live) : BoundField(l);
                    if (field == null || calculated.Contains(field) || SummaryRunningOf(l) != "None") continue;
                    if (list.Any(c => string.Equals(c.Field, field, StringComparison.OrdinalIgnoreCase))) continue;
                    List<XRControl> titles = ChartTitlesOver(r, l, fieldLabels);
                    string title = titles.Count > 0 ? CaptionText(titles[titles.Count - 1]).TrimEnd(':').Trim() : "";
                    bool untitled = title.Length == 0 || title.Length > 40 || !Regex.IsMatch(title, @"\p{L}");
                    if (untitled) title = FieldWords(field);
                    list.Add(new ChartColumn { Field = field, Title = title, PrintedTitle = title, Untitled = untitled, Suggest = WorthCounting(field, title), Item = l, Titles = titles });
                }
            }
            return list;
        }

        // ------------------------------------------------------------------------- report templates from the Adhoc Query (charts)
        // 2-Dec-2026 (the user: "go ahead with the build"): a report template (QueryReportTemplate) has no rows inside - its script
        // fetches them when it prints and hands them to its list, the nested band aiList, and (AqFeedCharts, in templates made
        // from 2-Dec-2026 ~2 pm) to every chart without rows of its own. AI Pal charts its list's columns; the charts go where the
        // lightbulb puts its own (DataReportBuilder.AddBoundCharts).
        const string QueryTemplateMark = "AqTemplate_BeforePrint";
        const string QueryTemplateFeedsCharts = "AqFeedCharts(xr, dt)";

        /// <summary>What AI Pal needs to know of an uploaded report template from the Adhoc Query: whether its script feeds charts
        /// added later (templates made before 2-Dec-2026 ~2 pm don't - such a chart would print empty) and the charts it has, with
        /// their titles (what "charts now" starts from).</summary>
        public sealed class QueryTemplateFacts
        {
            public bool FeedsCharts;
            public List<KeyValuePair<DataReportChart, string>> Charts = new List<KeyValuePair<DataReportChart, string>>();
        }

        /// <summary>Whether the report is a report template from the Adhoc Query (its script is QueryReportTemplate's).</summary>
        public static bool IsQueryTemplate(XtraReport r)
        {
            return (r?.ScriptsSource ?? "").Contains(QueryTemplateMark);
        }

        /// <summary>QueryTemplateFacts of a report file; null when it isn't a report template from the Adhoc Query (or can't be opened).</summary>
        public static QueryTemplateFacts QueryTemplate(byte[] repx, IEnumerable<string> trustedFolders)
        {
            if (repx == null || Encoding.UTF8.GetString(repx).IndexOf(QueryTemplateMark, StringComparison.Ordinal) < 0) return null;
            try
            {
                XtraReport r = Open(repx, trustedFolders);
                if (!IsQueryTemplate(r)) return null;
                return new QueryTemplateFacts { FeedsCharts = r.ScriptsSource.Contains(QueryTemplateFeedsCharts), Charts = DataReportBuilder.BoundChartsIn(r) };
            }
            catch (Exception)
            {
                return null;
            }
        }

        // A report template's columns: its list's (DataReportBuilder.ListBand - the column titles in the table aiTitles, the values
        // in aiValues, cell by cell), each value cell's field under its column title. A details page (one record a page) has none.
        static List<ChartColumn> TemplateListColumns(XtraReport r)
        {
            var list = new List<ChartColumn>();
            var titles = r.FindControl("aiTitles", true) as XRTable;
            var values = r.FindControl("aiValues", true) as XRTable;
            if (values == null || values.Rows.Count == 0) return list;
            XRTableRow head = titles != null && titles.Rows.Count > 0 ? titles.Rows[0] : null;
            XRTableRow row = values.Rows[0];
            for (int i = 0; i < row.Cells.Count; i++)
            {
                XRTableCell cell = row.Cells[i];
                string field = BoundField(cell);
                if (field == null || list.Any(c => string.Equals(c.Field, field, StringComparison.OrdinalIgnoreCase))) continue;
                XRTableCell over = head != null && i < head.Cells.Count ? head.Cells[i] : null;
                string title = over != null ? CaptionText(over).Trim() : "";
                bool untitled = title.Length == 0 || title.Length > 40 || !Regex.IsMatch(title, @"\p{L}");
                if (untitled) title = FieldWords(field);
                list.Add(new ChartColumn
                {
                    Field = field, Title = title, PrintedTitle = title, Untitled = untitled, Suggest = WorthCounting(field, title), Item = cell,
                    Titles = over != null ? new List<XRControl> { over } : new List<XRControl>()
                });
            }
            return list;
        }

        /// <summary>ChartColumns of a report file (an uploaded original); empty when it can't be opened.</summary>
        public static List<ChartColumn> ChartColumns(byte[] repx, IEnumerable<string> trustedFolders)
        {
            try
            {
                return repx == null ? new List<ChartColumn>() : ChartColumns(Open(repx, trustedFolders));
            }
            catch (Exception)
            {
                return new List<ChartColumn>();
            }
        }

        // The titles over a column of the list, top first (a group title, then the column's own): as ColumnTitles finds them,
        // among plain captions and rich text - old reports have their column titles in rich text (Staff Profile; its "Page"
        // caption at the top right stands over the last column, but the column's own rich-text title is lower, so it wins).
        // 25-Nov-2026 (the user's Debtors Detail Aging upload: its customer header is a block of "Label : value" lines - Contact
        // Person, Tel, Credit Term, Credit Limit - and the chart button "Credit Term" counted the customer code): a caption that
        // labels a field on its own line is that field's title and never a column title; in the value's own band a caption counts
        // only above it, never below; and a field of a group's header on a "Label : value" line takes a column title of the list
        // only when it stands right under it.
        static List<XRControl> ChartTitlesOver(XtraReport r, XRLabel value, HashSet<XRControl> fieldLabels)
        {
            RectangleF t = AbsBounds(value);
            float tol = 0.03f * r.Dpi, usable = UsableWidth(r);
            Band home = value.Band;
            var bands = new List<Band>();
            bands.AddRange(r.Bands.OfType<GroupHeaderBand>().OrderBy(g => g.Level));
            bands.AddRange(r.Bands.OfType<PageHeaderBand>());
            bands.AddRange(r.Bands.OfType<ReportHeaderBand>());
            bands.AddRange(r.Bands.OfType<TopMarginBand>());
            bool formLine = false;
            if (home is GroupHeaderBand)
            {
                // its own label on its line: "Credit Term : [credit term]"
                XRControl label = LineLabel(home, value);
                if (label != null) return new List<XRControl> { label };
                // right beside a ":" with no label of its own (the aging report's "CUST_CODE : CUST_NAME"): only a caption above it
                // in its band - the list's column titles under the header aren't its
                if (BesideColon(home, value)) return TitlesIn(r, home, value, t, tol, usable, fieldLabels);
                // further along a "Label : value" line (RPA-CLM-TRNS-DETL's "Org Unit: [code] [description]" - the description
                // spans several columns): a column title only when it stands right over it (RP_PAYR_ONE_TIME_WEB_DA's "Run No. :
                // [run] [division]" - the division under the Division column title)
                formLine = FormLine(home, value);
            }
            // a band the summary boxes added holds the column titles they moved (aiDeco_Titles): looked in too - its own new
            // items are no captions (IsCaption)
            foreach (Band b in bands)
            {
                List<XRControl> found = TitlesIn(r, b, value, t, tol, usable, fieldLabels);
                if (found.Count == 0) continue;
                if (!formLine || b == home) return found;
                RectangleF own = AbsBounds(found[found.Count - 1]);
                return Math.Abs(own.Left - t.Left) <= 0.1f * r.Dpi && t.Width <= 2 * own.Width ? found : new List<XRControl>();
            }
            return new List<XRControl>();
        }

        // Whether an item's line in its band is a "Label : value" line: a ":" stands on it, alone or ending a caption
        static bool FormLine(Band b, XRControl item)
        {
            RectangleF a = AbsBounds(item);
            float mid = a.Top + a.Height / 2;
            return BandControls(b).Any(c => c != item && c.Visible && c.Controls.Count == 0 &&
                                            ((IsPunctuation(c) && CaptionText(c).Contains(":")) || (IsCaption(c) && CaptionText(c).TrimEnd().EndsWith(":"))) &&
                                            Math.Abs(AbsBounds(c).Top + AbsBounds(c).Height / 2 - mid) <= Math.Max(AbsBounds(c).Height, a.Height) / 2);
        }

        // The titles over a value in one band, top first (a group title, then the column's own): the captions across it - not a
        // field's label ("Credit Term :"), and in the value's own band only those above it - the lowest one its own.
        static List<XRControl> TitlesIn(XtraReport r, Band b, XRLabel value, RectangleF t, float tol, float usable, HashSet<XRControl> fieldLabels)
        {
            bool home = b == value.Band;
            List<XRControl> over = BandControls(b).Where(c => IsCaption(c) && !fieldLabels.Contains(c) && Across(AbsBounds(c), t) &&
                                                              AbsBounds(c).Width <= 3.5f * Math.Max(t.Width, 0.4f * r.Dpi) &&
                                                              (!home || AbsBounds(c).Bottom <= t.Top + tol)).ToList();
            if (over.Count == 0) return new List<XRControl>();
            XRControl own = over.OrderByDescending(c => AbsBounds(c).Bottom).ThenBy(c => Math.Abs(AbsBounds(c).Width - t.Width)).First();
            RectangleF ob = AbsBounds(own);
            float mid = t.Left + t.Width / 2;
            XRControl group = BandControls(b).Where(c => c != own && IsCaption(c) && !fieldLabels.Contains(c))
                .Select(c => new { c, at = AbsBounds(c) })
                .Where(x => x.at.Bottom <= ob.Top + tol && ob.Top - x.at.Bottom <= 0.10f * r.Dpi && x.at.Width < 0.6f * usable &&
                            Math.Abs(x.at.Left + x.at.Width / 2 - mid) < Math.Max(ob.Width, t.Width))
                .OrderBy(x => Math.Abs(x.at.Left + x.at.Width / 2 - mid)).Select(x => x.c).FirstOrDefault();
            return group == null ? new List<XRControl> { own } : new List<XRControl> { group, own };
        }

        // The items of a band on the same line as an item, nearest first, to its left (toLeft) or right - past what is only
        // punctuation (the ":" between a label and its field); a table cell holding items of its own is looked through (its
        // items count: RPA-TRG-REC-SUMMARY's column titles are labels inside the header row's cells)
        static List<XRControl> OnLine(Band b, XRControl item, bool toLeft, bool pastPunctuation = true)
        {
            RectangleF a = AbsBounds(item);
            float mid = a.Top + a.Height / 2;
            return BandControls(b).Where(c => c != item && c.Visible && !IsDeco(c) && !(c is XRLine) && !(c is XRShape) && c.Controls.Count == 0)
                .Select(c => new { c, at = AbsBounds(c) })
                .Where(x => Math.Abs(x.at.Top + x.at.Height / 2 - mid) <= Math.Max(x.at.Height, a.Height) / 2 &&
                            (toLeft ? x.at.Right <= a.Left + 1 : x.at.Left >= a.Right - 1))
                .OrderBy(x => toLeft ? a.Left - x.at.Right : x.at.Left - a.Right)
                .Select(x => x.c).Where(c => !pastPunctuation || !IsPunctuation(c)).ToList();
        }

        static bool IsPunctuation(XRControl c)
        {
            string text = c is XRLabel && c.DataBindings.Count == 0 && c.ExpressionBindings.Count == 0 ? CaptionText(c) : null;
            return text != null && text.Length > 0 && Regex.IsMatch(text, @"^[\p{P}\p{S}\s]+$");
        }

        // The captions that label a field on their line ("Credit Term : 30 days": the first item to the caption's right on that
        // line, past the ":", prints a value), in the bands titles are looked for in - worked out once per report (ChartColumns)
        static HashSet<XRControl> FieldLabels(XtraReport r)
        {
            var set = new HashSet<XRControl>();
            string script = r.ScriptsSource ?? "";
            foreach (Band b in r.Bands.Cast<Band>().Where(b => b is GroupHeaderBand || b is PageHeaderBand || b is ReportHeaderBand || b is TopMarginBand))
                foreach (XRControl c in BandControls(b).Where(IsCaption).ToList())
                {
                    XRControl next = OnLine(b, c, false).FirstOrDefault();
                    if (next != null && !IsCaption(next) && PrintsValue(next, script)) set.Add(c);
                }
            return set;
        }

        // An item that prints a value: the page number or date, or text bound to the data or written by the report's script -
        // not an empty placeholder
        static bool PrintsValue(XRControl c, string script)
        {
            if (c is XRPageInfo) return true;
            if (!(c is XRLabel || c is XRRichText)) return false;
            return c.DataBindings.Count > 0 || c.ExpressionBindings.Count > 0 || FilledByScript(c, script) ||
                   (c is XRLabel && SummaryRunningOf((XRLabel)c) != "None");
        }

        // Whether an item stands right beside a ":" on its line - before it (a key: "CUST_CODE :") or after it (": CUST_NAME")
        static bool BesideColon(Band b, XRControl item)
        {
            XRControl left = OnLine(b, item, true, false).FirstOrDefault(), right = OnLine(b, item, false, false).FirstOrDefault();
            return (left != null && IsPunctuation(left) && CaptionText(left).Contains(":")) || (right != null && IsPunctuation(right) && CaptionText(right).Contains(":"));
        }

        // A field's own label on its line, to its left ("Credit Term :" before the credit term), or null
        static XRControl LineLabel(Band b, XRControl value)
        {
            XRControl before = OnLine(b, value, true).FirstOrDefault();
            return before != null && IsCaption(before) ? before : null;
        }

        // A caption: a plain one (not data), or rich text with words in it and no data of its own - not a placeholder that
        // only carries the item's name ("tableCell1": the script writes the title when it prints)
        static bool IsCaption(XRControl c)
        {
            if (IsDeco(c) || !c.Visible) return false;
            string text = CaptionText(c);
            if (text.Length == 0 || string.Equals(text, c.Name, StringComparison.OrdinalIgnoreCase) ||
                Regex.IsMatch(text, @"^(xr)?(label|table ?cell|cell|lbl|txt|rich ?text)\d*$", RegexOptions.IgnoreCase)) return false;
            if (c is XRRichText) return c.DataBindings.Count == 0 && c.ExpressionBindings.Count == 0;
            var l = c as XRLabel;
            return l != null && !LooksLikeData(l);
        }

        // What a caption says: a label's text, or rich text's words
        static string CaptionText(XRControl c)
        {
            try
            {
                return CleanText(c.Text);
            }
            catch (Exception)
            {
                return "";
            }
        }

        // The field an item prints, as the site's printer binds it: "FIELD" of a "TABLE.FIELD" binding or a plain "[FIELD]"
        // expression; null for anything else (a formula, a summary of its own).
        static string BoundField(XRLabel l)
        {
            XRBinding b = l.DataBindings.Cast<XRBinding>().FirstOrDefault(x => x.PropertyName == "Text");
            string f = b?.DataMember;
            if (string.IsNullOrEmpty(f))
            {
                ExpressionBinding e = l.ExpressionBindings.Cast<ExpressionBinding>().FirstOrDefault(x => x.PropertyName == "Text");
                Match m = e == null ? Match.Empty : Regex.Match(e.Expression ?? "", @"^\s*\[([^\[\]]+)\]\s*$");
                if (!m.Success) return null;
                f = m.Groups[1].Value;
            }
            int dot = f.LastIndexOf('.');
            f = (dot >= 0 ? f.Substring(dot + 1) : f).Trim();
            return Regex.IsMatch(f, @"^[A-Za-z_][A-Za-z0-9_]*$") ? f : null;
        }

        // The one column of the rows a script shows in an item as it is - every "<item>.text = ..." line of the script shows the
        // same column, at most wrapped in Convert.ToString / CStr / UCase / Trim / String.Format("{0:...}", ...) - else null.
        static string ScriptColumn(string item, string script)
        {
            if (string.IsNullOrEmpty(item)) return null;
            string found = null;
            foreach (string raw in (script ?? "").Replace("\r", "").Split('\n'))
            {
                Match m = Regex.Match(raw.Trim(), @"^(?:Me\.|this\.)?" + Regex.Escape(item) + @"\.text\s*=(?!=)\s*(.+?)\s*;?\s*$", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                string field = ShownColumn(m.Groups[1].Value);
                if (field == null || (found != null && !string.Equals(found, field, StringComparison.OrdinalIgnoreCase))) return null;
                found = field;
            }
            return found;
        }

        static string ShownColumn(string rhs)
        {
            string e = rhs ?? "";
            MatchCollection cols = Regex.Matches(e, @"(?:Me\.|this\.)?GetCurrentColumnValue\s*\(\s*""(\w+)""\s*\)", RegexOptions.IgnoreCase);
            if (cols.Count != 1) return null;
            string rest = Regex.Replace(e.Remove(cols[0].Index, cols[0].Length).Insert(cols[0].Index, "\u0001"), @"\s+", "");
            for (string before = null; before != rest;)
            {
                before = rest;
                rest = Regex.Replace(rest, @"(?:Convert\.ToString|CStr|UCase|LCase|Trim|LTrim|RTrim)\(\u0001\)", "\u0001", RegexOptions.IgnoreCase);
                rest = Regex.Replace(rest, @"String\.Format\(""\{0(?::[^""{}]*)?\}"",\u0001\)", "\u0001", RegexOptions.IgnoreCase);
                rest = Regex.Replace(rest, @"\u0001\.(?:ToString|Trim|ToUpper|ToLower)\(\)", "\u0001", RegexOptions.IgnoreCase);
                rest = Regex.Replace(rest, @"(?<![\w.])\(\u0001\)", "\u0001");      // bare brackets, not a wrapper's
            }
            return rest == "\u0001" ? cols[0].Groups[1].Value : null;
        }

        // "RACE_DESC" -> "Race Desc"
        static string FieldWords(string field)
        {
            return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Regex.Replace(field ?? "", @"[_\-]+", " ").Trim().ToLowerInvariant());
        }

        // Words in a field or a title that say what its values are. A chart counts how many rows have each value: worth it for
        // codes and descriptions (Gender, Race, Department, Status), not for values nearly every row has its own of.
        static readonly HashSet<string> CategoryWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CODE", "CD", "DESC", "TYPE", "STS", "STATUS", "CAT", "CATEGORY", "GRADE", "SEX", "GENDER", "RACE", "NAT", "NATIONALITY", "CITZ", "CITIZENSHIP",
            "RLGN", "RELIGION", "MARITAL", "DEPT", "DEPARTMENT", "ORG", "ORGANISATION", "ORGANIZATION", "DIV", "DIVISION", "SECT", "SECTION", "BRANCH", "LOC",
            "LOCATION", "CTY", "CITY", "COUNTRY", "QUAL", "QUALIFICATION", "LEVEL", "CLASS", "GROUP", "GRP", "SCH", "SCHEME", "APPT", "APPOINTMENT",
            "DESIGNATION", "DESG", "POSITION", "JOB", "MODE", "KIND"
        };
        static readonly HashSet<string> NotCountedWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // ids and numbers of records
            "ID", "NRIC", "IC", "PASSPORT", "NO", "SNO", "SN", "SERIAL", "REF",
            // names
            "NAME",
            // dates
            "DATE", "DT", "DTE", "DOB", "TIME",
            // numbers
            "AMT", "AMOUNT", "SALARY", "TOTAL", "TOT", "BAL", "BALANCE", "RATE", "HRS", "HR", "HOURS", "HOUR", "DAYS", "DAY", "DUR", "DURATION", "QTY",
            "AGE", "YR", "YRS", "YEARS", "MONTHS", "COUNT", "CNT", "NUM", "CPF", "GROSS", "NET", "PCT", "PERCENT", "SCORE", "POINTS", "MARKS",
            "FEE", "FEES", "COST", "PRICE", "REFUND", "CLAIM", "ALLW", "ALLOWANCE", "PAY", "WAGE", "WAGES", "DEDUCT", "DEDUCTION", "ARREAR", "ARREARS",
            "AC", "ACCOUNT", "ACCT",
            "MINS", "MINUTES",
            // contact details
            "ADDR", "ADDRESS", "BLDG", "BLK", "FLR", "FLOOR", "ST", "STREET", "POSTAL", "PHONE", "HDPH", "HP", "TEL", "FAX", "EMAIL", "MOBILE", "CONTACT",
            // remarks
            "RMK", "REMARK", "REMARKS", "NOTE", "NOTES", "REASON", "COMMENT", "COMMENTS"
        };

        // The field's own words decide first (EMPE_ID under a misplaced "Organisation Unit" title is still an id), then the title's.
        // (Also Print's own pick of count tables when the AI doesn't answer, 25-Nov-2026: QueryReportDesign.GroupColumns.)
        internal static bool WorthCounting(string field, string title)
        {
            List<string> own = Regex.Split(field ?? "", @"[^A-Za-z]+").Where(w => w.Length > 0).ToList();
            if (own.Any(CategoryWords.Contains)) return true;
            if (own.Any(NotCountedWords.Contains)) return false;
            List<string> words = Regex.Split(title ?? "", @"[^A-Za-z]+").Where(w => w.Length > 0).ToList();
            if (words.Any(CategoryWords.Contains)) return true;
            return !words.Any(NotCountedWords.Contains);
        }

        /// <summary>
        /// The charts of an uploaded report (the "charts" operation with bound: true, see above): each counts its column of the
        /// rows the report has when it prints. They go at the top of page 1, printed once: under the summary boxes when the
        /// report has them, else where the boxes would go (TopRow) - between the title and the column titles. Two side by side in
        /// a block as wide as a portrait page's content (one alone: bars that wide, a pie half of it in the middle; a wider page
        /// fits more in a row), titled "By <column title>" in the main colour (the operation's, else the house style's). Named
        /// aiChart0.. in their order (the editor's keys); a column the report doesn't print, or a kind it can't have (a line),
        /// is left out with a warning (ChartsWarning).
        /// </summary>
        static void BoundCharts(XtraReport r, JObject op, ReportStyle style, int n, ApplyOutcome outcome)
        {
            RemoveBoundCharts(r);
            List<ChartColumn> columns = ChartColumns(r);
            var charts = new List<KeyValuePair<DataReportChart, ChartColumn>>();
            var titles = new List<string>();
            foreach (JObject c in (op["charts"] as JArray ?? new JArray()).OfType<JObject>())
            {
                DataReportChart chart = DataReportBuilder.ChartOf((string)c["field"], (string)c["kind"], (string)c["colour"]);
                if (chart == null) continue;
                if (!DataReportBuilder.IsBoundChartKind(chart.Kind))
                {
                    outcome.Warnings.Add(ChartsWarning + "a " + chart.Kind + " chart can't go on this report");
                    continue;
                }
                ChartColumn col = columns.FirstOrDefault(x => string.Equals(x.Field, chart.Field, StringComparison.OrdinalIgnoreCase));
                if (col == null)
                {
                    outcome.Warnings.Add(ChartsWarning + chart.Field + " is not a column the report prints");
                    continue;
                }
                if (charts.Any(x => x.Value == col)) continue;
                string label = CleanText((string)c["label"]);
                charts.Add(new KeyValuePair<DataReportChart, ChartColumn>(chart, col));
                titles.Add(label.Length > 0 ? label : "By " + col.Title);
            }
            if (charts.Count == 0) return;

            float inch = r.Dpi;
            float h = 2.4f * inch, gap = 0.24f * inch, after = 0.14f * inch, padTop = 0.12f * inch, padBottom = 0.16f * inch;
            Color main = (Colour(op["main"]) ?? Colour(style?.MainColour)) ?? ColorTranslator.FromHtml("#1F4A9A");
            string font = !string.IsNullOrWhiteSpace(style?.Font) ? style.Font : FontFamily(charts[0].Value.Item) ?? "Tahoma";

            // a report template from the Adhoc Query (2-Dec-2026): the charts go where the lightbulb puts its own, a Charts section
            // at the foot of the report header (the ones it had came off above, with RemoveBoundCharts)
            if (IsQueryTemplate(r))
            {
                if (!DataReportBuilder.AddBoundCharts(r, charts.Select(x => x.Key).ToList(), titles, main))
                    outcome.Warnings.Add(ChartsWarning + "the report template has no report header to put them in");
                return;
            }

            // where: under the summary boxes, else where they would go (between the title and the column titles)
            List<XRControl> boxes = AllNonBand(r).Where(c => Regex.IsMatch(c.Name ?? "", @"^aiDeco_Box(Value|Caption)?\d")).ToList();
            Band boxesBand = boxes.Count > 0 ? boxes[0].Band : null;
            var heads = new List<XRControl>();
            var headRow = new List<XRControl>();
            // between the title and the LIST's column titles: when a chart counts a field of a group's header, the titles over the
            // list's own columns (the detail band's) say where those are - the field has none of them over it (25-Nov-2026: the
            // aging report's credit term, in the customer's header, put its chart under the column titles)
            List<List<XRControl>> over = charts.All(x => InListRows(r, x.Value.Item)) ? new List<List<XRControl>>() : ListTitles(r);
            if (over.Count == 0) over = charts.Select(x => x.Value.Titles).ToList();
            foreach (List<XRControl> above in over)
            {
                if (above.Count > 0) heads.Add(above[above.Count - 1]);
                headRow.AddRange(above);
            }
            float x0, x1;
            if (boxesBand != null)
            {
                x0 = boxes.Where(c => c.Band == boxesBand).Min(c => AbsBounds(c).Left);
                x1 = boxes.Where(c => c.Band == boxesBand).Max(c => AbsBounds(c).Right);
            }
            else
            {
                RectangleF? listSpan = SpanOfList(r, heads);
                x0 = listSpan.HasValue ? listSpan.Value.Left : 0;
                x1 = listSpan.HasValue ? listSpan.Value.Right : UsableWidth(r);
            }

            // two side by side in a block a portrait page's content wide; a wider page fits more in a row
            float block = Math.Min(x1 - x0, 7.5f * inch);
            float slot = (block - gap) / 2;
            int per = Math.Max(2, (int)Math.Floor((x1 - x0 + gap) / (slot + gap)));
            int count = charts.Count;
            int rows = (count + per - 1) / per;
            float rowsH = padTop + rows * h + (rows - 1) * after + padBottom;

            Band target;
            float y0;
            if (boxesBand != null)
            {
                // under the boxes: what stands below them in their band moves down by the charts' room (the band's new height
                // worked out first and set once: a band grows by itself when an item moves past its foot)
                target = boxesBand;
                y0 = boxes.Where(c => c.Band == boxesBand).Max(c => AbsBounds(c).Bottom);
                float height = target.HeightF + rowsH;
                foreach (XRControl c in target.Controls.Cast<XRControl>().Where(c => !(c is Band) && c.TopF >= y0 - 0.01f * inch).ToList()) c.TopF += rowsH;
                target.HeightF = height;
            }
            else
            {
                float tx0, tx1;
                target = TopRow(r, heads, headRow, rowsH, "aiDeco_Charts", n, out y0, out tx0, out tx1);
            }

            for (int i = 0; i < count; i++)
            {
                DataReportChart chart = charts[i].Key;
                int line = i / per, at = i % per;
                bool alone = per == 2 && i == count - 1 && count % 2 == 1;
                float y = y0 + padTop + line * (h + after);
                RectangleF place = alone
                    ? (chart.Kind == "pie" ? new RectangleF(x0 + (block - slot) / 2, y, slot, h) : new RectangleF(x0, y, block, h))
                    : new RectangleF(x0 + at * (slot + gap), y, slot, h);
                target.Controls.Add(DataReportBuilder.BoundChart("aiChart" + i, charts[i].Value.Field, chart.Kind, chart.Colour, titles[i], main, font, place));
            }
            target.HeightF = Math.Max(target.HeightF, y0 + rowsH);
        }

        // Whether an item prints in the list's rows (the main report's detail band)
        static bool InListRows(XtraReport r, XRControl item)
        {
            return item != null && item.Band is DetailBand && r.Bands.Contains(item.Band);
        }

        // The titles over each item of the list's rows (the main report's detail band), as ChartColumns finds a column's titles
        static List<List<XRControl>> ListTitles(XtraReport r)
        {
            HashSet<XRControl> fieldLabels = FieldLabels(r);
            return r.Bands.OfType<DetailBand>().SelectMany(b => BandControls(b)).OfType<XRLabel>().Where(l => l.Visible && !IsDeco(l))
                    .Select(l => ChartTitlesOver(r, l, fieldLabels)).Where(t => t.Count > 0).ToList();
        }

        // Across the list, as TopRow measures it: from the leftmost to the rightmost of its column titles and rows - the page's
        // width when they are much narrower; null when nothing tells.
        static RectangleF? SpanOfList(XtraReport r, List<XRControl> heads)
        {
            List<RectangleF> span = heads.Select(x => AbsBounds(x))
                .Concat(r.Bands.OfType<DetailBand>().SelectMany(db => BandControls(db)).Where(c => c.Visible && !IsDeco(c) && !(c is XRLine)).Select(c => AbsBounds(c))).ToList();
            if (span.Count == 0) return null;
            float usable = UsableWidth(r);
            float x0 = Math.Max(0, span.Min(b => b.Left)), x1 = Math.Min(usable, span.Max(b => b.Right));
            if (x1 - x0 < 0.5f * usable) { x0 = 0; x1 = usable; }
            return new RectangleF(x0, 0, x1 - x0, 1);
        }

        // A report that came with charts of its own from the chat (a version downloaded and uploaded again): they come off first.
        static void RemoveBoundCharts(XtraReport r)
        {
            if (r.FindControl("aiChartsCaption", true) != null)
            {
                DataReportBuilder.RemoveCharts(r);
                return;
            }
            foreach (XRControl c in AllNonBand(r).Where(c => c is XRChart && DataReportBuilder.IsChartPart(c)).ToList()) c.Parent?.Controls.Remove(c);
            foreach (Band b in r.Bands.Cast<Band>().Where(b => (b.Name ?? "").StartsWith("aiDeco_Charts", StringComparison.Ordinal) && !BandControls(b).Any()).ToList())
                r.Bands.Remove(b);
        }

        /// <summary>Does this change list carry charts that count an uploaded report's rows when it prints (round 3)?</summary>
        public static bool HasBoundCharts(JArray ops)
        {
            JObject op = (ops ?? new JArray()).OfType<JObject>().LastOrDefault(o => (string)o["op"] == DataReportBuilder.ChartsOpName);
            return op != null && IsBound(op) && (op["charts"] as JArray)?.Count > 0;
        }

        /// <summary>A charts operation for an uploaded report (bound: true), not one of a report made from data.</summary>
        public static bool IsBound(JObject chartsOp)
        {
            return chartsOp?["bound"]?.Type == JTokenType.Boolean && (bool)chartsOp["bound"];
        }

        // The biggest size, at most `size` and down to 6 pt, at which bold text fits a width in report units (GDI+ measure).
        static float FitSize(string text, string family, float size, float width, float dpi)
        {
            using (var bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                for (float s = size; s > 6f; s -= 0.25f)
                {
                    using (var f = new Font(family, s, FontStyle.Bold, GraphicsUnit.Point))
                    {
                        float w = g.MeasureString(text ?? "", f, int.MaxValue, StringFormat.GenericTypographic).Width / g.DpiX * dpi;
                        if (w <= width) return s;
                    }
                }
                return 6f;
            }
        }

        // The band the row of boxes goes in when it can print in the report header: the report's own, or a new one.
        static Band ReportHeaderOf(XtraReport r, int n)
        {
            Band rh = r.Bands.OfType<ReportHeaderBand>().FirstOrDefault();
            if (rh != null) return rh;
            rh = new ReportHeaderBand { Name = "aiDeco_ReportHeader" + n, HeightF = 0 };
            r.Bands.Add(rh);
            return rh;
        }

        static float ContentBottom(Band b)
        {
            return b.Controls.Cast<XRControl>().Where(c => !(c is Band) && c.Visible).Select(c => c.BottomF).DefaultIfEmpty(0).Max();
        }

        // The items of a band from y down (and what sits a little above y: the bar behind the titles) move to another band, in
        // their order; the band they left ends at y (a top margin: the page margin shrinks by as much).
        static void MoveBelow(XtraReport r, Band from, Band to, float y, float tol)
        {
            List<XRControl> block = from.Controls.Cast<XRControl>().Where(c => !(c is Band) && c.TopF >= y - tol).ToList();
            float top = block.Count == 0 ? y : Math.Min(y, block.Min(c => c.TopF));
            float rest = Math.Max(1, Math.Max(block.Select(c => c.BottomF).DefaultIfEmpty(top).Max(), from.HeightF) - top);
            to.HeightF = rest;
            r.Bands.Add(to);
            foreach (XRControl c in block)
            {
                from.Controls.Remove(c);
                c.TopF -= top;              // placed before it joins the band: a band grows to fit what is added below it
                to.Controls.Add(c);
            }
            to.HeightF = rest;
            if (from is TopMarginBand) SetTopMargin(r, top);
            else from.HeightF = top;
        }

        static void SetTopMargin(XtraReport r, float top)
        {
            PropertyInfo mp = r.GetType().GetProperties().First(p => p.Name == "Margins");
            object m = mp.GetValue(r, null);
            Type mt = m.GetType();
            double[] v = new[] { "Left", "Right", "Top", "Bottom" }.Select(s => Convert.ToDouble(mt.GetProperty(s).GetValue(m, null))).ToArray();
            v[2] = Math.Max(0, Math.Round(top));
            ConstructorInfo ci = mt.GetConstructors().First(c => c.GetParameters().Length == 4);
            mp.SetValue(r, ci.Invoke(ci.GetParameters().Select((p, k) => Convert.ChangeType(v[k], p.ParameterType)).ToArray()), null);
        }

        // The captions over a total's column, top first (a group title over several columns - "NEW" - then the column's own):
        // in the header band nearest the list that has any; captions only (not data), overlapping the total across by at
        // least half the narrower one, and not much wider than the column (a page-wide title is not a column title). The
        // group title is the caption in the row right above the column's own nearest the column's middle (RPA-POS-MAN-PWR-
        // COST-PRJ's NEW / EXISTING / LEAVING sit off-centre over their two columns).
        static List<XRLabel> ColumnTitles(XtraReport r, XRLabel total)
        {
            RectangleF t = AbsBounds(total);
            float tol = 0.03f * r.Dpi, usable = UsableWidth(r);
            var bands = new List<Band>();
            bands.AddRange(r.Bands.OfType<GroupHeaderBand>().OrderBy(g => g.Level));
            bands.AddRange(r.Bands.OfType<PageHeaderBand>());
            bands.AddRange(r.Bands.OfType<ReportHeaderBand>());
            bands.AddRange(r.Bands.OfType<TopMarginBand>());
            foreach (Band b in bands.Where(b => !IsDecoBand(b)))
            {
                List<XRLabel> over = BandControls(b).OfType<XRLabel>().Where(l => !IsDeco(l) && l.Visible && !LooksLikeData(l) && CleanText(l.Text).Length > 0 &&
                                                                                Across(AbsBounds(l), t) && AbsBounds(l).Width <= 3.5f * Math.Max(t.Width, 0.4f * r.Dpi)).ToList();
                if (over.Count == 0) continue;
                XRLabel own = over.OrderByDescending(l => AbsBounds(l).Bottom).ThenBy(l => Math.Abs(AbsBounds(l).Width - t.Width)).First();
                RectangleF ob = AbsBounds(own);
                float mid = t.Left + t.Width / 2;
                XRLabel group = BandControls(b).OfType<XRLabel>()
                    .Where(l => l != own && !IsDeco(l) && l.Visible && !LooksLikeData(l) && CleanText(l.Text).Length > 0)
                    .Select(l => new { l, at = AbsBounds(l) })
                    .Where(x => x.at.Bottom <= ob.Top + tol && ob.Top - x.at.Bottom <= 0.10f * r.Dpi && x.at.Width < 0.6f * usable &&
                                Math.Abs(x.at.Left + x.at.Width / 2 - mid) < Math.Max(ob.Width, t.Width))
                    .OrderBy(x => Math.Abs(x.at.Left + x.at.Width / 2 - mid)).Select(x => x.l).FirstOrDefault();
                return group == null ? new List<XRLabel> { own } : new List<XRLabel> { group, own };
            }
            return new List<XRLabel>();
        }

        static bool Across(RectangleF a, RectangleF b)
        {
            return Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 0.5f * Math.Min(a.Width, b.Width);
        }

        static string CleanText(string s) { return Regex.Replace(s ?? "", @"\s+", " ").Trim(); }

        static IEnumerable<string> WordsOf(string s)
        {
            return Regex.Matches(s ?? "", @"[\p{L}\p{N}]+").Cast<Match>().Select(m => m.Value.ToLowerInvariant());
        }

        // Every word printed or written in the report's items (a box caption may only use these).
        static HashSet<string> ReportWords(XtraReport r)
        {
            var words = new HashSet<string>();
            foreach (XRControl c in AllNonBand(r).Where(c => !IsDeco(c))) foreach (string w in WordsOf(c.Text)) words.Add(w);
            return words;
        }

        // The same total as src: its bindings, expressions, summary and format - the real value when the report prints.
        static void CopyTotal(XRLabel src, XRLabel dst)
        {
            foreach (XRBinding b in src.DataBindings) dst.DataBindings.Add(new XRBinding(b.PropertyName, b.DataSource, b.DataMember, b.FormatString));
            foreach (ExpressionBinding e in src.ExpressionBindings) dst.ExpressionBindings.Add(new ExpressionBinding(e.EventName, e.PropertyName, e.Expression));
            PropertyInfo sp = typeof(XRLabel).GetProperty("Summary");
            object s = sp.GetValue(src, null), copy = Activator.CreateInstance(sp.PropertyType);
            foreach (PropertyInfo p in sp.PropertyType.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0))
            {
                try { p.SetValue(copy, p.GetValue(s, null), null); }
                catch (Exception) { }
            }
            sp.SetValue(dst, copy, null);
            PropertyInfo fp = typeof(XRLabel).GetProperty("TextFormatString");
            if (fp != null && fp.CanWrite) fp.SetValue(dst, fp.GetValue(src, null), null);
            dst.Text = src.Text;
        }

        /// <summary>
        /// Pills (6-Nov-2026): a list value drawn on a rounded tag whose colour the row's own value picks - the rules in order
        /// (an exact value, or at least / below a number), else "otherwise" (grey) - a shape behind the value with a colour
        /// expression on the value's field, so the printed report colours every row itself. The value is centred and bold,
        /// its text in the tag's colour. A value the report's code fills has no field an expression can read: no pill. The
        /// rules stay in the shape's Tag (the preview reads them for its sample values).
        /// </summary>
        static void Pills(XtraReport r, List<XRControl> items, JObject op, int n, ApplyOutcome outcome)
        {
            float inch = r.Dpi;
            foreach (XRControl c in items)
            {
                if (outcome.Hidden.Contains(c)) continue;      // in a column the user hid on the picture: its pills go with it
                var l = c as XRLabel;
                string field = l == null ? null : FieldOf(l);
                if (l == null || !(l.Band is DetailBand) || IsDeco(l) || field == null)
                {
                    outcome.Warnings.Add(c.Name + " got no pills: " + (l == null || !(l.Band is DetailBand) ? "only a list's values can have them"
                                                                                                           : "the report's code fills it, so its value can't pick a colour"));
                    continue;
                }
                JArray rules = PillRules(op["rules"] as JArray, PercentField(l));
                if (rules.Count == 0)
                {
                    outcome.Warnings.Add(c.Name + " got no pills: no colour rules were given");
                    continue;
                }
                string otherwise = PillColours.ContainsKey((string)op["otherwise"] ?? "") ? ((string)op["otherwise"]).ToLowerInvariant() : "grey";
                Band band = l.Band;
                RectangleF at = AbsBounds(l);
                float h = Math.Max(0.12f * inch, Math.Min(at.Height - 0.04f * inch, 0.17f * inch));
                float w = Math.Max(0.30f * inch, Math.Min(at.Width - 0.04f * inch, PillChars(rules, l) * 0.065f * inch + 0.16f * inch));
                // the value's text colour follows the tag's - unless the report colours that value itself already
                string textColour = l.ExpressionBindings.Cast<ExpressionBinding>().Any(e => e.PropertyName == "ForeColor") ? null : PillExpression(field, rules, otherwise, 1);
                var spec = new JObject { ["item"] = l.Name, ["rules"] = rules, ["otherwise"] = otherwise, ["text"] = textColour };
                var shape = new XRShape
                {
                    Name = "aiDeco_Pill" + n + "_" + l.Name, Shape = new ShapeRectangle { Fillet = 100 }, LineWidth = 1, ForeColor = Color.Transparent,
                    FillColor = ColorTranslator.FromHtml(PillColours[otherwise][0]), Tag = spec.ToString(Formatting.None)
                };
                shape.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "FillColor", PillExpression(field, rules, otherwise, 0)));
                // sized and placed before it joins the band (a new shape is 100 high: the row would grow to fit it); behind the
                // value, above the row's stripes and lines (the last of a band is drawn first)
                shape.SizeF = new SizeF(w, h);
                shape.LocationF = new PointF(at.X + (at.Width - w) / 2, at.Y + (at.Height - h) / 2);
                List<XRControl> under = band.Controls.Cast<XRControl>().Where(x => (x.Name ?? "").StartsWith("aiDeco_Row")).ToList();
                foreach (XRControl x in under) band.Controls.Remove(x);
                band.Controls.Add(shape);
                foreach (XRControl x in under) band.Controls.Add(x);
                l.TextAlignment = TextAlignment.MiddleCenter;
                SetFont(l, null, null, true, null);
                l.BackColor = Color.Transparent;
                for (XRControl p = l.Parent; p != null && !(p is Band); p = p.Parent) if (IsWhite(p.BackColor)) p.BackColor = Color.Transparent;
                if (textColour != null) l.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "ForeColor", textColour));
            }
        }

        // A pill's spec (its Tag): the value it is behind, the rules, "otherwise", the text colour expression; null if unreadable.
        static JObject PillSpec(XRShape s)
        {
            try
            {
                return JObject.Parse(s.Tag as string ?? "");
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // The AI's rules, checked: a known colour and either an exact value or a number limit; at most 12. Limits on a value
        // printed as a percentage of a fraction (0.83 -> 83%) are said in percent and divided by 100.
        static JArray PillRules(JArray given, bool percentOfFraction)
        {
            var rules = new JArray();
            foreach (JObject g in (given ?? new JArray()).OfType<JObject>().Take(12))
            {
                string colour = ((string)g["colour"] ?? "").ToLowerInvariant();
                if (!PillColours.ContainsKey(colour)) continue;
                string value = g["value"] == null || g["value"].Type == JTokenType.Null ? null : CleanText((string)g["value"]);
                float? atLeast = Num(g["atLeast"]), below = Num(g["below"]);
                if (percentOfFraction)
                {
                    if (atLeast.HasValue && Math.Abs(atLeast.Value) > 1) atLeast /= 100;
                    if (below.HasValue && Math.Abs(below.Value) > 1) below /= 100;
                }
                if (string.IsNullOrEmpty(value) && !atLeast.HasValue && !below.HasValue) continue;
                bool exact = !string.IsNullOrEmpty(value);
                rules.Add(new JObject
                {
                    ["value"] = exact ? (JToken)value : JValue.CreateNull(),
                    ["atLeast"] = atLeast.HasValue && !exact ? (JToken)atLeast.Value : JValue.CreateNull(),
                    ["below"] = below.HasValue && !exact ? (JToken)below.Value : JValue.CreateNull(),
                    ["colour"] = colour
                });
            }
            return rules;
        }

        // A rule's exact value, or null for a number limit.
        static string RuleValue(JObject rule)
        {
            JToken v = rule["value"];
            string s = v == null || v.Type == JTokenType.Null ? null : (string)v;
            return string.IsNullOrEmpty(s) ? null : s;
        }

        // An Iif over the rules picking the tag's fill (which 0) or its text colour (1). Exact values compare the value's
        // text; limits its number (a text value's thousands separators dropped).
        static string PillExpression(string field, JArray rules, string otherwise, int which)
        {
            string text = "Trim(ToStr(" + field + "))";
            string num = "ToDouble(Replace(ToStr(" + field + "), ',', ''))";
            // with number limits among the rules, an exact value that is a number is compared as a number: "0" must match a
            // stored 0.00 (6-Nov-2026: the AI gave NPL Days "0 green, 1-2 amber, 3+ red" as a value 0 and two limits)
            bool numbers = rules.OfType<JObject>().Any(x => Num(x["atLeast"]).HasValue || Num(x["below"]).HasValue);
            var parts = new List<string>();
            foreach (JObject rule in rules)
            {
                string cond, value = RuleValue(rule);
                double asNumber;
                if (value != null && numbers && double.TryParse(value.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out asNumber))
                    cond = num + " == " + asNumber.ToString(CultureInfo.InvariantCulture);
                else if (value != null) cond = text + " == '" + value.Replace("'", "''") + "'";
                else
                {
                    var limits = new List<string>();
                    if (Num(rule["atLeast"]).HasValue) limits.Add(num + " >= " + Num(rule["atLeast"]).Value.ToString(CultureInfo.InvariantCulture));
                    if (Num(rule["below"]).HasValue) limits.Add(num + " < " + Num(rule["below"]).Value.ToString(CultureInfo.InvariantCulture));
                    cond = limits.Count == 1 ? limits[0] : "(" + string.Join(" And ", limits) + ")";
                }
                parts.Add(cond + ", '" + PillColours[(string)rule["colour"]][which] + "'");
            }
            return "Iif(" + string.Join(", ", parts) + ", '" + PillColours[otherwise][which] + "')";
        }

        // About how many characters a pill holds: the longest exact value, else a number as the value prints it.
        static int PillChars(JArray rules, XRLabel l)
        {
            List<string> values = rules.OfType<JObject>().Select(RuleValue).Where(v => v != null).ToList();
            if (values.Count > 0) return values.Max(v => v.Length);
            string fmt = FormatOf(l);
            int chars = Regex.IsMatch(fmt, @"0\.0|[nNfF][1-9]") ? 7 : 4;
            return fmt.Contains("%") || Regex.IsMatch(fmt, @"\{0:[pP]") ? chars + 1 : chars;
        }

        // A value printed as a percentage of a fraction ("{0:0.00%}", "{0:P2}"): its field holds 0.83 for 83%.
        static bool PercentField(XRLabel l)
        {
            return Regex.IsMatch(FormatOf(l), @"\{0:[^}]*%|\{0:[pP]\d*\}");
        }

        static string FormatOf(XRLabel l)
        {
            XRBinding b = l.DataBindings.Cast<XRBinding>().FirstOrDefault(x => x.PropertyName == "Text");
            string f = b != null && !string.IsNullOrEmpty(b.FormatString) ? b.FormatString : TextFormat(l);
            return f ?? "";
        }

        // A list value's field as an expression reads it: its Text expression, or its Text binding's field, relative to the
        // data member of the report or list band it prints in ("SV_TEMP.TYPE" stays whole when the data member is empty, as
        // rpt.GetDataSet leaves it - checked 6-Nov-2026); null when the report's code fills it.
        static string FieldOf(XRLabel l)
        {
            ExpressionBinding e = l.ExpressionBindings.Cast<ExpressionBinding>().FirstOrDefault(x => x.PropertyName == "Text" && !string.IsNullOrWhiteSpace(x.Expression));
            if (e != null) return "(" + e.Expression + ")";
            XRBinding b = l.DataBindings.Cast<XRBinding>().FirstOrDefault(x => x.PropertyName == "Text");
            if (b == null || string.IsNullOrWhiteSpace(b.DataMember)) return null;
            string member = b.DataMember;
            string dm = (l.Band == null ? null : l.Band.Parent as global::DevExpress.XtraReports.UI.XtraReportBase)?.DataMember ?? "";
            if (dm.Length > 0 && member.StartsWith(dm + ".", StringComparison.OrdinalIgnoreCase)) member = member.Substring(dm.Length + 1);
            return "[" + member + "]";
        }

        // The column a label shows, by its field's last name ("SV_TEMP.HOURS", "sumSum([HOURS])" -> HOURS): to match a total
        // with the list values it adds up.
        static string FieldKey(XRControl c)
        {
            XRBinding b = c.DataBindings.Cast<XRBinding>().FirstOrDefault(x => x.PropertyName == "Text");
            string f = b != null && !string.IsNullOrEmpty(b.DataMember) ? b.DataMember : null;
            if (f == null)
            {
                ExpressionBinding e = c.ExpressionBindings.Cast<ExpressionBinding>().FirstOrDefault(x => x.PropertyName == "Text");
                Match m = e == null ? Match.Empty : Regex.Match(e.Expression ?? "", @"\[([^\[\]]+)\]");
                if (m.Success) f = m.Groups[1].Value;
            }
            if (string.IsNullOrEmpty(f)) return null;
            int dot = f.LastIndexOf('.');
            return (dot >= 0 ? f.Substring(dot + 1) : f).Trim().ToUpperInvariant();
        }

        // ------------------------------------------------------------------------------------------------ integrity

        /// <summary>What must never change: every item's name, kind, place in the band tree, text, bindings and scripts; the report's scripts, parameters and bands.</summary>
        public sealed class Snap
        {
            public string ScriptsHash, ScriptRefs, DataMember, Params, Bands;
            public Dictionary<string, string> Controls = new Dictionary<string, string>();
        }

        public static Snap Snapshot(XtraReport r)
        {
            var s = new Snap
            {
                ScriptsHash = Hash(Norm(r.ScriptsSource)),
                ScriptRefs = Norm(r.ScriptReferencesString),
                DataMember = r.DataMember ?? "",
                Params = string.Join(";", r.Parameters.Cast<global::DevExpress.XtraReports.Parameters.Parameter>()
                    .Select(p => p.Name + ":" + (p.Type == null ? "" : p.Type.Name) + "=" + Convert.ToString(p.Value, CultureInfo.InvariantCulture))),
                // the bands a restyle adds (summary boxes) are left out; their items read as still in the band they came from
                Bands = string.Join(";", AllBands(r).Where(b => !IsDecoBand(b)).Select(b => b.Name + ":" + b.GetType().Name + GroupInfo(b) + "{" + Scripts(b) + "}"))
            };
            s.Controls["#report"] = Scripts(r);
            // a pill's value takes its tag's text colour from an expression the restyle added (kept in the pill's Tag): that
            // one expression is the restyle's own
            var pilled = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (XRShape x in AllNonBand(r).OfType<XRShape>().Where(x => (x.Name ?? "").StartsWith("aiDeco_Pill")))
            {
                JObject spec = PillSpec(x);
                if (spec != null && !string.IsNullOrEmpty((string)spec["item"]) && !string.IsNullOrEmpty((string)spec["text"])) pilled[(string)spec["item"]] = (string)spec["text"];
            }
            foreach (KeyValuePair<XRControl, string> kc in SnapKeys(r))
            {
                XRControl c = kc.Key;
                string key = kc.Value;
                string own;
                if (string.IsNullOrEmpty(c.Name) || !pilled.TryGetValue(c.Name, out own)) own = null;
                s.Controls[key] = string.Join(" | ", new[]
                {
                    c.GetType().Name,
                    "band=" + (c.Band == null ? "" : BandName(c.Band)),
                    "parent=" + (c.Parent == null ? "" : c.Parent is Band ? BandName((Band)c.Parent) : c.Parent.Name),
                    "text=" + Norm(c.Text),
                    "bind=" + string.Join(",", c.DataBindings.Cast<XRBinding>().Select(b => b.PropertyName + ">" + b.DataMember + ">" + b.FormatString)),
                    "expr=" + string.Join(",", c.ExpressionBindings.Cast<ExpressionBinding>().Where(b => !(own != null && b.PropertyName == "ForeColor" && b.Expression == own))
                                                .Select(b => b.EventName + "." + b.PropertyName + "=" + b.Expression)),
                    "scripts=" + Scripts(c),
                    // a report made from data's heading over its boxes or charts is taken off when the user moved everything
                    // out from under it (slots, 30-Nov-2026)
                    "visible=" + (IsSlotHeading(c) ? "(heading)" : c.Visible.ToString()),
                    Extra(c)
                });
            }
            return s;
        }

        // Each item (but a report made from data's charts) and the key Snapshot keeps it under: its name, or for an unnamed one
        // what it is, where and - a table cell - what it shows; a second one alike gets "#2" and so on.
        static List<KeyValuePair<XRControl, string>> SnapKeys(XtraReport r)
        {
            var keys = new List<KeyValuePair<XRControl, string>>();
            var seen = new Dictionary<string, int>();
            // the Charts section of a report made from data is the program's own drawing, from the rows inside the report: the
            // chat takes it off and draws it again when the charts change (round 2 of the charts, 20-Nov-2026)
            foreach (XRControl c in AllNonBand(r).Where(c => !DataReportBuilder.IsChartPart(c)))
            {
                // an unnamed table cell is told apart by what it shows, not by its place in the row: the user may move the list's
                // columns on the picture (30-Nov-2026) - two cells alike stay alike wherever they stand
                string key = string.IsNullOrEmpty(c.Name)
                    ? "(unnamed " + c.GetType().Name + " in " + (c.Band == null ? "" : BandName(c.Band)) +
                      (c is XRTableCell ? ": " + Norm(c.Text) + " " + string.Join(",", c.ExpressionBindings.Cast<ExpressionBinding>().Select(b => b.EventName + "." + b.PropertyName + "=" + b.Expression)) +
                                          string.Join(",", c.DataBindings.Cast<XRBinding>().Select(b => b.PropertyName + ">" + b.DataMember)) : "") + ")"
                    : c.Name;
                int count;
                seen[key] = seen.TryGetValue(key, out count) ? count + 1 : 1;
                if (seen[key] > 1) key += "#" + seen[key];
                keys.Add(new KeyValuePair<XRControl, string>(c, key));
            }
            return keys;
        }

        /// <summary>
        /// The Snapshot keys of the items the user hid with the list's columns on the picture (1-Dec-2026; ApplyOutcome.Hidden,
        /// on r - the report the outcome came from): Compare lets exactly these stop being shown. Empty when none.
        /// </summary>
        public static HashSet<string> HiddenSnapKeys(XtraReport r, ApplyOutcome outcome)
        {
            var keys = new HashSet<string>();
            if (outcome == null || outcome.Hidden.Count == 0) return keys;
            foreach (KeyValuePair<XRControl, string> kc in SnapKeys(r)) if (outcome.Hidden.Contains(kc.Key)) keys.Add(kc.Value);
            return keys;
        }

        /// <summary>Compare, letting the items the user hid (HiddenSnapKeys) be not shown - and nothing else about them change.</summary>
        public static List<string> Compare(Snap a, Snap b, ICollection<string> userHidden)
        {
            List<string> d = Compare(a, b);
            if (userHidden == null || userHidden.Count == 0) return d;
            return d.Where(x =>
            {
                const string tail = " changed";
                if (!x.EndsWith(tail, StringComparison.Ordinal)) return true;
                string key = x.Substring(0, x.Length - tail.Length);
                string was, now;
                if (!userHidden.Contains(key) || !a.Controls.TryGetValue(key, out was) || !b.Controls.TryGetValue(key, out now)) return true;
                return now.Replace(" | visible=False | ", " | visible=True | ") != was;
            }).ToList();
        }

        /// <summary>Everything that differs, except the decorative items the restyle adds ("aiDeco_..."). Empty = safe.</summary>
        public static List<string> Compare(Snap a, Snap b)
        {
            var d = new List<string>();
            if (a.ScriptsHash != b.ScriptsHash) d.Add("the report's script changed");
            if (a.ScriptRefs != b.ScriptRefs) d.Add("the script references changed");
            if (a.DataMember != b.DataMember) d.Add("the data member changed");
            if (a.Params != b.Params) d.Add("the parameters changed");
            if (a.Bands != b.Bands) d.Add("the bands changed");
            foreach (var kv in a.Controls)
            {
                // the restyle's own drawings in the original (a report restyled once already, uploaded again): decoration as
                // well - a new restyle may replace them (FillBox), as it adds its own (23-Nov-2026)
                if (kv.Key.StartsWith("aiDeco")) continue;
                string v;
                if (!b.Controls.TryGetValue(kv.Key, out v)) { d.Add(kv.Key + " is missing"); continue; }
                if (v != kv.Value) d.Add(kv.Key + " changed");
            }
            foreach (var kv in b.Controls)
            {
                if (!a.Controls.ContainsKey(kv.Key) && !kv.Key.StartsWith("aiDeco")) d.Add(kv.Key + " is new");
            }
            return d;
        }

        /// <summary>The plain sentence under a version: "Checked: all 32 items, the script and both parameters (DATE_FR, DATE_TO) are unchanged."</summary>
        public static string CheckedSentence(XtraReport r)
        {
            var parts = new List<string>();
            int items = AllNonBand(r).Count(c => !IsDeco(c));
            parts.Add(items == 1 ? "the 1 item" : "all " + items + " items");
            if (!string.IsNullOrWhiteSpace(r.ScriptsSource)) parts.Add("the script");
            List<string> names = r.Parameters.Cast<global::DevExpress.XtraReports.Parameters.Parameter>().Select(p => p.Name).ToList();
            if (names.Count == 1) parts.Add("the parameter (" + names[0] + ")");
            else if (names.Count == 2) parts.Add("both parameters (" + names[0] + ", " + names[1] + ")");
            else if (names.Count > 2) parts.Add("all " + names.Count + " parameters");
            string list = parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts.Last();
            return "Checked: " + list + (parts.Count == 1 && items == 1 ? " is" : " are") + " unchanged.";
        }

        /// <summary>
        /// Plain findings about how a version looks, for the designer's self-check: fixed captions (titles, column titles,
        /// labels) whose text doesn't fit their box - cut off at the side, or needing more lines than the box shows - or that
        /// touches the edge of the bar or coloured box behind it, or sticks out of it; and light text with nothing dark behind
        /// it (it can't be read). Data items are left out: their real values aren't known here (dates: ValuesThatWrap).
        /// Measured with GDI+ at the report's own unit, with some slack, so only clear cases are reported.
        /// </summary>
        public static List<string> LayoutProblems(XtraReport r)
        {
            var found = new List<string>();
            var edges = new Dictionary<string, List<string>>();     // the bar or box and which edge -> the captions at it
            float dpi = r.Dpi;
            string script = r.ScriptsSource ?? "";
            using (var bmp = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.PageUnit = GraphicsUnit.Inch;
                foreach (XRControl c in AllNonBand(r))
                {
                    if (found.Count >= 12) break;
                    var l = c as XRLabel;
                    if (l == null || IsDeco(c) || !c.Visible || c is XRRichText) continue;
                    string text = (c.Text ?? "").Trim();
                    // a cell still saying its own name ("tableCell10") is a designer's placeholder, never meant to be seen:
                    // RPA_PAYR_COMMIT keeps a row of them under a grey box
                    if (text == c.Name) continue;
                    bool caption = text.Length > 0 && !LooksLikeData(c) && !FilledByScript(c, script);
                    try
                    {
                        if (caption)
                        {
                            string family = FontFamily(c);
                            float size = FontSize(c);
                            if (string.IsNullOrEmpty(family) || size <= 0) continue;
                            object fs = GetFont(c).GetType().GetProperty("Style").GetValue(GetFont(c), null);
                            var style = (FontStyle)(Convert.ToInt32(fs) & 15);
                            PaddingInfo p = l.Padding;
                            float pdpi = p.Dpi > 0 ? p.Dpi : dpi;
                            float availW = Math.Max(1, c.WidthF - (p.Left + p.Right) * dpi / pdpi);
                            float availH = Math.Max(1, c.HeightF - (p.Top + p.Bottom) * dpi / pdpi);
                            // Typographic measuring (no GDI+ padding around the text) and 5% slack: the plain MeasureString
                            // found captions "cut off" that print fine on one line.
                            using (var font = new Font(family, size, style, GraphicsUnit.Point))
                            using (var fmt = (StringFormat)StringFormat.GenericTypographic.Clone())
                            {
                                float lineH = font.GetHeight(g) * dpi;
                                float oneLineW = g.MeasureString(text, font, PointF.Empty, fmt).Width * dpi;
                                bool fitsOnOneLine = oneLineW <= availW * 1.05f && !text.Contains("\n");
                                int lines = 1;     // the lines the text shows
                                if (!fitsOnOneLine && !l.WordWrap)
                                {
                                    lines = text.Split('\n').Length;
                                    found.Add(c.Name + " \"" + Short(text, 40) + "\": cut off at the side - the text is about " +
                                              Math.Round(oneLineW) + " wide, its box " + Math.Round(availW));
                                }
                                else if (!fitsOnOneLine)
                                {
                                    float needH = g.MeasureString(text, font, new SizeF(availW * 1.05f / dpi, 1000f), fmt).Height * dpi;
                                    int needLines = Math.Max(1, (int)Math.Ceiling(needH / lineH - 0.25));
                                    int fitLines = Math.Max(1, (int)Math.Floor(availH / lineH + 0.2));
                                    lines = Math.Min(needLines, fitLines);
                                    if (needLines > fitLines)
                                    {
                                        found.Add(c.Name + " \"" + Short(text, 40) + "\": cut off - the text needs " + needLines + " lines at this width, its box shows " +
                                                  fitLines + " (widen it, or make the text smaller)");
                                    }
                                }
                                if (l.WordWrap)
                                {
                                    // A word wider than its box breaks in the middle ("Employe / e ID" in RPA_PAYR_COMMIT, 5-Nov-2026).
                                    // Measured with no slack, and for a one-word caption too: the page broke "Formula" 51.3 wide in a
                                    // 50 cell, which the 5% slack above passes as fitting, while "Minutes" 49.2 in 50.4 stays whole
                                    // (RPT-OVER-SUMMARY-CLM, 16-Nov-2026).
                                    string word = text.Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                                                      .OrderByDescending(x => g.MeasureString(x, font, PointF.Empty, fmt).Width).FirstOrDefault();
                                    float wordW = word == null ? 0 : g.MeasureString(word, font, PointF.Empty, fmt).Width * dpi;
                                    // (one character can't break; a cell under a taller cell above it never prints)
                                    if (wordW > availW && word.Length > 1 && !SpannedOver(c))
                                    {
                                        found.Add(c.Name + " \"" + Short(text, 40) + "\": the word \"" + Short(word, 24) + "\" is wider than its box (about " + Math.Round(wordW) +
                                                  ", the box " + Math.Round(availW) + ") and breaks in the middle - " +
                                                  (c is XRTableCell
                                                      ? "widen its column and make a column of the same row with clearly spare room (often the names or descriptions) narrower by the same amount - resize both, never move a table cell - or make the text a little smaller"
                                                      : "widen the box (take room from a neighbour with spare space) or make the text a little smaller"));
                                    }
                                }
                                // Text on a bar or coloured box that touches its top or bottom edge, or sticks out of it: two-line
                                // column titles, top-aligned, sat on the bar's top edge (AD_EMPE_BANK with a design template,
                                // 3-Nov-2026). Where the text stands follows its top / middle / bottom alignment and padding.
                                RectangleF fill;
                                if (FillBehind(c, out fill))
                                {
                                    RectangleF box = AbsBounds(c);
                                    float textH = lines * lineH, padTop = p.Top * dpi / pdpi, padBottom = p.Bottom * dpi / pdpi;
                                    string v = l.TextAlignment.ToString();
                                    float top = v.StartsWith("Top") ? box.Top + padTop
                                              : v.StartsWith("Bottom") ? box.Bottom - padBottom - textH
                                              : box.Top + padTop + (availH - textH) / 2;
                                    float above = top - fill.Top, below = fill.Bottom - (top + textH);
                                    string edge = above < -0.25f * lineH || below < -0.25f * lineH ? "sticks out of"
                                                : above < 0.12f * lineH ? "touches the top edge of"
                                                : below < 0.12f * lineH ? "touches the bottom edge of" : null;
                                    if (edge != null)
                                    {
                                        string key = edge + "|" + fill;
                                        if (!edges.ContainsKey(key)) edges[key] = new List<string>();
                                        edges[key].Add(c.Name + " \"" + Short(text, 24) + "\"");
                                    }
                                }
                            }
                        }
                        Color fg = c.ForeColor;
                        if ((caption || text.Length > 0) && IsLight(fg) && !DarkBehind(c))
                        {
                            found.Add(c.Name + " \"" + Short(text, 40) + "\": light text on a light background - it can't be read");
                        }
                    }
                    catch
                    {
                        // a font or item the measuring can't handle: no finding rather than a wrong one
                    }
                }
            }
            foreach (KeyValuePair<string, List<string>> e in edges)
            {
                if (found.Count >= 12) break;
                bool outside = e.Key.StartsWith("sticks out");
                found.Add(string.Join(", ", e.Value.Take(8)) + (e.Value.Count > 8 ? " and " + (e.Value.Count - 8) + " more" : "") + ": the text " +
                          e.Key.Substring(0, e.Key.IndexOf('|')) + " the bar or box behind " + (e.Value.Count == 1 ? "it" : "them") +
                          (outside ? " - give the bar (and its band) more room, or the text less"
                                   : " - centre it up and down (style valign middle), or give the bar more room"));
            }
            foreach (string s in TitlesOffColumns(r, script))
            {
                if (found.Count >= 12) break;
                found.Add(s);
            }
            return found;
        }

        // In a list, a column title that isn't lined up with the column of values under it (5-Nov-2026): a front-end table's
        // header and cells share the column's edges and alignment - the left edge for text, the right edge for numbers, the
        // middle for centred values. Only a title over one column (not one spanning several), and only when clearly off.
        static List<string> TitlesOffColumns(XtraReport r, string script)
        {
            var found = new List<string>();
            float off = 0.06f * r.Dpi;
            foreach (DetailBand db in AllBands(r).OfType<DetailBand>())
            {
                if (db.HeightF > 0.8f * r.Dpi) continue;     // a form, not a list row
                List<XRControl> values = BandControls(db).Where(c => c is XRLabel && c.Visible && !IsDeco(c) && (LooksLikeData(c) || FilledByScript(c, script))).ToList();
                if (values.Count < 2) continue;
                List<XRControl> titles = AllBands(r).Where(b => b is PageHeaderBand || b is GroupHeaderBand).SelectMany(b => BandControls(b))
                    .Where(c => c is XRLabel && c.Visible && !IsDeco(c) && (c.Text ?? "").Trim().Length > 0 && (c.Text ?? "").Trim() != c.Name &&
                                !LooksLikeData(c) && !FilledByScript(c, script)).ToList();
                Func<RectangleF, RectangleF, float> overlap = (a, b) => Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left);
                foreach (XRControl v in values)
                {
                    RectangleF vb = AbsBounds(v);
                    List<XRControl> over = titles.Where(t => overlap(AbsBounds(t), vb) >= 0.5f * Math.Min(AbsBounds(t).Width, vb.Width)).ToList();
                    if (over.Count != 1) continue;
                    XRControl t1 = over[0];
                    RectangleF tb = AbsBounds(t1);
                    // a title over several columns of values is a group title: left alone
                    if (values.Count(o => o != v && overlap(tb, AbsBounds(o)) >= 0.5f * Math.Min(tb.Width, AbsBounds(o).Width)) > 0) continue;
                    Func<XRControl, string> sideOf = c => { string a = c.TextAlignment.ToString(); return a.EndsWith("Right") ? "right" : a.EndsWith("Center") ? "middle" : "left"; };
                    string side = sideOf(v), titleSide = sideOf(t1);
                    float gap = side == "right" ? Math.Abs(tb.Right - vb.Right) : side == "middle" ? Math.Abs(tb.X + tb.Width / 2 - (vb.X + vb.Width / 2)) : Math.Abs(tb.Left - vb.Left);
                    bool turned = side != "middle" && titleSide != side;     // centred over right-aligned amounts reads as off
                    if (gap <= off && !turned) continue;
                    string how = side == "middle" ? "centred" : side + "-aligned";
                    found.Add(t1.Name + " \"" + Short(t1.Text, 24) + "\": the column title isn't lined up with its column " + v.Name + " - " +
                              (turned ? "the title is " + (titleSide == "middle" ? "centred" : titleSide + "-aligned") + ", the values " + how + (gap > off ? ", and " : "; ") : "") +
                              (gap > off ? "their " + (side == "middle" ? "middles" : side + " edges") + " are " + Math.Round(gap) + " apart; " : "") +
                              "give the title the same " + (side == "middle" ? "middle" : side + " edge") + " and width as the values, " + how +
                              " (style align " + (side == "middle" ? "center" : side) + ")");
                    if (found.Count >= 4) return found;
                }
            }
            return found;
        }

        // The coloured bar or box an item stands on - its own background, a container's, a box, bar or shape under its
        // middle, or its band's - as bounds in the band; false on white or nothing.
        static bool FillBehind(XRControl c, out RectangleF fill)
        {
            fill = RectangleF.Empty;
            if (!IsNone(c.BackColor)) { fill = AbsBounds(c); return !IsWhite(c.BackColor); }
            for (XRControl p = c.Parent; p != null && !(p is Band); p = p.Parent)
            {
                if (!IsNone(p.BackColor)) { fill = AbsBounds(p); return !IsWhite(p.BackColor); }
            }
            if (c.Band == null) return false;
            RectangleF b = AbsBounds(c);
            var mid = new PointF(b.X + b.Width / 2, b.Y + b.Height / 2);
            foreach (XRControl o in BandControls(c.Band))
            {
                if (o == c || !o.Visible || !AbsBounds(o).Contains(mid)) continue;
                var shape = o as XRShape;
                bool filled = shape != null ? !IsNone(shape.FillColor) && !IsWhite(shape.FillColor)
                                            : o is XRLabel && !IsNone(o.BackColor) && !IsWhite(o.BackColor);
                if (filled) { fill = AbsBounds(o); return true; }
            }
            if (IsNone(c.Band.BackColor) || IsWhite(c.Band.BackColor)) return false;
            fill = new RectangleF(0, 0, 100000, c.Band.HeightF);
            return true;
        }

        /// <summary>
        /// Plain findings for the self-check: dates (with or without a time) that need more lines than their box shows, with
        /// the preview's made-up values (as long as real ones; names, numbers, times alone and other text are left out, their
        /// real length isn't known). The report engine itself lays out page 1 of a copy where those items may grow, so what it finds is what
        /// the picture shows: the measuring above judged "02/03/2026 09:14:00 AM" in Arial 8.25 pt to fit within its slack,
        /// and it broke onto a second line (AD_EMPE_BANK with a design template, 3-Nov-2026). Never throws.
        /// </summary>
        public static List<string> ValuesThatWrap(byte[] repx, IEnumerable<string> trustedFolders)
        {
            var found = new List<string>();
            try
            {
                XtraReport r = Open(repx, trustedFolders);
                float dpi = r.Dpi;
                string script = r.ScriptsSource ?? "";
                // item -> its height in the design, and whether it may grow there (a name may then use two lines)
                var watch = new Dictionary<XRControl, KeyValuePair<float, bool>>();
                foreach (XRControl c in AllNonBand(r))
                {
                    // the values and totals, and a page number or print date (16-Nov-2026: "16 November, 2026 12:0" was cut off)
                    bool value = c is XRLabel && !(c is XRRichText) && (LooksLikeData(c) || FilledByScript(c, script));
                    if (IsDeco(c) || !c.Visible || !(value || c is XRPageInfo)) continue;
                    watch[c] = new KeyValuePair<float, bool>(c.HeightF, c.CanGrow);
                    c.CanGrow = true;      // a value that doesn't fit then shows as a taller item instead of being cut off
                    c.WordWrap = true;
                }
                var totals = new HashSet<XRControl>(watch.Keys.OfType<XRLabel>().Where(l => SummaryRunningOf(l) != "None"));     // before the preview clears them
                PrepareForPreview(r);
                r.CreateDocument(false);
                if (r.Pages.Count == 0) return found;
                var seen = new HashSet<XRControl>();
                foreach (TextBrick tb in Bricks(r.Pages[0].InnerBricks).OfType<TextBrick>())
                {
                    var l = tb.BrickOwner as XRControl;
                    KeyValuePair<float, bool> design;
                    string text = (tb.Text ?? "").Trim();
                    // every value, not only dates (the user's wish, 16-Nov-2026: the picture's values must fit too - "Sample 1" in
                    // a narrow S/No, "1,250.50" in Days, the totals)
                    if (l == null || !watch.TryGetValue(l, out design) || seen.Contains(l) || text.Length == 0) continue;
                    float designH = design.Key;
                    bool date = FixedLengthValue.IsMatch(text);
                    float drawnH = tb.Rect.Height * dpi / GraphicsDpi.Document;
                    PaddingInfo p = l.Padding;
                    float pdpi = p.Dpi > 0 ? p.Dpi : dpi;
                    float pads = (p.Left + p.Right) * dpi / pdpi;
                    float inner = l.WidthF - pads;
                    // a name or other text of several words may use two lines where its row can grow (the user, 16-Nov-2026: "if
                    // the names need two lines then give it to them") - only a word broken in the middle is wrong there; numbers,
                    // codes, dates and totals stay on one line
                    float lineH = OneLineHeight(l, dpi);
                    bool mayWrap = !date && !totals.Contains(l) && !(l is XRPageInfo) && MayUseTwoLines(text, design.Value, designH, lineH);
                    float need = mayWrap ? LineParts(text).Select(w => OneLineWidth(w, l, dpi)).DefaultIfEmpty(0).Max() : OneLineWidth(text, l, dpi);
                    // more lines than its box shows - or more than one inside a box tall enough for them: the page breaks a
                    // text wider than its box with no slack ("Sample 1" in a 37-wide S/No, "18,887.00" in a 50-wide total,
                    // 16-Nov-2026)
                    bool wraps = need > 0 && need > inner && !text.Contains("\n");
                    bool grows = !mayWrap && drawnH > designH * 1.15f + 1 && !(need > 0 && need < inner * 0.97f);   // not a short box only
                    if (!wraps && !grows) continue;
                    seen.Add(l);
                    string what = date ? "a date" : totals.Contains(l) ? "a total" : l is XRPageInfo ? "a page number or print date" : "a value";
                    string how = l is XRTableCell ? " (widen its column and narrow a column of the same row with clearly spare room by the same amount, or make the text a little smaller)"
                                                  : " (widen it, or make the text a little smaller)";
                    if (mayWrap)
                    {
                        found.Add(l.Name + " \"" + Short(text, 40) + "\": a word of this text is wider than its box and breaks in the middle (it may use two " +
                                  "lines, but not break a word): its box is " + Math.Round(l.WidthF) + " wide, the word needs about " + Math.Ceiling(need * 1.04f + pads) + how);
                    }
                    else
                    {
                        int lines = wraps ? Math.Max(2, (int)Math.Ceiling(need / Math.Max(1, inner))) : Math.Max(2, (int)Math.Round(drawnH / Math.Max(1, designH)));
                        found.Add(l.Name + " \"" + Short(text, 40) + "\": " + what + " that needs " + lines + " lines at this width - it must fit on one line: its box is " +
                                  Math.Round(l.WidthF) + " wide" + (need > 0 ? ", it needs about " + Math.Ceiling(need * 1.04f + pads) : "") + how);
                    }
                    if (found.Count >= 8) break;
                }
            }
            catch
            {
                // a version the engine can't lay out: no finding rather than a wrong one
            }
            return found;
        }

        /// <summary>
        /// The columns of a version's tables as the picture shows them (16-Nov-2026), for the self-check: each column's width,
        /// what its title (its longest word) and its values and totals (on one line) need, and the room left over - so the AI
        /// sees which columns can give room instead of taking it back and forth between two (RPT-OVER-SUMMARY-CLM: Name and Type
        /// in turns while Arrears Month had room to spare). One line per table (rows with the same columns together), at most
        /// three; empty when the report has no table of 3 or more columns. Never throws.
        /// </summary>
        public static List<string> TableRoom(byte[] repx, IEnumerable<string> trustedFolders)
        {
            var lines = new List<string>();
            try
            {
                XtraReport r = Open(repx, trustedFolders);
                float dpi = r.Dpi;
                List<XRTableRow> rows = AllNonBand(r).OfType<XRTableRow>().Where(x => x.Cells.Count >= 3 && x.Visible).ToList();
                if (rows.Count == 0) return lines;
                var captions = new HashSet<XRTableCell>(rows.SelectMany(x => x.Cells.Cast<XRTableCell>()).Where(c => !LooksLikeData(c) && CleanText(c.Text).Length > 0 && !SpannedOver(c)));
                PrepareForPreview(r);
                r.CreateDocument(false);
                var needs = new Dictionary<XRTableCell, float>();
                Action<XRTableCell, float> need = (c, w) => { float x; needs[c] = needs.TryGetValue(c, out x) ? Math.Max(x, w) : w; };
                if (r.Pages.Count > 0)
                {
                    foreach (TextBrick tb in Bricks(r.Pages[0].InnerBricks).OfType<TextBrick>())
                    {
                        var c = tb.BrickOwner as XRTableCell;
                        string text = CleanText(tb.Text);
                        if (c == null || text.Length == 0) continue;
                        PaddingInfo p = c.Padding;
                        float pads = (p.Left + p.Right) * dpi / (p.Dpi > 0 ? p.Dpi : dpi);
                        // a title, or a name of several words where the row can grow, may use more lines (its longest word must
                        // fit); a number, code, date or total must fit on one - and every column keeps a small gap to the next
                        bool words = captions.Contains(c) || (!FixedLengthValue.IsMatch(text) && MayUseTwoLines(text, c.CanGrow, c.HeightF, OneLineHeight(c, dpi)));
                        string fit = words ? LineParts(text).OrderByDescending(x => OneLineWidth(x, c, dpi)).First() : text;
                        float w = OneLineWidth(fit, c, dpi);
                        // the gap to the next column: the cells' own inner room where it is that much (ColumnGapsOp), else on top
                        if (w > 0) need(c, w + Math.Max(pads, ColumnGap * dpi));
                    }
                }
                var done = new HashSet<XRTableRow>();
                float tol = 0.03f * dpi;
                foreach (XRTableRow row in rows)
                {
                    if (done.Contains(row) || lines.Count >= 3) continue;
                    List<float> edges = Edges(row);
                    List<XRTableRow> group = rows.Where(x => !done.Contains(x) && SameEdges(Edges(x), edges, tol)).ToList();
                    foreach (XRTableRow g in group) done.Add(g);
                    var parts = new List<string>();
                    for (int i = 0; i < row.Cells.Count; i++)
                    {
                        List<XRTableCell> col = group.Select(g => (XRTableCell)g.Cells[i]).ToList();
                        float width = row.Cells[i].WidthF, most = 0;
                        foreach (XRTableCell c in col) { float x; if (needs.TryGetValue(c, out x)) most = Math.Max(most, x); }
                        XRTableCell title = col.FirstOrDefault(c => captions.Contains(c));
                        string what = title != null ? "\"" + Short(CleanText(title.Text), 22) + "\"" : row.Cells[i].Name;
                        parts.Add(what + " [" + string.Join("/", col.Select(c => c.Name)) + "] " + Math.Round(width) + " wide, needs " + Math.Round(most) +
                                  (width - most >= 0 ? ", " + Math.Round(width - most) + " spare" : ", " + Math.Round(most - width) + " SHORT"));
                    }
                    float spare = 0, short_ = 0;
                    for (int i = 0; i < row.Cells.Count; i++)
                    {
                        float width = row.Cells[i].WidthF, most = 0;
                        foreach (XRTableRow g in group) { float x; if (needs.TryGetValue((XRTableCell)g.Cells[i], out x)) most = Math.Max(most, x); }
                        if (width >= most) spare += width - most; else short_ += most - width;
                    }
                    lines.Add("TABLE COLUMNS (left to right; values and totals as the picture shows them): " + string.Join("; ", parts) +
                              ". In all: " + Math.Round(spare) + " spare, " + Math.Round(short_) + " short" +
                              (short_ > spare + 1 ? " - more is short than spare: make the text of the short columns a little smaller (not below 7 pt) as well" : ""));
                }
            }
            catch
            {
                // no table room rather than a wrong one
            }
            return lines;
        }

        // A made-up value whose real ones are as long: a date, or a date and time. Not a time alone or a number: the made-up
        // "9:14:00 AM" and "1,250.50" are longer than what many reports print there ("09:00", an overtime rate "12.50" - the
        // 2-Nov test round's RP_PAYR_ONE_TIME_WEB_OT and RPA-TMS-TIMESHEET-JCR), and the AI would widen boxes for nothing.
        static readonly Regex FixedLengthValue = new Regex(
            @"^\d{1,2}[/.-]\d{1,2}[/.-]\d{2,4}( \d{1,2}:\d{2}(:\d{2})?( ?[AP]M)?)?$",
            RegexOptions.IgnoreCase);

        // A value that may use two lines where its row can grow or is tall enough for them (only a word broken in the middle is
        // wrong then): a name or other text of several words (the user, 16-Nov-2026: "if the names need two lines then give it
        // to them"), or a pair like "02/03/2026 / 02/03/2026" - one part on each line, as AD-PAYR-GROSS-ADJ's FEE DATE / END
        // DATE column was made. Numbers, codes, single dates and totals stay on one line.
        static bool MayUseTwoLines(string text, bool canGrow, float height, float lineH)
        {
            bool words = Regex.Matches(text, @"\p{L}{2,}").Count >= 2 || Regex.IsMatch(text, @"^\S+( [/-] \S+)+$");
            return words && (canGrow || (lineH > 0 && height >= 2 * lineH));
        }

        // What a text may break into across lines: its words - or, for a pair like "02/03/2026 / 02/03/2026", its parts with
        // the separator at the end of the first ("02/03/2026 /"): made only as wide as one date, the "/" stood alone on a
        // line of its own (16-Nov-2026).
        static IEnumerable<string> LineParts(string text)
        {
            return Regex.IsMatch(text, @"^\S+( [/-] \S+)+$") ? Regex.Split(text, @"(?<= [/-]) ") : text.Split(' ');
        }

        // The height of one line of an item's font, at the report's unit; 0 when the font can't be measured.
        static float OneLineHeight(XRControl c, float dpi)
        {
            try
            {
                object fs = GetFont(c).GetType().GetProperty("Style").GetValue(GetFont(c), null);
                using (var bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp))
                using (var font = new Font(FontFamily(c), FontSize(c), (FontStyle)(Convert.ToInt32(fs) & 15), GraphicsUnit.Point))
                {
                    g.PageUnit = GraphicsUnit.Inch;
                    return font.GetHeight(g) * dpi;
                }
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>The least room between the texts of two columns side by side (16-Nov-2026, the user: "the columns are almost
        /// touching each other"), in inches; TextsTouching reports less than about two thirds of it.</summary>
        const float ColumnGap = 0.08f;

        /// <summary>
        /// Plain findings for the self-check (16-Nov-2026): texts of neighbouring table columns that almost touch on the page -
        /// "Sample 1" right against "Tan Wei Ming", the Pay/Deduct title against the Type title - where each text stands in its
        /// cell by its alignment and padding, every printed row looked at. Never throws.
        /// </summary>
        public static List<string> TextsTouching(byte[] repx, IEnumerable<string> trustedFolders)
        {
            var found = new List<string>();
            try
            {
                XtraReport r = Open(repx, trustedFolders);
                float dpi = r.Dpi, docPer = GraphicsDpi.Document / dpi;
                var rowOf = new Dictionary<XRControl, object>();     // a cell: its table row; a box of a list row: its band
                foreach (XRTableRow row in AllNonBand(r).OfType<XRTableRow>().Where(x => x.Cells.Count >= 2))
                    foreach (XRTableCell c in row.Cells) rowOf[c] = row;
                // and the boxes side by side in a list row (16-Nov-2026: AD-PAYR-GROSS-ADJ's "Annual bonus" right up to "Sales")
                foreach (DetailBand db in AllBands(r).OfType<DetailBand>().Where(db => IsListRow(r, db)))
                    foreach (XRControl c in BandControls(db).Where(c => c is XRLabel && !(c is XRTableCell) && !(c is XRRichText) && c.Parent is Band && c.Visible && !IsDeco(c)))
                        rowOf[c] = db;
                if (rowOf.Count == 0) return found;
                var align = rowOf.Keys.ToDictionary(c => c, c => Side(c.TextAlignment));
                PrepareForPreview(r);
                r.CreateDocument(false);
                if (r.Pages.Count == 0) return found;
                // each printed row: its cells' texts, left and right edge on the page (document units)
                var lines = new Dictionary<string, List<Tuple<XRControl, float, float, string>>>();
                foreach (KeyValuePair<VisualBrick, RectangleF> d in DrawnBricks(r.Pages[0].InnerBricks))
                {
                    var tb = d.Key as TextBrick;
                    var c = tb?.BrickOwner as XRControl;
                    string text = CleanText(tb?.Text);
                    if (c == null || text.Length == 0 || !rowOf.ContainsKey(c)) continue;
                    RectangleF at = d.Value;
                    PaddingInfo p = c.Padding;
                    float pdpi = p.Dpi > 0 ? p.Dpi : dpi;
                    float padL = p.Left * GraphicsDpi.Document / pdpi, padR = p.Right * GraphicsDpi.Document / pdpi;
                    // a text on two or more lines (a wrapped title, a name) reaches only as far as its widest line
                    float innerDoc = Math.Max(0, at.Width - padL - padR);
                    float w = Math.Min(WidestLine(text, c, dpi, innerDoc / docPer) * docPer, innerDoc);
                    float x0, x1;
                    if (align[c] == "right") { x1 = at.Right - padR; x0 = x1 - w; }
                    else if (align[c] == "center") { float mid = at.X + padL + (at.Width - padL - padR) / 2; x0 = mid - w / 2; x1 = mid + w / 2; }
                    else { x0 = at.X + padL; x1 = x0 + w; }
                    // one printed line: a table row's cells start level; boxes of a list row within about 0.06 in of each other
                    string key = rowOf[c].GetHashCode() + "|" + (rowOf[c] is Band ? Math.Round(at.Y / 18) : Math.Round(at.Y / 3));
                    List<Tuple<XRControl, float, float, string>> l;
                    if (!lines.TryGetValue(key, out l)) lines[key] = l = new List<Tuple<XRControl, float, float, string>>();
                    l.Add(Tuple.Create(c, x0, x1, text));
                }
                var worst = new Dictionary<string, Tuple<float, string>>();
                float least = ColumnGap * 0.65f * dpi;
                foreach (List<Tuple<XRControl, float, float, string>> l in lines.Values)
                {
                    List<Tuple<XRControl, float, float, string>> row = l.OrderBy(x => x.Item2).ToList();
                    for (int i = 0; i + 1 < row.Count; i++)
                    {
                        float gap = (row[i + 1].Item2 - row[i].Item3) / docPer;
                        if (gap >= least) continue;
                        string pair = row[i].Item1.Name + " \"" + Short(row[i].Item4, 24) + "\" and " + row[i + 1].Item1.Name + " \"" + Short(row[i + 1].Item4, 24) + "\"";
                        string k = row[i].Item1.Name + "|" + row[i + 1].Item1.Name;
                        Tuple<float, string> was;
                        if (!worst.TryGetValue(k, out was) || gap < was.Item1) worst[k] = Tuple.Create(gap, pair);
                    }
                }
                foreach (Tuple<float, string> t in worst.Values.OrderBy(x => x.Item1).Take(8))
                {
                    found.Add(t.Item2 + ": side by side, their texts almost touch (about " + Math.Max(0, Math.Round(t.Item1)) + " apart; columns need about " +
                              Math.Round(ColumnGap * dpi) + " between their texts) - widen the column whose text runs up to the other (taking the room from a " +
                              "column with clearly spare room, the same amount narrower), or let one of them use two lines, or align them away from each other");
                }
            }
            catch
            {
                // no finding rather than a wrong one
            }
            return found;
        }

        /// <summary>
        /// Plain findings for the self-check (16-Nov-2026): a short caption (up to four words, not in a table) that fit on one
        /// line in the original and no longer does - "Printed Date :" broke onto two lines when the AI took its room for the
        /// print date next to it. Never throws.
        /// </summary>
        public static List<string> CaptionsBroken(byte[] repx, byte[] original, IEnumerable<string> trustedFolders)
        {
            var found = new List<string>();
            try
            {
                XtraReport was = Open(original, trustedFolders), now = Open(repx, trustedFolders);
                float dpi = now.Dpi;
                string script = now.ScriptsSource ?? "";
                Dictionary<string, XRControl> before = AllNonBand(was).Where(c => !string.IsNullOrEmpty(c.Name))
                    .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                Func<XRControl, float, float> inner = (c, d) =>
                {
                    PaddingInfo p = c.Padding;
                    return c.WidthF - (p.Left + p.Right) * d / (p.Dpi > 0 ? p.Dpi : d);
                };
                foreach (XRLabel l in AllNonBand(now).OfType<XRLabel>())
                {
                    string text = CleanText(l.Text);
                    XRControl o;
                    if (l is XRTableCell || l is XRRichText || !l.Visible || IsDeco(l) || LooksLikeData(l) || FilledByScript(l, script) || text.Length == 0 ||
                        text.Split(' ').Length > 4 || !before.TryGetValue(l.Name, out o) || CleanText(o.Text) != text) continue;
                    if (OneLineWidth(text, o, was.Dpi) > inner(o, was.Dpi) || OneLineWidth(text, l, dpi) <= inner(l, dpi)) continue;
                    found.Add(l.Name + " \"" + Short(text, 30) + "\": a short caption that was on one line in the original no longer fits on one " +
                              "line (its box is " + Math.Round(l.WidthF) + " wide, it needs about " + Math.Ceiling(OneLineWidth(text, l, dpi) * 1.04f + (l.WidthF - inner(l, dpi))) +
                              ") - give it back the room it had (narrow or move what took it), or make the text a little smaller");
                    if (found.Count >= 5) break;
                }
            }
            catch
            {
                // no finding rather than a wrong one
            }
            return found;
        }

        // The widest line of a text laid out word by word in a box this wide (report units) - the whole text when it fits on
        // one line; a word wider than the box counts as its own width.
        static float WidestLine(string text, XRControl c, float dpi, float boxW)
        {
            float whole = OneLineWidth(text, c, dpi);
            if (whole <= boxW || boxW <= 0) return whole;
            float widest = 0;
            string line = "";
            foreach (string word in text.Split(new[] { ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string tried = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && OneLineWidth(tried, c, dpi) > boxW)
                {
                    widest = Math.Max(widest, OneLineWidth(line, c, dpi));
                    line = word;
                }
                else line = tried;
            }
            return Math.Max(widest, OneLineWidth(line, c, dpi));
        }

        // ------------------------------------------------------------------------------- the program's own column fit

        // A column of a list being fitted: its items (values, title, totals) and the room they take (report units, in their bands).
        sealed class FitColumn
        {
            public readonly List<XRControl> Items = new List<XRControl>();
            public float Left, Right;
        }

        // A table being fitted: its rows with the same column edges, and the rows lined up with them (a total row whose
        // cells cover one column or several).
        // An item over two or three columns side by side (a title over a value and its unit, AD-PAYR-GROSS-ADJ's "ALLW/DED
        // UNIT"): it stretches with them - its left edge goes with the first column, its right edge with the last. Taken as
        // one column, the narrow unit under it made the whole of it need room for nothing (16-Nov-2026 site test).
        sealed class FitSpan
        {
            public XRControl Item;
            public int First, Last;
        }

        // A list of boxes being fitted: its columns, and the items over several of them.
        sealed class FitList
        {
            public List<FitColumn> Cols;
            public readonly List<FitSpan> Spans = new List<FitSpan>();
        }

        sealed class FitTable
        {
            public readonly List<XRTableRow> Rows = new List<XRTableRow>();
            public readonly List<XRTableRow> Linked = new List<XRTableRow>();
            public List<float> Edges;
        }

        // What one item needs to show its text: the text at its size now (a title's or a name's longest word, a value whole)
        // and the room inside its box; how small its text may become.
        sealed class FitNeed
        {
            public float Text, Pad, Size, Floor;
            public float SizeAt(float s) { return s >= 1 ? Size : Math.Max(Floor, (float)Math.Floor(Size * s * 4) / 4); }
            public float At(float s) { return Text * SizeAt(s) / Size + Pad; }
        }

        // The smallest text the program's own fit goes down to (smaller text it found stays as it is).
        const float FitSmallest = 7f;

        /// <summary>For tests only: where FitColumns writes its sums (null - nothing written - on the site).</summary>
        public static Action<string> FitTrace;

        /// <summary>
        /// The program's own fit of a list's columns (16-Nov-2026, the user's choice after the site test: "lets do 2"), for
        /// what is still wrong after the AI's check rounds - the AI got the sums wrong (RPT-OVER-SUMMARY-CLM's last round
        /// took room from Hours, which had none, and "1,378.00" broke) or ran out of rounds (AD-PAYR-GROSS-ADJ: TRANSACTIO-N,
        /// COMMA-ND, Procuremen-t). Here the widths are worked out: what each column needs (its title's longest word, its
        /// values and totals whole - a name of several words its longest word - with the preview's values) comes from the
        /// columns with room to spare, in proportion to their spare room, and from free room to the right of a list of boxes;
        /// the gaps between the columns stay at least ColumnGap. Where all of that isn't enough, the whole list's text gets a
        /// little smaller, all alike (not below 7 pt). Tables (rows with the same column edges, and the rows lined up with
        /// them - a total row) and lists of boxes (a list row's labels standing in columns, the row of titles over them and the
        /// totals under them). Returns the operations to put at the end of the change list - empty when nothing is short, or
        /// where the layout isn't plain enough to change safely (a picture or an upright line in the row, items that would
        /// end up on top of others). Never throws.
        /// </summary>
        public static JArray FitColumns(byte[] repx, IEnumerable<string> trustedFolders, out List<string> said)
        {
            return FitColumns(repx, trustedFolders, out said, null);
        }

        /// <summary>
        /// The sums of the lists of boxes, for the AI's check rounds (16-Nov-2026, like TableRoom for tables): each column's
        /// width and need, and the whole list's need against the room up to the page's right edge - where it is too wide
        /// (AD-PAYR-GROSS-ADJ laid out as 10 columns side by side needed about 950 with 827 of room), no widths can fix it, and
        /// the AI is told to put two values of a row one above the other in one column. Empty when nothing is short. Never throws.
        /// </summary>
        public static List<string> ListRoom(byte[] repx, IEnumerable<string> trustedFolders)
        {
            var lines = new List<string>();
            List<string> said;
            FitColumns(repx, trustedFolders, out said, lines);
            return lines;
        }

        // roomOnly: write each short list's sums there and change nothing (ListRoom)
        static JArray FitColumns(byte[] repx, IEnumerable<string> trustedFolders, out List<string> said, List<string> roomOnly)
        {
            said = new List<string>();
            var ops = new JArray();
            try
            {
                XtraReport r = Open(repx, trustedFolders);
                float dpi = r.Dpi, gap = ColumnGap * dpi, tol = 0.03f * dpi, link = 0.06f * dpi;
                string script = r.ScriptsSource ?? "";
                // titles: what the preview doesn't fill in (known before it does)
                var caption = new HashSet<XRControl>(AllNonBand(r).Where(c => c is XRLabel && !LooksLikeData(c) && !FilledByScript(c, script) &&
                                                                              CleanText(c.Text).Length > 0 && !SpannedOver(c)));
                // the tables, the biggest first; a row lined up with one already found goes with it
                var tables = new List<FitTable>();
                foreach (XRTableRow row in AllNonBand(r).OfType<XRTableRow>().Where(x => x.Visible && x.Cells.Count > 0).OrderByDescending(x => x.Cells.Count))
                {
                    if (row.Cells.Cast<XRTableCell>().Any(c => string.IsNullOrEmpty(c.Name))) continue;
                    List<float> e = Edges(row);
                    FitTable same = tables.FirstOrDefault(t => SameEdges(t.Edges, e, tol));
                    if (same != null) { same.Rows.Add(row); continue; }
                    FitTable under = tables.FirstOrDefault(t => Math.Abs(t.Edges[0] - e[0]) <= link && Math.Abs(t.Edges[t.Edges.Count - 1] - e[e.Count - 1]) <= link &&
                                                                e.All(x => t.Edges.Any(y => Math.Abs(x - y) <= link)));
                    if (under != null) { under.Linked.Add(row); continue; }
                    if (row.Cells.Count >= 3) { var t = new FitTable { Edges = e }; t.Rows.Add(row); tables.Add(t); }
                }
                // the lists of boxes
                var lists = new List<FitList>();
                foreach (DetailBand db in AllBands(r).OfType<DetailBand>().Where(db => IsListRow(r, db)))
                {
                    FitList cols = LabelColumns(r, db, caption, script);
                    if (cols != null) lists.Add(cols);
                }
                if (tables.Count == 0 && lists.Count == 0) return ops;

                // what each item needs, with the preview's values (page 1)
                PrepareForPreview(r);
                r.CreateDocument(false);
                if (r.Pages.Count == 0) return ops;
                var needs = new Dictionary<XRControl, FitNeed>();
                foreach (TextBrick tb in Bricks(r.Pages[0].InnerBricks).OfType<TextBrick>())
                {
                    var c = tb.BrickOwner as XRControl;
                    string text = CleanText(tb.Text);
                    if (c == null || text.Length == 0) continue;
                    bool words = caption.Contains(c) || (c.WordWrap && !FixedLengthValue.IsMatch(text) && MayUseTwoLines(text, c.CanGrow, c.HeightF, OneLineHeight(c, dpi)));
                    float w = words ? LineParts(text).Select(x => OneLineWidth(x, c, dpi)).DefaultIfEmpty(0).Max() : OneLineWidth(text, c, dpi);
                    if (w <= 0) continue;
                    w = w * 1.005f + 0.5f;      // a hair of slack over what the checks measure (they allow none)
                    PaddingInfo p = c.Padding;
                    float pads = (p.Left + p.Right) * dpi / (p.Dpi > 0 ? p.Dpi : dpi);
                    if (c is XRTableCell) pads = Math.Max(pads, gap);       // a table's gap between columns lies inside its cells
                    FitNeed had;
                    if (!needs.TryGetValue(c, out had) || w > had.Text)
                        needs[c] = new FitNeed { Text = w, Pad = pads, Size = FontSize(c), Floor = Math.Min(FontSize(c), FitSmallest) };
                }

                foreach (FitTable t in roomOnly == null ? tables : new List<FitTable>())
                {
                    int n = t.Edges.Count - 1;
                    float[] now = Enumerable.Range(0, n).Select(i => t.Edges[i + 1] - t.Edges[i]).ToArray();
                    float total = now.Sum();
                    // each column's items: its cells in the table's rows, and the cells of lined-up rows that cover it alone
                    var items = Enumerable.Range(0, n).Select(i => t.Rows.Select(x => (XRControl)x.Cells[i]).ToList()).ToList();
                    var spans = new List<KeyValuePair<XRTableCell, int[]>>();
                    foreach (XRTableRow x in t.Linked)
                    {
                        var mine = new List<KeyValuePair<XRTableCell, int[]>>();
                        foreach (XRTableCell c in x.Cells)
                        {
                            RectangleF b = AbsBounds(c);
                            mine.Add(new KeyValuePair<XRTableCell, int[]>(c, new[] { Nearest(t.Edges, b.Left), Nearest(t.Edges, b.Right) }));
                        }
                        if (mine.Any(kv => kv.Value[1] <= kv.Value[0])) continue;      // not lined up after all: left as it is
                        spans.AddRange(mine);
                        foreach (KeyValuePair<XRTableCell, int[]> kv in mine) if (kv.Value[1] == kv.Value[0] + 1) items[kv.Value[0]].Add(kv.Key);
                    }
                    Func<float, float[]> needAt = s => Enumerable.Range(0, n).Select(i =>
                        Math.Max(Math.Min(now[i], 0.15f * dpi), items[i].Select(c => { FitNeed f; return needs.TryGetValue(c, out f) ? f.At(s) : 0; }).DefaultIfEmpty(0).Max())).ToArray();
                    float[] need1 = needAt(1);
                    if (!Enumerable.Range(0, n).Any(i => need1[i] > now[i] + 0.5f)) continue;
                    float scale = Scale(needAt, total, items.SelectMany(x => x).Where(needs.ContainsKey).Select(c => needs[c]));
                    float[] w = Share(now, needAt(scale), total);
                    for (int i = 0; i < n; i++)
                    {
                        ops.Add(new JObject { ["op"] = "resize", ["ids"] = new JArray(t.Rows.Select(x => x.Cells[i].Name)), ["w"] = Math.Round(w[i], 2) });
                    }
                    foreach (KeyValuePair<XRTableCell, int[]> sp in spans)
                    {
                        float width = 0;
                        for (int i = sp.Value[0]; i < sp.Value[1]; i++) width += w[i];
                        ops.Add(new JObject { ["op"] = "resize", ["ids"] = new JArray(sp.Key.Name), ["w"] = Math.Round(width, 2) });
                    }
                    var cells = t.Rows.Concat(t.Linked).SelectMany(x => x.Cells.Cast<XRControl>()).ToList();
                    string smaller = Smaller(cells, needs, scale, ops);
                    said.Add("Gave the table's tight columns room from the roomier ones so their text fits" + smaller + ".");
                }

                foreach (FitList cols in lists)
                {
                    JArray these = FitLabelColumns(r, cols, needs, gap, out string line, roomOnly);
                    if (these == null) continue;
                    foreach (JToken op in these) ops.Add(op);
                    said.Add(line);
                }
            }
            catch
            {
                // no fit rather than a wrong one
                ops = new JArray();
                said.Clear();
            }
            return ops;
        }

        // The index of the edge nearest to x.
        static int Nearest(List<float> edges, float x)
        {
            int best = 0;
            for (int i = 1; i < edges.Count; i++) if (Math.Abs(edges[i] - x) < Math.Abs(edges[best] - x)) best = i;
            return best;
        }

        // How far the text must shrink (1 = not at all) for the columns' needs to fit in room: the first step of 2.5% that
        // fits, or the smallest one when none does (every item at its smallest).
        static float Scale(Func<float, float[]> needAt, float room, IEnumerable<FitNeed> items)
        {
            List<FitNeed> all = items.ToList();
            for (float s = 1; s > 0.5f; s -= 0.025f)
            {
                if (needAt(s).Sum() <= room) return s;
                if (all.All(f => f.SizeAt(s) <= f.Floor)) return s;
            }
            return 0.5f;
        }

        // New widths: each column at least what it needs, the room for it taken from the columns with spare room in proportion
        // to that spare room, the whole within room (and no wider than now plus what was short); when the needs together are
        // more than the room, the columns that need the most give up what is missing (up to 30% each) - one column a little
        // short rather than every column a little short (AD-PAYR-GROSS-ADJ, 16-Nov-2026: 8 findings became 11).
        static float[] Share(float[] now, float[] need, float room)
        {
            int n = now.Length;
            float all = need.Sum();
            if (all > room)
            {
                float[] s = need.ToArray();
                float missing = all - room;
                foreach (int i in Enumerable.Range(0, n).OrderByDescending(i => need[i]))
                {
                    float give = Math.Min(missing, 0.3f * need[i]);
                    s[i] -= give;
                    missing -= give;
                    if (missing <= 0) break;
                }
                if (missing > 0) { float left = s.Sum(); s = s.Select(x => x * room / left).ToArray(); }
                return s;
            }
            float[] w = now.Select((x, i) => Math.Max(x, need[i])).ToArray();
            float over = w.Sum() - room;
            if (over > 0)
            {
                float spare = Enumerable.Range(0, n).Sum(i => w[i] - need[i]);
                for (int i = 0; i < n; i++) w[i] -= over * (w[i] - need[i]) / spare;
            }
            return w;
        }

        // The "style" operations that make the items' text smaller (all by the same step), and the words for the summary.
        static string Smaller(List<XRControl> items, Dictionary<XRControl, FitNeed> needs, float scale, JArray ops)
        {
            if (scale >= 1) return "";
            var bySize = new Dictionary<float, List<string>>();
            float from = 0, to = 0;
            foreach (XRControl c in items)
            {
                FitNeed f;
                if (!needs.TryGetValue(c, out f) || f.SizeAt(scale) >= f.Size - 0.01f) continue;
                float z = f.SizeAt(scale);
                List<string> ids;
                if (!bySize.TryGetValue(z, out ids)) bySize[z] = ids = new List<string>();
                ids.Add(c.Name);
                from = Math.Max(from, f.Size);
                to = Math.Max(to, z);
            }
            foreach (KeyValuePair<float, List<string>> kv in bySize) ops.Add(new JObject { ["op"] = "style", ["ids"] = new JArray(kv.Value), ["size"] = kv.Key });
            return bySize.Count == 0 ? "" : ", and made its text a little smaller (" + from + " to " + to + " pt)";
        }

        // A list row's labels standing in columns (one above the other within a column), with the row of titles over them and
        // the totals under them - null when the row isn't that plain: a table, a picture, a box or an upright line in it,
        // items without names, fewer than 3 columns, or titles and totals that don't each stand over one column.
        // editor (30-Nov-2026, the picture editor's column tools - not the program's own fit): a rich text counts as a label
        // (RPA-LV-EMPE-TRNS's running number), and columns may meet by a hair (RPA-TRG-DTL's total a point wider than its column).
        static FitList LabelColumns(XtraReport r, DetailBand db, HashSet<XRControl> caption, string script, bool editor = false)
        {
            float dpi = r.Dpi, hair = editor ? 0.03f * dpi : 0.5f;
            Func<XRControl, bool> texty = c => c is XRLabel || (editor && c is XRRichText);
            List<XRControl> inRow = BandControls(db).Where(c => c.Visible && !IsDeco(c)).ToList();
            if (inRow.Any(c => !(c is XRLine && AbsBounds(c).Height <= 0.06f * dpi) && (!texty(c) || c is XRTableCell || !(c.Parent is Band))))
                return null;
            List<XRControl> labels = inRow.Where(texty).ToList();
            if (labels.Count < 3 || labels.Any(c => string.IsNullOrEmpty(c.Name))) return null;
            var cols = new List<FitColumn>();
            foreach (XRControl c in labels.OrderBy(c => AbsBounds(c).Left))
            {
                RectangleF b = AbsBounds(c);
                FitColumn last = cols.Count > 0 ? cols[cols.Count - 1] : null;
                if (last != null && b.Left < last.Right - hair) { last.Items.Add(c); last.Right = Math.Max(last.Right, b.Right); continue; }
                var col = new FitColumn { Left = b.Left, Right = b.Right };
                col.Items.Add(c);
                cols.Add(col);
            }
            if (cols.Count < 3) return null;
            Func<RectangleF, FitColumn, float> across = (t, col) => Math.Min(t.Right, col.Right) - Math.Max(t.Left, col.Left);
            // the columns an item stands over: one it mostly stands over, or two or three it reaches well into (a title over
            // two boxes side by side - AD-PAYR-GROSS-ADJ's "ALLW/DED UNIT" over the unit and its measure)
            Func<XRControl, List<int>> hits = c =>
            {
                RectangleF b = AbsBounds(c);
                // the editor: a title reaching a little into the next column (RPA-LV-EMPE-TRNS's "Leave Type" into Name) isn't over
                // it - over a column means a quarter of the title at least, or most of the column
                List<int> hit = Enumerable.Range(0, cols.Count).Where(i => across(b, cols[i]) > Math.Max(1f, 0.15f * (cols[i].Right - cols[i].Left)) &&
                    (!editor || across(b, cols[i]) >= 0.25f * b.Width || across(b, cols[i]) >= 0.85f * (cols[i].Right - cols[i].Left))).ToList();
                if (hit.Count == 1 && across(b, cols[hit[0]]) < 0.5f * Math.Min(b.Width, cols[hit[0]].Right - cols[hit[0]].Left)) return null;
                return hit.Count >= 1 && hit.Count <= 3 && hit[hit.Count - 1] - hit[0] == hit.Count - 1 ? hit : null;
            };
            Func<XRControl, bool> plain = c => texty(c) && !(c is XRTableCell) && c.Parent is Band && c.Visible && !IsDeco(c) && !string.IsNullOrEmpty(c.Name);
            // the row of titles: in a header band of the same report part, level with each other, over 3 columns or more
            List<KeyValuePair<XRControl, List<int>>> titles = null;
            Func<List<KeyValuePair<XRControl, List<int>>>, int> covered = l => l == null ? 0 : l.SelectMany(x => x.Value).Distinct().Count();
            foreach (Band b in AllBands(r).Where(b => (b is PageHeaderBand || b is GroupHeaderBand) && b.Parent == db.Parent))
            {
                var mine = BandControls(b).Where(c => plain(c) && caption.Contains(c)).Select(c => new KeyValuePair<XRControl, List<int>>(c, hits(c)))
                                          .Where(kv => kv.Value != null).OrderBy(kv => AbsBounds(kv.Key).Top).ToList();
                var levels = new List<List<KeyValuePair<XRControl, List<int>>>>();
                foreach (KeyValuePair<XRControl, List<int>> kv in mine)
                {
                    List<KeyValuePair<XRControl, List<int>>> level = levels.Count > 0 ? levels[levels.Count - 1] : null;
                    if (level == null || AbsBounds(kv.Key).Top >= level.Max(x => AbsBounds(x.Key).Bottom) - 1f) levels.Add(level = new List<KeyValuePair<XRControl, List<int>>>());
                    level.Add(kv);
                }
                if (levels.Count == 0) continue;
                // the best line of titles, with the lines right above and below it - a title of one word per line ("Time" /
                // "Wkd" / "From", RP_PAYR_ONE_TIME_WEB_OT) moves as one; only the top line moved, and "From" stayed behind
                int best = Enumerable.Range(0, levels.Count).OrderByDescending(i => covered(levels[i])).First();
                int top = best, bottom = best;
                float near = 0.12f * dpi;
                while (top > 0 && AbsBounds(levels[top][0].Key).Top - levels[top - 1].Max(x => AbsBounds(x.Key).Bottom) <= near) top--;
                while (bottom + 1 < levels.Count && AbsBounds(levels[bottom + 1][0].Key).Top - levels[bottom].Max(x => AbsBounds(x.Key).Bottom) <= near) bottom++;
                var block = levels.Skip(top).Take(bottom - top + 1).SelectMany(x => x).ToList();
                if (covered(block) > covered(titles)) titles = block;
            }
            if (covered(titles) < 3) titles = null;
            if (titles != null)
            {
                // any other text level with the titles over the columns would be left behind: not plain enough
                Band tb = titles[0].Key.Band;
                float y0 = titles.Min(x => AbsBounds(x.Key).Top), y1 = titles.Max(x => AbsBounds(x.Key).Bottom);
                var mineSet = new HashSet<XRControl>(titles.Select(x => x.Key));
                foreach (XRControl c in BandControls(tb).Where(c => plain(c) && !mineSet.Contains(c)))
                {
                    RectangleF b = AbsBounds(c);
                    if (Math.Min(b.Bottom, y1) - Math.Max(b.Top, y0) > 1f && b.Left < cols[cols.Count - 1].Right && b.Right > cols[0].Left) return null;
                }
            }
            // the titles and the totals (values in a footer band of the same report part): over one column they belong to it,
            // over two or three side by side (a title over a value and its unit) they stretch with them (FitSpan)
            var list = new FitList { Cols = cols };
            var extra = new List<KeyValuePair<XRControl, List<int>>>(titles ?? new List<KeyValuePair<XRControl, List<int>>>());
            foreach (XRControl c in AllBands(r).Where(b => (b is GroupFooterBand || b is ReportFooterBand) && b.Parent == db.Parent)
                                               .SelectMany(b => BandControls(b)).Where(c => plain(c) && (LooksLikeData(c) || FilledByScript(c, script))))
            {
                List<int> h = hits(c);
                if (h != null) extra.Add(new KeyValuePair<XRControl, List<int>>(c, h));
            }
            foreach (KeyValuePair<XRControl, List<int>> kv in extra)
            {
                if (kv.Value.Count > 1) { list.Spans.Add(new FitSpan { Item = kv.Key, First = kv.Value[0], Last = kv.Value[kv.Value.Count - 1] }); continue; }
                FitColumn col = cols[kv.Value[0]];
                col.Items.Add(kv.Key);
                if (editor) continue;           // the editor measures a column by its values: a title may reach a little past them
                RectangleF b = AbsBounds(kv.Key);
                col.Left = Math.Min(col.Left, b.Left);
                col.Right = Math.Max(col.Right, b.Right);
            }
            for (int i = 0; i + 1 < cols.Count; i++) if (cols[i].Right > cols[i + 1].Left + hair) return null;
            // no two of the items on top of each other
            foreach (IGrouping<Band, XRControl> g in cols.SelectMany(c => c.Items).Concat(list.Spans.Select(s => s.Item)).GroupBy(c => c.Band))
            {
                List<RectangleF> rs = g.Select(AbsBounds).ToList();
                for (int i = 0; i < rs.Count; i++)
                    for (int j = i + 1; j < rs.Count; j++)
                        if (Hits(rs[i], rs[j])) return null;
            }
            return list;
        }

        // The fit of one list of boxes (see FitColumns): new places and widths for the columns, each column's items moved and
        // widened with it (an item across most of its column across all of it, a narrower one in proportion), the room taken
        // from columns with spare room and from free room to the right, gaps of at least ColumnGap. Null when nothing is short
        // or an item would end up on top of another.
        static JArray FitLabelColumns(XtraReport r, FitList list, Dictionary<XRControl, FitNeed> needs, float gap, out string said, List<string> roomOnly)
        {
            said = null;
            List<FitColumn> cols = list.Cols;
            int n = cols.Count;
            float dpi = r.Dpi;
            float[] now = cols.Select(c => c.Right - c.Left).ToArray();
            float[] gaps = Enumerable.Range(0, n - 1).Select(i => Math.Max(0, cols[i + 1].Left - cols[i].Right)).ToArray();
            float usable = UsableWidth(r);
            float content = AllNonBand(r).Where(c => !IsDeco(c) && c.Visible).Select(c => AbsBounds(c).Right).DefaultIfEmpty(usable).Max();
            float rightEdge = Math.Max(cols[n - 1].Right, content < 0.9f * usable ? content : usable);
            float room = rightEdge - cols[0].Left;
            // an item across most of its column takes all of it; a narrower one keeps its part, so its column needs more
            Func<XRControl, int, bool> full = (c, i) => AbsBounds(c).Width >= 0.85f * now[i];
            // the gap each pair of columns needs between their boxes: ColumnGap between their texts, less the room inside the
            // boxes on those sides (the least of the column's items)
            Func<int, bool, float> pad = (i, left) => cols[i].Items.Where(needs.ContainsKey).Select(c => PadSide(c, dpi, left)).DefaultIfEmpty(0).Min();
            float[] least = Enumerable.Range(0, n - 1).Select(i => Math.Max(0, gap - pad(i, false) - pad(i + 1, true))).ToArray();
            Func<float, float[]> needAt = s =>
            {
                float[] v = Enumerable.Range(0, n).Select(i =>
                    Math.Max(Math.Min(now[i], 0.15f * dpi), cols[i].Items.Select(c =>
                    {
                        FitNeed f;
                        if (!needs.TryGetValue(c, out f)) return 0f;
                        return full(c, i) ? f.At(s) : f.At(s) * now[i] / Math.Max(1f, AbsBounds(c).Width);
                    }).DefaultIfEmpty(0).Max())).ToArray();
                // an item over several columns takes its part of them (as now): they get together what it needs
                foreach (FitSpan sp in list.Spans)
                {
                    FitNeed f;
                    if (!needs.TryGetValue(sp.Item, out f)) continue;
                    RectangleF b = AbsBounds(sp.Item);
                    float part = Math.Max(0.1f, b.Width / Math.Max(1f, cols[sp.Last].Right - cols[sp.First].Left));
                    float between = 0, have = 0;
                    for (int i = sp.First; i <= sp.Last; i++) { have += v[i]; if (i < sp.Last) between += least[i]; }
                    float want = f.At(s) / part - between;
                    if (want > have + 0.5f) for (int i = sp.First; i <= sp.Last; i++) v[i] += (want - have) * v[i] / Math.Max(1f, have);
                }
                return v;
            };
            float[] need1 = needAt(1);
            // something to do: a column too narrow, or two columns too close (16-Nov-2026: "1,250.50" 4 from the dates)
            if (!Enumerable.Range(0, n).Any(i => need1[i] > now[i] + 0.5f) && !Enumerable.Range(0, n - 1).Any(i => gaps[i] < least[i] - 0.5f)) return null;
            // the gaps: as they are where wider than that and there is room for it, else down to it
            float wide = Enumerable.Range(0, n - 1).Sum(i => Math.Max(gaps[i], least[i])), narrow = least.Sum();
            List<XRControl> everything = cols.SelectMany(c => c.Items).Concat(list.Spans.Select(sp => sp.Item)).ToList();
            List<FitNeed> all = everything.Where(needs.ContainsKey).Select(c => needs[c]).ToList();
            float scale = Scale(needAt, room - narrow, all);
            float[] need = needAt(scale);
            float[] newGaps;
            if (need.Sum() + wide <= room) newGaps = Enumerable.Range(0, n - 1).Select(i => Math.Max(gaps[i], least[i])).ToArray();
            else
            {
                float excess = Enumerable.Range(0, n - 1).Sum(i => Math.Max(0, gaps[i] - least[i])), left = Math.Max(0, room - need.Sum() - narrow);
                newGaps = Enumerable.Range(0, n - 1).Select(i => least[i] + (excess > 0 ? Math.Max(0, gaps[i] - least[i]) * Math.Min(1, left / excess) : 0)).ToArray();
            }
            if (roomOnly != null)
            {
                // the sums for the AI: each column (its title, its boxes), and the whole list against the room
                float all1 = need1.Sum() + least.Sum();
                var parts = new List<string>();
                for (int i = 0; i < n; i++)
                {
                    XRControl title = cols[i].Items.FirstOrDefault(c => !(c.Band is DetailBand) && (c.Band is PageHeaderBand || c.Band is GroupHeaderBand));
                    string what = title != null ? "\"" + Short(CleanText(title.Text), 22) + "\" " : "";
                    parts.Add(what + "[" + string.Join("/", cols[i].Items.Where(c => c.Band is DetailBand).Select(c => c.Name)) + "] " + Math.Round(now[i]) + " wide, needs " +
                              Math.Round(need1[i]) + (need1[i] > now[i] + 0.5f ? " (" + Math.Round(need1[i] - now[i]) + " SHORT)" : ""));
                }
                roomOnly.Add("LIST COLUMNS (boxes side by side in a list row, left to right; values as the picture shows them): " + string.Join("; ", parts) +
                             ". In all they need about " + Math.Round(all1) + " with the gaps between them, and there is " + Math.Round(room) + " up to the page's right edge" +
                             (all1 > room + 1
                                 ? " - TOO WIDE by " + Math.Round(all1 - room) + ": no widths can fix that - put two values of a row one above the other in one column (a " +
                                   "code over its description, a user over a time, as the original report does; the row grows to two lines), or make the list's text " +
                                   "smaller (not below 7 pt)"
                                 : " - widen the short columns, taking the room from columns with spare room and from free room to the right"));
                return null;
            }
            float[] w = Share(now, need, room - newGaps.Sum());
            if (FitTrace != null)
            {
                FitTrace("list: room " + room + ", scale " + scale + ", gaps now " + string.Join("/", gaps.Select(g => Math.Round(g))) + " -> " + string.Join("/", newGaps.Select(g => Math.Round(g))));
                for (int i = 0; i < n; i++)
                    FitTrace("  col " + i + " [" + string.Join(",", cols[i].Items.Select(c => c.Name)) + "] now " + Math.Round(now[i]) + " need " + Math.Round(need1[i]) + "/" + Math.Round(need[i]) + " -> " + Math.Round(w[i]));
                foreach (FitSpan sp in list.Spans) FitTrace("  span " + sp.Item.Name + " cols " + sp.First + "-" + sp.Last);
            }
            // the new places
            var ops = new JArray();
            var moved = new Dictionary<XRControl, RectangleF>();
            var lefts = new float[n];
            float x = cols[0].Left;
            for (int i = 0; i < n; i++)
            {
                lefts[i] = x;
                float k = w[i] / Math.Max(1f, now[i]);
                foreach (XRControl c in cols[i].Items)
                {
                    RectangleF b = AbsBounds(c);
                    float nx = full(c, i) ? x : x + (b.Left - cols[i].Left) * k, nw = full(c, i) ? w[i] : b.Width * k;
                    moved[c] = new RectangleF(nx, b.Top, nw, b.Height);
                }
                x += w[i] + (i < n - 1 ? newGaps[i] : 0);
            }
            // an item over several columns: its left edge goes with the first, its right edge with the last
            Func<int, float, float> along = (i, at) => lefts[i] + (at - cols[i].Left) * w[i] / Math.Max(1f, now[i]);
            foreach (FitSpan sp in list.Spans)
            {
                RectangleF b = AbsBounds(sp.Item);
                float l = along(sp.First, b.Left), rr = along(sp.Last, b.Right);
                moved[sp.Item] = new RectangleF(l, b.Top, Math.Max(4, rr - l), b.Height);
            }
            // nothing ends up on top of another item
            foreach (IGrouping<Band, XRControl> g in moved.Keys.GroupBy(c => c.Band))
            {
                List<XRControl> others = BandControls(g.Key).Where(c => c.Visible && !IsDeco(c) && !(c is XRLine) && !moved.ContainsKey(c) && c.Parent is Band).ToList();
                foreach (XRControl c in g)
                {
                    RectangleF to = moved[c], was = AbsBounds(c);
                    foreach (XRControl o in others)
                    {
                        RectangleF ob = AbsBounds(o);
                        if (Hits(to, ob) && !Hits(was, ob)) return null;
                    }
                    foreach (XRControl o in g) if (o != c && Hits(to, moved[o]) && !Hits(was, AbsBounds(o))) return null;
                }
            }
            foreach (KeyValuePair<XRControl, RectangleF> kv in moved)
            {
                RectangleF b = AbsBounds(kv.Key);
                if (Math.Abs(kv.Value.Left - b.Left) < 0.3f && Math.Abs(kv.Value.Width - b.Width) < 0.3f) continue;
                var moveOp = new JObject { ["op"] = "move", ["ids"] = new JArray(kv.Key.Name), ["x"] = Math.Round(kv.Value.Left, 2) };
                var sizeOp = new JObject { ["op"] = "resize", ["ids"] = new JArray(kv.Key.Name), ["w"] = Math.Round(kv.Value.Width, 2) };
                // narrower first, then moved; or moved first, then wider - so the page's edge never stops either
                if (kv.Value.Width <= b.Width) { ops.Add(sizeOp); ops.Add(moveOp); }
                else { ops.Add(moveOp); ops.Add(sizeOp); }
            }
            string smaller = Smaller(everything, needs, scale, ops);
            if (ops.Count == 0) return null;
            said = "Gave the list's columns the room their text needs and a small gap between neighbours, from the roomier columns" +
                   (rightEdge > cols[n - 1].Right + 0.5f ? " and the free space to the right" : "") + smaller + ".";
            return ops;
        }

        // Two boxes overlapping by more than a hair both ways.
        static bool Hits(RectangleF a, RectangleF b)
        {
            return Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left) > 1f && Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top) > 1f;
        }

        // Every visual brick of a page with its place on the page (bricks inside panels and tables placed relative to them).
        static List<KeyValuePair<VisualBrick, RectangleF>> DrawnBricks(IEnumerable bricks)
        {
            var drawn = new List<KeyValuePair<VisualBrick, RectangleF>>();
            Placed(bricks, PointF.Empty, drawn);
            return drawn;
        }

        // The width of a text on one line in an item's font, typographic (as the measuring above), at the report's unit; 0 when
        // the font can't be measured.
        static float OneLineWidth(string text, XRControl c, float dpi)
        {
            try
            {
                object fs = GetFont(c).GetType().GetProperty("Style").GetValue(GetFont(c), null);
                using (var bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp))
                using (var font = new Font(FontFamily(c), FontSize(c), (FontStyle)(Convert.ToInt32(fs) & 15), GraphicsUnit.Point))
                {
                    g.PageUnit = GraphicsUnit.Inch;
                    return g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width * dpi;
                }
            }
            catch
            {
                return 0;
            }
        }

        /// <summary>
        /// Plain findings for the self-check: text the report engine draws and then covers, half or more, with something
        /// filled that it draws after it - a bar across the page over the table or box holding the text, an item with a
        /// background over another. The picture then shows an empty filled area where the text should be: PaySlip lost
        /// both TOTAL rows and the YTD figures that way, and the measuring above saw nothing (3-Nov-2026). Page 1 with the
        /// preview's made-up values; text the original report already covers is left out (its own design). A box the
        /// restyle drew is named by the operation that made it (pass the version's operations). Never throws.
        /// </summary>
        public static List<string> HiddenText(byte[] repx, byte[] original, IEnumerable<string> trustedFolders, JArray ops)
        {
            var found = new List<string>();
            try
            {
                List<Tuple<XRControl, string, XRControl>> now = Covered(repx, trustedFolders);
                if (now.Count == 0) return found;
                var already = new HashSet<string>(original == null ? new string[0] : Covered(original, trustedFolders).Select(t => t.Item1.Name));
                XtraReport orig = original == null ? null : Open(original, trustedFolders);
                foreach (IGrouping<XRControl, Tuple<XRControl, string, XRControl>> g in now.Where(t => !already.Contains(t.Item1.Name)).GroupBy(t => t.Item3))
                {
                    if (found.Count >= 8) break;
                    List<string> under = g.Select(t => t.Item1.Name + " \"" + Short(t.Item2, 24) + "\"").Distinct().ToList();
                    bool drawn = IsDeco(g.Key);
                    // See-through in the original and lying over them there too: the background the restyle gave it is what
                    // hides them, and moving it breaks the layout - RPA_DETAIL_VARIANCE's tall box over a description and its
                    // amounts was moved under the row, where it read as the next row's first line (5-Nov-2026).
                    XRControl was = drawn || orig == null || string.IsNullOrEmpty(g.Key.Name) ? null : orig.FindControl(g.Key.Name, true);
                    bool seeThrough = was != null && IsNone(was.BackColor) && g.Any(t =>
                    {
                        XRControl item = string.IsNullOrEmpty(t.Item1.Name) ? null : orig.FindControl(t.Item1.Name, true);
                        return item != null && Overlaps(AbsBounds(was), AbsBounds(item));
                    });
                    found.Add(string.Join(", ", under.Take(8)) + (under.Count > 8 ? " and " + (under.Count - 8) + " more" : "") + ": hidden - " +
                              CoverName(g.Key, ops) + " is drawn on top of " + (under.Count == 1 ? "it" : "them") +
                              " (the picture shows a filled area where the text should be); the text must show - " +
                              (drawn ? "colour the items or their table cells instead (style background) and drop that operation"
                                     : seeThrough ? "make " + g.Key.Name + " see-through again (style background none): it lies over them in the original too, " +
                                                    "with no fill - do not move or resize anything"
                                                  : "move or resize them so they no longer overlap"));
                }
            }
            catch
            {
                // a version the engine can't lay out: no finding rather than a wrong one
            }
            return found;
        }

        /// <summary>
        /// Plain findings from page 1 as the engine draws it, sub-reports inside (subs, as the version's picture has them), for
        /// the self-check (5-Nov-2026, RPA_PAYR_COMMIT): text too close in colour to what is behind it - dark on dark as well
        /// as light on light; two lines running side by side a few units apart (a box's outline and an item's border); a line
        /// that stops just short of another or runs just past it; a line running out of the box it starts in; a dark fill
        /// taller than a row. What the original report already does itself is left out. Never throws.
        /// </summary>
        public static List<string> PageProblems(byte[] repx, byte[] original, IEnumerable<string> trustedFolders, Func<string, XtraReport> subs, JArray ops)
        {
            var found = new List<string>();
            try
            {
                List<KeyValuePair<VisualBrick, RectangleF>> now = DrawnPage(repx, trustedFolders, subs);
                List<KeyValuePair<VisualBrick, RectangleF>> was = original == null ? new List<KeyValuePair<VisualBrick, RectangleF>>()
                                                                                   : DrawnPage(original, trustedFolders, null);
                // the report's scripts, before the preview removes them: which labels a script fills (titles)
                string script = Open(repx, trustedFolders).ScriptsSource ?? "";
                found.AddRange(Unreadable(now, was, ops, script));
                List<Seg> segs = Segments(now), oldSegs = Segments(was);
                var doubled = new HashSet<string>();      // owners of double lines: their near misses are the same thing
                found.AddRange(SideBySide(segs, oldSegs, ops, doubled));
                found.AddRange(NotMeeting(segs, oldSegs, ops, doubled));
                found.AddRange(OutOfBox(now, segs, ops));
                found.AddRange(TallDarkFills(now, was, ops));
                if (original != null) found.InsertRange(0, Squeezed(Open(repx, trustedFolders), Open(original, trustedFolders)));
            }
            catch
            {
                // a version the engine can't lay out: no finding rather than a wrong one
            }
            return found.Take(10).ToList();
        }

        // A column squeezed far narrower than it was (5-Nov-2026, RPT-OVER-SUMMARY-CLM): in a table, a wider column takes its
        // room from the one next to it, and widening "Type" to stop its title breaking crushed "Hours" to 18 - its title and
        // every value broke over three lines. Under 60% of its old width and under half an inch.
        static List<string> Squeezed(XtraReport now, XtraReport was)
        {
            var found = new List<string>();
            Dictionary<string, XRControl> old = AllNonBand(was).Where(c => !string.IsNullOrEmpty(c.Name)).GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.First());
            foreach (XRControl c in AllNonBand(now).Where(c => c is XRLabel && c.Visible && !IsDeco(c)))
            {
                XRControl o;
                if (!old.TryGetValue(c.Name ?? "", out o) || c.WidthF >= 0.6f * o.WidthF || c.WidthF >= 0.5f * now.Dpi) continue;
                found.Add(c.Name + " \"" + Short(c.Text, 24) + "\": squeezed to " + Math.Round(c.WidthF) + " wide (it was " + Math.Round(o.WidthF) + ") - its text and " +
                          "values no longer fit; give it back its room" + (c is XRTableCell ? " (in a table, take the room from a column with spare space)" : ""));
                if (found.Count >= 3) break;
            }
            return found;
        }

        // Page 1's visual bricks in drawing order, with their places on the page (document units: 300 a inch).
        static List<KeyValuePair<VisualBrick, RectangleF>> DrawnPage(byte[] repx, IEnumerable<string> trustedFolders, Func<string, XtraReport> subs)
        {
            var drawn = new List<KeyValuePair<VisualBrick, RectangleF>>();
            XtraReport r = Open(repx, trustedFolders);
            PrepareForPreview(r, subs);
            r.CreateDocument(false);
            if (r.Pages.Count > 0) Placed(r.Pages[0].InnerBricks, PointF.Empty, drawn);
            return drawn;
        }

        const float DocPerUnit = 3f;      // document units (1/300 inch) in one outline unit (1/100 inch)

        static bool Opaque(Color c) { return !c.IsEmpty && c.A >= 200; }

        // The WCAG contrast of two colours: 1 (same) to 21 (black on white).
        static double Contrast(Color a, Color b)
        {
            Func<int, double> f = v => { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); };
            Func<Color, double> lum = c => 0.2126 * f(c.R) + 0.7152 * f(c.G) + 0.0722 * f(c.B);
            double la = lum(a), lb = lum(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        static string NameOf(VisualBrick b) { return ((b?.BrickOwner as XRControl)?.Name) ?? ""; }

        // What a brick fills its area with, or Empty.
        static Color FillOf(VisualBrick b)
        {
            var shape = b as ShapeBrick;
            if (shape != null && Opaque(shape.FillColor)) return shape.FillColor;
            return Opaque(b.BackColor) ? b.BackColor : Color.Empty;
        }

        // Text whose colour is too close to what is drawn behind it (a contrast under 3, the least for large text).
        static List<string> Unreadable(List<KeyValuePair<VisualBrick, RectangleF>> now, List<KeyValuePair<VisualBrick, RectangleF>> was, JArray ops, string script)
        {
            Func<List<KeyValuePair<VisualBrick, RectangleF>>, List<Tuple<string, string, Color, Color, VisualBrick>>> poor = drawn =>
            {
                var list = new List<Tuple<string, string, Color, Color, VisualBrick>>();
                for (int i = 0; i < drawn.Count; i++)
                {
                    var tb = drawn[i].Key as TextBrick;
                    string text = (tb?.Text ?? "").Trim();
                    var owner = tb?.BrickOwner as XRControl;
                    if (tb == null || owner == null || IsDeco(owner) || text.Length == 0 || !Opaque(tb.ForeColor)) continue;
                    RectangleF t = drawn[i].Value;
                    var mid = new PointF(t.X + t.Width / 2, t.Y + t.Height / 2);
                    // Its own background, else the smallest filled thing under its middle, else the white page. Not the
                    // order the page lists them in: it lists a box's shape after the caption the shape is painted under
                    // (RPA_PAYR_COMMIT's "Deduction", 5-Nov-2026).
                    Color bg = Opaque(tb.BackColor) ? tb.BackColor : Color.Empty;
                    VisualBrick from = null;
                    if (bg.IsEmpty)
                    {
                        KeyValuePair<VisualBrick, RectangleF> under = drawn.Where((d, j) => j != i && !FillOf(d.Key).IsEmpty && d.Value.Contains(mid))
                                                                           .OrderBy(d => d.Value.Width * d.Value.Height).FirstOrDefault();
                        if (under.Key != null) { bg = FillOf(under.Key); from = under.Key; }
                    }
                    if (bg.IsEmpty) bg = Color.White;
                    if (Contrast(tb.ForeColor, bg) < 3.0) list.Add(Tuple.Create(owner.Name ?? "", text, tb.ForeColor, bg, from));
                }
                return list;
            };
            var already = new HashSet<string>(poor(was).Select(p => p.Item1));
            var found = new List<string>();
            // Text that grows taller than its box when printed (a long title on a second line) and runs out of the fill behind
            // it: the fill is fitted to the box, so the AI's "dark fill behind the title" never reached the second line
            // (RPA_PAYR_COMMIT, Banded, 3 rounds, 5-Nov-2026). Said as what to do: a box tall enough, or smaller text.
            var grown = new HashSet<string>();
            for (int i = 0; i < now.Count && grown.Count < 2; i++)
            {
                var tb = now[i].Key as TextBrick;
                var owner = tb?.BrickOwner as XRControl;
                RectangleF t = now[i].Value;
                if (tb == null || owner == null || IsDeco(owner) || (tb.Text ?? "").Trim().Length == 0 || !Opaque(tb.ForeColor)) continue;
                // captions and script-filled titles (their preview text is the real words); a field's made-up value is no
                // guide to how long the real ones are ("Sample 1" in a narrow total cell)
                if (LooksLikeData(owner) && !FilledByScript(owner, script)) continue;
                // a script that fills in a value gets made-up text in the preview ("Sample 1", a number, a date): no guide either
                if (Regex.IsMatch((tb.Text ?? "").Trim(), @"^(Sample \d+|[\d.,:/ -]+( ?[AP]M)?|[\d.,]+ ?%)$", RegexOptions.IgnoreCase)) continue;
                if (t.Height <= owner.HeightF * DocPerUnit * 1.15f + 3) continue;
                var topMid = new PointF(t.X + t.Width / 2, t.Y + 4);
                var bottomMid = new PointF(t.X + t.Width / 2, t.Bottom - 4);
                bool fillEnds = now.Any(d => d.Key != tb && !FillOf(d.Key).IsEmpty && Contrast(tb.ForeColor, FillOf(d.Key)) >= 3.0 &&
                                             d.Value.Contains(topMid) && !d.Value.Contains(bottomMid));
                if (!fillEnds || grown.Contains(owner.Name ?? "")) continue;
                grown.Add(owner.Name ?? "");
                found.Add(owner.Name + " \"" + Short(tb.Text, 24) + "\": printed, the text grows to about " + Math.Round(t.Height / (owner.HeightF * DocPerUnit), 1) +
                          " times its box's height (more lines than the box holds) and runs out of the fill behind it, where it can't be read - make the box " +
                          "tall enough for all its lines (resize h; a bar or band behind it follows the box) or the text smaller so it fits");
            }
            foreach (var g in poor(now).Where(p => !already.Contains(p.Item1) && !grown.Contains(p.Item1)).GroupBy(p => Hex(p.Item3) + " on " + Hex(p.Item4) + "|" + NameOf(p.Item5)))
            {
                List<string> who = g.Select(p => p.Item1 + " \"" + Short(p.Item2, 20) + "\"").Distinct().ToList();
                var first = g.First();
                var behind = first.Item5?.BrickOwner as XRControl;
                found.Add(string.Join(", ", who.Take(6)) + (who.Count > 6 ? " and " + (who.Count - 6) + " more" : "") + ": " + Hex(first.Item3) + " text on " +
                          Hex(first.Item4) + (behind == null ? "" : " (" + CoverName(behind, ops) + ")") +
                          " - too little contrast, it can't be read: change the text colour or what is behind it");
                if (found.Count >= 3) break;
            }
            return found;
        }

        // A straight line on the page: a line item, a box outline's edge or an item's border. H = across (at = its y, from a0
        // to a1 along x), else down (at = its x, a0..a1 along y). In document units.
        sealed class Seg
        {
            public bool H;
            public float At, A0, A1;
            public string Owner, What;
            public bool Deco;
            public float Len { get { return A1 - A0; } }
        }

        static List<Seg> Segments(List<KeyValuePair<VisualBrick, RectangleF>> drawn)
        {
            var list = new List<Seg>();
            Action<bool, float, float, float, VisualBrick, string> add = (h, at, a0, a1, b, what) =>
            {
                if (a1 - a0 < 15) return;       // shorter than 0.05 inch: a tick, not a line
                var o = b.BrickOwner as XRControl;
                list.Add(new Seg { H = h, At = at, A0 = a0, A1 = a1, Owner = o?.Name ?? "", What = what, Deco = o != null && IsDeco(o) });
            };
            foreach (KeyValuePair<VisualBrick, RectangleF> d in drawn)
            {
                VisualBrick b = d.Key;
                RectangleF r = d.Value;
                string name = NameOf(b);
                var line = b as LineBrick;
                if (line != null)
                {
                    if (!Opaque(line.ForeColor) || line.LineWidth <= 0) continue;
                    string dir = line.LineDirection.ToString();
                    if (dir == "Horizontal") add(true, r.Y + r.Height / 2, r.Left, r.Right, b, LineWhat(name));
                    else if (dir == "Vertical") add(false, r.X + r.Width / 2, r.Top, r.Bottom, b, LineWhat(name));
                    continue;
                }
                var shape = b as ShapeBrick;
                if (shape != null && shape.Shape != null && shape.Shape.GetType().Name == "ShapeRectangle" && shape.LineWidth > 0 && Opaque(shape.ForeColor))
                {
                    string what = "the outline of " + name;
                    add(true, r.Top, r.Left, r.Right, b, what + " (top)");
                    add(true, r.Bottom, r.Left, r.Right, b, what + " (bottom)");
                    add(false, r.Left, r.Top, r.Bottom, b, what + " (left)");
                    add(false, r.Right, r.Top, r.Bottom, b, what + " (right)");
                }
                if (b.Sides != BorderSide.None && b.BorderWidth > 0 && Opaque(b.BorderColor) && !(b is LineBrick))
                {
                    if ((b.Sides & BorderSide.Top) != 0) add(true, r.Top, r.Left, r.Right, b, "the top border of " + name);
                    if ((b.Sides & BorderSide.Bottom) != 0) add(true, r.Bottom, r.Left, r.Right, b, "the bottom border of " + name);
                    if ((b.Sides & BorderSide.Left) != 0) add(false, r.Left, r.Top, r.Bottom, b, "the left border of " + name);
                    if ((b.Sides & BorderSide.Right) != 0) add(false, r.Right, r.Top, r.Bottom, b, "the right border of " + name);
                }
            }
            return list;
        }

        static string LineWhat(string name)
        {
            if (name.StartsWith("aiDeco_RowLine")) return "the row lines (op rowLines)";
            if (name.StartsWith("aiDeco_TopRule")) return "the line under the logo";
            Match m = Regex.Match(name, @"^aiDeco_Line(\d+)");
            if (m.Success) return "the line of operation " + m.Groups[1].Value;
            return "the line " + name;
        }

        // Two lines running along each other a few units apart: they read as a double line (the box's outline and the
        // caption's border of RPA_PAYR_COMMIT, 3 units apart).
        // doubled gets the pairs of items found (their near misses are the same thing, NotMeeting leaves them out). Said as
        // what to do: a line the restyle drew next to an outline goes - it can't be lined up with an edge in another band
        // (the AI tried 3 rounds on RPA_PAYR_COMMIT, Minimal, 5-Nov-2026).
        static List<string> SideBySide(List<Seg> segs, List<Seg> oldSegs, JArray ops, HashSet<string> doubled)
        {
            Func<List<Seg>, List<Tuple<Seg, Seg, float>>> pairs = list =>
            {
                var result = new List<Tuple<Seg, Seg, float>>();
                for (int i = 0; i < list.Count; i++)
                for (int j = i + 1; j < list.Count; j++)
                {
                    Seg a = list[i], b = list[j];
                    if (a.H != b.H || a.What == b.What) continue;
                    float d = Math.Abs(a.At - b.At);
                    if (d < 1.5f || d > 12f) continue;       // the same line, or clearly two
                    float shared = Math.Min(a.A1, b.A1) - Math.Max(a.A0, b.A0);
                    if (shared < 0.5f * Math.Min(a.Len, b.Len)) continue;
                    result.Add(Tuple.Create(a, b, d));
                }
                return result;
            };
            var already = new HashSet<string>(pairs(oldSegs).Select(p => PairKey(p.Item1.Owner, p.Item2.Owner)));
            var found = new List<string>();
            foreach (var p in pairs(segs).Where(p => !already.Contains(PairKey(p.Item1.Owner, p.Item2.Owner))).GroupBy(p => PairKey(p.Item1.Owner, p.Item2.Owner)).Select(g => g.First()))
            {
                doubled.Add(PairKey(p.Item1.Owner, p.Item2.Owner));
                Seg drawn = new[] { p.Item1, p.Item2 }.FirstOrDefault(s => s.What.StartsWith("the line of operation"));
                Seg border = new[] { p.Item1, p.Item2 }.FirstOrDefault(s => s.What.Contains(" border of "));
                Seg outline = new[] { p.Item1, p.Item2 }.FirstOrDefault(s => s.What.StartsWith("the outline of"));
                string fix = drawn != null ? "drop operation " + drawn.What.Substring("the line of operation ".Length) + " (the line it draws) - the other one already draws that edge"
                           : border != null && outline != null ? "drop the border of " + border.Owner + " (style borders none) - the outline already draws that edge"
                           : "keep one (drop an item's border: style borders none) or line them up exactly";
                found.Add(Cap(p.Item1.What) + " and " + p.Item2.What + " run side by side, " + Math.Round(p.Item3 / DocPerUnit, 1) +
                          " apart: they read as a double line - " + fix);
                if (found.Count >= 3) break;
            }
            return found;
        }

        // A line ending just short of a line across its path, or running just past it: frames that don't meet.
        static List<string> NotMeeting(List<Seg> segs, List<Seg> oldSegs, JArray ops, HashSet<string> doubled)
        {
            Func<List<Seg>, List<Tuple<Seg, Seg, float, bool>>> misses = list =>
            {
                var result = new List<Tuple<Seg, Seg, float, bool>>();
                // the row lines follow the list's own items (a sub-report's, in a box of the main report): nothing to fix there
                foreach (Seg a in list.Where(s => !s.What.StartsWith("the row lines")))
                foreach (Seg b in list.Where(s => !s.What.StartsWith("the row lines")))
                {
                    if (a.H == b.H || a.Owner == b.Owner && a.Owner.Length > 0) continue;
                    if (a.At < b.A0 - 3 || a.At > b.A1 + 3) continue;          // a doesn't reach across b's span
                    foreach (float end in new[] { a.A0, a.A1 })
                    {
                        float other = end == a.A0 ? a.A1 : a.A0;
                        float d = Math.Abs(end - b.At);
                        if (d < 1.5f || d > 18f) continue;
                        bool past = (other < b.At && end > b.At) || (other > b.At && end < b.At);
                        result.Add(Tuple.Create(a, b, d, past));
                    }
                }
                return result;
            };
            var already = new HashSet<string>(misses(oldSegs).Select(m => PairKey(m.Item1.Owner, m.Item2.Owner)));
            var found = new List<string>();
            foreach (var m in misses(segs).Where(m => !already.Contains(PairKey(m.Item1.Owner, m.Item2.Owner)) && !doubled.Contains(PairKey(m.Item1.Owner, m.Item2.Owner)))
                                          .GroupBy(m => PairKey(m.Item1.Owner, m.Item2.Owner)).Select(g => g.First()))
            {
                found.Add(Cap(m.Item1.What) + (m.Item4 ? " runs " + Math.Round(m.Item3 / DocPerUnit, 1) + " past " : " stops " + Math.Round(m.Item3 / DocPerUnit, 1) + " short of ") +
                          m.Item2.What + " - make them meet exactly (move or resize the item, or drop its border)");
                if (found.Count >= 3) break;
            }
            return found;
        }

        // A line that starts inside a box and runs out of it (a sub-report's row lines across the gap to the next box).
        static List<string> OutOfBox(List<KeyValuePair<VisualBrick, RectangleF>> drawn, List<Seg> segs, JArray ops)
        {
            List<RectangleF> boxes = drawn.Where(d => d.Key is ShapeBrick || (d.Key.Sides & BorderSide.All) == BorderSide.All && d.Key.BorderWidth > 0)
                                          .Select(d => d.Value).Where(r => r.Width > 60 && r.Height > 60).ToList();
            var found = new List<string>();
            foreach (Seg s in segs.Where(x => x.What.StartsWith("the line") || x.What.StartsWith("the row lines")).GroupBy(x => x.What).Select(g => g.First()))
            {
                PointF start = s.H ? new PointF(s.A0 + 6, s.At) : new PointF(s.At, s.A0 + 6);
                RectangleF? box = boxes.Where(b => b.Contains(start) && (s.H ? s.At > b.Top + 3 && s.At < b.Bottom - 3 : s.At > b.Left + 3 && s.At < b.Right - 3))
                                       .OrderBy(b => b.Width * b.Height).Cast<RectangleF?>().FirstOrDefault();
                if (box == null) continue;
                float past = s.H ? s.A1 - box.Value.Right : s.A1 - box.Value.Bottom;
                if (past <= 6) continue;
                found.Add(Cap(s.What) + " run" + (s.What.StartsWith("the row lines") ? "" : "s") + " " + Math.Round(past / DocPerUnit) +
                          " past the edge of the box " + (s.What.StartsWith("the row lines") ? "they start" : "it starts") + " in - keep " +
                          (s.What.StartsWith("the row lines") ? "them" : "it") + " inside the box");
                if (found.Count >= 2) break;
            }
            return found;
        }

        // A dark fill taller than a row (about 0.6 inch): dark is for one row of column titles or the top band, never a box of
        // rows or values.
        static List<string> TallDarkFills(List<KeyValuePair<VisualBrick, RectangleF>> now, List<KeyValuePair<VisualBrick, RectangleF>> was, JArray ops)
        {
            // the top band (Banded's band in the main colour) is meant to be dark: left out
            Func<VisualBrick, bool> top = b => { Band band = (b.BrickOwner as XRControl)?.Band; return band is ReportHeaderBand || band is PageHeaderBand; };
            Func<List<KeyValuePair<VisualBrick, RectangleF>>, List<Tuple<VisualBrick, float>>> tall = drawn => drawn
                .Where(d => !FillOf(d.Key).IsEmpty && Contrast(FillOf(d.Key), Color.White) > 7 && d.Value.Height > 0.6f * 300 && !top(d.Key))
                .Select(d => Tuple.Create(d.Key, d.Value.Height)).ToList();
            var already = new HashSet<string>(tall(was).Select(t => NameOf(t.Item1)));
            var found = new List<string>();
            foreach (var t in tall(now).Where(t => !already.Contains(NameOf(t.Item1))).GroupBy(t => NameOf(t.Item1)).Select(g => g.First()))
            {
                var owner = t.Item1.BrickOwner as XRControl;
                found.Add((owner == null ? "a box" : CoverName(owner, ops)) + " is filled dark and is " + Math.Round(t.Item2 / 300, 1).ToString(CultureInfo.InvariantCulture) +
                          " inch tall: a dark fill is for one row (column titles, or the top band) - use a pale tint, or colour only the caption row");
                if (found.Count >= 2) break;
            }
            return found;
        }

        static string PairKey(string a, string b) { return string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a; }

        static string Cap(string s) { return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1); }

        // The text items the engine draws on page 1 (preview values) and then covers, half or more, with a filled item drawn
        // after them: (the item, its text, the item covering it).
        static List<Tuple<XRControl, string, XRControl>> Covered(byte[] repx, IEnumerable<string> trustedFolders)
        {
            var result = new List<Tuple<XRControl, string, XRControl>>();
            XtraReport r = Open(repx, trustedFolders);
            PrepareForPreview(r);
            r.CreateDocument(false);
            if (r.Pages.Count == 0) return result;
            var drawn = new List<KeyValuePair<VisualBrick, RectangleF>>();     // in the order the engine draws them
            Placed(r.Pages[0].InnerBricks, PointF.Empty, drawn);
            for (int i = 0; i < drawn.Count; i++)
            {
                var tb = drawn[i].Key as TextBrick;
                var owner = tb?.BrickOwner as XRControl;
                string text = (tb?.Text ?? "").Trim();
                RectangleF t = drawn[i].Value;
                if (owner == null || IsDeco(owner) || text.Length == 0 || t.Width <= 0 || t.Height <= 0) continue;
                for (int j = i + 1; j < drawn.Count; j++)
                {
                    VisualBrick b = drawn[j].Key;
                    var cover = b.BrickOwner as XRControl;
                    if (cover == null || cover == owner || b.BackColor.IsEmpty || b.BackColor.A < 200 || SpannedTogether(owner, cover)) continue;
                    RectangleF o = RectangleF.Intersect(t, drawn[j].Value);
                    if (o.Width * o.Height < 0.5f * t.Width * t.Height) continue;
                    result.Add(Tuple.Create(owner, text, cover));
                    break;
                }
            }
            return result;
        }

        // Two cells of one table where one spans down over the other's row (RowSpan): the cell under the span is the span's
        // own room, and the engine draws the title over it - PRFM_REVW_EMPE_EXEC1_SECA2's two-row column titles were reported
        // "hidden" in three check rounds while the picture showed every one (5-Nov-2026).
        static bool SpannedTogether(XRControl a, XRControl b)
        {
            var ca = a as XRTableCell;
            var cb = b as XRTableCell;
            if (ca == null || cb == null) return false;
            XRTable ta = ca.Row?.Table, tb = cb.Row?.Table;
            return ta != null && ta == tb && (ca.RowSpan > 1 || cb.RowSpan > 1);
        }

        // What covers hidden text, in the self-check's words: a box the restyle drew by the operation that made it (its
        // number n is the operation's place in the list), anything else by its id.
        static string CoverName(XRControl c, JArray ops)
        {
            Match m = Regex.Match(c.Name ?? "", @"^aiDeco_(Bar|TotalBand|RowStripe)(\d+)");
            if (!m.Success) return IsDeco(c) ? "something the restyle drew" : c.Name;
            string kind = m.Groups[1].Value == "Bar" ? "bar" : m.Groups[1].Value == "TotalBand" ? "totalBand" : "rowStripes";
            int n = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var ids = (ops != null && n >= 1 && n <= ops.Count ? ops[n - 1]["ids"] as JArray : null) ?? new JArray();
            return "the filled box of the " + kind + " operation" +
                   (ids.Count > 0 ? " for " + string.Join(", ", ids.Take(6).Select(x => (string)x)) + (ids.Count > 6 ? "..." : "") : "");
        }

        // Every visual brick of a page in drawing order, with its place on the page (bricks inside panels and tables are
        // placed relative to them).
        static void Placed(IEnumerable bricks, PointF at, List<KeyValuePair<VisualBrick, RectangleF>> drawn)
        {
            if (bricks == null) return;
            foreach (object o in bricks)
            {
                var b = o as Brick;
                if (b == null) continue;
                var rect = new RectangleF(b.Rect.X + at.X, b.Rect.Y + at.Y, b.Rect.Width, b.Rect.Height);
                if (b is VisualBrick) drawn.Add(new KeyValuePair<VisualBrick, RectangleF>((VisualBrick)b, rect));
                Placed(Inner(b), rect.Location, drawn);
            }
        }

        // A brick's own bricks (panels, tables, rows), or null.
        static IEnumerable Inner(Brick b)
        {
            PropertyInfo inner = b.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => (p.Name == "InnerBricks" || p.Name == "Bricks") && p.GetIndexParameters().Length == 0)
                .OrderBy(p => p.Name == "InnerBricks" ? 0 : 1).FirstOrDefault();
            return inner?.GetValue(b, null) as IEnumerable;
        }

        // Every brick of a page, those inside panels and tables too.
        static IEnumerable<Brick> Bricks(IEnumerable bricks)
        {
            if (bricks == null) yield break;
            foreach (object o in bricks)
            {
                var b = o as Brick;
                if (b == null) continue;
                yield return b;
                foreach (Brick k in Bricks(Inner(b))) yield return k;
            }
        }

        // Light enough that it needs something dark behind it to be read.
        static bool IsLight(Color c)
        {
            return !c.IsEmpty && c.A > 0 && (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0 > 0.82;
        }

        // Is there something dark behind this item: its own background, a container's, or a box, bar or shape under its middle?
        static bool DarkBehind(XRControl c)
        {
            if (!IsNone(c.BackColor)) return !IsLight(c.BackColor);
            for (XRControl p = c.Parent; p != null && !(p is Band); p = p.Parent)
            {
                if (!IsNone(p.BackColor)) return !IsLight(p.BackColor);
            }
            if (c.Band == null) return true;
            RectangleF b = AbsBounds(c);
            var mid = new PointF(b.X + b.Width / 2, b.Y + b.Height / 2);
            foreach (XRControl o in BandControls(c.Band))
            {
                if (o == c || !o.Visible || !AbsBounds(o).Contains(mid)) continue;
                var shape = o as XRShape;
                if (shape != null && !IsNone(shape.FillColor) && !IsLight(shape.FillColor)) return true;
                if (o is XRLabel && !IsNone(o.BackColor) && !IsLight(o.BackColor)) return true;
            }
            return !IsNone(c.Band.BackColor) && !IsLight(c.Band.BackColor);
        }

        static string GroupInfo(Band b)
        {
            var gh = b as GroupHeaderBand;
            return gh == null ? "" : "[" + string.Join(",", gh.GroupFields.Cast<GroupField>().Select(g => g.FieldName + " " + g.SortOrder)) + "]";
        }

        static string Extra(XRControl c)
        {
            var sr = c as XRSubreport;
            if (sr != null) return "sub=" + sr.ReportSourceUrl;
            var l = c as XRLabel;
            if (l != null) return "summary=" + SummaryRunningOf(l) + " fmt=" + TextFormat(l);
            return "";
        }

        // ------------------------------------------------------------------------------------------------ slots (drag on the picture)

        // Round 1 of dragging on the picture (30-Nov-2026; the user's agreed design, prototype PGnKMwSUHr7xFthqjqniUo): the
        // summary boxes and charts at the top of page 1 sit in SLOTS - rows that share the width evenly (at most
        // MaxSlotsPerRow parts, the summary boxes' gap between them), each heading of a report made from data on a row of its
        // own, carrying the rows under it; a heading left with nothing under it is taken off. The user drags them on the
        // picture (Edit or ask on the picture) and the program keeps the order as ONE operation of the version's change list,
        // applied after everything that places them (the summary boxes, the charts): {op: "slots", rows: [[key, ...], ...],
        // heights: {key: inches}, spans: {key: [left, right]} (a part alone in its row made narrower, see SpanStops)}. Keys:
        // "head:<caption>" (aiSummaryCaption, aiChartsCaption), "box:<aiBox name>" (a report made from data) or "box:<the
        // total it copies>" (an uploaded report's summary box), "chart:<field>". Parts the operation doesn't name (added
        // later) go below, in the rows they stand in. The AI is never shown it and never writes it; every new version carries
        // it over, like the charts.

        /// <summary>The name of the slots operation in a change list.</summary>
        public const string SlotsOpName = "slots";

        /// <summary>The most parts in one row of slots.</summary>
        public const int MaxSlotsPerRow = 4;

        // A part that sits in a slot: a heading, a summary box (its shape, caption and value) or a chart.
        sealed class SlotPart
        {
            public string Key, Kind, Name;                          // Kind: head | box | chart; Name: what the chat calls it
            public XRControl Main;                                  // the heading, the box's shape, the chart
            public List<XRControl> Items = new List<XRControl>();   // what moves with it
            public RectangleF Bounds;                               // where it stands in its band
        }

        /// <summary>The slots operation of a change list, or null.</summary>
        public static JObject SlotsOpIn(JArray ops)
        {
            return (ops ?? new JArray()).OfType<JObject>().LastOrDefault(o => (string)o["op"] == SlotsOpName);
        }

        /// <summary>A change list with this slots operation (at its end) instead of any other; null: with none.</summary>
        public static JArray WithSlotsOp(JArray ops, JObject slotsOp)
        {
            JArray list = WithoutSlots(ops);
            if (slotsOp != null) list.Add(slotsOp.DeepClone());
            return list;
        }

        /// <summary>A change list without its slots operation.</summary>
        public static JArray WithoutSlots(JArray ops)
        {
            return new JArray((ops ?? new JArray()).Where(o => !(o is JObject) || (string)o["op"] != SlotsOpName).Select(o => o.DeepClone()));
        }

        /// <summary>A key the slots operation can name: "head:...", "box:..." or "chart:...".</summary>
        public static bool IsSlotKey(string key)
        {
            return Regex.IsMatch(key ?? "", @"^(head|box|chart):[^\s<>""]{1,100}$");
        }

        // The headings a report made from data has over its summary boxes and its charts (DataReportBuilder): they may be taken
        // off when nothing is left under them (Snapshot leaves their being shown out).
        static readonly string[] SlotHeadings = { "aiSummaryCaption", "aiChartsCaption" };

        static bool IsSlotHeading(XRControl c)
        {
            return c is XRLabel && SlotHeadings.Contains(c.Name ?? "");
        }

        // The field a chart counts: its note (DataReportBuilder.Chart and BoundChart; the charts are drawn again from the charts
        // operation every time a version is made), else its name.
        static string ChartFieldOf(XRChart chart)
        {
            string tag = chart.Tag as string;
            return string.IsNullOrWhiteSpace(tag) ? chart.Name : tag.Trim();
        }

        // The parts at the top of page 1 that sit in slots, in the one band most of them stand in (a part elsewhere, or inside
        // a panel, is left where it is), each with where it stands.
        static List<SlotPart> SlotParts(XtraReport r)
        {
            var parts = new List<SlotPart>();
            foreach (string name in SlotHeadings)
            {
                var l = r.FindControl(name, true) as XRLabel;
                if (l != null && l.Visible) parts.Add(new SlotPart { Key = "head:" + name, Kind = "head", Main = l, Items = { l }, Name = "“" + CleanText(l.Text) + "” heading" });
            }
            foreach (XRShape s in AllNonBand(r).OfType<XRShape>())
            {
                string n = s.Name ?? "";
                Match own = Regex.Match(n, @"^aiBox\d+$"), deco = Regex.Match(n, @"^aiDeco_Box(\d+_\d+)$");
                if (!own.Success && !deco.Success) continue;
                XRControl cap = r.FindControl(own.Success ? n + "Caption" : "aiDeco_BoxCaption" + deco.Groups[1].Value, true);
                XRControl val = r.FindControl(own.Success ? n + "Value" : "aiDeco_BoxValue" + deco.Groups[1].Value, true);
                string total = deco.Success ? val?.Tag as string : null;
                var p = new SlotPart { Key = "box:" + (string.IsNullOrEmpty(total) ? n : total), Kind = "box", Main = s, Name = "“" + CleanText(cap?.Text ?? n) + "” box" };
                p.Items.Add(s);
                if (cap != null) p.Items.Add(cap);
                if (val != null) p.Items.Add(val);
                parts.Add(p);
            }
            foreach (XRChart c in AllNonBand(r).OfType<XRChart>().Where(c => DataReportBuilder.IsChartPart(c)))
            {
                parts.Add(new SlotPart { Key = "chart:" + ChartFieldOf(c), Kind = "chart", Main = c, Items = { c }, Name = "“" + (DataReportBuilder.ChartTitleText(c) ?? c.Name) + "” chart" });
            }
            if (parts.Count == 0) return parts;
            Band band = parts.Where(p => p.Main.Band != null).GroupBy(p => p.Main.Band).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            parts = parts.Where(p => band != null && p.Main.Band == band && p.Items.All(c => c.Parent == band)).ToList();
            foreach (SlotPart p in parts) p.Bounds = AbsBounds(p.Main);
            return parts.GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();
        }

        // The rows the parts stand in now: a heading on its own, parts beside each other (their tops above the row's foot) in one.
        static List<List<SlotPart>> PresentSlotRows(List<SlotPart> parts)
        {
            var rows = new List<List<SlotPart>>();
            List<SlotPart> cur = null;
            float foot = float.MinValue;
            foreach (SlotPart p in parts.OrderBy(p => p.Bounds.Top).ThenBy(p => p.Bounds.Left))
            {
                if (p.Kind == "head")
                {
                    rows.Add(new List<SlotPart> { p });
                    cur = null;
                    continue;
                }
                if (cur != null && cur.Count < MaxSlotsPerRow && p.Bounds.Top < foot - 1)
                {
                    cur.Add(p);
                    foot = Math.Max(foot, p.Bounds.Bottom);
                    continue;
                }
                cur = new List<SlotPart> { p };
                rows.Add(cur);
                foot = p.Bounds.Bottom;
            }
            foreach (List<SlotPart> row in rows) row.Sort((a, b) => a.Bounds.Left.CompareTo(b.Bounds.Left));
            return rows;
        }

        // The rows the slots operation asks for (parts it names that are there), then the parts it doesn't name, in the rows
        // they stand in now, below.
        static List<List<SlotPart>> SlotRows(JObject op, List<SlotPart> parts)
        {
            var byKey = new Dictionary<string, SlotPart>(StringComparer.OrdinalIgnoreCase);
            foreach (SlotPart p in parts) byKey[p.Key] = p;
            var used = new HashSet<SlotPart>();
            var rows = new List<List<SlotPart>>();
            foreach (JArray row in ((op?["rows"] as JArray) ?? new JArray()).OfType<JArray>())
            {
                var list = new List<SlotPart>();
                foreach (string k in row.Select(t => t.Type == JTokenType.String ? (string)t : null))
                {
                    SlotPart p;
                    if (k == null || !byKey.TryGetValue(k, out p) || used.Contains(p)) continue;
                    used.Add(p);
                    if (p.Kind == "head")
                    {
                        if (list.Count > 0) rows.Add(list);
                        rows.Add(new List<SlotPart> { p });
                        list = new List<SlotPart>();
                        continue;
                    }
                    if (list.Count == MaxSlotsPerRow)
                    {
                        rows.Add(list);
                        list = new List<SlotPart>();
                    }
                    list.Add(p);
                }
                if (list.Count > 0) rows.Add(list);
            }
            foreach (List<SlotPart> row in PresentSlotRows(parts))
            {
                List<SlotPart> rest = row.Where(p => !used.Contains(p)).ToList();
                if (rest.Count == 0) continue;
                rows.Add(rest);
                foreach (SlotPart p in rest) used.Add(p);
            }
            return rows;
        }

        /// <summary>The lowest a summary box and a chart can be pulled (inches; the prototype's 48 and 150 pixels), and the highest.</summary>
        public const float MinBoxInches = 0.44f, MinChartInches = 1.36f, MaxSlotInches = 6f;

        // A box or chart ALONE in its row can be made narrower than the row (30-Nov-2026, the user's pick: "where you leave it"):
        // its left and right edges stand on these parts of the row - the edges of the slots in rows of 2, 3 and 4 - so they
        // line up with the parts in other rows; at least a quarter of the row wide. The operation keeps them as spans:
        // {key: [left, right]}. A part sharing its row shares it evenly, as before.
        static readonly double[] SpanStops = { 0, 0.25, 1.0 / 3, 0.5, 2.0 / 3, 0.75, 1 };
        const double MinSpan = 0.25;

        static double SnapStop(double f)
        {
            return SpanStops.OrderBy(s => Math.Abs(s - f)).First();
        }

        // The span the operation gives a part (snapped; null when none, or the whole row, or not a sensible one).
        static double[] SpanOf(JObject op, string key)
        {
            var a = (op?["spans"] as JObject)?[key] as JArray;
            if (a == null || a.Count != 2 || a.Any(t => t.Type != JTokenType.Float && t.Type != JTokenType.Integer)) return null;
            double l = SnapStop((double)a[0]), r = SnapStop((double)a[1]);
            if (r - l < MinSpan - 1e-6 || (l < 1e-6 && r > 1 - 1e-6)) return null;
            return new[] { l, r };
        }

        // Where a span puts a part across the area x0..x1 with the gap between slots: the edges of the slots of a row of 2, 3 or 4.
        static RectangleF SpanRect(double[] span, float x0, float x1, float gap, float y, float h)
        {
            float unit = x1 - x0 + gap;
            return new RectangleF(x0 + (float)span[0] * unit, y, (float)(span[1] - span[0]) * unit - gap, h);
        }

        // "Keep their own size" (30-Nov-2026, the user's pick after trying round 1: a row stretched the summary boxes "all the
        // way"): an operation of version 2 gives every box and chart its own span ({key: [left, right]}, any part of the row -
        // the editor snaps what the user pulls), and a row lines its parts up as they are. Version 1 (round 1: a row shares its
        // width evenly; a part alone in it may be narrower) is kept for versions saved with it.
        static bool OwnSizes(JObject op)
        {
            JToken v = op?["v"];
            return v != null && (v.Type == JTokenType.Integer || v.Type == JTokenType.Float) && (double)v >= 2;
        }

        // A span the operation gives a part as it is (version 2), or null when none or not a sensible one.
        static double[] RawSpan(JObject op, string key)
        {
            var a = (op?["spans"] as JObject)?[key] as JArray;
            if (a == null || a.Count != 2 || a.Any(t => t.Type != JTokenType.Float && t.Type != JTokenType.Integer)) return null;
            double l = (double)a[0], r = (double)a[1];
            return l < -1e-6 || r > 1 + 1e-4 || r - l < 0.05 ? null : new[] { Math.Max(0, l), Math.Min(1, r) };
        }

        // Each part's own place across its row (version 2): the operation's span, else where it stands now - in the row's order,
        // none over the one before it; a row wider than the area is packed from the left, its parts sharing it in proportion to
        // their widths.
        static List<double[]> RowSpans(JObject op, List<SlotPart> row, float x0, float x1, float gap)
        {
            float unit = x1 - x0 + gap;
            List<double[]> spans = row.Select(p => RawSpan(op, p.Key) ?? new[] { Math.Max(0, (double)((p.Bounds.Left - x0) / unit)), Math.Min(1, (double)((p.Bounds.Right + gap - x0) / unit)) }).ToList();
            for (int j = 0; j < spans.Count; j++)
            {
                double w = Math.Max(0.05, spans[j][1] - spans[j][0]);
                double l = j == 0 ? spans[j][0] : Math.Max(spans[j][0], spans[j - 1][1]);
                spans[j] = new[] { l, l + w };
            }
            if (spans[spans.Count - 1][1] > 1 + 1e-6)
            {
                double total = spans.Sum(s => s[1] - s[0]), at = 0;
                for (int j = 0; j < spans.Count; j++)
                {
                    double w = (spans[j][1] - spans[j][0]) / Math.Max(1, total);
                    spans[j] = new[] { at, at + w };
                    at += w;
                }
            }
            return spans;
        }

        // The height a part is given (the operation's, in inches, kept within sense), else its own.
        static float SlotHeight(SlotPart p, JObject op, float inch)
        {
            if (p.Kind == "head") return p.Bounds.Height;
            JToken t = (op?["heights"] as JObject)?[p.Key];
            if (t == null || (t.Type != JTokenType.Float && t.Type != JTokenType.Integer)) return p.Bounds.Height;
            float min = p.Kind == "box" ? MinBoxInches : MinChartInches;
            return Math.Max(min, Math.Min(MaxSlotInches, (float)(double)t)) * inch;
        }

        /// <summary>
        /// Puts the summary boxes and charts in the slots the operation asks for (see above): rows across the parts' own width,
        /// from where the first of them stands; what stands below them in their band moves with their foot, the restyle's own
        /// drawings behind a part move with it. A heading with nothing under it is taken off.
        /// </summary>
        static void ApplySlots(XtraReport r, JObject op, ApplyOutcome outcome)
        {
            List<SlotPart> parts = SlotParts(r);
            if (parts.Count == 0) return;
            Band band = parts[0].Main.Band;
            float inch = r.Dpi, gap = 0.12f * inch, afterRow = 0.08f * inch, afterHead = 0.06f * inch;
            float x0 = parts.Min(p => p.Bounds.Left), x1 = parts.Max(p => p.Bounds.Right);
            float top = parts.Min(p => p.Bounds.Top), oldFoot = parts.Max(p => p.Bounds.Bottom);
            List<List<SlotPart>> rows = SlotRows(op, parts);

            // what else stands in the band: the restyle's drawings behind a part ride with it; what stands below the parts
            // moves with their foot
            var partItems = new HashSet<XRControl>(parts.SelectMany(p => p.Items));
            List<XRControl> others = band.Controls.Cast<XRControl>().Where(c => !partItems.Contains(c)).ToList();
            var riders = new Dictionary<XRControl, SlotPart>();
            foreach (XRControl c in others.Where(IsDeco))
            {
                RectangleF b = AbsBounds(c);
                SlotPart under = parts.FirstOrDefault(p => b.Contains(new PointF(p.Bounds.X + p.Bounds.Width / 2, p.Bounds.Y + p.Bounds.Height / 2)) &&
                                                           b.Width <= p.Bounds.Width * 1.6f + 1 && b.Height <= p.Bounds.Height * 1.6f + 1);
                if (under != null) riders[c] = under;
            }
            List<XRControl> below = others.Where(c => !riders.ContainsKey(c) && c.TopF >= oldFoot - 0.02f * inch).ToList();

            var placed = new List<KeyValuePair<SlotPart, RectangleF>>();
            var taken = new List<string>();
            float y = top;
            for (int i = 0; i < rows.Count; i++)
            {
                List<SlotPart> row = rows[i];
                if (row[0].Kind == "head")
                {
                    if (i + 1 >= rows.Count || rows[i + 1][0].Kind == "head")
                    {
                        row[0].Main.Visible = false;            // nothing under it
                        taken.Add(row[0].Name);
                        continue;
                    }
                    placed.Add(new KeyValuePair<SlotPart, RectangleF>(row[0], new RectangleF(x0, y, x1 - x0, row[0].Bounds.Height)));
                    y += row[0].Bounds.Height + afterHead;
                    continue;
                }
                int n = row.Count;
                float w = (x1 - x0 - (n - 1) * gap) / n, tall = 0;
                List<double[]> own = OwnSizes(op) ? RowSpans(op, row, x0, x1, gap) : null;     // version 2: each its own size
                double[] span = own == null && n == 1 ? SpanOf(op, row[0].Key) : null;       // version 1: alone in its row, maybe narrower
                for (int j = 0; j < n; j++)
                {
                    float h = SlotHeight(row[j], op, inch);
                    RectangleF to = own != null ? SpanRect(own[j], x0, x1, gap, y, h)
                                  : span != null ? SpanRect(span, x0, x1, gap, y, h) : new RectangleF(x0 + j * (w + gap), y, w, h);
                    placed.Add(new KeyValuePair<SlotPart, RectangleF>(row[j], to));
                    tall = Math.Max(tall, h);
                }
                y += tall + afterRow;
            }
            outcome.SlotArea = new[] { x0, x1 };
            float foot = placed.Count == 0 ? top : placed.Max(kv => kv.Value.Bottom);
            float delta = foot - oldFoot;
            float height = Math.Max(0, band.HeightF + delta);         // worked out first: a band grows when an item moves past its foot
            foreach (KeyValuePair<SlotPart, RectangleF> kv in placed) PlaceSlot(kv.Key, kv.Value, riders, inch);
            foreach (XRControl c in below) c.TopF += delta;
            band.HeightF = Math.Max(height, band.Controls.Cast<XRControl>().Where(c => c.Visible).Select(c => c.BottomF).DefaultIfEmpty(0).Max());
            if (taken.Count > 0) outcome.Tidied.Add("taken off, nothing under it: " + string.Join(", ", taken));
        }

        // A part into its slot: a heading across, a chart at the slot's size, a box's shape at the slot's size with its caption
        // and value as wide as it gives them (in the middle up and down, a smaller font when the text no longer fits).
        static void PlaceSlot(SlotPart p, RectangleF to, Dictionary<XRControl, SlotPart> riders, float inch)
        {
            RectangleF from = p.Bounds;
            float dx = to.X - from.X, dy = to.Y - from.Y, dw = to.Width - from.Width, dh = to.Height - from.Height;
            if (p.Kind == "box")
            {
                foreach (XRControl c in p.Items)
                {
                    if (c == p.Main)
                    {
                        c.SizeF = new SizeF(to.Width, to.Height);
                        c.LocationF = new PointF(to.X, to.Y);
                        continue;
                    }
                    c.SizeF = new SizeF(Math.Max(1, c.WidthF + dw), c.HeightF);
                    c.LocationF = new PointF(c.LeftF + dx, c.TopF + dy + dh / 2);
                    var l = c as XRLabel;
                    if (l != null && !l.WordWrap && dw < 0)
                    {
                        float size = FontSize(l);
                        float fit = FitSize(CleanText(l.Text), FontFamily(l), size, l.WidthF, inch);
                        if (fit < size) SetFont(l, FontFamily(l), fit, null, null);
                    }
                }
            }
            else
            {
                p.Main.SizeF = new SizeF(to.Width, p.Kind == "head" ? p.Main.HeightF : to.Height);
                p.Main.LocationF = new PointF(to.X, to.Y);
            }
            foreach (KeyValuePair<XRControl, SlotPart> kv in riders.Where(kv => kv.Value == p))
            {
                XRControl c = kv.Key;
                bool across = Math.Abs(c.WidthF - from.Width) < 1;
                c.LocationF = new PointF(c.LeftF + dx, c.TopF + dy);
                if (across) c.WidthF = to.Width;
            }
        }

        /// <summary>
        /// What the picture editor needs to drag the parts in slots (round 1 of dragging, 30-Nov-2026), measured on the
        /// drawn page: the rows they stand in (each { head, keys }), where each is drawn (px), the area across (x0, x1, px)
        /// and the gaps between them (px); every box and chart also says which part of the row it spans (span [left, right],
        /// 0..1) and whether it is alone in its row (lone). op: the slots operation the page was drawn with, or null; area:
        /// the area the slots were laid out across (px), when they were. Null when page 1 has none.
        /// </summary>
        static JObject SlotInfo(List<SlotPart> parts, Dictionary<XRControl, RectangleF> drawnAt, int dpi, JObject op, float[] area)
        {
            parts = parts.Where(p => drawnAt.ContainsKey(p.Main)).ToList();
            if (parts.Count == 0) return null;
            float gap = 0.12f * dpi;
            List<List<SlotPart>> present = PresentSlotRows(parts);
            // the area across: where the slots were laid out (ApplySlots), else every row's own width - except a part alone in
            // its row made narrower (version 1): the area its span was measured on
            float x0 = float.MaxValue, x1 = float.MinValue;
            if (area != null)
            {
                x0 = area[0];
                x1 = area[1];
            }
            else foreach (List<SlotPart> row in present)
            {
                double[] span = row.Count == 1 && row[0].Kind != "head" ? SpanOf(op, row[0].Key) : null;
                if (span != null)
                {
                    RectangleF b = drawnAt[row[0].Main];
                    float unit = (b.Width + gap) / (float)(span[1] - span[0]), a0 = b.X - (float)span[0] * unit;
                    x0 = Math.Min(x0, a0);
                    x1 = Math.Max(x1, a0 + unit - gap);
                    continue;
                }
                foreach (SlotPart p in row)
                {
                    x0 = Math.Min(x0, drawnAt[p.Main].Left);
                    x1 = Math.Max(x1, drawnAt[p.Main].Right);
                }
            }
            var at = new JObject();
            foreach (SlotPart p in parts)
            {
                RectangleF b = drawnAt[p.Main];
                at[p.Key] = new JObject
                {
                    ["kind"] = p.Kind, ["name"] = p.Name, ["rect"] = new JArray(Math.Round(b.X, 1), Math.Round(b.Y, 1), Math.Round(b.Width, 1), Math.Round(b.Height, 1))
                };
            }
            var rows = new JArray();
            foreach (List<SlotPart> row in present)
            {
                rows.Add(new JObject { ["head"] = row[0].Kind == "head", ["keys"] = new JArray(row.Select(p => p.Key).ToArray()) });
                if (row[0].Kind == "head") continue;
                // each box and chart: which part of the row it spans (version 1's snapped span of a part alone, else as drawn)
                float unit = x1 - x0 + gap;
                foreach (SlotPart p in row)
                {
                    RectangleF b = drawnAt[p.Main];
                    double[] span = (row.Count == 1 && !OwnSizes(op) ? SpanOf(op, p.Key) : null) ??
                                    new[] { (double)((b.Left - x0) / unit), (double)((b.Right + gap - x0) / unit) };
                    var info = (JObject)at[p.Key];
                    if (row.Count == 1) info["lone"] = true;
                    info["span"] = new JArray(Math.Round(Math.Max(0, span[0]), 4), Math.Round(Math.Min(1, span[1]), 4));
                }
            }
            return new JObject
            {
                ["rows"] = rows, ["parts"] = at, ["max"] = MaxSlotsPerRow,
                ["x0"] = Math.Round(x0, 1), ["x1"] = Math.Round(x1, 1),
                ["gap"] = Math.Round(gap, 2), ["afterRow"] = Math.Round(0.08 * dpi, 2), ["afterHead"] = Math.Round(0.06 * dpi, 2),
                ["minBox"] = Math.Round(MinBoxInches * dpi, 1), ["minChart"] = Math.Round(MinChartInches * dpi, 1), ["maxH"] = Math.Round(MaxSlotInches * dpi, 1),
                ["stops"] = new JArray(SpanStops.Select(s => Math.Round(s, 4)).ToArray()), ["minSpan"] = MinSpan
            };
        }

        /// <summary>How the plain line about the boxes and charts the user dragged starts (WithSlotEdits): no wish for the AI -
        /// the slots operation carries it into every new version.</summary>
        public const string SlotsSaidPrefix = "Layout - ";

        /// <summary>
        /// The user's drags on the picture (30-Nov-2026) into the change list's slots operation - version 2, every box and chart
        /// its own size: { kind: "slots", rows: [[key, ...], ...] (as the user left them, top first), spans: {key: [left,
        /// right]} (each box's and chart's place across its row, 0..1), moved: [key], wider: [key], narrower: [key], names:
        /// {key: what the picture called it} } and { kind: "slotHeight", part: key, h, was (pixels at dpi: the new height, the
        /// one before) }. said gets a line for each change ("Layout - moved the “Race” chart"). ops is not changed.
        /// </summary>
        public static JArray WithSlotEdits(JArray ops, JArray edits, int dpi, List<string> said)
        {
            List<JObject> asked = (edits ?? new JArray()).OfType<JObject>().Where(e => (string)e["kind"] == "slots" || (string)e["kind"] == "slotHeight").Take(MaxEdits).ToList();
            if (asked.Count == 0 || dpi <= 0) return ops;
            JObject was = SlotsOpIn(ops);
            var op = was != null ? (JObject)was.DeepClone() : new JObject { ["op"] = SlotsOpName };
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var moved = new List<string>();
            var wider = new List<string>();
            var narrower = new List<string>();
            var taller = new List<string>();
            var shorter = new List<string>();
            bool rowsChanged = false;
            Func<JToken, List<string>> keysOf = a => ((a as JArray) ?? new JArray()).Select(t => t.Type == JTokenType.String ? (string)t : null).Where(IsSlotKey).Take(40).ToList();
            Action<List<string>, IEnumerable<string>> addAll = (list, keys) => { foreach (string k in keys) if (!list.Contains(k, StringComparer.OrdinalIgnoreCase)) list.Add(k); };
            foreach (JObject e in asked)
            {
                foreach (JProperty p in ((e["names"] as JObject) ?? new JObject()).Properties().Take(40))
                {
                    string n = p.Value.Type == JTokenType.String ? Short(CleanText((string)p.Value), 80) : "";
                    if (IsSlotKey(p.Name) && n.Length > 0) names[p.Name] = n;
                }
                if ((string)e["kind"] == "slots")
                {
                    JArray rows = SlotRowsOf(e["rows"] as JArray);
                    if (rows == null) continue;
                    op["rows"] = rows;
                    op["v"] = 2;
                    // the places across their rows of the boxes and charts in the rows the user changed, as the editor laid them out
                    // (packed, snapped where pulled), over the places the version had; every other part stays where it stands
                    var spans = OwnSizes(was) ? ((was["spans"] as JObject)?.DeepClone() as JObject ?? new JObject()) : new JObject();
                    foreach (JProperty p in ((e["spans"] as JObject) ?? new JObject()).Properties().Take(40))
                    {
                        var a = p.Value as JArray;
                        if (!IsSlotKey(p.Name) || p.Name.StartsWith("head:", StringComparison.Ordinal) || a == null || a.Count != 2 ||
                            a.Any(t => t.Type != JTokenType.Float && t.Type != JTokenType.Integer)) continue;
                        double l = (double)a[0], r = (double)a[1];
                        if (l < -1e-6 || r > 1 + 1e-4 || r - l < 0.05) continue;
                        spans[p.Name] = new JArray(Math.Round(Math.Max(0, l), 4), Math.Round(Math.Min(1, r), 4));
                    }
                    if (spans.Count > 0) op["spans"] = spans;
                    else op.Remove("spans");
                    rowsChanged = true;
                    addAll(moved, keysOf(e["moved"]));
                    addAll(wider, keysOf(e["wider"]));
                    addAll(narrower, keysOf(e["narrower"]));
                    continue;
                }
                string part = (string)e["part"];
                JToken h = e["h"], before = e["was"];
                if (!IsSlotKey(part) || part.StartsWith("head:", StringComparison.Ordinal) || h == null || (h.Type != JTokenType.Float && h.Type != JTokenType.Integer)) continue;
                float min = part.StartsWith("box:", StringComparison.Ordinal) ? MinBoxInches : MinChartInches;
                double inches = Math.Round(Math.Max(min, Math.Min(MaxSlotInches, (double)h / dpi)), 3);
                var heights = (op["heights"] as JObject) ?? new JObject();
                heights[part] = inches;
                op["heights"] = heights;
                bool up = before != null && (before.Type == JTokenType.Float || before.Type == JTokenType.Integer) ? (double)h >= (double)before : true;
                (up ? taller : shorter).Add(part);
            }
            if (!rowsChanged && taller.Count == 0 && shorter.Count == 0) return ops;
            Func<string, string> nameOf = k =>
            {
                string n;
                if (names.TryGetValue(k, out n)) return "the " + n;
                return k.StartsWith("box:", StringComparison.Ordinal) ? "a summary box" : k.StartsWith("chart:", StringComparison.Ordinal) ? "a chart" : "a heading";
            };
            if (moved.Count > 0) said.Add(SlotsSaidPrefix + "moved " + SlotNames(moved.Select(nameOf).ToList()));
            if (wider.Count > 0) said.Add(SlotsSaidPrefix + SlotNames(wider.Select(nameOf).ToList()) + " wider");
            if (narrower.Count > 0) said.Add(SlotsSaidPrefix + SlotNames(narrower.Select(nameOf).ToList()) + " narrower");
            if (rowsChanged && moved.Count == 0 && wider.Count == 0 && narrower.Count == 0 && was == null) said.Add(SlotsSaidPrefix + "the boxes and charts put in rows");
            if (taller.Count > 0) said.Add(SlotsSaidPrefix + SlotNames(taller.Select(nameOf).ToList()) + " taller");
            if (shorter.Count > 0) said.Add(SlotsSaidPrefix + SlotNames(shorter.Select(nameOf).ToList()) + " shorter");
            return WithSlotsOp(ops, op);
        }

        // The rows the editor sent, checked: keys only, each once, at most MaxSlotsPerRow in a row; null when none is left.
        static JArray SlotRowsOf(JArray rows)
        {
            if (rows == null) return null;
            var list = new JArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JArray row in rows.OfType<JArray>().Take(40))
            {
                var keys = new List<string>();
                foreach (string k in row.Select(t => t.Type == JTokenType.String ? (string)t : null))
                {
                    if (keys.Count == MaxSlotsPerRow) break;
                    if (IsSlotKey(k) && seen.Add(k)) keys.Add(k);
                }
                if (keys.Count > 0) list.Add(new JArray(keys.ToArray()));
            }
            return list.Count > 0 ? list : null;
        }

        // "the A", "the A and the B", "the A, the B and 2 more"
        static string SlotNames(List<string> names)
        {
            if (names.Count <= 2) return string.Join(" and ", names);
            if (names.Count == 3) return names[0] + ", " + names[1] + " and " + names[2];
            return names[0] + ", " + names[1] + " and " + (names.Count - 2) + " more";
        }

        // ------------------------------------------------------------------------------------------------ the list's columns

        // Round 2 of dragging on the picture (30-Nov-2026; the agreed prototype PGnKMwSUHr7xFthqjqniUo): the list's columns,
        // like Excel's header row. A column title's edge pulled for the column's width (the next column gives up the room),
        // double-clicked to fit; a title dragged to move its column; the first row's bottom edge for every row's least height;
        // the titles' bottom edge for theirs. Lists drawn as tables: the row of values in a detail band and the row of titles
        // over it with the same column edges; rows lined up with them (totals, group titles) follow, a cell over several
        // columns keeping them together. The user's list is ONE operation of the change list, applied with the layout (before
        // the bars, pills and row lines are drawn, so they follow it): {op: "columns", order: [key, ...], widths: {key: share
        // of the list's width}, rowH: inches, titleH: inches}. Keys: a value cell's name, else "f:<the field it shows>". The
        // AI is never shown it and never writes it; every new version carries it over, like the slots.

        /// <summary>The name of the list's columns operation in a change list.</summary>
        public const string ColumnsOpName = "columns";

        /// <summary>The list's columns operation of a change list, or null.</summary>
        public static JObject ColumnsOpIn(JArray ops)
        {
            return (ops ?? new JArray()).OfType<JObject>().LastOrDefault(o => (string)o["op"] == ColumnsOpName);
        }

        /// <summary>A change list with this columns operation (at its end) instead of any other; null: with none.</summary>
        public static JArray WithColumnsOp(JArray ops, JObject columnsOp)
        {
            JArray list = WithoutColumns(ops);
            if (columnsOp != null) list.Add(columnsOp.DeepClone());
            return list;
        }

        /// <summary>A change list without its columns operation.</summary>
        public static JArray WithoutColumns(JArray ops)
        {
            return new JArray((ops ?? new JArray()).Where(o => !(o is JObject) || (string)o["op"] != ColumnsOpName).Select(o => o.DeepClone()));
        }

        // ---- the table's look on the picture (3-Dec-2026, round 2 of the ribbon - the agreed prototype "the ribbon") ----
        // The Table tab's styles are the agent's four looks for the table alone (Classic: white titles on a dark bar, thin lines
        // between the rows; Minimal: dark titles with one thin line in the colour under them; Banded: the dark bar and light
        // stripes; Soft: titles in the colour on a pale tint and light stripes), then tick boxes (a bar behind the titles,
        // stripes, lines between the rows, a box round every cell), the colour every shade comes from, the font and a size step.
        // ONE operation of the change list, the program's own like the columns: {op: "tableStyle", bar, pale, stripes, lines,
        // box, hue ("#RRGGBB": the bar is its deep shade, the tints its pale ones; null: the main colour), font (null: as it is),
        // step (points up or down)}. Applied last - after the AI's bars and row lines and the user's other changes - on the
        // list's titles and rows, so it wins there. The AI is never shown it; every new version carries it over unless the
        // request asked to change the table's look or the whole report's (the newer instruction wins: the AI's tableChanged).

        /// <summary>The name of the table's look operation in a change list.</summary>
        public const string TableStyleOpName = "tableStyle";

        /// <summary>The table's look operation of a change list, or null.</summary>
        public static JObject TableStyleOpIn(JArray ops)
        {
            return (ops ?? new JArray()).OfType<JObject>().LastOrDefault(o => (string)o["op"] == TableStyleOpName);
        }

        /// <summary>A change list with this table's look operation (at its end) instead of any other; null: with none.</summary>
        public static JArray WithTableStyleOp(JArray ops, JObject tableOp)
        {
            JArray list = WithoutTableStyle(ops);
            if (tableOp != null) list.Add(tableOp.DeepClone());
            return list;
        }

        /// <summary>A change list without its table's look operation.</summary>
        public static JArray WithoutTableStyle(JArray ops)
        {
            return new JArray((ops ?? new JArray()).Where(o => !(o is JObject) || (string)o["op"] != TableStyleOpName).Select(o => o.DeepClone()));
        }

        static bool Flag(JToken t, bool otherwise = false)
        {
            return t != null && t.Type == JTokenType.Boolean ? (bool)t : otherwise;
        }

        // the four looks' tables (ReportLooks: DataReportBuilder.Look draws them so) - bar, pale, stripes, lines, box
        static readonly Dictionary<string, bool[]> TableLooks = new Dictionary<string, bool[]>
        {
            ["Classic"] = new[] { true, false, false, true, false },
            ["Minimal"] = new[] { false, false, false, false, false },
            ["Banded"] = new[] { true, false, true, false, false },
            ["Soft"] = new[] { true, true, true, false, false }
        };

        // The look a table's settings are, or null (with no bar, pale doesn't matter).
        static string TableLookName(bool bar, bool pale, bool stripes, bool lines, bool box)
        {
            foreach (KeyValuePair<string, bool[]> kv in TableLooks)
            {
                bool[] s = kv.Value;
                if (s[0] == bar && (!bar || s[1] == pale) && s[2] == stripes && s[3] == lines && s[4] == box) return kv.Key;
            }
            return null;
        }

        // The items a table's look is drawn on: the list's column titles and its values, and the rows' band (and table row).
        sealed class TableItems
        {
            public readonly List<XRControl> Titles = new List<XRControl>();
            public readonly List<XRControl> Values = new List<XRControl>();
            public readonly List<DetailBand> Rows = new List<DetailBand>();
            public readonly List<XRTableRow> ValueRows = new List<XRTableRow>();
            // a list of boxes side by side: each column's items (its Box is a grid of lines at the columns' edges, not a box round
            // each item - the items don't fill their columns)
            public List<List<XRControl>> Cols;
        }

        // The list's titles and values - a table, else boxes side by side - found before any operation (they are the same items
        // when it is drawn on at the end); null when the report has no list like that.
        static TableItems TableItemsOf(XtraReport r, ListTable t = null, ListLabels l = null)
        {
            var ti = new TableItems();
            t = t ?? (l == null ? FindListTable(r) : null);
            if (t != null)
            {
                ti.Titles.AddRange(t.Titles.Cells.Cast<XRControl>());
                ti.Values.AddRange(t.Values.Cells.Cast<XRControl>());
                ti.ValueRows.Add(t.Values);
                if (t.Values.Band is DetailBand) ti.Rows.Add((DetailBand)t.Values.Band);
            }
            else
            {
                l = l ?? FindListLabels(r);
                if (l == null) return null;
                ti.Titles.AddRange(l.Titles.SelectMany(x => x).Distinct());
                // a title over two or more columns is the list's title too (RPA-LV-EMPE-TRNS's "Employee ID" and "Day(s)"), as is any
                // other text standing in the titles' row across the list; every text of the row's band is the row's
                ti.Titles.AddRange(l.Spans.Select(s => s.Item).Where(c => c.Band != null && c.Band != l.Row && IsTitleBand(c.Band) && !ti.Titles.Contains(c)));
                if (ti.Titles.Count > 0)
                {
                    Band tband = ti.Titles[0].Band;
                    List<RectangleF> tbs = ti.Titles.Where(c => c.Band == tband).Select(AbsBounds).ToList();
                    float top = tbs.Min(b => b.Top), bottom = tbs.Max(b => b.Bottom);
                    float x0 = l.Cols.Min(c => c.Left), x1 = l.Cols.Max(c => c.Right);
                    foreach (XRControl c in BandControls(tband).Where(c => c is XRLabel && !IsDeco(c) && c.Visible && !ti.Titles.Contains(c)).ToList())
                    {
                        RectangleF b = AbsBounds(c);
                        float down = Math.Min(b.Bottom, bottom) - Math.Max(b.Top, top), across = Math.Min(b.Right, x1) - Math.Max(b.Left, x0);
                        if (down >= 0.6f * b.Height && across >= 0.5f * b.Width) ti.Titles.Add(c);
                    }
                }
                ti.Values.AddRange(BandControls(l.Row).Where(c => c is XRLabel && !IsDeco(c)).Distinct());
                ti.Rows.Add(l.Row);
                ti.Cols = l.Cols.Select(c => c.Items.ToList()).ToList();
            }
            return ti.Titles.Count > 0 && ti.Values.Count > 0 && ti.Rows.Count > 0 ? ti : null;
        }

        // Two areas over each other: across at least half of the narrower one, and most of the lower one's height.
        static bool OverTitles(RectangleF a, RectangleF titles)
        {
            float across = Math.Min(a.Right, titles.Right) - Math.Max(a.Left, titles.Left);
            float down = Math.Min(a.Bottom, titles.Bottom) - Math.Max(a.Top, titles.Top);
            return across >= 0.5f * Math.Min(a.Width, titles.Width) && down >= 0.6f * Math.Min(a.Height, titles.Height);
        }

        /// <summary>
        /// The table's look drawn on the list (see TableStyleOpName): what drew its titles and rows before goes - a bar behind
        /// the titles, their own fills, a line right under them, the rows' lines and stripes, the cells' borders - and the look
        /// asked for is drawn instead, across the list (its first column's left to its last column's right).
        /// </summary>
        static void ApplyTableStyle(XtraReport r, JObject op, TableItems ti, ReportStyle style, HashSet<XRControl> absorbed)
        {
            float inch = r.Dpi;
            List<XRControl> titles = ti.Titles.Where(c => c.Visible && c.Band != null).ToList();
            List<XRControl> values = ti.Values.Where(c => c.Visible && c.Band != null).ToList();
            if (titles.Count == 0 || values.Count == 0) return;
            string main = HexOf((string)op["hue"]) ?? HexOf(style?.MainColour) ?? "#1F3864";
            bool bar = Flag(op["bar"], true), pale = bar && Flag(op["pale"]), stripes = Flag(op["stripes"]), lines = Flag(op["lines"]), box = Flag(op["box"]);
            Color mainC = ColorTranslator.FromHtml(main), ink = ColorTranslator.FromHtml("#1F2937");
            Color fill = ColorTranslator.FromHtml(pale ? ReportLooks.Tint(main, 0.925, 0.45) : ReportLooks.Shade(main));
            Color stripe = ColorTranslator.FromHtml(pale ? ReportLooks.Tint(main, 0.975, 0.35) : ReportLooks.Tint(main, 0.97, 0.40));
            Color rowLine = ColorTranslator.FromHtml("#D5DBE5"), grid = ColorTranslator.FromHtml("#C9CFDA");
            // what this look sets is the items' own, not a style's they are given (RPA-LV-EMPE-TRNS's list keeps its font in a
            // style: set on the item alone it didn't show)
            foreach (XRControl c in titles.Concat(values)) OwnLook(c);
            Band titleBand = titles[0].Band;
            List<RectangleF> tbs = titles.Where(c => c.Band == titleBand).Select(AbsBounds).ToList();
            var tb = RectangleF.FromLTRB(tbs.Min(b => b.Left), tbs.Min(b => b.Top), tbs.Max(b => b.Right), tbs.Max(b => b.Bottom));
            float left = Math.Min(tb.Left, values.Min(c => AbsBounds(c).Left)), right = Math.Max(tb.Right, values.Max(c => AbsBounds(c).Right));
            float thin = 0.1f * inch;

            // the titles: what drew their look before goes - a bar behind them, their own fills and borders, a line right under them
            foreach (XRControl d in AllNonBand(r).Where(c => c.Band == titleBand && IsDeco(c) && c is XRLabel && Regex.IsMatch(c.Name ?? "", @"^aiDeco_(Bar|TableBar)") &&
                                                           OverTitles(AbsBounds(c), tb)).ToList())
            {
                d.Parent?.Controls.Remove(d);
            }
            foreach (XRLine ln in AllNonBand(r).OfType<XRLine>().Where(c => c.Band == titleBand && c.Visible).ToList())
            {
                RectangleF lb = AbsBounds(ln);
                if (lb.Height > thin || lb.Top < tb.Bottom - 0.06f * inch || lb.Top > tb.Bottom + 0.12f * inch || lb.Right < tb.Left || lb.Left > tb.Right) continue;
                if (IsDeco(ln)) ln.Parent?.Controls.Remove(ln);
                else
                {
                    ln.ForeColor = Color.Transparent;     // an item is never removed: out of sight under the new look
                    absorbed.Add(ln);
                }
            }
            foreach (XRControl c in titles)
            {
                c.BackColor = Color.Transparent;
                c.Borders = BorderSide.None;
            }
            if (bar)
            {
                if (titles.All(c => c.Parent is XRTableRow)) foreach (XRControl c in titles) c.BackColor = fill;
                else
                {
                    var strip = new XRLabel { Name = "aiDeco_TableBar", Text = "", BackColor = fill, Borders = BorderSide.None, CanGrow = false, CanShrink = false };
                    titleBand.Controls.Add(strip);
                    strip.SizeF = new SizeF(Math.Max(1, right - left), Math.Max(1, tb.Height));     // size first: see Rows
                    strip.LocationF = new PointF(left, tb.Top);
                    strip.SendToBack();
                    absorbed.Add(strip);
                }
                foreach (XRControl c in titles) c.ForeColor = pale ? mainC : Color.White;
            }
            else
            {
                foreach (XRControl c in titles) c.ForeColor = ink;
                float y = tb.Bottom;
                if (y + 0.03f * inch > titleBand.HeightF) titleBand.HeightF = y + 0.03f * inch;
                XRLine under = NewLine("aiDeco_TableTitleLine", mainC, 1);
                titleBand.Controls.Add(under);
                under.SizeF = new SizeF(Math.Max(1, right - left), 0.03f * inch);
                under.LocationF = new PointF(left, y);
            }

            // the rows: their lines and stripes, the cells' fills and borders, a table's stripes by its own style
            foreach (DetailBand db in ti.Rows)
            {
                foreach (XRControl d in BandControls(db).Where(c => IsDeco(c) && Regex.IsMatch(c.Name ?? "", @"^aiDeco_(RowLine|RowStripe|TableStripe|TableRowLine|TableGrid)")).ToList())
                {
                    d.Parent?.Controls.Remove(d);
                }
            }
            foreach (XRTableRow row in ti.ValueRows)
            {
                row.EvenStyleName = "";
                row.OddStyleName = "";
                if (WhiteFill(row)) row.BackColor = Color.Transparent;
                var table = row.Parent as XRTable;
                if (table != null && WhiteFill(table)) table.BackColor = Color.Transparent;
            }
            foreach (XRControl c in values)
            {
                c.EvenStyleName = "";
                c.OddStyleName = "";
                if (!IsNone(c.BackColor)) c.BackColor = Color.Transparent;
                c.Borders = BorderSide.None;
            }
            int i = 0;
            foreach (DetailBand db in ti.Rows)
            {
                i++;
                if (stripes)
                {
                    string styleName = "aiTableStripe" + i;
                    if (r.StyleSheet[styleName] == null) r.StyleSheet.Add(new XRControlStyle { Name = styleName, BackColor = stripe });
                    var s = new XRLabel { Name = "aiDeco_TableStripe" + i, Text = "", Borders = BorderSide.None, CanGrow = false, CanShrink = false, EvenStyleName = styleName };
                    db.Controls.Add(s);
                    s.SizeF = new SizeF(Math.Max(1, right - left), db.HeightF);
                    s.LocationF = new PointF(left, 0);
                    s.AnchorVertical = VerticalAnchorStyles.Both;     // as tall as its row when the row grows (see RowLine)
                    s.SendToBack();
                }
                if (lines)
                {
                    XRLine ln = NewLine("aiDeco_TableRowLine" + i, rowLine, 1);
                    db.Controls.Add(ln);
                    ln.SizeF = new SizeF(Math.Max(1, right - left), 0.03f * inch);     // size first: see RowLine
                    ln.LocationF = new PointF(left, Math.Max(0, db.HeightF - 0.03f * inch));
                    ln.AnchorVertical = VerticalAnchorStyles.Bottom;
                }
            }
            if (box)
            {
                Color onBar = bar && !pale ? ColorTranslator.FromHtml(ReportLooks.Tint(main, 0.82, 0.30)) : grid;
                if (ti.Cols != null) GridLines(r, ti, titleBand, tb, left, right, onBar, grid);
                else
                {
                    // a table: its cells meet, so a box round each is the grid
                    foreach (XRControl c in titles)
                    {
                        c.Borders = BorderSide.All;
                        c.BorderColor = onBar;
                    }
                    foreach (XRControl c in values)
                    {
                        c.Borders = BorderSide.All;
                        c.BorderColor = grid;
                    }
                }
            }

            // the font, and the size a step up or down
            string font = (string)op["font"];
            if (string.IsNullOrWhiteSpace(font) || !Regex.IsMatch(font.Trim(), @"^[A-Za-z0-9 \-]{2,40}$")) font = null;
            float? numStep = Num(op["step"]);
            int step = numStep.HasValue ? Math.Max(-4, Math.Min(6, (int)Math.Round(numStep.Value))) : 0;
            if (font == null && step == 0) return;
            foreach (XRControl c in titles.Concat(values))
            {
                if (c is XRRichText || c is XRSubreport) continue;
                float size = FontSize(c);
                SetFont(c, font?.Trim(), step != 0 && size > 0 ? Quarter(Math.Max(5f, Math.Min(28f, size + step))) : (float?)null, null, null);
            }
        }

        // A list of boxes side by side boxed: lines at its columns' edges (the shown ones, as they stand now) down the titles' row
        // and every row, a line over the titles and under them, and under every row.
        static void GridLines(XtraReport r, TableItems ti, Band titleBand, RectangleF tb, float left, float right, Color onBar, Color grid)
        {
            float t = 0.03f * r.Dpi;
            var cols = ti.Cols.Select(items => items.Where(c => c.Visible && c.Band != null).Select(AbsBounds).ToList()).Where(bs => bs.Count > 0)
                              .Select(bs => new { L = bs.Min(b => b.Left), R = bs.Max(b => b.Right) }).OrderBy(c => c.L).ToList();
            if (cols.Count == 0) return;
            var edges = new List<float> { left };
            for (int i = 0; i + 1 < cols.Count; i++) edges.Add((cols[i].R + cols[i + 1].L) / 2);
            edges.Add(right);
            int k = 0;
            Action<Band, float, float, float, float, Color, bool> draw = (b, x, y, w, h, colour, down) =>
            {
                XRLine ln = NewLine("aiDeco_TableGrid" + (++k), colour, 1);
                if (down) ln.LineDirection = LineDirection.Vertical;
                b.Controls.Add(ln);
                ln.SizeF = new SizeF(Math.Max(t, w), Math.Max(t, h));     // size first: see RowLine
                ln.LocationF = new PointF(Math.Max(0, x), Math.Max(0, y));
                if (b is DetailBand) ln.AnchorVertical = down ? VerticalAnchorStyles.Both : VerticalAnchorStyles.Bottom;
            };
            draw(titleBand, left, tb.Top, right - left, t, onBar, false);
            draw(titleBand, left, tb.Bottom - t, right - left, t, onBar, false);
            foreach (float x in edges) draw(titleBand, x - t / 2, tb.Top, t, tb.Height, onBar, true);
            foreach (DetailBand db in ti.Rows)
            {
                foreach (float x in edges) draw(db, x - t / 2, 0, t, db.HeightF, grid, true);
                draw(db, left, db.HeightF - t, right - left, t, grid, false);
            }
        }

        // An item's own font, colours and borders win over a style it is given (DevExpress lets the style win unless told so):
        // each is first made the item's own as the style shows it, so nothing changes until the look sets it. One whose shown
        // value can't be read stays the style's.
        static void OwnLook(XRControl c)
        {
            if (string.IsNullOrEmpty(c.StyleName)) return;
            Func<string, object> shown = m =>
            {
                try
                {
                    MethodInfo mi = typeof(XRControl).GetMethod(m, Type.EmptyTypes);
                    return mi?.Invoke(c, null);
                }
                catch
                {
                    return null;
                }
            };
            object font = shown("GetEffectiveFont"), fore = shown("GetEffectiveForeColor"), back = shown("GetEffectiveBackColor");
            object borders = shown("GetEffectiveBorders"), borderColour = shown("GetEffectiveBorderColor");
            PropertyInfo fp = typeof(XRControl).GetProperty("Font");
            if (font != null && fp.PropertyType.IsInstanceOfType(font))
            {
                fp.SetValue(c, font, null);
                c.StylePriority.UseFont = false;
            }
            if (fore is Color)
            {
                c.ForeColor = (Color)fore;
                c.StylePriority.UseForeColor = false;
            }
            if (back is Color)
            {
                c.BackColor = (Color)back;
                c.StylePriority.UseBackColor = false;
            }
            if (borders is BorderSide)
            {
                c.Borders = (BorderSide)borders;
                c.StylePriority.UseBorders = false;
            }
            if (borderColour is Color)
            {
                c.BorderColor = (Color)borderColour;
                c.StylePriority.UseBorderColor = false;
            }
        }

        // The hues the Table tab offers (EditPalette's): the main colour, then navy, teal, green and maroon - those that don't look
        // the same as the main colour.
        static List<KeyValuePair<string, string>> TableHues(string main)
        {
            var hues = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Main colour", main) };
            foreach (var h in new[] { new KeyValuePair<string, string>("Navy", "#1F3864"), new KeyValuePair<string, string>("Teal", "#0F6E6E"),
                                      new KeyValuePair<string, string>("Green", "#1E6B52"), new KeyValuePair<string, string>("Maroon", "#7A1F3D") })
            {
                if (ColourGap(ReportLooks.Shade(h.Value), ReportLooks.Shade(main)) < 18) continue;
                hues.Add(h);
            }
            return hues;
        }

        /// <summary>
        /// The table's look as the picture shows it, for the Table tab: its tableStyle operation's when the user set one (own:
        /// true), else read off the report - {bar, pale, stripes, lines, box, hue (null: the main colour, or none of the hues),
        /// font, size, step, look (Classic | Minimal | Banded | Soft | null), own}. r: the report with its operations applied.
        /// </summary>
        static JObject TableStateOf(XtraReport r, JArray ops, ListTable t, ListLabels l)
        {
            TableItems ti = TableItemsOf(r, t, l);
            if (ti == null) return null;
            List<XRControl> titles = ti.Titles.Where(c => c.Visible).ToList(), values = ti.Values.Where(c => c.Visible).ToList();
            if (titles.Count == 0 || values.Count == 0) return null;
            JObject op = TableStyleOpIn(ops);
            bool bar, pale, stripes, lines, box;
            string hue = null;
            int step = 0;
            if (op != null)
            {
                bar = Flag(op["bar"], true);
                pale = bar && Flag(op["pale"]);
                stripes = Flag(op["stripes"]);
                lines = Flag(op["lines"]);
                box = Flag(op["box"]);
                hue = HexOf((string)op["hue"]);
                float? s = Num(op["step"]);
                step = s.HasValue ? (int)Math.Round(s.Value) : 0;
            }
            else
            {
                Color behind = BehindColour(titles[0]);
                bar = !IsNone(behind) && !IsWhite(behind);
                pale = bar && ReportLooks.TextOn(Hex(behind)) != "#FFFFFF";
                var db = values[0].Band as DetailBand;
                stripes = db != null && (BandControls(db).Any(c => Regex.IsMatch(c.Name ?? "", @"^aiDeco_(RowStripe|TableStripe)")) ||
                                         ti.ValueRows.Any(x => !string.IsNullOrEmpty(x.EvenStyleName) || !string.IsNullOrEmpty(x.OddStyleName)) ||
                                         values.Any(v => !string.IsNullOrEmpty(v.EvenStyleName) || !string.IsNullOrEmpty(v.OddStyleName)));
                box = values.All(v => v.Borders == BorderSide.All);
                lines = db != null && (BandControls(db).OfType<XRLine>().Any(c => Regex.IsMatch(c.Name ?? "", @"^aiDeco_(RowLine|TableRowLine)")) ||
                                       !box && values.Any(v => (v.Borders & BorderSide.Bottom) != 0));
                // the hue its bar is a shade or tint of (navy, teal, green, maroon), else none of them (the main colour)
                if (bar)
                {
                    string b = Hex(behind);
                    foreach (string h in new[] { "#1F3864", "#0F6E6E", "#1E6B52", "#7A1F3D" })
                    {
                        if (new[] { ReportLooks.Shade(h), ReportLooks.Tint(h, 0.925, 0.45), ReportLooks.Tint(h, 0.94, 0.55) }.Any(x => ColourGap(x, b) < 14)) { hue = h; break; }
                    }
                }
            }
            return new JObject
            {
                ["bar"] = bar, ["pale"] = pale, ["stripes"] = stripes, ["lines"] = lines, ["box"] = box, ["hue"] = hue,
                ["font"] = FontFamily(values[0]), ["size"] = FontSize(values[0]), ["step"] = step,
                ["look"] = TableLookName(bar, pale, stripes, lines, box), ["own"] = op != null
            };
        }

        /// <summary>
        /// A version's change list with the user's table look from the picture's Table tab (3-Dec-2026): the newest change of
        /// kind "tableStyle" ({bar, pale, stripes, lines, box, hue, font, step}) becomes the table's look operation; one with
        /// "none": true takes it away (the table as the version had it). said gets one plain line ("the table - Banded look,
        /// teal, Verdana, bigger"). ops is not changed.
        /// </summary>
        public static JArray WithTableEdits(JArray ops, JArray edits, ReportStyle style, List<string> said)
        {
            JObject e = (edits ?? new JArray()).OfType<JObject>().LastOrDefault(x => (string)x["kind"] == TableStyleOpName);
            if (e == null) return ops;
            if (Flag(e["none"])) return WithoutTableStyle(ops);
            bool bar = Flag(e["bar"], true), pale = bar && Flag(e["pale"]), stripes = Flag(e["stripes"]), lines = Flag(e["lines"]), box = Flag(e["box"]);
            string main = HexOf(style?.MainColour) ?? "#1F3864";
            string hue = HexOf((string)e["hue"]);
            string font = ((string)e["font"] ?? "").Trim();
            if (!Regex.IsMatch(font, @"^[A-Za-z0-9 \-]{2,40}$")) font = null;
            float? s = Num(e["step"]);
            int step = s.HasValue ? Math.Max(-4, Math.Min(6, (int)Math.Round(s.Value))) : 0;
            var op = new JObject
            {
                ["op"] = TableStyleOpName, ["bar"] = bar, ["pale"] = pale, ["stripes"] = stripes, ["lines"] = lines, ["box"] = box,
                ["hue"] = hue, ["font"] = font, ["step"] = step
            };
            var words = new List<string>();
            string look = TableLookName(bar, pale, stripes, lines, box);
            if (look != null) words.Add(look + " look");
            else
            {
                words.Add(!bar ? "no bar over the column titles" : pale ? "a pale bar over the column titles" : "a dark bar over the column titles");
                words.Add(stripes ? "stripes" : lines ? "lines between the rows" : "nothing between the rows");
                if (box) words.Add("a box round every cell");
            }
            if (hue != null)
            {
                KeyValuePair<string, string> named = TableHues(main).FirstOrDefault(h => string.Equals(h.Value, hue, StringComparison.OrdinalIgnoreCase));
                if (named.Key != null && named.Key != "Main colour") words.Add(named.Key.ToLowerInvariant());
            }
            if (font != null) words.Add(font);
            if (step != 0) words.Add(step > 0 ? "bigger" : "smaller");
            // "Layout - ": the program carries it (no wish for the AI), like the boxes and charts dragged into slots
            said.Add(SlotsSaidPrefix + "the table - " + string.Join(", ", words));
            return WithTableStyleOp(ops, op);
        }

        // Hiding a column on the picture (1-Dec-2026, the agreed prototype PGnKMwSUHr7xFthqjqniUo: the column's bar has "Hide
        // column", the other columns share its room in proportion, a purple mark where it was brings it back). The columns
        // operation keeps them: hidden: [{key, share (its part of the list's width when it was hidden: it comes back at it),
        // title}], in the order they were hidden; order then names every column, a hidden one where it stood. A hidden column
        // isn't printed but stays in the report (an item is never removed): its title, values and totals are not shown, a cell
        // over it and others narrows to the others, its pills go with it. At least one column stays.

        /// <summary>The keys of the columns a columns operation hides, in the order they were hidden (none: empty).</summary>
        public static List<string> HiddenColumnKeys(JObject op)
        {
            var keys = new List<string>();
            foreach (JToken h in ((op?["hidden"] as JArray) ?? new JArray()).Take(60))
            {
                string key = h is JObject ? (string)h["key"] : h.Type == JTokenType.String ? (string)h : null;
                if (IsColumnKey(key) && !keys.Contains(key, StringComparer.OrdinalIgnoreCase)) keys.Add(key);
            }
            return keys;
        }

        // A hidden column's entry in the columns operation (its share when hidden, its title), or null.
        static JObject HiddenEntry(JObject op, string key)
        {
            return ((op?["hidden"] as JArray) ?? new JArray()).OfType<JObject>().FirstOrDefault(h => string.Equals((string)h["key"], key, StringComparison.OrdinalIgnoreCase));
        }

        // Which of the list's columns (by their places now) the operation hides - never every one: when it asks for that, the
        // ones hidden last stay shown.
        static bool[] HiddenOf(List<string> keys, JObject op, ApplyOutcome outcome)
        {
            var hide = new bool[keys.Count];
            foreach (string key in HiddenColumnKeys(op))
            {
                int i = keys.FindIndex(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
                if (i < 0 || hide[i]) continue;
                if (hide.Count(x => !x) <= 1)
                {
                    outcome.Warnings.Add("one column of the list stays shown: every column can't be hidden");
                    break;
                }
                hide[i] = true;
            }
            return hide;
        }

        // The widths (by each column's place now, report units) of a list with columns hidden: each shown one at its share of
        // the shown ones together (the operation's widths), else as it is now, the hidden ones' room shared in proportion;
        // the hidden ones 0. Together: total.
        static float[] ShownWidths(List<string> keys, JObject op, bool[] hide, float total, float dpi, float[] now, ApplyOutcome outcome)
        {
            int n = keys.Count;
            var w = new float[n];
            var shares = op?["widths"] as JObject;
            if (shares != null)
            {
                bool ok = true;
                for (int i = 0; i < n && ok; i++)
                {
                    if (hide[i]) continue;
                    float? s = Num(shares[keys[i]]);
                    if (!s.HasValue || s.Value <= 0) ok = false;
                    else w[i] = s.Value;
                }
                float sum = Enumerable.Range(0, n).Where(i => !hide[i]).Sum(i => w[i]);
                ok = ok && sum > 0.05f && sum < 1.02f;
                if (ok) for (int i = 0; i < n; i++) w[i] = hide[i] ? 0 : w[i] / sum * total;
                if (ok && Enumerable.Range(0, n).Any(i => !hide[i] && w[i] < MinColumnInches * dpi - 0.5f)) ok = false;
                if (ok) return w;
                outcome.Warnings.Add("the list's columns kept their widths: the new ones didn't add up");
            }
            float shown = Enumerable.Range(0, n).Where(i => !hide[i]).Sum(i => now[i]);
            for (int i = 0; i < n; i++) w[i] = hide[i] ? 0 : now[i] * total / Math.Max(1f, shown);
            return w;
        }

        // The narrowest DevExpress lets a table cell be (2 report units at hundredths of an inch), measured on a cell of the row
        // (put back as it was; the row's widths are all set again after).
        static float NarrowestCell(XRTableRow row)
        {
            XRTableCell c = row.Cells.Cast<XRTableCell>().First();
            float was = c.WidthF;
            c.WidthF = 0.001f;
            float least = c.WidthF;
            c.WidthF = was;
            return Math.Max(0.001f, least);
        }

        // A row of the list with its cells in their new order: the cells' widths when some columns are hidden. A cell over only
        // hidden columns is hidden itself, at the narrowest a cell can be; the shown cell before it (else after it) is that much
        // narrower and takes its room when printed (StretchPreviousCell, set on the table); a shown cell over hidden columns and
        // others is as wide as the others. covers: the columns [first, end) under each cell, in the new order; w: the columns'
        // widths (hidden 0). Returns the widths; hidden: which cells are hidden.
        static float[] HiddenRowWidths(List<int[]> covers, float[] w, bool[] hideCol, float least, out bool[] hidden)
        {
            int m = covers.Count;
            var widths = new float[m];
            hidden = new bool[m];
            for (int c = 0; c < m; c++)
            {
                IEnumerable<int> cols = Enumerable.Range(covers[c][0], covers[c][1] - covers[c][0]);
                hidden[c] = cols.All(i => hideCol[i]);
                widths[c] = hidden[c] ? least : cols.Sum(i => w[i]);
            }
            for (int c = 0; c < m; c++)
            {
                if (!hidden[c]) continue;
                int by = c - 1;
                while (by >= 0 && hidden[by]) by--;
                if (by < 0) { by = c + 1; while (by < m && hidden[by]) by++; }
                if (by < m) widths[by] -= least;
            }
            return widths;
        }

        // The table a hidden cell is in fills its room with the cell before it, when the report left that to DevExpress's
        // default (an empty space).
        static void FillHiddenRoom(XRTableRow row)
        {
            var table = row.Parent as XRTable;
            if (table != null && table.ProcessHiddenCellMode == ProcessHiddenCellMode.LeaveEmptySpace) table.ProcessHiddenCellMode = ProcessHiddenCellMode.StretchPreviousCell;
        }

        // The narrowest a column, and the lowest and highest a row and the titles, can be made (inches; the prototype's limits).
        const float MinColumnInches = 0.15f, MinRowInches = 0.15f, MaxRowInches = 0.8f, MinTitleInches = 0.18f, MaxTitleInches = 0.9f;

        // A list drawn as a table: its row of values, the row of titles over it, and the rows lined up with them, each cell of
        // those over its columns [first, end).
        sealed class ListTable
        {
            public XRTableRow Values, Titles;
            public List<XRTableRow> Linked = new List<XRTableRow>();
            public Dictionary<XRTableRow, List<int[]>> Covers = new Dictionary<XRTableRow, List<int[]>>();
            public List<string> Keys;
            public List<float> Edges;
        }

        static readonly Regex FieldOnly = new Regex(@"^\[([^\[\]]+)\]$");

        // A column's key: its value cell's name, else the field it shows; null when neither.
        static string ColumnKey(XRTableCell c)
        {
            if (!string.IsNullOrEmpty(c.Name)) return c.Name;
            string expr = c.ExpressionBindings.Cast<ExpressionBinding>().Where(b => b.PropertyName == "Text").Select(b => b.Expression).FirstOrDefault();
            Match m = FieldOnly.Match((expr ?? "").Trim());
            if (m.Success) return "f:" + m.Groups[1].Value;
            string member = c.DataBindings.Cast<XRBinding>().Where(b => b.PropertyName == "Text").Select(b => b.DataMember).FirstOrDefault();
            return string.IsNullOrEmpty(member) ? null : "f:" + member;
        }

        /// <summary>A key the columns operation can name.</summary>
        public static bool IsColumnKey(string key)
        {
            return key != null && Regex.IsMatch(key, @"^[^<>""\r\n]{1,120}$");
        }

        /// <summary>
        /// Does the AI's new change list set a width of the list's columns itself - a "resize" with a width on one of the list's
        /// cells that the version it builds on didn't have (30-Nov-2026, the user's pick: the agent's newer widths then win over
        /// the ones the user dragged on the picture; the order and heights the user set stay). False when it can't tell.
        /// </summary>
        public static bool ResizesListColumns(byte[] original, IEnumerable<string> trustedFolders, JArray newOps, JArray oldOps)
        {
            try
            {
                XtraReport r = Open(original, trustedFolders);
                ListTable t = FindListTable(r);
                IEnumerable<XRControl> items = t != null ? new[] { t.Values, t.Titles }.Concat(t.Linked).SelectMany(row => row.Cells.Cast<XRControl>()) : null;
                if (items == null)
                {
                    ListLabels l = FindListLabels(r);          // a list of boxes side by side
                    if (l == null) return false;
                    items = l.Cols.SelectMany(c => c.Items).Concat(l.Spans.Select(s => s.Item));
                }
                var cells = new HashSet<string>(items.Select(c => c.Name).Where(n => !string.IsNullOrEmpty(n)), StringComparer.OrdinalIgnoreCase);
                Func<JObject, string> idsOf = o => string.Join("|", ((o["ids"] as JArray) ?? new JArray()).Select(x => ((string)x ?? "").ToLowerInvariant()).OrderBy(x => x));
                var had = (oldOps ?? new JArray()).OfType<JObject>().Where(o => (string)o["op"] == "resize" && Num(o["w"]).HasValue)
                                                  .Select(o => new KeyValuePair<string, float>(idsOf(o), Num(o["w"]).Value)).ToList();
                return (newOps ?? new JArray()).OfType<JObject>()
                    .Where(o => (string)o["op"] == "resize" && Num(o["w"]).HasValue && ((o["ids"] as JArray) ?? new JArray()).Any(x => cells.Contains((string)x ?? "")))
                    .Any(o => !had.Any(kv => kv.Key == idsOf(o) && Math.Abs(kv.Value - Num(o["w"]).Value) < 0.01f));
            }
            catch
            {
                return false;
            }
        }

        // The list (the detail band's row of values with the most columns) when it is drawn as a table whose columns can be told
        // apart: a row of titles over it with the same column edges, and a key for every column. Null otherwise. hidden: the keys
        // of the columns the user hid (their cells aren't shown, 1-Dec-2026).
        static ListTable FindListTable(XtraReport r, ICollection<string> hidden = null)
        {
            float tol = 0.03f * r.Dpi, link = 0.06f * r.Dpi;
            var hid = new HashSet<string>(hidden ?? new string[0], StringComparer.OrdinalIgnoreCase);
            List<XRTableRow> rows = AllNonBand(r).OfType<XRTableRow>().Where(x => x.Visible && x.Cells.Count >= 2 && x.Band != null && x.Parent is XRTable).ToList();
            XRTableRow values = rows.Where(x => x.Band is DetailBand && x.Cells.Cast<XRTableCell>().All(c => (c.Visible || hid.Contains(ColumnKey(c) ?? "")) && c.RowSpan <= 1))
                                    .OrderByDescending(x => x.Cells.Count).FirstOrDefault();
            if (values == null) return null;
            List<float> edges = Edges(values);
            Func<Band, bool> header = b => b is PageHeaderBand || b is GroupHeaderBand || b is ReportHeaderBand || b is TopMarginBand;
            XRTableRow titles = rows.Where(x => x != values && header(x.Band) && SameEdges(Edges(x), edges, tol) && x.Cells.Cast<XRTableCell>().All(c => c.RowSpan <= 1))
                                    .OrderBy(x => x.Band.Report == values.Band.Report ? 0 : 1)
                                    .ThenByDescending(x => AbsBounds(x).Bottom)                 // a header's lowest row: right over the values
                                    .FirstOrDefault();
            if (titles == null) return null;
            List<string> keys = values.Cells.Cast<XRTableCell>().Select(ColumnKey).ToList();
            if (keys.Any(k => !IsColumnKey(k)) || keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Count) return null;
            var t = new ListTable { Values = values, Titles = titles, Keys = keys, Edges = edges };
            foreach (XRTableRow x in rows.Where(x => x != values && x != titles))
            {
                List<float> e = Edges(x);
                if (Math.Abs(e[0] - edges[0]) > link || Math.Abs(e[e.Count - 1] - edges[edges.Count - 1]) > link || !e.All(v => edges.Any(y => Math.Abs(v - y) <= link)))
                    continue;
                var cover = x.Cells.Cast<XRTableCell>().Select(c => { RectangleF b = AbsBounds(c); return new[] { Nearest(edges, b.Left), Nearest(edges, b.Right) }; }).ToList();
                if (cover.Any(cv => cv[1] <= cv[0]) || x.Cells.Cast<XRTableCell>().Any(c => c.RowSpan > 1)) continue;
                // a row of the list's own tables (group titles over the column titles), or one with a cell under a single column
                // (totals); not a line that only happens to meet the columns' edges ("Total records | 959")
                if (x.Parent != titles.Parent && x.Parent != values.Parent && !cover.Any(cv => cv[1] - cv[0] == 1)) continue;
                t.Linked.Add(x);
                t.Covers[x] = cover;
            }
            return t;
        }

        // The order a columns operation asks for: for each new place, the column (its place now) that goes there - null when it
        // isn't a new order of these keys, or when it would split a group of columns [first, end) kept together by a cell or item
        // over them (bad: true then).
        static int[] OrderFor(List<string> keys, IEnumerable<int[]> groups, JObject op, out bool bad)
        {
            bad = false;
            List<string> order = (op?["order"] as JArray)?.Select(x => x.Type == JTokenType.String ? (string)x : null).ToList();
            int n = keys.Count;
            if (order == null) return null;
            int[] from = order.Select(k => keys.FindIndex(x => string.Equals(x, k, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (order.Count != n || from.Any(i => i < 0) || from.Distinct().Count() != n) { bad = true; return null; }
            if (from.Select((o, i) => o == i).All(same => same)) return null;
            var place = new int[n];
            for (int i = 0; i < n; i++) place[from[i]] = i;
            foreach (int[] cv in groups)
            {
                List<int> at = Enumerable.Range(cv[0], cv[1] - cv[0]).Select(i => place[i]).ToList();
                if (at.Max() - at.Min() != at.Count - 1) { bad = true; return null; }
            }
            return from;
        }

        static int[] ColumnOrder(ListTable t, JObject op, out bool bad)
        {
            return OrderFor(t.Keys, t.Covers.Values.SelectMany(x => x), op, out bad);
        }

        // The widths a columns operation asks for, by each column's place now (report units, together total) - null when it
        // doesn't give every column's share, or they don't make the whole, or one would be narrower than MinColumnInches.
        static float[] WidthsFor(List<string> keys, JObject op, float total, float dpi, float[] now = null)
        {
            var shares = op?["widths"] as JObject;
            if (shares == null) return null;
            int n = keys.Count;
            var w = new float[n];
            for (int i = 0; i < n; i++)
            {
                JToken s = shares[keys[i]];
                if (s == null || (s.Type != JTokenType.Float && s.Type != JTokenType.Integer)) return null;
                w[i] = (float)(double)s;
            }
            float sum = w.Sum();
            if (sum < 0.98f || sum > 1.02f) return null;
            for (int i = 0; i < n; i++) w[i] = w[i] / sum * total;
            if (now != null)
            {
                // a column the user didn't change keeps its width exactly (the shares are rounded); the last one changed takes
                // what is left over, so the whole stays as wide as it was
                var changed = new List<int>();
                for (int i = 0; i < n; i++)
                {
                    if (Math.Abs(w[i] - now[i]) < 0.6f) w[i] = now[i];
                    else changed.Add(i);
                }
                if (changed.Count > 0) w[changed[changed.Count - 1]] += total - w.Sum();
            }
            return w.Any(x => x < MinColumnInches * dpi - 0.5f) ? null : w;
        }

        static float[] ColumnWidths(ListTable t, JObject op, float dpi)
        {
            int n = t.Keys.Count;
            return WidthsFor(t.Keys, op, t.Edges[n] - t.Edges[0], dpi, Enumerable.Range(0, n).Select(i => t.Edges[i + 1] - t.Edges[i]).ToArray());
        }

        // ---- lists drawn as boxes side by side (30-Nov-2026, the user's pick: the column tools on those lists too) ----

        // Such a list (LabelColumns: plain labels standing in columns, the titles over them, the totals under them, nothing on
        // top of anything): its row (a detail band), its columns left to right (each with its items), the items over two or
        // three columns, each column's own titles, and its key (its first value's name).
        sealed class ListLabels
        {
            public DetailBand Row;
            public List<FitColumn> Cols;
            public List<FitSpan> Spans;
            public List<List<XRControl>> Titles;
            public List<string> Keys;
        }

        static bool IsTitleBand(Band b)
        {
            return b is PageHeaderBand || b is GroupHeaderBand;
        }

        // The biggest list drawn as boxes side by side whose columns can be told apart, with titles over it; null when none.
        static ListLabels FindListLabels(XtraReport r)
        {
            string script = r.ScriptsSource ?? "";
            var caption = new HashSet<XRControl>(AllNonBand(r).Where(c => (c is XRLabel || c is XRRichText) && !LooksLikeData(c) && !FilledByScript(c, script) &&
                                                                          CleanText(c.Text).Length > 0 && !SpannedOver(c)));
            foreach (DetailBand db in AllBands(r).OfType<DetailBand>().Where(db => IsListRow(r, db)).OrderByDescending(db => BandControls(db).Count()))
            {
                FitList list = LabelColumns(r, db, caption, script, true);
                if (list == null) continue;
                List<string> keys = list.Cols.Select(c => c.Items.Where(x => x.Band == db).OrderBy(x => AbsBounds(x).Top).Select(x => x.Name).FirstOrDefault()).ToList();
                if (keys.Any(k => !IsColumnKey(k)) || keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Count) continue;
                List<List<XRControl>> titles = list.Cols.Select(c => c.Items.Where(x => x.Band != null && IsTitleBand(x.Band)).ToList()).ToList();
                if (titles.All(t => t.Count == 0)) continue;
                return new ListLabels { Row = db, Cols = list.Cols, Spans = list.Spans, Titles = titles, Keys = keys };
            }
            return null;
        }

        // The groups of columns an item over several of them keeps together ([first, end)).
        static IEnumerable<int[]> SpanGroups(ListLabels l)
        {
            return l.Spans.Select(s => new[] { s.First, s.Last + 1 });
        }

        /// <summary>
        /// A list of boxes side by side where the user left its columns: each column at its new place and width - its items
        /// moved and widened with it in proportion - an item over several columns from the first of them to the last, the gaps
        /// between the columns as they were; the rows' height (the detail band's) as asked, the boxes as tall as the row growing
        /// with it.
        /// </summary>
        static void ApplyLabelColumns(XtraReport r, ListLabels l, JObject op, ApplyOutcome outcome)
        {
            float dpi = r.Dpi;
            int n = l.Cols.Count;
            float[] now = l.Cols.Select(c => c.Right - c.Left).ToArray();
            float[] gaps = Enumerable.Range(0, n - 1).Select(i => l.Cols[i + 1].Left - l.Cols[i].Right).ToArray();      // as they are (a hair under 0 too)
            bool bad;
            int[] from = OrderFor(l.Keys, SpanGroups(l), op, out bad);
            if (bad) outcome.Warnings.Add("the list's columns kept their order: the new one didn't fit the report's titles");
            bool[] hide = HiddenOf(l.Keys, op, outcome);
            if (hide.Any(hc => hc))
            {
                ApplyHiddenLabelColumns(r, l, op, from ?? Enumerable.Range(0, n).ToArray(), hide, now, gaps, outcome);
                return;
            }
            float[] w = WidthsFor(l.Keys, op, now.Sum(), dpi, now);
            if (op["widths"] != null && w == null) outcome.Warnings.Add("the list's columns kept their widths: the new ones didn't add up");
            w = w ?? now;
            from = from ?? Enumerable.Range(0, n).ToArray();
            var lefts = new float[n];
            float x = l.Cols[0].Left;
            for (int p = 0; p < n; p++)
            {
                lefts[from[p]] = x;
                x += w[from[p]] + (p < n - 1 ? gaps[p] : 0);
            }
            var place = new int[n];
            for (int p = 0; p < n; p++) place[from[p]] = p;
            // where each item goes, worked out before any moves (their places now are what they are measured from)
            var to = new Dictionary<XRControl, RectangleF>();
            for (int c = 0; c < n; c++)
            {
                float k = w[c] / Math.Max(1f, now[c]);
                foreach (XRControl item in l.Cols[c].Items)
                {
                    // its room inside the column in proportion (a column at its own width keeps its items exactly where they
                    // stand); a title reaching past the column's edge reaches past it as far as before
                    RectangleF b = AbsBounds(item);
                    float inL = b.Left - l.Cols[c].Left, inR = l.Cols[c].Right - b.Right;
                    float nl = lefts[c] + (inL >= 0 ? inL * k : inL), nr = lefts[c] + w[c] - (inR >= 0 ? inR * k : inR);
                    to[item] = new RectangleF(nl, b.Top, Math.Max(1, nr - nl), b.Height);
                }
            }
            foreach (FitSpan sp in l.Spans)
            {
                // from the leftmost of its columns to the rightmost, as they now stand, keeping its insets
                List<int> its = Enumerable.Range(sp.First, sp.Last - sp.First + 1).ToList();
                int first = its.OrderBy(i => place[i]).First(), last = its.OrderBy(i => place[i]).Last();
                RectangleF b = AbsBounds(sp.Item);
                float left = lefts[first] + (b.Left - l.Cols[sp.First].Left) * w[first] / Math.Max(1f, now[first]);
                float right = lefts[last] + w[last] - (l.Cols[sp.Last].Right - b.Right) * w[last] / Math.Max(1f, now[last]);
                to[sp.Item] = new RectangleF(left, b.Top, Math.Max(1, right - left), b.Height);
            }
            foreach (KeyValuePair<XRControl, RectangleF> kv in to)
            {
                kv.Key.SizeF = new SizeF(Math.Max(1, kv.Value.Width), kv.Key.HeightF);
                kv.Key.LocationF = new PointF(kv.Value.X, kv.Key.TopF);
            }
            float? rowH = Num(op["rowH"]);
            if (rowH.HasValue) LabelRowHeight(l.Row, Math.Max(MinRowInches, Math.Min(MaxRowInches, rowH.Value)) * dpi, dpi);
        }

        /// <summary>A list of boxes side by side as the columns operation found it, with every column (1-Dec-2026): by names,
        /// the columns in the order they now stand - so the picture editor still knows it with columns hidden.</summary>
        internal sealed class LabelListShape
        {
            public string Row;                                                  // the list row's band
            public readonly List<string> Keys = new List<string>();             // the columns, in the order they now stand
            public readonly List<List<string>> Items = new List<List<string>>();    // each column's items
            public readonly List<List<string>> Titles = new List<List<string>>();   // each column's own titles
            public readonly List<Tuple<string, int, int>> Spans = new List<Tuple<string, int, int>>();   // an item over columns: first, last
        }

        // A list of boxes side by side with some columns hidden (1-Dec-2026): the shown ones at their widths (ShownWidths) and in
        // their order from the list's left edge, with the gaps between them as they were, the list as wide as it was; a hidden
        // column's items not shown (where they stood); an item over several columns from the first shown one of them to the
        // last, or hidden with them. The list as found goes into the outcome for the picture editor.
        static void ApplyHiddenLabelColumns(XtraReport r, ListLabels l, JObject op, int[] from, bool[] hide, float[] now, float[] gaps, ApplyOutcome outcome)
        {
            float dpi = r.Dpi;
            int n = l.Cols.Count, m = hide.Count(hc => !hc);
            float room = l.Cols[n - 1].Right - l.Cols[0].Left - gaps.Take(m - 1).Sum();
            float[] w = ShownWidths(l.Keys, op, hide, room, dpi, now, outcome);
            var lefts = new float[n];
            var place = new int[n];
            float x = l.Cols[0].Left;
            for (int p = 0, q = 0; p < n; p++)
            {
                int c = from[p];
                place[c] = p;
                lefts[c] = x;
                if (hide[c]) continue;
                x += w[c] + (q < m - 1 ? gaps[q] : 0);
                q++;
            }
            var to = new Dictionary<XRControl, RectangleF>();
            for (int c = 0; c < n; c++)
            {
                if (hide[c])
                {
                    foreach (XRControl item in l.Cols[c].Items) Hide(item, outcome);
                    continue;
                }
                float k = w[c] / Math.Max(1f, now[c]);
                foreach (XRControl item in l.Cols[c].Items)
                {
                    RectangleF b = AbsBounds(item);
                    float inL = b.Left - l.Cols[c].Left, inR = l.Cols[c].Right - b.Right;
                    float nl = lefts[c] + (inL >= 0 ? inL * k : inL), nr = lefts[c] + w[c] - (inR >= 0 ? inR * k : inR);
                    to[item] = new RectangleF(nl, b.Top, Math.Max(1, nr - nl), b.Height);
                }
            }
            foreach (FitSpan sp in l.Spans)
            {
                List<int> shown = Enumerable.Range(sp.First, sp.Last - sp.First + 1).Where(i => !hide[i]).ToList();
                if (shown.Count == 0)
                {
                    Hide(sp.Item, outcome);
                    continue;
                }
                int first = shown.OrderBy(i => place[i]).First(), last = shown.OrderBy(i => place[i]).Last();
                RectangleF b = AbsBounds(sp.Item);
                float inL = Math.Max(0, b.Left - l.Cols[first].Left) * w[first] / Math.Max(1f, now[first]);
                float inR = Math.Max(0, l.Cols[last].Right - b.Right) * w[last] / Math.Max(1f, now[last]);
                to[sp.Item] = new RectangleF(lefts[first] + inL, b.Top, Math.Max(1, lefts[last] + w[last] - inR - lefts[first] - inL), b.Height);
            }
            // a caption on the list's totals line that is none of its columns' (not data: "Total Applied") keeps to the total right
            // after it on its line - RPA-LV-EMPE-TRNS's Leave Type hidden ran the leave date's total into "Total Applied" - unless
            // it would then stand on something
            var listItems = new HashSet<XRControl>(l.Cols.SelectMany(c => c.Items).Concat(l.Spans.Select(s => s.Item)));
            foreach (Band fb in AllBands(r).Where(b => (b is GroupFooterBand || b is ReportFooterBand) && b.Parent == l.Row.Parent))
            {
                List<XRControl> inBand = BandControls(fb).ToList();
                List<XRControl> totals = inBand.Where(c => listItems.Contains(c) && c.Visible && to.ContainsKey(c)).ToList();
                foreach (XRControl cap in inBand.Where(c => c is XRLabel && !(c is XRRichText) && !listItems.Contains(c) && c.Visible && !IsDeco(c) && c.Parent is Band &&
                                                          CleanText(c.Text).Length > 0 && !LooksLikeData(c)).ToList())
                {
                    RectangleF cb = AbsBounds(cap);
                    XRControl next = totals.Where(t =>
                    {
                        RectangleF tb = AbsBounds(t);
                        return tb.Left >= cb.Right - 0.5f && Math.Min(tb.Bottom, cb.Bottom) - Math.Max(tb.Top, cb.Top) >= 0.5f * Math.Min(tb.Height, cb.Height);
                    }).OrderBy(t => AbsBounds(t).Left).FirstOrDefault();
                    if (next == null) continue;
                    float dx = to[next].X - AbsBounds(next).Left;
                    if (Math.Abs(dx) < 0.5f) continue;
                    var moved = new RectangleF(cb.X + dx, cb.Y, cb.Width, cb.Height);
                    // (what it already stood on - a frame round the line - doesn't count)
                    bool onSomething = moved.Left < 0 || inBand.Any(o => o != cap && o.Visible && !IsDeco(o) && !(o is XRLine) && o.Parent is Band &&
                                                                         !Hits(cb, AbsBounds(o)) && Hits(moved, to.ContainsKey(o) ? to[o] : AbsBounds(o)));
                    if (!onSomething) to[cap] = moved;
                }
            }
            foreach (KeyValuePair<XRControl, RectangleF> kv in to)
            {
                kv.Key.SizeF = new SizeF(Math.Max(1, kv.Value.Width), kv.Key.HeightF);
                kv.Key.LocationF = new PointF(kv.Value.X, kv.Key.TopF);
            }
            var shape = new LabelListShape { Row = l.Row.Name };
            for (int p = 0; p < n; p++)
            {
                int c = from[p];
                shape.Keys.Add(l.Keys[c]);
                shape.Items.Add(l.Cols[c].Items.Select(i => i.Name).ToList());
                shape.Titles.Add(l.Titles[c].Select(i => i.Name).ToList());
            }
            foreach (FitSpan sp in l.Spans)
            {
                List<int> at = Enumerable.Range(sp.First, sp.Last - sp.First + 1).Select(i => place[i]).ToList();
                shape.Spans.Add(Tuple.Create(sp.Item.Name, at.Min(), at.Max()));
            }
            outcome.HiddenLabelList = shape;
            float? rowH = Num(op["rowH"]);
            if (rowH.HasValue) LabelRowHeight(l.Row, Math.Max(MinRowInches, Math.Min(MaxRowInches, rowH.Value)) * dpi, dpi);
        }

        // An item of a column the user hid: not shown (never removed), and known as hidden by the user (integrity, pills).
        static void Hide(XRControl item, ApplyOutcome outcome)
        {
            item.Visible = false;
            outcome.Hidden.Add(item);
        }

        // The list of boxes the columns operation found (LabelListShape), on the report as it now is: null when it isn't all
        // there (then the list is looked for again).
        static ListLabels LabelListOf(XtraReport r, LabelListShape s)
        {
            if (s == null || string.IsNullOrEmpty(s.Row)) return null;
            var byName = new Dictionary<string, XRControl>(StringComparer.Ordinal);
            foreach (XRControl c in AllNonBand(r)) if (!string.IsNullOrEmpty(c.Name) && !byName.ContainsKey(c.Name)) byName[c.Name] = c;
            DetailBand row = AllBands(r).OfType<DetailBand>().FirstOrDefault(b => b.Name == s.Row);
            if (row == null) return null;
            var cols = new List<FitColumn>();
            var titles = new List<List<XRControl>>();
            for (int c = 0; c < s.Keys.Count; c++)
            {
                if (s.Items[c].Any(nm => !byName.ContainsKey(nm)) || s.Titles[c].Any(nm => !byName.ContainsKey(nm))) return null;
                var col = new FitColumn();
                col.Items.AddRange(s.Items[c].Select(nm => byName[nm]));
                // measured by its values, as the editor measures a column (LabelColumns)
                List<RectangleF> values = col.Items.Where(i => i.Band == row).Select(AbsBounds).ToList();
                if (values.Count == 0) return null;
                col.Left = values.Min(b => b.Left);
                col.Right = values.Max(b => b.Right);
                cols.Add(col);
                titles.Add(s.Titles[c].Select(nm => byName[nm]).ToList());
            }
            var list = new ListLabels { Row = row, Cols = cols, Spans = new List<FitSpan>(), Titles = titles, Keys = s.Keys.ToList() };
            foreach (Tuple<string, int, int> sp in s.Spans)
            {
                if (!byName.ContainsKey(sp.Item1)) return null;
                list.Spans.Add(new FitSpan { Item = byName[sp.Item1], First = sp.Item2, Last = sp.Item3 });
            }
            return list;
        }

        // A list row of boxes at a new height: the boxes as tall as the row grow or shrink with it, a line along its foot stays
        // at its foot; the others keep their size.
        static void LabelRowHeight(DetailBand db, float h, float dpi)
        {
            float was = db.HeightF, delta = h - was;
            if (Math.Abs(delta) < 0.05f) return;
            List<XRControl> items = BandControls(db).ToList();
            float lowest = 0;
            foreach (XRControl c in items)
            {
                if (c is XRLine && c.TopF >= was - 0.06f * dpi) c.TopF = Math.Max(0, c.TopF + delta);
                else if (!(c is XRLine) && c.HeightF >= 0.85f * was && c.TopF <= 0.15f * was) c.HeightF = Math.Max(1, c.HeightF + delta);
                lowest = Math.Max(lowest, c.BottomF);
            }
            db.HeightF = Math.Max(h, lowest);
        }

        /// <summary>
        /// The list's columns where the user left them (see above): its rows' cells in the new order and at the new widths (a
        /// lined-up cell over several columns as wide as they are together), the rows of values and of titles at the heights
        /// asked for, what stands under them in their band moving with them.
        /// </summary>
        static void ApplyColumns(XtraReport r, JObject op, ApplyOutcome outcome)
        {
            ListTable t = FindListTable(r);
            if (t == null)
            {
                // a list of boxes side by side (30-Nov-2026)
                ListLabels l = FindListLabels(r);
                if (l != null) ApplyLabelColumns(r, l, op, outcome);
                else outcome.Warnings.Add("the list's columns could not be changed: its columns can't be told apart");
                return;
            }
            float dpi = r.Dpi;
            int n = t.Keys.Count;
            bool bad;
            int[] from = ColumnOrder(t, op, out bad);
            if (bad) outcome.Warnings.Add("the list's columns kept their order: the new one didn't fit the report's rows");
            bool[] hide = HiddenOf(t.Keys, op, outcome);
            if (hide.Any(x => x))
            {
                ApplyHiddenColumns(t, op, from ?? Enumerable.Range(0, n).ToArray(), hide, dpi, outcome);
            }
            else
            {
                float[] w = ColumnWidths(t, op, dpi);
                if (op["widths"] != null && w == null) outcome.Warnings.Add("the list's columns kept their widths: the new ones didn't add up");
                w = w ?? Enumerable.Range(0, n).Select(i => t.Edges[i + 1] - t.Edges[i]).ToArray();
                from = from ?? Enumerable.Range(0, n).ToArray();
                var place = new int[n];
                for (int i = 0; i < n; i++) place[from[i]] = i;
                float[] now = from.Select(o => w[o]).ToArray();
                ArrangeRow(t.Values, from, now);
                ArrangeRow(t.Titles, from, now);
                foreach (XRTableRow row in t.Linked)
                {
                    // a lined-up cell goes where its first column goes, as wide as its columns together
                    List<int[]> cover = t.Covers[row];
                    int[] cellsFrom = Enumerable.Range(0, cover.Count).OrderBy(k => Enumerable.Range(cover[k][0], cover[k][1] - cover[k][0]).Min(i => place[i])).ToArray();
                    float[] widths = cellsFrom.Select(k => Enumerable.Range(cover[k][0], cover[k][1] - cover[k][0]).Sum(i => w[i])).ToArray();
                    ArrangeRow(row, cellsFrom, widths);
                }
            }
            float? rowH = Num(op["rowH"]), titleH = Num(op["titleH"]);
            if (rowH.HasValue) RowHeight(t.Values, Math.Max(MinRowInches, Math.Min(MaxRowInches, rowH.Value)) * dpi);
            if (titleH.HasValue) RowHeight(t.Titles, Math.Max(MinTitleInches, Math.Min(MaxTitleInches, titleH.Value)) * dpi);
        }

        // The list's columns with some hidden (1-Dec-2026): every row's cells in the new order, the shown columns at their widths
        // (ShownWidths) filling the list as wide as it was; a hidden column's cells - and a lined-up cell over only hidden
        // columns - not shown (HiddenRowWidths: the cell before takes their room when printed).
        static void ApplyHiddenColumns(ListTable t, JObject op, int[] from, bool[] hide, float dpi, ApplyOutcome outcome)
        {
            int n = t.Keys.Count;
            float[] now = Enumerable.Range(0, n).Select(i => t.Edges[i + 1] - t.Edges[i]).ToArray();
            float[] w = ShownWidths(t.Keys, op, hide, t.Edges[n] - t.Edges[0], dpi, now, outcome);
            var place = new int[n];
            for (int i = 0; i < n; i++) place[from[i]] = i;
            float least = NarrowestCell(t.Values);
            // each row and, for each new place, its cell now there: the values and titles a cell per column; a lined-up cell
            // where its first column goes
            var rows = new List<KeyValuePair<XRTableRow, int[]>> { new KeyValuePair<XRTableRow, int[]>(t.Values, from), new KeyValuePair<XRTableRow, int[]>(t.Titles, from) };
            foreach (XRTableRow row in t.Linked)
            {
                List<int[]> cover = t.Covers[row];
                rows.Add(new KeyValuePair<XRTableRow, int[]>(row, Enumerable.Range(0, cover.Count).OrderBy(k => Enumerable.Range(cover[k][0], cover[k][1] - cover[k][0]).Min(i => place[i])).ToArray()));
            }
            foreach (KeyValuePair<XRTableRow, int[]> kv in rows)
            {
                XRTableRow row = kv.Key;
                List<XRTableCell> cells = row.Cells.Cast<XRTableCell>().ToList();
                List<int[]> covers = row == t.Values || row == t.Titles ? kv.Value.Select(o => new[] { o, o + 1 }).ToList() : kv.Value.Select(k => t.Covers[row][k]).ToList();
                bool[] hidden;
                float[] widths = HiddenRowWidths(covers, w, hide, least, out hidden);
                ArrangeRow(row, kv.Value, widths);
                for (int c = 0; c < covers.Count; c++) if (hidden[c]) Hide(cells[kv.Value[c]], outcome);
                if (hidden.Any(x => x)) FillHiddenRoom(row);
            }
        }

        // A row's cells in a new order (for each new place, the cell now there) and widths (left to right).
        static void ArrangeRow(XRTableRow row, int[] from, float[] widths)
        {
            List<XRTableCell> cells = row.Cells.Cast<XRTableCell>().ToList();
            if (!from.Select((o, i) => o == i).All(same => same))
            {
                var table = row.Parent as XRTable;
                table?.BeginInit();
                try
                {
                    foreach (XRTableCell c in cells) row.Cells.Remove(c);
                    row.Cells.AddRange(from.Select(o => cells[o]).ToArray());
                }
                finally
                {
                    table?.EndInit();
                }
            }
            SetRowWidths(row, widths);
        }

        // A table row at a new height: what stands under it in its band moves with it (the band's new height worked out first:
        // a band grows by itself when an item moves past its foot).
        static void RowHeight(XRTableRow row, float h)
        {
            var table = row.Parent as XRTable;
            Band band = row.Band;
            float delta = h - row.HeightF;
            if (table == null || band == null || Math.Abs(delta) < 0.05f) return;
            float foot = AbsBounds(row).Bottom;
            float height = Math.Max(0, band.HeightF + delta);
            List<XRControl> under = band.Controls.Cast<XRControl>().Where(c => c != table && c.TopF >= foot - 0.5f).ToList();
            row.HeightF = h;
            foreach (XRControl c in under) c.TopF += delta;
            band.HeightF = Math.Max(height, band.Controls.Cast<XRControl>().Where(c => c.Visible).Select(c => c.BottomF).DefaultIfEmpty(0).Max());
        }

        /// <summary>
        /// What the picture editor needs for the list's columns (round 2 of dragging, 30-Nov-2026), measured on the drawn
        /// pages (px at dpi): each column's key, title, where its title is drawn on page 1, its share of the list's width, the
        /// narrowest it can be (its title's longest word) and the width that fits its title and every value and total on one
        /// line (all pages); the list across (x0, x1), the row of titles and the first row of values on page 1, the last row's
        /// foot there, the rows' and titles' heights with their limits, and the columns kept together by a cell over them
        /// (spans). Null when the titles aren't all on page 1.
        /// </summary>
        static JObject ListInfo(XtraReport r, ListTable t, List<KeyValuePair<VisualBrick, RectangleF>> drawn, float k, int dpi, JObject op = null)
        {
            int n = t.Keys.Count;
            float units = r.Dpi, toPx = dpi / units;
            // the columns the user hid (1-Dec-2026): their cells are there, not shown - the editor gets the shown ones, and the
            // hidden ones apart (where they stand, their width to come back at)
            var hid = new HashSet<string>(HiddenColumnKeys(op), StringComparer.OrdinalIgnoreCase);
            bool[] hide = Enumerable.Range(0, n).Select(i => hid.Contains(t.Keys[i]) && !t.Values.Cells[i].Visible).ToArray();
            List<int> shown = Enumerable.Range(0, n).Where(i => !hide[i]).ToList();
            List<XRTableCell> titleCells = t.Titles.Cells.Cast<XRTableCell>().ToList();
            var colOf = new Dictionary<XRControl, int>();
            for (int i = 0; i < n; i++)
            {
                colOf[titleCells[i]] = i;
                colOf[t.Values.Cells[i]] = i;
            }
            foreach (XRTableRow row in t.Linked)
                for (int c = 0; c < row.Cells.Count; c++)
                    if (t.Covers[row][c][1] - t.Covers[row][c][0] == 1) colOf[row.Cells[c]] = t.Covers[row][c][0];   // a total under one column
            var titleAt = new Dictionary<XRControl, RectangleF>();
            var valueAt = new List<RectangleF>();
            var values = new HashSet<XRControl>(t.Values.Cells.Cast<XRControl>());
            foreach (KeyValuePair<VisualBrick, RectangleF> d in drawn)
            {
                var owner = d.Key.BrickOwner as XRControl;
                if (owner == null) continue;
                var px = new RectangleF(d.Value.X * k, d.Value.Y * k, d.Value.Width * k, d.Value.Height * k);
                if (px.Width < 1 || px.Height < 1) continue;
                if (owner is XRTableCell && titleCells.Contains((XRTableCell)owner)) { if (!titleAt.ContainsKey(owner)) titleAt[owner] = px; }
                else if (values.Contains(owner)) valueAt.Add(px);
            }
            if (titleAt.Count != shown.Count) return null;
            // what each column's text needs on one line, on every page: each item's longest texts measured (measuring every
            // value of a 23-page list took seconds)
            var need = new float[n];
            var texts = new Dictionary<XRControl, HashSet<string>>();
            foreach (Page p in r.Pages.Cast<Page>())
            {
                foreach (TextBrick tb in Bricks(p.InnerBricks).OfType<TextBrick>())
                {
                    var c = tb.BrickOwner as XRControl;
                    string text = CleanText(tb.Text);
                    if (c == null || text.Length == 0 || !colOf.ContainsKey(c)) continue;
                    HashSet<string> seenTexts;
                    if (!texts.TryGetValue(c, out seenTexts)) texts[c] = seenTexts = new HashSet<string>();
                    seenTexts.Add(text);
                }
            }
            foreach (KeyValuePair<XRControl, HashSet<string>> kv in texts)
            {
                int i = colOf[kv.Key];
                foreach (string s in kv.Value.OrderByDescending(x => x.Length).Take(12))
                    need[i] = Math.Max(need[i], OneLineWidth(s, kv.Key, units) + Pads(kv.Key, units));
            }
            var cols = new JArray();
            float total = t.Edges[n] - t.Edges[0];
            bool[] totals = TotalsOf(t);
            Func<int, float> leastOf = i =>
            {
                XRTableCell tc = titleCells[i];
                float longest = Regex.Split(CleanText(tc.Text), @"\s+").Where(x => x.Length > 0).Select(x => OneLineWidth(x, tc, units)).DefaultIfEmpty(0).Max() + Pads(tc, units) + 1;
                return Math.Max(MinColumnInches * units, longest);
            };
            for (int s = 0; s < shown.Count; s++)
            {
                int i = shown[s];
                XRTableCell tc = titleCells[i];
                RectangleF at = titleAt[tc];
                string title = CleanText(tc.Text);
                float least = leastOf(i);
                // across from its own left edge (the first one from the list's) to the next shown column's: a hidden cell's room
                // goes to the cell before it when printed (StretchPreviousCell); with none hidden, its own edges
                float left = s == 0 ? t.Edges[0] : t.Edges[i], right = s + 1 < shown.Count ? t.Edges[shown[s + 1]] : t.Edges[n];
                var col = new JObject
                {
                    ["key"] = t.Keys[i], ["title"] = title.Length > 0 ? title : "Column " + (i + 1),
                    ["rect"] = new JArray(Math.Round(at.X, 1), Math.Round(at.Y, 1), Math.Round(at.Width, 1), Math.Round(at.Height, 1)),
                    ["share"] = Math.Round((right - left) / total, 5),
                    ["min"] = Math.Round(least * toPx, 1), ["fit"] = Math.Round(Math.Max(least, need[i] + 1.5f) * toPx, 1)
                };
                if (totals[i]) col["total"] = true;         // hiding it hides its total too (the column's bar says so)
                cols.Add(col);
            }
            var titlesAt = titleAt.Values.Aggregate(RectangleF.Union);
            float rowTop = valueAt.Count > 0 ? valueAt.Min(x => x.Y) : 0;
            List<RectangleF> firstRow = valueAt.Where(x => Math.Abs(x.Y - rowTop) < 1).ToList();
            var spans = new JArray();
            foreach (int[] cv in t.Covers.Values.SelectMany(x => x).Where(cv => cv[1] - cv[0] > 1))
            {
                var keys = new JArray(Enumerable.Range(cv[0], cv[1] - cv[0]).Select(i => t.Keys[i]).ToArray());
                if (!spans.Any(s => JToken.DeepEquals(s, keys))) spans.Add(keys);
            }
            Func<RectangleF, JArray> rect = b => new JArray(Math.Round(b.X, 1), Math.Round(b.Y, 1), Math.Round(b.Width, 1), Math.Round(b.Height, 1));
            var info = new JObject
            {
                ["cols"] = cols, ["x0"] = Math.Round(titlesAt.Left, 1), ["x1"] = Math.Round(titlesAt.Right, 1),
                ["titles"] = rect(titlesAt),
                ["row"] = firstRow.Count > 0 ? (JToken)rect(firstRow.Aggregate(RectangleF.Union)) : JValue.CreateNull(),
                ["rowsBottom"] = Math.Round(valueAt.Count > 0 ? valueAt.Max(x => x.Bottom) : titlesAt.Bottom, 1),
                ["rowH"] = Math.Round(t.Values.HeightF * toPx, 1), ["titleH"] = Math.Round(t.Titles.HeightF * toPx, 1),
                ["minRow"] = Math.Round(MinRowInches * dpi, 1), ["maxRow"] = Math.Round(MaxRowInches * dpi, 1),
                ["minTitle"] = Math.Round(MinTitleInches * dpi, 1), ["maxTitle"] = Math.Round(MaxTitleInches * dpi, 1),
                ["spans"] = spans
            };
            if (shown.Count < n) AddHidden(info, t.Keys, hide, op, i => CleanText(titleCells[i].Text), i => leastOf(i) * toPx);
            return info;
        }

        // With columns hidden (1-Dec-2026), what the editor needs to bring them back: every column in the order it stands (the
        // hidden ones where they were: a mark shows the place) and each hidden one - in the order they were hidden - with its
        // title, its width to come back at (share of the list's) and the narrowest it can be (px).
        static void AddHidden(JObject info, List<string> keys, bool[] hide, JObject op, Func<int, string> titleOf, Func<int, float> leastPx)
        {
            info["order"] = new JArray(keys.ToArray());
            var hidden = new JArray();
            foreach (string key in HiddenColumnKeys(op))
            {
                int i = keys.FindIndex(x => string.Equals(x, key, StringComparison.OrdinalIgnoreCase));
                if (i < 0 || !hide[i]) continue;
                JObject entry = HiddenEntry(op, key);
                string title = titleOf(i);
                if (title.Length == 0) title = (string)entry?["title"] ?? "";
                float? share = Num(entry?["share"]);
                hidden.Add(new JObject
                {
                    ["key"] = keys[i], ["title"] = title.Length > 0 ? title : "Column " + (i + 1),
                    ["share"] = Math.Round(share.HasValue && share.Value > 0 && share.Value < 1 ? share.Value : 1f / keys.Count, 5),
                    ["min"] = Math.Round(leastPx(i), 1)
                });
            }
            info["hidden"] = hidden;
        }

        // The list's columns with a total under them (1-Dec-2026, the column's bar says hiding it hides its total too): a row
        // lined up with them below the list's rows with a cell under that column alone that shows something.
        static bool[] TotalsOf(ListTable t)
        {
            var has = new bool[t.Keys.Count];
            foreach (XRTableRow row in t.Linked)
            {
                Band b = row.Band;
                if (b == t.Values.Band || b is PageHeaderBand || b is GroupHeaderBand || b is ReportHeaderBand || b is TopMarginBand) continue;
                for (int c = 0; c < row.Cells.Count && c < t.Covers[row].Count; c++)
                {
                    int[] cv = t.Covers[row][c];
                    var cell = (XRTableCell)row.Cells[c];
                    if (cv[1] - cv[0] == 1 && (CleanText(cell.Text).Length > 0 || cell.ExpressionBindings.Count > 0 || cell.DataBindings.Count > 0)) has[cv[0]] = true;
                }
            }
            return has;
        }

        /// <summary>
        /// ListInfo for a list of boxes side by side (30-Nov-2026), in the same shape: each column's extent across the page
        /// (rect: the column across, the titles' height), its title (its own titles' words, else those of a title over it and
        /// its neighbours), its share of the columns' widths together (width, px - the gaps between them aren't anyone's), the
        /// narrowest it can be and the width that fits its texts; no titles' height (they share their band with other things).
        /// </summary>
        static JObject LabelListInfo(XtraReport r, ListLabels l, List<KeyValuePair<VisualBrick, RectangleF>> drawn, float k, int dpi, JObject op = null)
        {
            int n = l.Cols.Count;
            float units = r.Dpi, toPx = dpi / units, left = r.Margins.Left;
            // the columns the user hid (1-Dec-2026): their items not shown - the editor gets the shown ones, and the hidden ones apart
            var hid = new HashSet<string>(HiddenColumnKeys(op), StringComparer.OrdinalIgnoreCase);
            bool[] hide = Enumerable.Range(0, n).Select(c => hid.Contains(l.Keys[c]) && l.Cols[c].Items.Where(x => x.Band == l.Row).All(x => !x.Visible)).ToArray();
            List<int> shown = Enumerable.Range(0, n).Where(c => !hide[c]).ToList();
            var titleItems = new HashSet<XRControl>(shown.SelectMany(c => l.Titles[c]).Concat(l.Spans.Where(s => s.Item.Band != null && IsTitleBand(s.Item.Band)).Select(s => s.Item)));
            var values = new HashSet<XRControl>(shown.SelectMany(c => l.Cols[c].Items).Where(x => x.Band == l.Row));
            var titleAt = new Dictionary<XRControl, RectangleF>();
            var valueAt = new List<RectangleF>();
            foreach (KeyValuePair<VisualBrick, RectangleF> d in drawn)
            {
                var owner = d.Key.BrickOwner as XRControl;
                if (owner == null) continue;
                var px = new RectangleF(d.Value.X * k, d.Value.Y * k, d.Value.Width * k, d.Value.Height * k);
                if (px.Width < 1 || px.Height < 1) continue;
                if (titleItems.Contains(owner)) { if (!titleAt.ContainsKey(owner)) titleAt[owner] = px; }
                else if (values.Contains(owner)) valueAt.Add(px);
            }
            if (titleAt.Count == 0) return null;
            RectangleF block = titleAt.Values.Aggregate(RectangleF.Union);
            // what each column's texts need on one line, on every page (each item's longest texts)
            var colOf = new Dictionary<XRControl, int>();
            for (int c = 0; c < n; c++) foreach (XRControl item in l.Cols[c].Items) colOf[item] = c;
            var texts = new Dictionary<XRControl, HashSet<string>>();
            foreach (Page p in r.Pages.Cast<Page>())
            {
                foreach (TextBrick tb in Bricks(p.InnerBricks).OfType<TextBrick>())
                {
                    var c = tb.BrickOwner as XRControl;
                    string text = CleanText(tb.Text);
                    if (c == null || text.Length == 0 || !colOf.ContainsKey(c)) continue;
                    HashSet<string> seenTexts;
                    if (!texts.TryGetValue(c, out seenTexts)) texts[c] = seenTexts = new HashSet<string>();
                    seenTexts.Add(text);
                }
            }
            var need = new float[n];
            foreach (KeyValuePair<XRControl, HashSet<string>> kv in texts)
            {
                int c = colOf[kv.Key];
                foreach (string s in kv.Value.OrderByDescending(x => x.Length).Take(12))
                    need[c] = Math.Max(need[c], OneLineWidth(s, kv.Key, units) + Pads(kv.Key, units));
            }
            float[] now = l.Cols.Select(c => c.Right - c.Left).ToArray();
            float total = shown.Sum(c => now[c]);
            var cols = new JArray();
            Func<int, string> titleOf = c =>
            {
                string title = string.Join(" ", l.Titles[c].OrderBy(x => AbsBounds(x).Top).ThenBy(x => AbsBounds(x).Left).Select(x => CleanText(x.Text)).Where(x => x.Length > 0));
                if (title.Length > 0) return title;
                // under a title over it and its neighbours: "Employee ID (part 1 of 2)"
                FitSpan over = l.Spans.FirstOrDefault(s => s.First <= c && s.Last >= c && titleItems.Contains(s.Item));
                return over != null ? CleanText(over.Item.Text) + " (part " + (c - over.First + 1) + " of " + (over.Last - over.First + 1) + ")" : l.Keys[c];
            };
            // the narrowest it can be keeps each of its titles on the lines it takes now: a title in a header band of boxes that
            // wraps onto one line more grows and pushes what is under it out from behind the title bar
            Func<int, float> leastOf = c => Math.Min(now[c], Math.Max(MinColumnInches * units, l.Titles[c].Select(x => TitleLeast(x, units)).DefaultIfEmpty(0).Max()));
            foreach (int c in shown)
            {
                float least = leastOf(c);
                var col = new JObject
                {
                    ["key"] = l.Keys[c], ["title"] = titleOf(c),
                    ["rect"] = new JArray(Math.Round((left + l.Cols[c].Left) * toPx, 1), Math.Round(block.Y, 1), Math.Round(now[c] * toPx, 1), Math.Round(block.Height, 1)),
                    ["share"] = Math.Round(now[c] / total, 5),
                    ["min"] = Math.Round(least * toPx, 1), ["fit"] = Math.Round(Math.Max(least, need[c] + 1.5f) * toPx, 1)
                };
                // a total under it (a footer's value): hiding it hides its total too (the column's bar says so)
                if (l.Cols[c].Items.Any(x => x.Band is GroupFooterBand || x.Band is ReportFooterBand)) col["total"] = true;
                cols.Add(col);
            }
            float rowTop = valueAt.Count > 0 ? valueAt.Min(x => x.Y) : 0;
            List<RectangleF> firstRow = valueAt.Where(x => Math.Abs(x.Y - rowTop) < 1).ToList();
            var spans = new JArray(l.Spans.Select(s => new JArray(Enumerable.Range(s.First, s.Last - s.First + 1).Select(i => l.Keys[i]).ToArray())).Distinct(JToken.EqualityComparer).ToArray());
            float x0 = (left + l.Cols[shown[0]].Left) * toPx, x1 = (left + l.Cols[shown[shown.Count - 1]].Right) * toPx;
            Func<RectangleF, JArray> rect = b => new JArray(Math.Round(b.X, 1), Math.Round(b.Y, 1), Math.Round(b.Width, 1), Math.Round(b.Height, 1));
            var info = new JObject
            {
                ["kind"] = "boxes", ["cols"] = cols, ["x0"] = Math.Round(x0, 1), ["x1"] = Math.Round(x1, 1), ["width"] = Math.Round(total * toPx, 1),
                ["titles"] = new JArray(Math.Round(x0, 1), Math.Round(block.Y, 1), Math.Round(x1 - x0, 1), Math.Round(block.Height, 1)),
                ["row"] = firstRow.Count > 0 ? (JToken)rect(firstRow.Aggregate(RectangleF.Union)) : JValue.CreateNull(),
                ["rowsBottom"] = Math.Round(valueAt.Count > 0 ? valueAt.Max(x => x.Bottom) : block.Bottom, 1),
                ["rowH"] = Math.Round(l.Row.HeightF * toPx, 1), ["titleH"] = JValue.CreateNull(),
                ["minRow"] = Math.Round(MinRowInches * dpi, 1), ["maxRow"] = Math.Round(MaxRowInches * dpi, 1),
                ["spans"] = spans
            };
            if (shown.Count < n) AddHidden(info, l.Keys, hide, op, titleOf, c => Math.Max(MinColumnInches * units, l.Titles[c].Select(x => TitleLeast(x, units)).DefaultIfEmpty(0).Max()) * toPx);
            return info;
        }

        // The narrowest a title box can be and keep its text on the lines it takes now (report units): its longest word, or its
        // text on one line shared out over those lines, with its inner room.
        static float TitleLeast(XRControl x, float units)
        {
            string text = CleanText(x.Text);
            if (text.Length == 0) return 0;
            float one = OneLineWidth(text, x, units), lineH = OneLineHeight(x, units);
            int lines = lineH > 0 ? Math.Max(1, (int)Math.Round(x.HeightF / lineH)) : 1;
            float word = Regex.Split(text, @"\s+").Where(wd => wd.Length > 0).Select(wd => OneLineWidth(wd, x, units)).DefaultIfEmpty(0).Max();
            return Math.Max(word, one / lines) + Pads(x, units) + 2;
        }

        // A control's left and right inner room together (report units).
        static float Pads(XRControl c, float units)
        {
            PaddingInfo p = c.Padding;
            return (p.Left + p.Right) * units / (p.Dpi > 0 ? p.Dpi : units);
        }

        /// <summary>
        /// The user's changes to the list's columns on the picture (30-Nov-2026) into the change list's columns operation:
        /// { kind: "colOrder", order: [key, ...], moved: [key] }, { kind: "colWidths", widths: {key: share}, wider: [key],
        /// narrower: [key] }, { kind: "rowHeight", h, was } and { kind: "titleHeight", h, was } (pixels at dpi), each with
        /// names: {key: the column's title}. said gets a plain line for each ("Layout - the “Name” column wider"). ops is not
        /// changed.
        /// </summary>
        public static JArray WithColumnEdits(JArray ops, JArray edits, int dpi, List<string> said)
        {
            // and { kind: "colHidden", hidden: [{key, share, title}], order: [every key, the hidden ones where they stand] }: the
            // columns hidden now (1-Dec-2026) - said as "hid the “Race” column" / "brought back the “Race” column"
            var kinds = new HashSet<string> { "colOrder", "colWidths", "rowHeight", "titleHeight", "colHidden" };
            List<JObject> asked = (edits ?? new JArray()).OfType<JObject>().Where(e => kinds.Contains((string)e["kind"] ?? "")).Take(MaxEdits).ToList();
            if (asked.Count == 0 || dpi <= 0) return ops;
            JObject was = ColumnsOpIn(ops);
            var op = was != null ? (JObject)was.DeepClone() : new JObject { ["op"] = ColumnsOpName };
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var moved = new List<string>();
            var wider = new List<string>();
            var narrower = new List<string>();
            var lines = new List<string>();
            bool any = false;
            Func<JToken, List<string>> keysOf = a => ((a as JArray) ?? new JArray()).Select(x => x.Type == JTokenType.String ? (string)x : null).Where(IsColumnKey).Take(60).ToList();
            foreach (JObject e in asked)
            {
                foreach (JProperty p in ((e["names"] as JObject) ?? new JObject()).Properties().Take(60))
                {
                    string nm = p.Value.Type == JTokenType.String ? Short(CleanText((string)p.Value), 60) : "";
                    if (IsColumnKey(p.Name) && nm.Length > 0) names[p.Name] = nm;
                }
                string kind = (string)e["kind"];
                if (kind == "colOrder")
                {
                    List<string> order = keysOf(e["order"]);
                    if (order.Count < 2 || order.Count != ((e["order"] as JArray)?.Count ?? 0) || order.Distinct(StringComparer.OrdinalIgnoreCase).Count() != order.Count) continue;
                    op["order"] = new JArray(order.ToArray());
                    foreach (string m in keysOf(e["moved"])) if (!moved.Contains(m, StringComparer.OrdinalIgnoreCase)) moved.Add(m);
                    any = true;
                    continue;
                }
                if (kind == "colHidden")
                {
                    var hidden = new JArray();
                    var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (JObject he in ((e["hidden"] as JArray) ?? new JArray()).OfType<JObject>().Take(60))
                    {
                        string key = he["key"]?.Type == JTokenType.String ? (string)he["key"] : null;
                        if (!IsColumnKey(key) || !taken.Add(key)) continue;
                        var entry = new JObject { ["key"] = key };
                        float? share = Num(he["share"]);
                        if (share.HasValue && share.Value > 0 && share.Value < 1) entry["share"] = Math.Round(share.Value, 5);
                        string title = he["title"]?.Type == JTokenType.String ? Short(CleanText((string)he["title"]), 60) : "";
                        if (title.Length > 0) entry["title"] = title;
                        hidden.Add(entry);
                    }
                    if (hidden.Count > 0) op["hidden"] = hidden;
                    else op.Remove("hidden");
                    // where the hidden ones stand among the others (a list of boxes is found again without them)
                    List<string> order = keysOf(e["order"]);
                    if (hidden.Count > 0 && op["order"] == null && order.Count >= 2 && order.Count == ((e["order"] as JArray)?.Count ?? 0) &&
                        order.Distinct(StringComparer.OrdinalIgnoreCase).Count() == order.Count)
                        op["order"] = new JArray(order.ToArray());
                    any = true;
                    continue;
                }
                if (kind == "colWidths")
                {
                    var given = e["widths"] as JObject;
                    if (given == null || given.Count < 2 || given.Count > 60) continue;
                    var shares = new JObject();
                    bool ok = true;
                    foreach (JProperty p in given.Properties())
                    {
                        float? v = Num(p.Value);
                        if (!IsColumnKey(p.Name) || !v.HasValue || v.Value <= 0 || v.Value >= 1) { ok = false; break; }
                        shares[p.Name] = Math.Round(v.Value, 5);
                    }
                    if (!ok) continue;
                    op["widths"] = shares;
                    foreach (string m in keysOf(e["wider"])) if (!wider.Contains(m, StringComparer.OrdinalIgnoreCase)) wider.Add(m);
                    foreach (string m in keysOf(e["narrower"])) if (!narrower.Contains(m, StringComparer.OrdinalIgnoreCase)) narrower.Add(m);
                    any = true;
                    continue;
                }
                // a height: the rows' (every row follows) or the column titles'
                float? h = Num(e["h"]), before = Num(e["was"]);
                if (!h.HasValue) continue;
                bool rows = kind == "rowHeight";
                float inches = Math.Max(rows ? MinRowInches : MinTitleInches, Math.Min(rows ? MaxRowInches : MaxTitleInches, h.Value / dpi));
                op[rows ? "rowH" : "titleH"] = Math.Round(inches, 3);
                if (before.HasValue && Math.Abs(h.Value - before.Value) >= 0.5f)
                    lines.Add(SlotsSaidPrefix + (rows ? "rows " : "column titles ") + (h.Value > before.Value ? "taller" : "shorter"));
                any = true;
            }
            if (!any) return ops;
            // a hidden column is called by its title as the hiding kept it when the change doesn't say
            foreach (JObject h in new[] { was, op }.Where(x => x != null).SelectMany(x => ((x["hidden"] as JArray) ?? new JArray()).OfType<JObject>()))
            {
                string key = (string)h["key"], nm = (string)h["title"];
                if (IsColumnKey(key) && !string.IsNullOrEmpty(nm) && !names.ContainsKey(key)) names[key] = nm;
            }
            Func<string, string> nameOf = key => { string nm; return names.TryGetValue(key, out nm) ? "the “" + nm + "” column" : "a column"; };
            if (moved.Count > 0) said.Add(SlotsSaidPrefix + "moved " + SlotNames(moved.Select(nameOf).ToList()));
            // the columns hidden or brought back against the version's (1-Dec-2026): named one by one, as the prototype says it;
            // the other columns' new widths came with them and aren't listed
            List<string> hidBefore = HiddenColumnKeys(was), hidNow = HiddenColumnKeys(op);
            foreach (string key in hidNow.Where(x => !hidBefore.Contains(x, StringComparer.OrdinalIgnoreCase))) said.Add(SlotsSaidPrefix + "hid " + nameOf(key));
            foreach (string key in hidBefore.Where(x => !hidNow.Contains(x, StringComparer.OrdinalIgnoreCase))) said.Add(SlotsSaidPrefix + "brought back " + nameOf(key));
            if (wider.Count > 0) said.Add(SlotsSaidPrefix + SlotNames(wider.Select(nameOf).ToList()) + " wider");
            if (narrower.Count > 0) said.Add(SlotsSaidPrefix + SlotNames(narrower.Select(nameOf).ToList()) + " narrower");
            said.AddRange(lines.Distinct());
            return WithColumnsOp(ops, op);
        }

        // ------------------------------------------------------------------------------------------------ editing on the picture

        // "Edit or ask on the picture" (6-Nov-2026, option C of the interactive preview, prototype JBRBRs2ePyBaQoXfQJw4u9): the
        // user opens a version big, clicks a part and changes it with a small toolbar - the program redraws it, no AI - or
        // tells the agent what to change there. What can be clicked (RenderParts), and the quick changes made into the
        // version's change list (WithEdits). The column titles and the boxes the restyle drew are changed as a whole, as the
        // prototype has them; every other text on its own.

        /// <summary>The most quick changes one request carries (one per part the user changed).</summary>
        public const int MaxEdits = 60;

        // A part of the picture: the column titles of a list, or a bar or box the restyle drew and what stands on it.
        sealed class PicGroup
        {
            public string Key, Kind, Fill;      // Kind: titles | box; Fill: #RRGGBB, or null for none
            public int Op;                      // the bar operation (1-based place in the list) behind it, or 0
            public bool Total;
            public List<XRControl> Items = new List<XRControl>();
        }

        /// <summary>
        /// Page 1 as RenderPreview draws it, but without the page's border line, so its pixels match the page's own measures
        /// (document units at dpi/300, checked against a bar's pixels on 6-Nov-2026), and the parts that can be clicked on it:
        /// each list's column titles as one group, each bar or box behind items as one group with everything standing on it,
        /// every other text on its own. Each part: key, kind (titles | box | text), name and detail (what the toolbar and the
        /// hover tag say), its items' ids, where it is drawn (rects [x, y, w, h] in pixels, every place a repeated row prints),
        /// and how it looks now (fill, bold, italic, size, colour, align, borders). Sub-reports are drawn inside their boxes but
        /// can't be clicked: they are versions of their own. Changes r: pass a fresh copy.
        /// </summary>
        /// <summary>For tests only: where RenderParts writes how long its steps took (null - nothing written - on the site).</summary>
        public static Action<string> PartsTrace;

        public static byte[] RenderParts(XtraReport r, JArray ops, out int pages, out JArray parts, int dpi = 110, Func<string, XtraReport> subReport = null)
        {
            JObject slots, list;
            return RenderParts(r, ops, out pages, out parts, out slots, out list, dpi, subReport);
        }

        /// <summary>RenderParts, and what the editor needs to drag the summary boxes and charts in slots (SlotInfo; null: none) and
        /// to change the list's columns (ListInfo; null: the list isn't a table whose columns can be told apart, or its titles
        /// aren't on page 1).</summary>
        public static byte[] RenderParts(XtraReport r, JArray ops, out int pages, out JArray parts, out JObject slots, out JObject list, int dpi = 110,
                                         Func<string, XtraReport> subReport = null, float[] slotArea = null, ApplyOutcome applied = null)
        {
            var watch = Stopwatch.StartNew();
            // found before the preview gives the list its made-up values; with columns the user hid (1-Dec-2026), their cells are
            // there but not shown, and a list of boxes is the one the columns operation found
            JObject columnsOp = ColumnsOpIn(ops);
            ListTable listTable = FindListTable(r, HiddenColumnKeys(columnsOp));
            ListLabels listLabels = listTable == null ? LabelListOf(r, applied?.HiddenLabelList) ?? FindListLabels(r) : null;
            PartsTrace?.Invoke("find list " + watch.ElapsedMilliseconds + "ms");
            string script = r.ScriptsSource ?? "";
            List<XRControl> texts = AllNonBand(r).Where(IsClickText).ToList();
            List<PicGroup> groups = PictureGroups(r, ops);
            var groupOf = new Dictionary<XRControl, PicGroup>();
            foreach (PicGroup g in groups) foreach (XRControl c in g.Items) groupOf[c] = g;
            // how each text looks and is called, before the preview gives it made-up values
            Dictionary<XRControl, JObject> looks = texts.ToDictionary(c => c, LookOf);
            Dictionary<XRControl, string> names = texts.ToDictionary(c => c, c => PartName(r, c, script));
            // the parts in slots (round 1 of dragging, 30-Nov-2026): where each is drawn, measured below
            List<SlotPart> slotList = SlotParts(r);
            var slotMains = new HashSet<XRControl>(slotList.Select(p => p.Main));
            var slotDrawn = new Dictionary<XRControl, RectangleF>();
            PartsTrace?.Invoke("parts found " + watch.ElapsedMilliseconds + "ms");

            PrepareForPreview(r, subReport);
            r.CreateDocument(false);
            pages = r.Pages.Count;
            PartsTrace?.Invoke("document (" + pages + " pages) " + watch.ElapsedMilliseconds + "ms");
            var drawn = new List<KeyValuePair<VisualBrick, RectangleF>>();
            if (r.Pages.Count > 0) Placed(r.Pages[0].InnerBricks, PointF.Empty, drawn);
            float k = dpi / 300f;
            var rects = new Dictionary<XRControl, List<RectangleF>>();
            var words = new Dictionary<XRControl, string>();             // what each text prints first on the page
            var boxes = new List<KeyValuePair<int, RectangleF>>();       // a bar's drawn box, by its operation
            var charts = new Dictionary<XRControl, List<RectangleF>>();  // a report made from data: its charts (round 2, 20-Nov-2026)
            var mine = new HashSet<XRControl>(texts);
            foreach (KeyValuePair<VisualBrick, RectangleF> d in drawn)
            {
                var owner = d.Key.BrickOwner as XRControl;
                if (owner == null) continue;
                RectangleF px = new RectangleF(d.Value.X * k, d.Value.Y * k, d.Value.Width * k, d.Value.Height * k);
                if (slotMains.Contains(owner) && !slotDrawn.ContainsKey(owner) && px.Width >= 2 && px.Height >= 2) slotDrawn[owner] = px;
                Match deco = Regex.Match(owner.Name ?? "", @"^aiDeco_(?:Bar|TotalBand)(\d+)");
                if (deco.Success && !IsNone(FillOf(d.Key))) { boxes.Add(new KeyValuePair<int, RectangleF>(int.Parse(deco.Groups[1].Value), px)); continue; }
                if (!(owner is XRLabel) && DataReportBuilder.IsChartPart(owner))
                {
                    List<RectangleF> at;
                    if (!charts.TryGetValue(owner, out at)) charts[owner] = at = new List<RectangleF>();
                    if (px.Width >= 2 && px.Height >= 2 && at.Count < 4) at.Add(px);
                    continue;
                }
                var tb = d.Key as TextBrick;
                if (tb == null || !mine.Contains(owner) || CleanText(tb.Text).Length == 0 || px.Width < 2 || px.Height < 2) continue;
                List<RectangleF> seenAt;
                if (!rects.TryGetValue(owner, out seenAt)) rects[owner] = seenAt = new List<RectangleF>();
                if (seenAt.Count < 40 && !seenAt.Any(x => Math.Abs(x.X - px.X) < 0.5f && Math.Abs(x.Y - px.Y) < 0.5f)) seenAt.Add(px);
                if (!words.ContainsKey(owner)) words[owner] = CleanText(tb.Text);
            }
            // what stands on a box the restyle drew joins it (a staff box's values beside its captions)
            foreach (KeyValuePair<XRControl, List<RectangleF>> kv in rects.Where(x => !groupOf.ContainsKey(x.Key)).ToList())
            {
                foreach (RectangleF at in kv.Value)
                {
                    var mid = new PointF(at.X + at.Width / 2, at.Y + at.Height / 2);
                    KeyValuePair<int, RectangleF> under = boxes.Where(b => b.Value.Contains(mid)).OrderBy(b => b.Value.Width * b.Value.Height).FirstOrDefault();
                    PicGroup g = under.Key == 0 ? null : groups.FirstOrDefault(x => x.Op == under.Key);
                    if (g == null) continue;
                    g.Items.Add(kv.Key);
                    groupOf[kv.Key] = g;
                    break;
                }
            }

            parts = new JArray();
            foreach (PicGroup g in groups)
            {
                List<XRControl> shown = g.Items.Where(rects.ContainsKey).ToList();
                if (shown.Count == 0) continue;
                XRControl first = shown.OrderBy(c => AbsBounds(c).Top).ThenBy(c => AbsBounds(c).Left).First();
                JObject p = PartJson(g.Key, g.Kind, GroupName(g), GroupDetail(g, shown, names), shown, rects);
                foreach (JProperty lp in looks[first].Properties()) p[lp.Name] = lp.Value;
                p["fill"] = g.Fill == null ? JValue.CreateNull() : new JValue(g.Fill);
                p["dark"] = g.Fill != null && ReportLooks.TextOn(g.Fill) == "#FFFFFF";
                parts.Add(p);
            }
            // every other text on its own - not a lone ":" or "-" - and texts called alike told apart by their line, top first
            // (a description with its dates and amounts stacked under one column title)
            List<XRControl> singles = texts.Where(c => rects.ContainsKey(c) && !groupOf.ContainsKey(c) && Regex.IsMatch(words[c], @"[\p{L}\p{N}]")).ToList();
            foreach (IGrouping<string, XRControl> same in singles.GroupBy(c => names[c] ?? "").Where(g => g.Count() > 1))
            {
                int line = 0;
                foreach (XRControl c in same.OrderBy(c => rects[c].Min(a => a.Y)).ThenBy(c => rects[c].Min(a => a.X)))
                {
                    if (++line > 1) names[c] = same.Key + ", line " + line;
                }
            }
            foreach (XRControl c in singles)
            {
                JObject p = PartJson("text:" + c.Name, "text", names[c] ?? "“" + Short(words[c], 40) + "”", "", new List<XRControl> { c }, rects);
                foreach (JProperty lp in looks[c].Properties()) p[lp.Name] = lp.Value;
                parts.Add(p);
            }
            // each chart as a whole, named by its title: what it shows and its colour are the chat's to say (the plugin adds them)
            foreach (KeyValuePair<XRControl, List<RectangleF>> kv in charts.Where(x => x.Value.Count > 0)
                                                                            .OrderBy(x => x.Value.Min(a => a.Y)).ThenBy(x => x.Value.Min(a => a.X)))
            {
                parts.Add(PartJson("chart:" + kv.Key.Name, "chart", "Chart: " + (DataReportBuilder.ChartTitleText(kv.Key) ?? kv.Key.Name), "",
                                   new List<XRControl> { kv.Key }, charts));
            }
            // the parts in slots (round 1 of dragging, 30-Nov-2026): each summary box as a whole (its caption and value can
            // still be clicked on their own), and each slot part's key on the part it is clicked as (a heading's text, a chart)
            List<SlotPart> slotted = slotList.Where(p => slotDrawn.ContainsKey(p.Main)).ToList();
            // the area the slots were laid out across (ApplyOutcome.SlotArea, report units in their band): in the picture's pixels
            float[] areaPx = slotArea == null || slotArea.Length != 2 ? null : slotArea.Select(x => (r.Margins.Left + x) * dpi / r.Dpi).ToArray();
            slots = SlotInfo(slotted, slotDrawn, dpi, SlotsOpIn(ops), areaPx);
            foreach (SlotPart sp in slotted)
            {
                if (sp.Kind == "box")
                {
                    XRControl cap = sp.Items.FirstOrDefault(c => c != sp.Main && (c.Name ?? "").IndexOf("Caption", StringComparison.Ordinal) >= 0);
                    JObject box = PartJson(sp.Key, "sbox", "Summary box", CleanText(cap?.Text ?? ""), new List<XRControl> { sp.Main },
                                           new Dictionary<XRControl, List<RectangleF>> { [sp.Main] = new List<RectangleF> { slotDrawn[sp.Main] } });
                    box["ids"] = new JArray(sp.Items.Select(c => c.Name).ToArray());
                    box["slot"] = sp.Key;
                    parts.Add(box);
                    continue;
                }
                string partKey = (sp.Kind == "head" ? "text:" : "chart:") + sp.Main.Name;
                JObject on = parts.OfType<JObject>().FirstOrDefault(x => (string)x["key"] == partKey);
                if (on != null) on["slot"] = sp.Key;
            }
            // the list's columns (round 2 of dragging, 30-Nov-2026)
            list = null;
            if (listTable != null || listLabels != null)
            {
                try
                {
                    PartsTrace?.Invoke("before list info " + watch.ElapsedMilliseconds + "ms");
                    list = listTable != null ? ListInfo(r, listTable, drawn, k, dpi, columnsOp) : LabelListInfo(r, listLabels, drawn, k, dpi, columnsOp);
                    // the table's look now, for the Table tab (3-Dec-2026)
                    if (list != null)
                    {
                        try
                        {
                            list["style"] = TableStateOf(r, ops, listTable, listLabels);
                        }
                        catch
                        {
                            list["style"] = null;      // no table tools rather than wrong ones
                        }
                    }
                    PartsTrace?.Invoke("list info " + watch.ElapsedMilliseconds + "ms");
                }
                catch
                {
                    list = null;            // no column tools rather than wrong ones
                }
            }

            var o = new ImageExportOptions();
            PropertyInfo fp = typeof(ImageExportOptions).GetProperty("Format");
            fp.SetValue(o, fp.PropertyType.GetProperty("Png", BindingFlags.Public | BindingFlags.Static).GetValue(null, null), null);
            o.ExportMode = ImageExportMode.SingleFilePageByPage;
            o.PageRange = "1";
            o.Resolution = dpi;
            o.PageBorderWidth = 0;
            using (var ms = new MemoryStream())
            {
                r.ExportToImage(ms, o);
                PartsTrace?.Invoke("picture " + watch.ElapsedMilliseconds + "ms");
                return ms.ToArray();
            }
        }

        // A text the user can click: a label, table cell or page number/date the report prints itself (not the restyle's own),
        // and not a cell hidden under a taller cell above it.
        static bool IsClickText(XRControl c)
        {
            return (c is XRLabel || c is XRPageInfo) && !(c is XRRichText) && !IsDeco(c) && c.Visible && !string.IsNullOrEmpty(c.Name) && !SpannedOver(c);
        }

        // A table cell under a cell of a row above that spans down over its row (RowSpan): PRFM_REVW_EMPE_EXEC1_SECA2's
        // header has a second row of title cells that the first row's tall cells cover (6-Nov-2026).
        static bool SpannedOver(XRControl c)
        {
            var row = (c as XRTableCell)?.Parent as XRTableRow;
            var table = row?.Parent as XRTable;
            if (table == null) return false;
            List<XRTableRow> rows = table.Rows.Cast<XRTableRow>().ToList();
            int i = rows.IndexOf(row);
            RectangleF me = AbsBounds(c);
            for (int j = 0; j < i; j++)
            {
                if (rows[j].Cells.Cast<XRTableCell>().Any(above => above.RowSpan > i - j && Across(AbsBounds(above), me))) return true;
            }
            return false;
        }

        // Where an item stands, a table cell that spans rows down (RowSpan) as tall as all of them.
        static RectangleF SpanBounds(XRControl c)
        {
            RectangleF at = AbsBounds(c);
            var cell = c as XRTableCell;
            var row = cell?.Parent as XRTableRow;
            var table = row?.Parent as XRTable;
            if (table == null || cell.RowSpan <= 1) return at;
            List<XRTableRow> rows = table.Rows.Cast<XRTableRow>().ToList();
            int i = rows.IndexOf(row);
            float h = rows.Skip(i).Take(cell.RowSpan).Sum(x => x.HeightF);
            return new RectangleF(at.X, at.Y, at.Width, Math.Max(at.Height, h));
        }

        static JObject PartJson(string key, string kind, string name, string detail, List<XRControl> items, Dictionary<XRControl, List<RectangleF>> rects)
        {
            var at = new JArray();
            foreach (RectangleF a in items.SelectMany(c => rects[c])) at.Add(new JArray(Math.Round(a.X, 1), Math.Round(a.Y, 1), Math.Round(a.Width, 1), Math.Round(a.Height, 1)));
            return new JObject { ["key"] = key, ["kind"] = kind, ["name"] = name, ["detail"] = detail, ["ids"] = new JArray(items.Select(c => c.Name).ToArray()), ["rects"] = at };
        }

        // How a text looks now, for the toolbar: bold, italic, size (pt), colour, alignment (left | center | right), borders.
        static JObject LookOf(XRControl c)
        {
            int st = FontStyleOf(c);
            return new JObject
            {
                ["bold"] = (st & 1) != 0,
                ["italic"] = (st & 2) != 0,
                ["size"] = Math.Round(FontSize(c), 2),
                ["colour"] = IsNone(c.ForeColor) ? "#000000" : Hex(c.ForeColor),
                ["align"] = Side(c.TextAlignment),
                ["borders"] = c.Borders == BorderSide.None ? "none" : c.Borders == BorderSide.Bottom ? "bottom" : c.Borders == BorderSide.All ? "all" : "other"
            };
        }

        static int FontStyleOf(XRControl c)
        {
            object f = GetFont(c);
            return f == null ? 0 : Convert.ToInt32(f.GetType().GetProperty("Style").GetValue(f, null));
        }

        // The groups of a version: each list's column titles (TitleRows), then each bar or band operation's items not already
        // in one - the titles' own bar gives the titles their fill. Its other items join after drawing (RenderParts).
        static List<PicGroup> PictureGroups(XtraReport r, JArray ops)
        {
            var groups = new List<PicGroup>();
            var taken = new HashSet<XRControl>();
            foreach (KeyValuePair<Band, List<XRControl>> row in TitleRows(r))
            {
                var g = new PicGroup { Key = "titles:" + BandName(row.Key), Kind = "titles" };
                g.Items.AddRange(row.Value.Where(c => !taken.Contains(c)));
                if (g.Items.Count < 2) continue;
                foreach (XRControl c in g.Items) taken.Add(c);
                groups.Add(g);
            }
            Dictionary<string, XRControl> byId = ById(r);
            JArray list = ops ?? new JArray();
            for (int i = 0; i < list.Count; i++)
            {
                var op = list[i] as JObject;
                string kind = (string)op?["op"];
                if (kind != "bar" && kind != "totalBand") continue;
                List<XRControl> items = ((op["ids"] as JArray) ?? new JArray()).Select(t => (string)t)
                    .Where(id => !string.IsNullOrEmpty(id) && byId.ContainsKey(id)).Select(id => byId[id]).Where(IsClickText).Distinct().ToList();
                if (items.Count == 0) continue;     // taken out of its bar ("No box"): nothing drawn
                string fill = HexOf((string)op["background"]) ?? (kind == "bar" ? "#2E3A4F" : "#E7EEFA");
                PicGroup titles = groups.FirstOrDefault(g => g.Kind == "titles" && items.Count(c => g.Items.Contains(c)) * 2 >= g.Items.Count);
                if (titles != null)
                {
                    if (titles.Fill == null)
                    {
                        titles.Fill = fill;
                        titles.Op = i + 1;
                    }
                    // a second row of titles on the same bar (a title over two columns) is part of the column titles: one
                    // bar, one colour (AD_EMPE_BANK's "EMPE ID/ NAME", CLM-ETLMT-HIST's "Entitlement / Claimed / Balance")
                    foreach (XRControl c in items.Where(c => !taken.Contains(c)))
                    {
                        titles.Items.Add(c);
                        taken.Add(c);
                    }
                    continue;
                }
                var box = new PicGroup { Key = "box:" + (i + 1), Kind = "box", Op = i + 1, Fill = fill, Total = kind == "totalBand" };
                box.Items.AddRange(items.Where(c => !taken.Contains(c)));
                if (box.Items.Count == 0) continue;
                foreach (XRControl c in box.Items) taken.Add(c);
                groups.Add(box);
            }
            // titles on a fill of their own (table cells coloured, an original's grey header): that is their bar
            foreach (PicGroup g in groups.Where(g => g.Kind == "titles" && g.Fill == null))
            {
                List<string> fills = g.Items.Select(c => IsNone(c.BackColor) || IsWhite(c.BackColor) ? "" : Hex(c.BackColor)).Distinct().ToList();
                if (fills.Count == 1 && fills[0].Length > 0) g.Fill = fills[0];
            }
            return groups;
        }

        // The column titles of each list (6-Nov-2026): the captions in the header band nearest a list's rows (a group header
        // above it first, then the page header) that stand over its values, in the row of captions right above the list -
        // two or more in a page header, three or more in a group header (two there are as often a section's "Staff ID / Staff
        // Name" captions). Not a page-wide caption, a field or a script's text.
        static List<KeyValuePair<Band, List<XRControl>>> TitleRows(XtraReport r)
        {
            var rows = new List<KeyValuePair<Band, List<XRControl>>>();
            string script = r.ScriptsSource ?? "";
            float usable = UsableWidth(r);
            foreach (DetailBand db in AllBands(r).OfType<DetailBand>().Where(d => IsListRow(r, d)).ToList())
            {
                List<RectangleF> values = BandControls(db).Where(c => (c is XRLabel || c is XRPageInfo) && c.Visible && !IsDeco(c)).Select(AbsBounds).ToList();
                if (values.Count == 0) continue;
                IEnumerable<Band> heads = AllBands(r)
                    .Where(b => b.Parent == db.Parent && !IsDecoBand(b) && (b is GroupHeaderBand || b is PageHeaderBand || b is ReportHeaderBand || b is TopMarginBand))
                    .OrderBy(b => b is GroupHeaderBand ? ((GroupHeaderBand)b).Level : b is PageHeaderBand ? 1000 : b is ReportHeaderBand ? 1001 : 1002);
                foreach (Band b in heads)
                {
                    List<XRControl> over = BandControls(b).Where(c => IsClickText(c) && c is XRLabel && CleanText(c.Text).Length > 0 &&
                                                                      !LooksLikeData(c) && !FilledByScript(c, script) && AbsBounds(c).Width < 0.6f * usable &&
                                                                      values.Any(v => Across(AbsBounds(c), v))).ToList();
                    if (over.Count < 2) continue;
                    // the row nearest the list: the caption lowest down, and those beside it (a cell spanning two rows of
                    // titles is as tall as both - PRFM_REVW_EMPE_EXEC1_SECA2)
                    RectangleF low = over.Select(SpanBounds).OrderByDescending(a => a.Bottom).ThenBy(a => a.Height).First();
                    List<XRControl> row = over.Where(c =>
                    {
                        RectangleF a = SpanBounds(c);
                        return Math.Min(a.Bottom, low.Bottom) - Math.Max(a.Top, low.Top) >= 0.5f * Math.Min(a.Height, low.Height);
                    }).OrderBy(c => AbsBounds(c).Left).ToList();
                    if (row.Count < (b is GroupHeaderBand ? 3 : 2)) continue;
                    if (!rows.Any(x => x.Key == b)) rows.Add(new KeyValuePair<Band, List<XRControl>>(b, row));
                    break;
                }
            }
            return rows;
        }

        static string GroupName(PicGroup g)
        {
            if (g.Kind == "titles") return "Column titles";
            if (g.Total) return "Totals";
            return g.Fill != null && ReportLooks.TextOn(g.Fill) == "#FFFFFF" ? "Band" : "Box";
        }

        // What a group holds, for the toolbar's second line: "all 6 titles", "Staff ID and Staff Name".
        static string GroupDetail(PicGroup g, List<XRControl> shown, Dictionary<XRControl, string> names)
        {
            if (g.Kind == "titles") return "all " + shown.Count + " titles";
            List<string> said = shown.Where(c => !LooksLikeData(c)).OrderBy(c => AbsBounds(c).Top).ThenBy(c => AbsBounds(c).Left)
                                     .Select(c => Short(CleanText(c.Text), 30)).Where(t => t.Length > 0).Distinct().ToList();
            if (said.Count == 0) return shown.Count == 1 ? "1 item" : shown.Count + " items";
            if (said.Count > 3) return string.Join(", ", said.Take(3)) + " and " + (said.Count - 3) + " more";
            return said.Count == 1 ? said[0] : string.Join(", ", said.Take(said.Count - 1)) + " and " + said.Last();
        }

        // What one text is called on the picture: a caption by its words, a list's values by their column title ("Amount"
        // values), a value beside its caption by that caption, a page number or date by what it is; null = by its words as
        // drawn (a script's text - the real title words).
        static string PartName(XtraReport r, XRControl c, string script)
        {
            var pi = c as XRPageInfo;
            if (pi != null)
            {
                string what = pi.PageInfo.ToString();
                return what.Contains("Date") ? "Date printed" : what.Contains("User") ? "User name" : what.Contains("Number") || what.Contains("Total") ? "Page number" : "Page info";
            }
            bool scripted = FilledByScript(c, script);
            if (scripted && !(c.Band is DetailBand))
            {
                // the words the script writes (a title's real words), unless they are made up for the preview
                string rhs;
                string words = ScriptTexts(script).TryGetValue(c.Name ?? "", out rhs) ? CleanText(ScriptSample(rhs, 0, r.Name)) : "";
                return words.Length == 0 || Regex.IsMatch(words, @"^(Sample \d+\s*)+$|^[\d.,:/ -]+( ?[AP]M)?$", RegexOptions.IgnoreCase)
                    ? "Text filled in when it prints" : "“" + Short(words, 40) + "”";
            }
            if (!scripted && !LooksLikeData(c)) return "“" + Short(CleanText(c.Text), 40) + "”";
            var l = c as XRLabel;
            List<XRLabel> titles = l == null ? new List<XRLabel>() : ColumnTitles(r, l);
            if (c.Band is DetailBand)
            {
                if (titles.Count > 0) return "“" + Short(CleanText(titles.Last().Text), 30) + "” values";
                string field = FieldKey(c);
                return field != null ? "“" + field + "” values" : "Values";
            }
            // a caption on the same line, just before it
            RectangleF me = AbsBounds(c);
            XRControl caption = BandControls(c.Band).Where(o => o != c && o is XRLabel && o.Visible && !IsDeco(o) && !LooksLikeData(o) && CleanText(o.Text).Length > 0)
                .Select(o => new { o, at = AbsBounds(o) })
                .Where(x => x.at.Right <= me.Left + 2 && me.Left - x.at.Right < 2f * r.Dpi &&
                            Math.Min(x.at.Bottom, me.Bottom) - Math.Max(x.at.Top, me.Top) >= 0.5f * Math.Min(x.at.Height, me.Height))
                .OrderBy(x => me.Left - x.at.Right).Select(x => x.o).FirstOrDefault();
            if (caption != null) return "“" + Short(CleanText(caption.Text).TrimEnd(':', ' '), 30) + "” value";
            if (titles.Count > 0) return "“" + Short(CleanText(titles.Last().Text), 30) + "”";
            string f2 = FieldKey(c);
            return f2 != null ? "“" + f2 + "”" : "Value";
        }

        static Dictionary<string, XRControl> ById(XtraReport r)
        {
            return AllNonBand(r).Where(c => !string.IsNullOrEmpty(c.Name)).GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }

        static string HexOf(string s)
        {
            Color? c = Colour(s);
            return c.HasValue ? Hex(c.Value) : null;
        }

        // The colours the toolbar offers (6-Nov-2026), each with its name: dark bars (a deep shade, as the looks draw the bar
        // behind the column titles), pale boxes (a pale tint) and text colours - the main colour first, then a few others
        // (the prototype's navy, teal, green and maroon), leaving out any that would look the same as the main colour.
        public static JObject EditPalette(ReportStyle style)
        {
            string main = HexOf(style?.MainColour) ?? "#1F3864";
            var hues = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Main colour", main) };
            foreach (var h in new[] { new KeyValuePair<string, string>("Navy", "#1F3864"), new KeyValuePair<string, string>("Teal", "#0F6E6E"),
                                      new KeyValuePair<string, string>("Green", "#1E6B52"), new KeyValuePair<string, string>("Maroon", "#7A1F3D") })
            {
                if (ColourGap(ReportLooks.Shade(h.Value), ReportLooks.Shade(main)) < 18) continue;
                hues.Add(h);
            }
            var dark = new JArray();
            var pale = new JArray();
            foreach (var h in hues)
            {
                dark.Add(new JObject { ["hex"] = ReportLooks.Shade(h.Value), ["name"] = h.Key });
                pale.Add(new JObject { ["hex"] = ReportLooks.Tint(h.Value, 0.94, 0.55), ["name"] = h.Key == "Main colour" ? "Pale main colour" : "Pale " + h.Key.ToLowerInvariant() });
            }
            var text = new JArray { new JObject { ["hex"] = "#1F2937", ["name"] = "Near-black" } };
            foreach (var h in new[] { new KeyValuePair<string, string>("Main colour", main), new KeyValuePair<string, string>("Navy", "#1F3864"),
                                      new KeyValuePair<string, string>("Teal", "#0F6E6E"), new KeyValuePair<string, string>("Maroon", "#7A1F3D"),
                                      new KeyValuePair<string, string>("Grey", "#6B7280") })
            {
                if (h.Key != "Main colour" && text.Any(t => ColourGap((string)t["hex"], h.Value) < 18)) continue;
                text.Add(new JObject { ["hex"] = h.Value, ["name"] = h.Key });
            }
            // the Table tab's colours (3-Dec-2026): each hue itself (the table's look keeps it) with its deep shade (its swatch)
            var tableHues = new JArray();
            foreach (var h in hues) tableHues.Add(new JObject { ["main"] = h.Value, ["shade"] = ReportLooks.Shade(h.Value), ["name"] = h.Key });
            return new JObject { ["dark"] = dark, ["pale"] = pale, ["text"] = text, ["hues"] = tableHues };
        }

        // How far apart two colours look, roughly (0 = the same): the largest difference of red, green and blue.
        static int ColourGap(string a, string b)
        {
            Color? x = Colour(a), y = Colour(b);
            if (!x.HasValue || !y.HasValue) return 255;
            return Math.Max(Math.Abs(x.Value.R - y.Value.R), Math.Max(Math.Abs(x.Value.G - y.Value.G), Math.Abs(x.Value.B - y.Value.B)));
        }

        // A toolbar colour by its name ("teal", "pale main colour"); "a new colour" for one it doesn't offer.
        static string ColourName(string hex, JObject palette)
        {
            foreach (string set in new[] { "dark", "pale", "text" })
            {
                foreach (JObject c in (palette[set] as JArray ?? new JArray()).OfType<JObject>())
                {
                    if (string.Equals((string)c["hex"], hex, StringComparison.OrdinalIgnoreCase)) return ((string)c["name"]).ToLowerInvariant();
                }
            }
            return "a new colour";
        }

        /// <summary>
        /// A version's change list with the user's quick changes on its picture made into operations (6-Nov-2026). Each change
        /// is { key, kind (titles | box | text), ids, and what changed: fill (#RRGGBB or none - the bar behind the column titles
        /// or a box), bold, italic, step (size in points, up or down from now), colour, align (left | center | right), borders
        /// (none | bottom | all) }. A new fill goes into the bar operation behind those items (or a new one); none takes them
        /// out of it - the operation keeps its place in the list. The rest become userStyle operations, applied after the bars
        /// (UserStyleOp). Text a new fill would leave unreadable gets a colour that reads on it. said: one plain line per part
        /// changed, e.g. "column titles - teal bar, a line under each". ops is not changed.
        /// </summary>
        public static JArray WithEdits(byte[] original, IEnumerable<string> trustedFolders, JArray ops, JArray edits, ReportStyle style, out List<string> said)
        {
            said = new List<string>();
            JArray list = (JArray)(ops ?? new JArray()).DeepClone();
            List<JObject> asked = (edits ?? new JArray()).OfType<JObject>().Take(MaxEdits).ToList();
            if (asked.Count == 0) return list;
            XtraReport now = Open(original, trustedFolders);
            ApplyOps(now, list, style);
            Dictionary<string, XRControl> byId = ById(now);
            string script = now.ScriptsSource ?? "";
            JObject palette = EditPalette(style);
            var filled = new List<string>();       // items given a new fill, or none: checked for readable text at the end
            foreach (JObject e in asked)
            {
                List<string> ids = ((e["ids"] as JArray) ?? new JArray()).Select(t => (string)t)
                    .Where(id => !string.IsNullOrEmpty(id) && byId.ContainsKey(id) && IsClickText(byId[id])).Distinct(StringComparer.OrdinalIgnoreCase).Take(300).ToList();
                if (ids.Count == 0) continue;
                string kind = (string)e["kind"];
                if (kind != "titles" && kind != "box") kind = "text";
                var words = new List<string>();
                string fill = ((string)e["fill"] ?? "").Trim();
                fill = fill == "none" ? "none" : HexOf(fill);
                if (fill != null && kind != "text")
                {
                    SetFill(list, ids, fill, byId);
                    filled.AddRange(ids);
                    words.Add(fill == "none" ? (kind == "titles" ? "no bar" : "no box") : ColourName(fill, palette) + (kind == "titles" ? " bar" : " box"));
                }
                JObject us = NewOperation(UserStyleOp);
                bool any = false;
                if (e["bold"]?.Type == JTokenType.Boolean)
                {
                    us["bold"] = (bool)e["bold"];
                    any = true;
                    words.Add((bool)e["bold"] ? "bold" : "not bold");
                }
                if (e["italic"]?.Type == JTokenType.Boolean)
                {
                    us["italic"] = (bool)e["italic"];
                    any = true;
                    words.Add((bool)e["italic"] ? "italic" : "not italic");
                }
                string colour = HexOf((string)e["colour"]);
                if (colour != null)
                {
                    us["colour"] = colour;
                    any = true;
                    words.Add(ColourName(colour, palette) + " text");
                }
                string align = (string)e["align"];
                if (align == "left" || align == "center" || align == "right")
                {
                    us["align"] = align;
                    any = true;
                    words.Add(align == "center" ? "centred" : align + "-aligned");
                }
                string borders = (string)e["borders"];
                if (borders == "none" || borders == "bottom" || borders == "all")
                {
                    us["borders"] = borders;
                    if (borders != "none")
                    {
                        // a light line on a dark fill, the main colour on white
                        Color behind = fill != null && fill != "none" ? Colour(fill).Value : fill == "none" ? Color.White : BehindColour(byId[ids[0]]);
                        us["borderColour"] = ReportLooks.TextOn(Hex(behind)) == "#FFFFFF" ? ReportLooks.Tint(Hex(behind), 0.82, 0.30) : (HexOf(style?.MainColour) ?? "#1F3864");
                    }
                    any = true;
                    words.Add(borders == "none" ? "no borders" : borders == "bottom" ? (ids.Count > 1 ? "a line under each" : "a line under it") : (ids.Count > 1 ? "each in a box" : "in a box"));
                }
                if (any) MergeUserStyle(list, ids, us);
                int step = e["step"]?.Type == JTokenType.Integer || e["step"]?.Type == JTokenType.Float ? (int)Math.Round((double)e["step"]) : 0;
                step = Math.Max(-12, Math.Min(12, step));
                if (step != 0)
                {
                    foreach (IGrouping<float, string> g in ids.GroupBy(id => Quarter(Math.Max(5f, Math.Min(28f, FontSize(byId[id]) + step)))))
                    {
                        JObject s = NewOperation(UserStyleOp);
                        s["size"] = g.Key;
                        MergeUserStyle(list, g.ToList(), s);
                    }
                    words.Add(step > 0 ? "bigger" : "smaller");
                }
                if (words.Count > 0) said.Add(EditName(now, (string)e["key"], kind, ids, byId, list, script) + " - " + string.Join(", ", words));
            }
            if (filled.Count > 0) KeepReadable(original, trustedFolders, list, style, filled);
            return list;
        }

        // The colour of a group's bar or box: into the bar operations behind those items (a new one when there is none), or
        // "none" - the items out of them, and a fill of their own made see-through.
        static void SetFill(JArray list, List<string> ids, string fill, Dictionary<string, XRControl> byId)
        {
            var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            List<JObject> covering = list.OfType<JObject>().Where(o => ((string)o["op"] == "bar" || (string)o["op"] == "totalBand") &&
                                                                       ((o["ids"] as JArray) ?? new JArray()).Any(t => set.Contains((string)t ?? ""))).ToList();
            if (fill == "none")
            {
                foreach (JObject o in covering) o["ids"] = new JArray(((JArray)o["ids"]).Where(t => !set.Contains((string)t ?? "")).ToArray());
                List<string> own = ids.Where(id => !IsNone(byId[id].BackColor) && !IsWhite(byId[id].BackColor)).ToList();
                if (own.Count > 0)
                {
                    JObject s = NewOperation(UserStyleOp);
                    s["background"] = "none";
                    MergeUserStyle(list, own, s);
                }
                return;
            }
            string text = ReportLooks.TextOn(fill);
            if (covering.Count > 0)
            {
                foreach (JObject o in covering)
                {
                    o["background"] = fill;
                    o["colour"] = text;
                }
                return;
            }
            JObject bar = NewOperation("bar");
            bar["ids"] = new JArray(ids.ToArray());
            bar["background"] = fill;
            bar["colour"] = text;
            list.Add(bar);
        }

        // A userStyle operation for these items, last in the list so it wins over earlier ones: what it sets is taken out of
        // earlier userStyle operations for these items or some of them (one left with nothing to set goes), and the last one
        // takes it when it is for the same items.
        static void MergeUserStyle(JArray list, List<string> ids, JObject us)
        {
            var set = new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase);
            List<string> sets = StyleFields.Where(f => us[f] != null && us[f].Type != JTokenType.Null).ToList();
            foreach (JObject o in list.OfType<JObject>().Where(o => (string)o["op"] == UserStyleOp).ToList())
            {
                List<string> theirs = ((o["ids"] as JArray) ?? new JArray()).Select(t => (string)t).ToList();
                if (theirs.Count == 0 || !theirs.All(t => set.Contains(t ?? ""))) continue;
                foreach (string f in sets)
                {
                    o[f] = null;
                    if (f == "borders") o["borderColour"] = null;
                }
            }
            for (int i = list.Count - 1; i >= 0; i--)
            {
                var o = list[i] as JObject;
                if (o != null && (string)o["op"] == UserStyleOp && StyleFields.All(f => o[f] == null || o[f].Type == JTokenType.Null)) list.RemoveAt(i);
            }
            var last = list.Count > 0 ? list[list.Count - 1] as JObject : null;
            if (last != null && (string)last["op"] == UserStyleOp &&
                new HashSet<string>(((last["ids"] as JArray) ?? new JArray()).Select(t => (string)t ?? ""), StringComparer.OrdinalIgnoreCase).SetEquals(set))
            {
                foreach (string f in sets) last[f] = us[f].DeepClone();
                if (sets.Contains("borders")) last["borderColour"] = us["borderColour"]?.DeepClone();
                return;
            }
            us["ids"] = new JArray(ids.ToArray());
            list.Add(us);
        }

        static readonly string[] StyleFields = { "size", "bold", "italic", "colour", "background", "align", "valign", "borders", "borderColour" };

        // An operation with every field the AI's schema has, empty: the change list stays one shape for the AI to copy.
        static JObject NewOperation(string kind)
        {
            var o = new JObject();
            foreach (JProperty p in ((JObject)OperationsSchema()["properties"]["ops"]["items"]["properties"]).Properties()) o[p.Name] = null;
            o["op"] = kind;
            o["ids"] = new JArray();
            return o;
        }

        // After a new fill: any of those items whose text no longer reads on what is behind it (white titles once their dark
        // bar is gone, dark values on a box made dark) gets the text colour that reads there.
        static void KeepReadable(byte[] original, IEnumerable<string> trustedFolders, JArray list, ReportStyle style, List<string> ids)
        {
            XtraReport check = Open(original, trustedFolders);
            ApplyOps(check, list, style);
            Dictionary<string, XRControl> byId = ById(check);
            var fix = new Dictionary<string, List<string>>();
            foreach (string id in ids.Distinct(StringComparer.OrdinalIgnoreCase).Where(byId.ContainsKey))
            {
                XRControl c = byId[id];
                Color behind = BehindColour(c);
                Color fore = IsNone(c.ForeColor) ? Color.Black : c.ForeColor;
                if (Contrast(fore, behind) >= 3.0) continue;
                string to = ReportLooks.TextOn(Hex(behind));
                List<string> l;
                if (!fix.TryGetValue(to, out l)) fix[to] = l = new List<string>();
                l.Add(c.Name);
            }
            foreach (KeyValuePair<string, List<string>> kv in fix)
            {
                JObject s = NewOperation(UserStyleOp);
                s["colour"] = kv.Key;
                MergeUserStyle(list, kv.Value, s);
            }
        }

        // What is drawn behind an item: its own fill, its container's, the smallest filled thing under its middle (a bar, box
        // or shape), its band's - else the white page.
        static Color BehindColour(XRControl c)
        {
            if (!IsNone(c.BackColor) && c.BackColor.A >= 200) return c.BackColor;
            // a table row draws nothing itself: its colour shows only in cells that take it over, and a see-through cell
            // shows what is behind the table (RPA_PAYR_COMMIT's DimGray title row, 6-Nov-2026)
            for (XRControl p = c.Parent; p != null && !(p is Band); p = p.Parent)
            {
                if (p is XRTableRow) continue;
                if (!IsNone(p.BackColor) && p.BackColor.A >= 200) return p.BackColor;
            }
            if (c.Band == null) return Color.White;
            RectangleF b = AbsBounds(c);
            var mid = new PointF(b.X + b.Width / 2, b.Y + b.Height / 2);
            Color found = Color.Empty;
            float area = float.MaxValue;
            foreach (XRControl o in BandControls(c.Band))
            {
                if (o == c || !o.Visible) continue;
                RectangleF ob = AbsBounds(o);
                if (!ob.Contains(mid) || ob.Width * ob.Height >= area) continue;
                var shape = o as XRShape;
                Color f = shape != null ? shape.FillColor : o is XRLabel || o is XRPanel ? o.BackColor : Color.Empty;
                if (IsNone(f) || f.A < 200) continue;
                found = f;
                area = ob.Width * ob.Height;
            }
            if (!found.IsEmpty) return found;
            return !IsNone(c.Band.BackColor) && c.Band.BackColor.A >= 200 ? c.Band.BackColor : Color.White;
        }

        // The part a change was for, in the words of the reply: "column titles", "the box with Staff ID and Staff Name",
        // "“Amount” values".
        static string EditName(XtraReport now, string key, string kind, List<string> ids, Dictionary<string, XRControl> byId, JArray list, string script)
        {
            if (kind == "titles") return "column titles";
            if (kind == "box")
            {
                List<string> captions = ids.Select(id => byId[id]).Where(c => !LooksLikeData(c)).OrderBy(c => AbsBounds(c).Top).ThenBy(c => AbsBounds(c).Left)
                                           .Select(c => Short(CleanText(c.Text), 30)).Where(t => t.Length > 0).Distinct().Take(3).ToList();
                Match m = Regex.Match(key ?? "", @"^box:(\d+)$");
                int n = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                bool total = n > 0 && n <= list.Count && (string)list[n - 1]["op"] == "totalBand";
                string what = total ? "the totals" : "the box";
                return captions.Count == 0 ? what : what + " with " + (captions.Count == 1 ? captions[0] : string.Join(", ", captions.Take(captions.Count - 1)) + " and " + captions.Last());
            }
            XRControl one = byId[ids[0]];
            string name = PartName(now, one, script);
            if (name == null)
            {
                string rhs;
                name = ScriptTexts(script).TryGetValue(one.Name, out rhs) ? "“" + Short(CleanText(ScriptSample(rhs, 0, now.Name)), 40) + "”" : "“" + one.Name + "”";
            }
            return name;
        }

        // ------------------------------------------------------------------------------------------------ preview

        /// <summary>
        /// Page 1 as a PNG, filled with made-up values: the report's scripts are removed first (so no report script and no
        /// database call ever runs), labels a script fills get sample text built from that script (the real title words),
        /// and the detail rows get eight rows of sample data. Sub-reports are drawn inside their boxes when subReport gives
        /// one for the box's name (a fresh copy, opened the safe way; made-up values too, its own sub-reports empty), else
        /// left empty. Changes r: pass a fresh copy.
        /// </summary>
        public static byte[] RenderPreview(XtraReport r, out int pages, int dpi = 110, Func<string, XtraReport> subReport = null)
        {
            PrepareForPreview(r, subReport);
            r.CreateDocument(false);
            pages = r.Pages.Count;
            var o = new ImageExportOptions();
            PropertyInfo fp = typeof(ImageExportOptions).GetProperty("Format");
            fp.SetValue(o, fp.PropertyType.GetProperty("Png", BindingFlags.Public | BindingFlags.Static).GetValue(null, null), null);
            o.ExportMode = ImageExportMode.SingleFilePageByPage;
            o.PageRange = "1";
            o.Resolution = dpi;
            using (var ms = new MemoryStream())
            {
                r.ExportToImage(ms, o);
                return ms.ToArray();
            }
        }

        /// <summary>
        /// The top part of a page picture - title, column titles, the first rows - for the self-check's close look: on the
        /// whole page the AI missed a date breaking onto a second line and titles sitting on the edge of their bar
        /// (3-Nov-2026). Pass a picture drawn at a higher resolution than the page's.
        /// </summary>
        public static byte[] TopOf(byte[] png, double share)
        {
            using (var src = new MemoryStream(png))
            using (var img = Image.FromStream(src))
            {
                int h = Math.Max(1, Math.Min(img.Height, (int)(img.Height * share)));
                using (var bmp = new Bitmap(img.Width, h))
                using (var g = Graphics.FromImage(bmp))
                using (var ms = new MemoryStream())
                {
                    g.Clear(Color.White);
                    g.DrawImage(img, new Rectangle(0, 0, img.Width, h), new Rectangle(0, 0, img.Width, h), GraphicsUnit.Pixel);
                    bmp.Save(ms, ImageFormat.Png);
                    return ms.ToArray();
                }
            }
        }

        /// <summary>A PNG as JPEG (for the AI's look at the page; smaller than PNG for the same detail).</summary>
        public static byte[] ToJpeg(byte[] png, int maxEdge = 1600)
        {
            using (var src = new MemoryStream(png))
            using (var img = Image.FromStream(src))
            {
                double scale = Math.Min(1.0, maxEdge / (double)Math.Max(img.Width, img.Height));
                using (var bmp = new Bitmap(Math.Max(1, (int)(img.Width * scale)), Math.Max(1, (int)(img.Height * scale))))
                using (var g = Graphics.FromImage(bmp))
                using (var dst = new MemoryStream())
                {
                    g.Clear(Color.White);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(img, 0, 0, bmp.Width, bmp.Height);
                    ImageCodecInfo jpeg = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
                    var p = new EncoderParameters(1);
                    p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 85L);
                    bmp.Save(dst, jpeg, p);
                    return dst.ToArray();
                }
            }
        }

        static void PrepareForPreview(XtraReport r, Func<string, XtraReport> subReport = null)
        {
            // A report that carries its own rows (the agent's reports made from data, 18-Nov-2026 - see CarriesOwnData) keeps
            // them: its picture shows the real records, as its print does. Its scripts are removed like every report's.
            bool ownData = CarriesOwnData(r);
            Dictionary<string, string> scripted = ScriptTexts(r.ScriptsSource);
            // labels that print nothing keep no made-up value (their scripts are read before they are cleared)
            string live = LiveScript(r.ScriptsSource);
            var silent = new HashSet<XRLabel>(AllNonBand(r).OfType<XRLabel>().Where(l => !IsDeco(l) && PrintsNothing(l, live)));
            r.ScriptsSource = string.Empty;
            ClearScripts(r);
            foreach (Band b in AllBands(r)) ClearScripts(b);
            foreach (XRControl c in AllNonBand(r)) ClearScripts(c);
            r.CalculatedFields.Clear();
            r.FilterString = string.Empty;
            r.DataMember = string.Empty;
            r.DataAdapter = null;      // an old report's adapter would fill the sample data from the database
            r.RequestParameters = false;
            foreach (XRSubreport sr in AllNonBand(r).OfType<XRSubreport>().ToList())
            {
                sr.ReportSource = null;
                sr.ReportSourceUrl = null;
                // The sub-report the caller has for this box (4-Nov-2026), else the box stays empty: the PaySlip's payment
                // and deduction lists showed as a blank middle.
                XtraReport sub;
                try { sub = subReport?.Invoke(sr.Name ?? ""); }
                catch { sub = null; }
                if (sub == null) continue;
                try
                {
                    PrepareForPreview(sub);
                    sr.ParameterBindings.Clear();     // they read the main report's data, which the preview doesn't have
                    sr.ReportSource = sub;
                }
                catch
                {
                    sr.ReportSource = null;
                }
            }
            // A picture box without a picture of its own is filled when the report prints (usually the company logo,
            // by the report's code): the preview marks where it goes instead of leaving a hole. Picture links and
            // bindings are dropped, so drawing the preview never fetches anything.
            foreach (XRPictureBox pb in AllNonBand(r).OfType<XRPictureBox>().Where(p => !IsDeco(p)).ToList())
            {
                bool own = pb.ImageSource != null;
                pb.ImageUrl = null;
                pb.DataBindings.Clear();
                pb.ExpressionBindings.Clear();
                if (!own)
                {
                    SetImage(pb, PlaceholderPng(pb.WidthF, pb.HeightF));
                    pb.Sizing = ImageSizeMode.StretchImage;
                }
            }
            if (ownData)
            {
                // the real rows stay, with their groups and sorting; only pills need their colours set up
                ColourPills(r);
                return;
            }
            foreach (GroupHeaderBand gh in AllBands(r).OfType<GroupHeaderBand>()) gh.GroupFields.Clear();
            foreach (DetailBand db in AllBands(r).OfType<DetailBand>()) db.SortFields.Clear();

            string rname = r.Name;
            var table = new DataTable("Preview");
            var makers = new List<Func<int, object>>();
            // a pill's values come from its rules (each colour shows); a total adds up its column's made-up values (fieldCols)
            Dictionary<string, JObject> pillSpecs = AllNonBand(r).OfType<XRShape>().Where(s => (s.Name ?? "").StartsWith("aiDeco_Pill")).Select(s => PillSpec(s))
                .Where(s => s != null && !string.IsNullOrEmpty((string)s["item"])).GroupBy(s => (string)s["item"], StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var fieldCols = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // the list's made-up column for each field it shows - also one its script shows: the chat's own charts count them
            // (round 3, 20-Nov-2026); the totals keep using fieldCols, as before
            var chartCols = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (DetailBand db in AllBands(r).OfType<DetailBand>())
            {
                foreach (XRLabel l in BandControls(db).OfType<XRLabel>().Where(x => !IsDeco(x) && !silent.Contains(x)).ToList())
                {
                    string rhs;
                    bool fromScript = scripted.TryGetValue(l.Name ?? "", out rhs);
                    if (!fromScript && !LooksLikeData(l)) continue;
                    string hint = Hint(l) + " " + rhs;
                    string col = "c" + makers.Count;
                    JObject pill;
                    if (pillSpecs.TryGetValue(l.Name ?? "", out pill))
                    {
                        JObject mine = PillForColumn(pill, ColumnTitles(r, l));
                        makers.Add(i => PillSample(mine, i));
                    }
                    else makers.Add(fromScript ? (Func<int, object>)(i => ScriptSample(rhs, i, rname)) : (i => Sample(hint, i, rname)));
                    table.Columns.Add(col, typeof(string));
                    string key = FieldKey(l);
                    if (key != null && !fieldCols.ContainsKey(key)) fieldCols[key] = col;
                    string shownKey = key ?? (fromScript ? ShownColumn(rhs)?.ToUpperInvariant() : null);
                    if (shownKey != null && !chartCols.ContainsKey(shownKey)) chartCols[shownKey] = col;
                    l.DataBindings.Clear();
                    l.ExpressionBindings.Clear();
                    ClearSummary(l);
                    l.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "Text", "[" + col + "]"));
                }
            }
            // Charts draw their series from fields of the report's data: those fields get made-up values too (numbers
            // for values, labels for arguments and series names), or the chart's type check refuses the sample data.
            List<XRControl> charts = AllNonBand(r).Where(c => c.GetType().Name == "XRChart").ToList();
            foreach (XRControl chart in charts)
            {
                var series = ((Prop(chart, "Series") as IEnumerable) ?? new object[0]).Cast<object>().ToList();
                if (Prop(chart, "SeriesTemplate") != null) series.Add(Prop(chart, "SeriesTemplate"));
                AddSampleColumn(table, makers, Prop(chart, "SeriesDataMember") as string, false);
                foreach (object s in series)
                {
                    // the chat's own charts on an uploaded report (round 3, 20-Nov-2026) count the made-up values its list shows
                    // in the picture
                    string arg = Prop(s, "ArgumentDataMember") as string, listed;
                    if (DataReportBuilder.IsChartPart(chart) && !string.IsNullOrWhiteSpace(arg) && !table.Columns.Contains(arg) &&
                        chartCols.TryGetValue(arg.Trim().ToUpperInvariant(), out listed) && table.Columns.Contains(listed))
                    {
                        Func<int, object> same = makers[table.Columns.IndexOf(listed)];
                        table.Columns.Add(arg, typeof(string));
                        makers.Add(same);
                    }
                    else AddSampleColumn(table, makers, arg, false);
                    foreach (object v in (Prop(s, "ValueDataMembers") as IEnumerable) ?? new object[0]) AddSampleColumn(table, makers, Convert.ToString(v), true);
                }
            }
            int rows = table.Columns.Count == 0 ? 1 : 8;
            for (int i = 0; i < rows; i++)
            {
                DataRow dr = table.NewRow();
                for (int k = 0; k < makers.Count; k++) dr[k] = makers[k](i) ?? DBNull.Value;
                table.Rows.Add(dr);
            }
            foreach (XRLabel l in AllNonBand(r).OfType<XRLabel>().Where(x => !IsDeco(x) && !(x.Band is DetailBand) && !silent.Contains(x)).ToList())
            {
                string rhs, v;
                if (scripted.TryGetValue(l.Name ?? "", out rhs)) v = ScriptSample(rhs, 0, rname);
                else if (LooksLikeData(l)) v = SampleTotal(l, table, fieldCols) ?? Sample(Hint(l), 0, rname);
                else continue;
                l.DataBindings.Clear();
                l.ExpressionBindings.Clear();
                ClearSummary(l);
                if (v != null) l.Text = v;
            }
            // a pill reads its value's sample column; a summary box shows the made-up total it copies
            ColourPills(r);
            foreach (XRLabel box in AllNonBand(r).OfType<XRLabel>().Where(x => (x.Name ?? "").StartsWith("aiDeco_BoxValue")).ToList())
            {
                XRLabel src = AllNonBand(r).OfType<XRLabel>().FirstOrDefault(x => !IsDeco(x) && string.Equals(x.Name, box.Tag as string, StringComparison.OrdinalIgnoreCase));
                box.DataBindings.Clear();
                box.ExpressionBindings.Clear();
                ClearSummary(box);
                box.Text = src == null ? "" : src.Text;
            }
            try
            {
                UseSampleData(r, table, charts);
            }
            catch (Exception)
            {
                // A chart that still refuses made-up data stays out of the picture; the report itself is unchanged.
                foreach (XRControl chart in charts) chart.Visible = false;
                UseSampleData(r, table, new List<XRControl>());
            }
        }

        // A pill's colour (and its text's, when the pill sets one) follows the value it shows: the item's own Text binding.
        static void ColourPills(XtraReport r)
        {
            foreach (XRShape s in AllNonBand(r).OfType<XRShape>().Where(x => (x.Name ?? "").StartsWith("aiDeco_Pill")).ToList())
            {
                JObject spec = PillSpec(s);
                XRLabel item = spec == null ? null : AllNonBand(r).OfType<XRLabel>().FirstOrDefault(x => string.Equals(x.Name, (string)spec["item"], StringComparison.OrdinalIgnoreCase));
                ExpressionBinding shown = item == null ? null : item.ExpressionBindings.Cast<ExpressionBinding>().FirstOrDefault(e => e.PropertyName == "Text");
                s.ExpressionBindings.Clear();
                JArray rules = spec?["rules"] as JArray;
                string otherwise = (string)spec?["otherwise"] ?? "grey";
                if (shown == null || rules == null || rules.Count == 0 || !PillColours.ContainsKey(otherwise)) continue;
                s.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "FillColor", PillExpression(shown.Expression, rules, otherwise, 0)));
                if (spec["text"] != null && spec["text"].Type != JTokenType.Null)
                    item.ExpressionBindings.Add(new ExpressionBinding("BeforePrint", "ForeColor", PillExpression(shown.Expression, rules, otherwise, 1)));
            }
        }

        /// <summary>
        /// True when the report's rows are inside the file itself (18-Nov-2026: the reports the agent makes from data,
        /// DataReportBuilder): every data source it holds is a JSON data source whose JSON is written in the file - never one
        /// that reads a web address, the database, a file or code - every band and item with data reads one of them, and it
        /// prints no sub-reports. Drawing such a report reads nothing but the file, so its picture shows the real rows.
        /// </summary>
        public static bool CarriesOwnData(XtraReport r)
        {
            var sources = new List<object>();
            foreach (object c in r.ComponentStorage)
            {
                if (!IsJsonInFile(c)) return false;
                sources.Add(c);
            }
            if (sources.Count == 0 || r.DataAdapter != null) return false;
            if (r.DataSource != null && !sources.Contains(r.DataSource)) return false;
            bool bound = r.DataSource != null;
            foreach (DetailReportBand d in AllBands(r).OfType<DetailReportBand>())
            {
                if (d.DataAdapter != null) return false;
                if (d.DataSource == null) continue;
                if (!sources.Contains(d.DataSource)) return false;
                bound = true;
            }
            foreach (XRControl c in AllNonBand(r))
            {
                if (c is XRSubreport) return false;
                // charts, cross tabs, sparklines and the like hold a data source of their own (a property a subclass may hide:
                // every one of that name is read)
                foreach (PropertyInfo dp in c.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                             .Where(p => p.Name == "DataSource" && p.CanRead && p.GetIndexParameters().Length == 0))
                {
                    object ds = dp.GetValue(c, null);
                    if (ds != null && !sources.Contains(ds)) return false;
                }
            }
            return bound;
        }

        /// <summary>How many records a report that carries its own rows lists (CarriesOwnData), else -1.</summary>
        public static int OwnDataRecords(XtraReport r)
        {
            if (!CarriesOwnData(r)) return -1;
            object ds = r.DataSource ?? AllBands(r).OfType<DetailReportBand>().Select(d => d.DataSource).FirstOrDefault(d => d != null);
            try
            {
                JToken t = JToken.Parse(JsonInFile(ds) ?? "");
                return t is JArray ? ((JArray)t).Count : 1;
            }
            catch (JsonException)
            {
                return 0;
            }
        }

        /// <summary>The rows a report that carries its own data lists (CarriesOwnData), as written in the file - dates stay
        /// the text they were written as, numbers stay numbers; null for any other report.</summary>
        public static JArray OwnDataRows(XtraReport r)
        {
            if (!CarriesOwnData(r)) return null;
            object ds = r.DataSource ?? AllBands(r).OfType<DetailReportBand>().Select(d => d.DataSource).FirstOrDefault(d => d != null);
            string json = JsonInFile(ds);
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                using (var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Decimal })
                {
                    return JToken.ReadFrom(reader) as JArray;
                }
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>The PDF of a report that carries its own rows (CarriesOwnData), drawn the safe way (no scripts); null for
        /// any other report - its rows would be made up.</summary>
        public static byte[] OwnDataPdf(byte[] repx)
        {
            if (repx == null || !IsXmlLayout(repx)) return null;
            XtraReport r = Load(repx);
            if (!CarriesOwnData(r)) return null;
            PrepareForPreview(r);
            using (var ms = new MemoryStream())
            {
                r.ExportToPdf(ms);
                return ms.ToArray();
            }
        }

        // DevExpress.DataAccess isn't referenced by this project (the reports load it by name), hence the type names.
        static bool IsJsonInFile(object c)
        {
            if (c == null || c.GetType().FullName != "DevExpress.DataAccess.Json.JsonDataSource") return false;
            object src = c.GetType().GetProperty("JsonSource")?.GetValue(c, null);
            return src != null && src.GetType().FullName == "DevExpress.DataAccess.Json.CustomJsonSource";
        }

        static string JsonInFile(object c)
        {
            if (!IsJsonInFile(c)) return null;
            object src = c.GetType().GetProperty("JsonSource").GetValue(c, null);
            return src.GetType().GetProperty("Json")?.GetValue(src, null) as string;
        }

        // Every data source in the report becomes the sample table: nothing reads the database while drawing. A report whose
        // own detail shows nothing - its list is a detail report band, as in the Adhoc Query's report templates, whose script
        // hands that band the rows when it prints (2-Dec-2026, the user's test: the template's picture showed its list once per
        // sample row, page after page) - prints that list once: the report itself gets one sample row, and its charts the table.
        static void UseSampleData(XtraReport r, DataTable table, List<XRControl> charts)
        {
            bool ownRows = ListsOwnRows(r);
            foreach (DetailReportBand drb in AllBands(r).OfType<DetailReportBand>())
            {
                drb.DataAdapter = null;
                drb.DataSource = table;
                drb.DataMember = string.Empty;
                drb.FilterString = string.Empty;
            }
            foreach (XRControl chart in charts)
            {
                PropertyInfo ds = chart.GetType().GetProperty("DataSource", BindingFlags.Public | BindingFlags.Instance);
                if (ds != null && ds.CanWrite && (ds.GetValue(chart, null) != null || !ownRows)) ds.SetValue(chart, table, null);
            }
            if (ownRows)
            {
                r.DataSource = table;
                return;
            }
            DataTable one = table.Clone();
            if (table.Rows.Count > 0) one.ImportRow(table.Rows[0]);
            r.DataSource = one;
        }

        // the report's own detail band prints its rows: it has items and height (an empty one, 0 high, only carries the bands under it)
        static bool ListsOwnRows(XtraReport r)
        {
            DetailBand own = r.Bands.OfType<DetailBand>().FirstOrDefault();
            return own != null && own.HeightF > 1f && own.Controls.Count > 0;
        }

        // A light grey box with "picture" in it, about the size of the box it stands in for.
        static byte[] PlaceholderPng(float w, float h)
        {
            int pw = Math.Max(24, Math.Min(800, (int)w)), ph = Math.Max(16, Math.Min(400, (int)h));
            using (var bmp = new Bitmap(pw, ph))
            using (var g = Graphics.FromImage(bmp))
            using (var ms = new MemoryStream())
            {
                g.Clear(ColorTranslator.FromHtml("#EEF1F6"));
                using (var pen = new Pen(ColorTranslator.FromHtml("#C5CCD8"), 1) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                {
                    g.DrawRectangle(pen, 0, 0, pw - 1, ph - 1);
                }
                using (var font = new Font("Segoe UI", Math.Max(7f, Math.Min(14f, ph / 4f)), GraphicsUnit.Pixel))
                using (var brush = new SolidBrush(ColorTranslator.FromHtml("#8A94A6")))
                using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    g.DrawString("picture", font, brush, new RectangleF(0, 0, pw, ph), fmt);
                }
                bmp.Save(ms, ImageFormat.Png);
                return ms.ToArray();
            }
        }

        static void AddSampleColumn(DataTable table, List<Func<int, object>> makers, string field, bool number)
        {
            if (string.IsNullOrWhiteSpace(field) || table.Columns.Contains(field)) return;
            table.Columns.Add(field, number ? typeof(double) : typeof(string));
            makers.Add(number ? (Func<int, object>)(i => 40.0 + i * 37 % 50) : (i => "Item " + (i + 1)));
        }

        // The rules a column's made-up values come from: of a pills change covering several columns, the exact values this
        // column's own title lists ("Type (ND/OT/RD/PH/TO)") - else the preview showed "OT" under Pay/Deduct (6-Nov-2026).
        static JObject PillForColumn(JObject spec, List<XRLabel> titles)
        {
            var tokens = new HashSet<string>(titles.SelectMany(t => Regex.Matches(t.Text ?? "", @"[\p{L}\p{N}]+").Cast<Match>().Select(m => m.Value)), StringComparer.Ordinal);
            List<JObject> rules = (spec["rules"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            List<JObject> exact = rules.Where(x => RuleValue(x) != null).ToList();
            List<JObject> listed = exact.Where(x => tokens.Contains(RuleValue(x))).ToList();
            if (listed.Count == 0 || listed.Count == exact.Count) return spec;
            var copy = (JObject)spec.DeepClone();
            copy["rules"] = new JArray(rules.Where(x => RuleValue(x) == null || listed.Contains(x)).Select(x => x.DeepClone()).ToArray());
            return copy;
        }

        // A pill's made-up values: its rules' own values in turn, or numbers below, at, between and above its limits - so
        // every colour shows in the picture.
        static object PillSample(JObject spec, int i)
        {
            List<JObject> rules = (spec["rules"] as JArray ?? new JArray()).OfType<JObject>().ToList();
            List<string> values = rules.Select(RuleValue).Where(v => v != null).ToList();
            List<double> limits = rules.SelectMany(x => new[] { Num(x["atLeast"]), Num(x["below"]) }).Where(v => v.HasValue).Select(v => (double)v.Value).ToList();
            if (limits.Count == 0) return values.Count > 0 ? values[i % values.Count] : null;
            // number limits: exact values that are numbers count as limits too (an exact 0 next to 1-2 and 3+)
            foreach (string v in values)
            {
                double d;
                if (double.TryParse(v.Replace(",", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out d)) limits.Add(d);
            }
            limits = limits.Distinct().OrderBy(v => v).ToList();
            double lo = limits[0], hi = limits[limits.Count - 1];
            bool whole = limits.All(v => Math.Abs(v - Math.Round(v)) < 1e-6) && Math.Abs(hi) >= 1;
            double step = whole ? 1 : Math.Max(Math.Abs(hi - lo) / 2, Math.Max(Math.Abs(hi) * 0.25, 0.01));
            double mid = whole ? Math.Round((lo + hi) / 2) : (lo + hi) / 2;
            double[] at = { lo - step, lo, mid, hi, hi + step };
            int[] order = { 0, 1, 0, 3, 0, 2, 0, 4 };
            double v0 = Math.Max(whole ? 0 : double.MinValue, at[order[i % order.Length]]);
            return whole ? Math.Round(v0).ToString("0", CultureInfo.InvariantCulture) : v0.ToString("0.00", CultureInfo.InvariantCulture);
        }

        // A total's preview value: its function over the made-up values of the column it adds up, as it prints them - so the
        // totals (and the summary boxes copying them) match the rows in the picture. Null when it isn't a column's total or
        // the column isn't numbers.
        static string SampleTotal(XRLabel l, DataTable table, Dictionary<string, string> fieldCols)
        {
            if (SummaryRunningOf(l) == "None") return null;
            string key = FieldKey(l), col;
            if (key == null || !fieldCols.TryGetValue(key, out col) || !table.Columns.Contains(col) || table.Rows.Count == 0) return null;
            var nums = new List<double>();
            foreach (DataRow row in table.Rows)
            {
                double v;
                string s = Regex.Replace(Convert.ToString(row[col], CultureInfo.InvariantCulture) ?? "", @"[,\s$%]", "");
                if (!double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v)) return null;
                nums.Add(v);
            }
            string func = SummaryFuncOf(l);
            double total = func == "Sum" ? nums.Sum() : func == "Avg" ? nums.Average() : func == "Count" ? nums.Count : func == "Max" ? nums.Max() : func == "Min" ? nums.Min() : double.NaN;
            if (double.IsNaN(total)) return null;
            string fmt = SummaryFormat(l);
            try
            {
                if (fmt.Contains("{0")) return string.Format(CultureInfo.InvariantCulture, fmt, total);
                bool whole = func == "Count" || nums.All(x => Math.Abs(x - Math.Round(x)) < 1e-9);     // counts print as 36, not 36.00
                return total.ToString(fmt.Length > 0 ? fmt : whole ? "#,##0" : "#,##0.00", CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                return total.ToString("#,##0.00", CultureInfo.InvariantCulture);
            }
        }

        // A summary's function: from its expression (sumAvg([X])), else its Summary.Func.
        static string SummaryFuncOf(XRLabel l)
        {
            ExpressionBinding e = l.ExpressionBindings.Cast<ExpressionBinding>().FirstOrDefault(x => x.PropertyName == "Text");
            Match m = e == null ? Match.Empty : Regex.Match(e.Expression ?? "", @"\bsum(Sum|Avg|Count|Max|Min)\s*\(", RegexOptions.IgnoreCase);
            if (m.Success) return char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[1].Value.Substring(1).ToLowerInvariant();
            object s = typeof(XRLabel).GetProperty("Summary")?.GetValue(l, null);
            return s == null ? "" : Convert.ToString(s.GetType().GetProperty("Func")?.GetValue(s, null));
        }

        // How a summary prints its value: its own format, else the label's, else its binding's.
        static string SummaryFormat(XRLabel l)
        {
            object s = typeof(XRLabel).GetProperty("Summary")?.GetValue(l, null);
            string f = s == null ? "" : Convert.ToString(s.GetType().GetProperty("FormatString")?.GetValue(s, null));
            if (string.IsNullOrEmpty(f)) f = TextFormat(l);
            if (string.IsNullOrEmpty(f)) f = l.DataBindings.Cast<XRBinding>().Where(b => b.PropertyName == "Text").Select(b => b.FormatString).FirstOrDefault() ?? "";
            return f ?? "";
        }

        // A public property's value by name, or null (DevExpress chart types are not referenced here).
        static object Prop(object o, string name)
        {
            try
            {
                PropertyInfo p = o?.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                  .FirstOrDefault(x => x.Name == name && x.GetIndexParameters().Length == 0);
                return p == null ? null : p.GetValue(o, null);
            }
            catch
            {
                return null;
            }
        }

        static readonly string[] Names = { "Tan Wei Ming", "Nur Aisyah Rahman", "Rajesh Kumar", "Lim Mei Ling", "Ong Jia Hui", "Muhammad Hafiz", "Chen Xiao Yu", "Siti Nurhaliza" };
        static readonly string[] Banks = { "DBS", "OCBC", "UOB", "POSB", "HSBC", "MBB" };
        static readonly string[] Depts = { "Finance", "Human Resources", "Operations", "Sales", "IT", "Procurement" };
        static readonly string[] Descs = { "Monthly salary", "Transport allowance", "Overtime pay", "Annual bonus", "Meal allowance", "Shift allowance" };
        static readonly string[] Actions = { "A", "U", "U", "D" };
        static readonly string[] Users = { "ADMIN", "HRUSER1", "PAYROLL2", "JLIM" };

        /// <summary>label name -> the right-hand side of "&lt;label&gt;.Text = ..." in the report's script (first one wins)</summary>
        static Dictionary<string, string> ScriptTexts(string script)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in (script ?? "").Replace("\r", "").Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("'") || line.StartsWith("//")) continue;
                Match m = Regex.Match(line, @"^(?:Me\.|this\.)?(\w+)\.text\s*=\s*(.+?)\s*;?\s*$", RegexOptions.IgnoreCase);
                if (m.Success && !map.ContainsKey(m.Groups[1].Value)) map[m.Groups[1].Value] = m.Groups[2].Value;
            }
            return map;
        }

        // Sample text from a script expression: literals kept, dates in the script's own format, the rest guessed from names.
        static string ScriptSample(string rhs, int i, string reportName)
        {
            var sb = new StringBuilder();
            foreach (string part0 in SplitTopLevel(rhs))
            {
                string part = part0.Trim();
                Match lit = Regex.Match(part, "^\"((?:[^\"]|\"\")*)\"$");
                if (lit.Success) { sb.Append(lit.Groups[1].Value.Replace("\"\"", "\"").Replace("\\r", "").Replace("\\n", " ")); continue; }
                string v;
                Match fmt = Regex.Match(part, "(?:ToString\\(\\s*\"|\\{0:)([^\"}]+)");
                if (fmt.Success && Regex.IsMatch(part, "Now|Date|TIME|_DT|DTE", RegexOptions.IgnoreCase))
                {
                    DateTime d = new DateTime(2026, 3, 2, 9, 14, 0).AddDays(i * 3).AddMinutes(i * 47);
                    try { v = d.ToString(fmt.Groups[1].Value, CultureInfo.InvariantCulture); } catch (FormatException) { v = d.ToString("dd/MM/yyyy"); }
                }
                else v = Sample(part, i, reportName);
                if (Regex.IsMatch(part, @"^(UCASE|UCase|ToUpper)\(|\.ToUpper\(", RegexOptions.IgnoreCase) && v != null) v = v.ToUpperInvariant();
                sb.Append(v);
            }
            string s = sb.ToString();
            return s.Length == 0 ? null : s;
        }

        static List<string> SplitTopLevel(string s)
        {
            var parts = new List<string>();
            var cur = new StringBuilder();
            bool q = false; int depth = 0;
            for (int k = 0; k < s.Length; k++)
            {
                char ch = s[k];
                if (q)
                {
                    cur.Append(ch);
                    if (ch == '\\' && k + 1 < s.Length) { cur.Append(s[++k]); continue; }
                    if (ch == '"') { if (k + 1 < s.Length && s[k + 1] == '"') { cur.Append(s[++k]); continue; } q = false; }
                    continue;
                }
                if (ch == '"') { q = true; cur.Append(ch); continue; }
                if (ch == '(') depth++;
                if (ch == ')') depth--;
                if ((ch == '&' || ch == '+') && depth == 0) { parts.Add(cur.ToString()); cur.Clear(); continue; }
                cur.Append(ch);
            }
            parts.Add(cur.ToString());
            return parts;
        }

        static string Humanize(string reportName) { return Regex.Replace(reportName ?? "REPORT", @"[_\-]+", " ").ToUpperInvariant(); }

        static string Sample(string hint, int i, string reportName)
        {
            string h = (hint ?? "").ToUpperInvariant();
            DateTime d = new DateTime(2026, 3, 2).AddDays(i * 3);
            DateTime tm = new DateTime(2026, 1, 1, 9, 14, 0).AddMinutes(i * 47);
            if (Has(h, "COMP") && Has(h, "NAME")) return "SAMPLE COMPANY PTE LTD";
            if (Has(h, "TITLE", "HEADING")) return Humanize(reportName);
            if (Has(h, "PROJ", "REF")) return "PRJ-2026-" + (101 + i).ToString("000");
            if (Has(h, "PAGE")) return "Page 1 of 3";
            if (Has(h, "TIME", "_TM", "TM_") && Has(h, "DATE", "LOG", "_DT")) return d.ToString("dd/MM/yyyy") + " " + tm.ToString("hh:mm:ss tt", CultureInfo.InvariantCulture);
            if (Has(h, "DATE", "_DT", "DT_", "DTE", "PDATE", "PERIOD", "PERD")) return d.ToString("dd/MM/yyyy");
            if (Has(h, "TIME", "PTIME")) return tm.ToString("h:mm:ss tt", CultureInfo.InvariantCulture);
            if (Has(h, "EMPE_ID", "EMPEID", "EMP_ID", "EMPID", "STAFF")) return "E" + (10231 + i * 7).ToString("000000");
            if (Has(h, "NAME", "FAM")) return Names[i % Names.Length];
            if (Has(h, "BANK")) return Has(h, "AC", "ACCT") ? (100 + i * 13).ToString("000") + "-" + (345678 + i * 1111).ToString("000000") + "-" + (i % 9) : Banks[i % Banks.Length];
            if (Has(h, "DEPT", "ORG", "UNIT", "DIV", "SECT")) return Depts[i % Depts.Length];
            if (Has(h, "CMD", "ACTN", "ACTION")) return Actions[i % Actions.Length];
            if (Has(h, "USER")) return Users[i % Users.Length];
            if (Has(h, "DESC", "REMARK", "RMK", "NOTE", "REASON")) return Descs[i % Descs.Length];
            if (Has(h, "HRS", "HOUR", "_HR ") || h.EndsWith("_HR")) return (160 + i * 3.5).ToString("0.00", CultureInfo.InvariantCulture);
            if (Has(h, "AMT", "AMOUNT", "TOTAL", "TOT", "SAL", "PAY", "CPF", "BAL", "RATE", "CONTR", "SUM", "VAL", "NET", "GROSS", "DEDU", "ALLW",
                       "FEE", "COST", "PRICE", "REFUND", "CLAIM"))
                return (1250.5 + i * 317.25).ToString("#,##0.00", CultureInfo.InvariantCulture);
            // durations and day counts are numbers too: a summary box adds them up (6-Nov-2026, RPA-TRG-DTL's DUR_IN_DAY)
            if (Has(h, "DUR", "DAYS", "_DAY")) return (0.5 + i % 4 * 0.5).ToString("0.00", CultureInfo.InvariantCulture);
            if (Has(h, "QTY", "NUM", "CNT", "COUNT", "_NO")) return (i + 1).ToString();
            if (Has(h, "GL", "CODE", "_CD", "CD_")) return "GL" + (4100 + i * 10);
            return "Sample " + (i + 1);
        }

        static bool Has(string h, params string[] keys) { return keys.Any(k => h.Contains(k)); }

        // What a made-up value goes by: the label's text and name, and its fields WITHOUT their table (6-Nov-2026: every value of
        // RPA-TMS-PERD-ALLW-LIST-SUMM came out a date - its table SV_TMS_PERD_ALLW_LIST_SUMM has "PERD" in it).
        static string Hint(XRControl c)
        {
            var sb = new StringBuilder();
            sb.Append(c.Text).Append(' ').Append(c.Name);
            foreach (XRBinding b in c.DataBindings) sb.Append(' ').Append(Regex.Replace(b.DataMember ?? "", @"^.*\.", ""));
            foreach (ExpressionBinding b in c.ExpressionBindings) sb.Append(' ').Append(Regex.Replace(b.Expression ?? "", @"\[[^\[\]]*\.([^\[\].]+)\]", "[$1]"));
            return sb.ToString();
        }

        // A label whose text is a placeholder (empty, txt/lbl name, FIELD_NAME, bound or summed) holds data; else it's a caption.
        // A label whose text the report's own script sets as it prints ("txtSubTotal.Text = String.Format(...)"): the text in
        // the layout is only a placeholder, so measuring it says nothing about what prints (a false alarm on
        // RP_PAYR_ONE_TIME_WEB_OT's totals, test plan of 2-Nov-2026, ST-3).
        static bool FilledByScript(XRControl c, string script)
        {
            // not on a comment line: RPA_DETAIL_VARIANCE's "'label36.text = ..." is switched off (5-Nov-2026)
            return script.Length > 0 && !string.IsNullOrEmpty(c.Name) &&
                   Regex.IsMatch(script, @"^(?![ \t]*('|//))[^\r\n]*\b" + Regex.Escape(c.Name) + @"\s*\.\s*Text\s*=(?!=)", RegexOptions.IgnoreCase | RegexOptions.Multiline);
        }

        static bool LooksLikeData(XRControl c)
        {
            if (c.DataBindings.Count > 0 || c.ExpressionBindings.Count > 0) return true;
            XRLabel l = c as XRLabel;
            if (l != null && SummaryRunningOf(l) != "None") return true;
            string t = (c.Text ?? "").Trim();
            if (t.Length == 0) return true;
            if (Regex.IsMatch(t, @"^(txt|lbl|xrLabel|xrTableCell)\w*$|^(label|cell)\d+$", RegexOptions.IgnoreCase)) return true;
            if (Regex.IsMatch(t, @"^\[?[A-Za-z0-9]+(_[A-Za-z0-9]+)+\]?$")) return true;
            if (c.Band is DetailBand && Regex.IsMatch(t, @"^[A-Z0-9_\.]{2,}$")) return true;
            return false;
        }

        // ------------------------------------------------------------------------------------------------ helpers

        static IEnumerable<Band> AllBands(global::DevExpress.XtraReports.UI.XtraReportBase r)
        {
            foreach (Band b in r.Bands)
            {
                yield return b;
                var drb = b as DetailReportBand;
                if (drb != null) foreach (Band x in AllBands(drb)) yield return x;
            }
        }

        // Items inside one band, without going into nested report bands (AllBands visits those).
        static IEnumerable<XRControl> BandControls(Band b) { return Descend(b); }

        static IEnumerable<XRControl> Descend(XRControl root)
        {
            if (root is global::DevExpress.XtraReports.UI.XtraReportBase) yield break;
            foreach (XRControl c in root.Controls)
            {
                if (c is Band) continue;
                yield return c;
                foreach (XRControl d in Descend(c)) yield return d;
            }
        }

        static IEnumerable<XRControl> AllNonBand(XtraReport r) { return AllBands(r).SelectMany(b => BandControls(b)); }

        static bool IsDeco(XRControl c) { return (c.Name ?? "").StartsWith("aiDeco"); }

        static RectangleF AbsBounds(XRControl c)
        {
            float x = c.LeftF, y = c.TopF;
            for (XRControl p = c.Parent; p != null && !(p is Band); p = p.Parent) { x += p.LeftF; y += p.TopF; }
            return new RectangleF(x, y, c.WidthF, c.HeightF);
        }

        static float UsableWidth(XtraReport r)
        {
            object m = r.GetType().GetProperties().First(p => p.Name == "Margins").GetValue(r, null);
            Type mt = m.GetType();
            return r.PageWidth - Convert.ToSingle(mt.GetProperty("Left").GetValue(m, null)) - Convert.ToSingle(mt.GetProperty("Right").GetValue(m, null));
        }

        static void RoundMargins(XtraReport r)
        {
            PropertyInfo mp = r.GetType().GetProperties().First(p => p.Name == "Margins");
            object m = mp.GetValue(r, null);
            Type mt = m.GetType();
            double[] v = new[] { "Left", "Right", "Top", "Bottom" }.Select(s => Math.Round(Convert.ToDouble(mt.GetProperty(s).GetValue(m, null)))).ToArray();
            ConstructorInfo ci = mt.GetConstructors().First(c => c.GetParameters().Length == 4);
            mp.SetValue(r, ci.Invoke(ci.GetParameters().Select((p, k) => Convert.ChangeType(v[k], p.ParameterType)).ToArray()), null);
        }

        static object GetFont(XRControl c) { return typeof(XRControl).GetProperty("Font").GetValue(c, null); }

        static float FontSize(XRControl c)
        {
            object f = GetFont(c);
            return f == null ? 0 : Convert.ToSingle(f.GetType().GetProperty("Size").GetValue(f, null));
        }

        static string FontFamily(XRControl c)
        {
            object f = GetFont(c);
            return f == null ? "" : Convert.ToString(f.GetType().GetProperty("Name").GetValue(f, null));
        }

        static string FontText(XRControl c)
        {
            object f = GetFont(c);
            if (f == null) return "";
            Type ft = f.GetType();
            return ft.GetProperty("Name").GetValue(f, null) + " " + Convert.ToSingle(ft.GetProperty("Size").GetValue(f, null)).ToString("0.##", CultureInfo.InvariantCulture) + "pt " + ft.GetProperty("Style").GetValue(f, null);
        }

        // The font type differs by DevExpress version (DXFont in 22.2), hence reflection. family/size/bold/italic: null = keep.
        static bool SetFont(XRControl c, string family, float? size, bool? bold, bool? italic)
        {
            PropertyInfo fp = typeof(XRControl).GetProperty("Font");
            object f = fp.GetValue(c, null);
            if (f == null) return false;
            Type ft = f.GetType();
            string fam = family ?? Convert.ToString(ft.GetProperty("Name").GetValue(f, null));
            float sz = size ?? Convert.ToSingle(ft.GetProperty("Size").GetValue(f, null));
            object style = ft.GetProperty("Style").GetValue(f, null);
            int st = Convert.ToInt32(style);
            if (bold.HasValue) st = bold.Value ? (st | 1) : (st & ~1);
            if (italic.HasValue) st = italic.Value ? (st | 2) : (st & ~2);
            style = Enum.ToObject(style.GetType(), st);
            object nf = null;
            PropertyInfo up = ft.GetProperty("Unit");
            if (up != null) { try { nf = Activator.CreateInstance(ft, fam, sz, style, up.GetValue(f, null)); } catch { nf = null; } }
            if (nf == null) nf = Activator.CreateInstance(ft, fam, sz, style);
            fp.SetValue(c, nf, null);
            return true;
        }

        // The picture's own bytes go into the layout (no file left behind).
        static void SetImage(XRPictureBox pb, byte[] bytes)
        {
            string path = Path.Combine(Path.GetTempPath(), "aipal-report-design", Guid.NewGuid().ToString("N") + ".img");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllBytes(path, bytes);
            try
            {
                PropertyInfo ip = typeof(XRPictureBox).GetProperty("ImageSource");
                Type it = ip.PropertyType;
                MethodInfo fromFile = it.GetMethod("FromFile", BindingFlags.Public | BindingFlags.Static, null, new[] { typeof(string) }, null);
                object src = fromFile != null ? fromFile.Invoke(null, new object[] { path }) : Activator.CreateInstance(it, Image.FromFile(path));
                ip.SetValue(pb, src, null);
            }
            finally
            {
                try { File.Delete(path); } catch { }
            }
        }

        static XRLine NewLine(string name, Color color, int width)
        {
            var line = new XRLine { Name = name, ForeColor = color };
            PropertyInfo lw = typeof(XRLine).GetProperty("LineWidth");
            lw.SetValue(line, Convert.ChangeType(width, lw.PropertyType), null);
            return line;
        }

        static string SummaryRunningOf(XRLabel l)
        {
            PropertyInfo sp = typeof(XRLabel).GetProperty("Summary");
            object s = sp == null ? null : sp.GetValue(l, null);
            if (s == null) return "None";
            return Convert.ToString(s.GetType().GetProperty("Running").GetValue(s, null));
        }

        static void ClearSummary(XRLabel l)
        {
            PropertyInfo sp = typeof(XRLabel).GetProperty("Summary");
            if (sp != null && sp.CanWrite) sp.SetValue(l, Activator.CreateInstance(sp.PropertyType), null);
        }

        static string TextFormat(XRLabel l)
        {
            PropertyInfo p = typeof(XRLabel).GetProperty("TextFormatString");
            return p == null ? "" : Convert.ToString(p.GetValue(l, null));
        }

        static string Scripts(XRControl c)
        {
            object sc = c.Scripts;
            if (sc == null) return "";
            return string.Join(";", sc.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.PropertyType == typeof(string) && p.CanRead && p.GetIndexParameters().Length == 0)
                .Select(p => new { p.Name, V = p.GetValue(sc, null) as string })
                .Where(x => !string.IsNullOrEmpty(x.V))
                .OrderBy(x => x.Name, StringComparer.Ordinal)
                .Select(x => x.Name + "=" + x.V));
        }

        // An empty label nothing fills - no binding, expression or summary, no script of its own, never named in the report's
        // script outside comment lines: it prints nothing and only draws its box. RPA_DETAIL_VARIANCE's label36 frames the
        // Description cell (its "label36.text = ..." line is commented out); the made-up "Sample 1" the preview gave it printed
        // on top of the amounts, and the restyle moved it about to make room (5-Nov-2026).
        static bool PrintsNothing(XRLabel l, string liveScript)
        {
            if ((l.Text ?? "").Trim().Length > 0 || l.DataBindings.Count > 0 || l.ExpressionBindings.Count > 0 || SummaryRunningOf(l) != "None") return false;
            object sc = l.Scripts;
            if (sc != null && sc.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                                 .Any(p => p.PropertyType == typeof(string) && p.GetIndexParameters().Length == 0 && !string.IsNullOrEmpty((string)p.GetValue(sc, null))))
                return false;
            return !string.IsNullOrEmpty(l.Name) && !Regex.IsMatch(liveScript, @"\b" + Regex.Escape(l.Name) + @"\b", RegexOptions.IgnoreCase);
        }

        // The report's script without its comment lines.
        static string LiveScript(string script)
        {
            return string.Join("\n", (script ?? "").Replace("\r", "").Split('\n').Where(line => !line.TrimStart().StartsWith("'") && !line.TrimStart().StartsWith("//")));
        }

        static void ClearScripts(XRControl c)
        {
            object sc = c.Scripts;
            if (sc == null) return;
            foreach (PropertyInfo p in sc.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (p.PropertyType == typeof(string) && p.CanWrite && p.GetIndexParameters().Length == 0) p.SetValue(sc, null, null);
            }
        }

        static bool IsNone(Color c) { return c.IsEmpty || c.A == 0; }
        static bool IsWhite(Color c) { return !c.IsEmpty && c.A > 0 && c.R > 245 && c.G > 245 && c.B > 245; }
        static string Hex(Color c) { return c.IsEmpty ? "" : c.A == 0 ? "transparent" : "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
        static string Short(string s, int max) { s = Norm(s); return s.Length > max ? s.Substring(0, max) + "…" : s; }
        static string Norm(string s) { return (s ?? "").Replace("\r", "").Replace("\n", "\\n"); }

        static string Hash(string s)
        {
            using (var sha = SHA256.Create())
            {
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s ?? ""))).Replace("-", "").Substring(0, 12);
            }
        }
    }

    /// <summary>
    /// One picture + one strict JSON schema -> one JSON answer, over the Azure OpenAI Responses API (the same call shape
    /// InspectVisionClient proved, with room for a longer answer: a big report's change list plus the model's reasoning).
    /// </summary>
    public static class ReportDesignAI
    {
        private const string ApiVersion = "2025-04-01-preview";
        private const int MaxOutputTokens = 16000;
        private static readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromMinutes(4) };

        public sealed class Answer
        {
            public JObject Result;
            public int InputTokens;
            public int OutputTokens;
            public long ElapsedMs;
        }

        /// <summary>secondJpeg: a design template to copy, shown after the report's own page; thirdJpeg: the user's screenshot of
        /// a problem, shown last (null = none).</summary>
        public static async Task<Answer> AskAsync(string endpoint, string apiKey, string deploymentName,
                                                  string instructions, string userText, byte[] jpeg, JObject schema, byte[] secondJpeg = null,
                                                  byte[] thirdJpeg = null)
        {
            if (string.IsNullOrWhiteSpace(endpoint) || string.IsNullOrWhiteSpace(apiKey) || string.IsNullOrWhiteSpace(deploymentName))
            {
                throw new Exception("the agent has no model credentials");
            }
            var content = new JArray { new JObject { ["type"] = "input_text", ["text"] = userText ?? "" } };
            if (jpeg != null && jpeg.Length > 0)
            {
                content.Add(new JObject { ["type"] = "input_image", ["image_url"] = "data:image/jpeg;base64," + Convert.ToBase64String(jpeg), ["detail"] = "high" });
            }
            if (secondJpeg != null && secondJpeg.Length > 0)
            {
                content.Add(new JObject { ["type"] = "input_image", ["image_url"] = "data:image/jpeg;base64," + Convert.ToBase64String(secondJpeg), ["detail"] = "high" });
            }
            if (thirdJpeg != null && thirdJpeg.Length > 0)
            {
                content.Add(new JObject { ["type"] = "input_image", ["image_url"] = "data:image/jpeg;base64," + Convert.ToBase64String(thirdJpeg), ["detail"] = "high" });
            }
            var body = new JObject
            {
                ["model"] = deploymentName,
                ["instructions"] = instructions ?? "",
                ["input"] = new JArray { new JObject { ["role"] = "user", ["content"] = content } },
                ["text"] = new JObject { ["format"] = new JObject { ["type"] = "json_schema", ["name"] = "report_design", ["strict"] = true, ["schema"] = schema } },
                ["max_output_tokens"] = MaxOutputTokens
            };
            string url = endpoint.TrimEnd('/') + "/openai/responses?api-version=" + ApiVersion;
            string payload = body.ToString(Formatting.None);
            var sw = Stopwatch.StartNew();
            string lastError = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                HttpResponseMessage response;
                string responseBody;
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        request.Headers.Add("api-key", apiKey);
                        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                        response = await _http.SendAsync(request);
                    }
                    responseBody = await response.Content.ReadAsStringAsync();
                }
                catch (Exception ex)
                {
                    // "An error occurred while sending the request" says nothing: the reason is the innermost one.
                    Exception inner = ex;
                    while (inner.InnerException != null) inner = inner.InnerException;
                    lastError = inner.Message;
                    if (attempt == 3) break;
                    await Task.Delay(1500 * attempt);
                    continue;
                }
                int status = (int)response.StatusCode;
                if ((status == 429 || status >= 500) && attempt < 3)
                {
                    lastError = "HTTP " + status;
                    await Task.Delay(3000 * attempt);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                {
                    throw new Exception("the model returned HTTP " + status + ": " + (responseBody.Length > 400 ? responseBody.Substring(0, 400) : responseBody));
                }
                JObject json = JObject.Parse(responseBody);
                string text = OutputText(json);
                if (string.IsNullOrWhiteSpace(text))
                {
                    throw new Exception("the model returned no answer" + (json["incomplete_details"] != null ? " (" + json["incomplete_details"] + ")" : ""));
                }
                return new Answer
                {
                    Result = JObject.Parse(text),
                    InputTokens = json["usage"]?["input_tokens"]?.ToObject<int>() ?? 0,
                    OutputTokens = json["usage"]?["output_tokens"]?.ToObject<int>() ?? 0,
                    ElapsedMs = sw.ElapsedMilliseconds
                };
            }
            throw new Exception("the model could not be reached (" + (lastError ?? "unknown") + ")");
        }

        static string OutputText(JObject json)
        {
            if (json["output_text"] != null) return json["output_text"].ToString();
            foreach (JToken item in json["output"] as JArray ?? new JArray())
            {
                if ((string)item["type"] != "message") continue;
                foreach (JToken part in item["content"] as JArray ?? new JArray())
                {
                    if ((string)part["type"] == "output_text") return (string)part["text"];
                }
            }
            return null;
        }
    }

    /// <summary>
    /// The plan of a report made from data, inside its downloaded .repx (23-Nov-2026, the user's pick): an upload of the file
    /// then works like "Change it in AI Pal" - its other looks are drawn again from its own rows by the program, and its charts
    /// work as in the lightbulb's popup. An XML comment right after the file's first line (the XML declaration):
    /// &lt;!--AIPAL_RECIPE:base64 JSON--&gt;, the JSON { v: 1, made: DataReportBuilder.Kept (plan, by, when, cut), look, h: the
    /// short hash of the file without the comment }. Read back only when the rest of the file is byte for byte what was
    /// downloaded: a file saved again in the report designer loses the comment, one edited by hand fails the hash - both are
    /// uploads like any other. XML readers skip comments (IsXmlLayout, DevExpress and the site's printers).
    /// </summary>
    public static class ReportRecipe
    {
        const string Head = "<!--AIPAL_RECIPE:", Tail = "-->";
        const int Window = 512;                   // the comment sits within the file's first bytes, or it isn't ours

        /// <summary>The file with its plan inside (an older recipe in it replaced); the file itself when there is no plan.</summary>
        public static byte[] Embed(byte[] repx, JObject made, string look)
        {
            if (repx == null || repx.Length == 0 || made == null) return repx;
            JObject had;
            byte[] plain = Without(repx, out had);
            var j = new JObject { ["v"] = 1, ["made"] = made, ["look"] = look ?? "", ["h"] = Hash(plain) };
            byte[] comment = Encoding.ASCII.GetBytes(Head + Convert.ToBase64String(Encoding.UTF8.GetBytes(j.ToString(Formatting.None))) + Tail);
            int at = AfterDeclaration(plain);
            var result = new byte[plain.Length + comment.Length];
            Buffer.BlockCopy(plain, 0, result, 0, at);
            Buffer.BlockCopy(comment, 0, result, at, comment.Length);
            Buffer.BlockCopy(plain, at, result, at + comment.Length, plain.Length - at);
            return result;
        }

        /// <summary>The plan inside an uploaded file, when the file is otherwise exactly as it was downloaded.</summary>
        public static bool TryRead(byte[] repx, out JObject made, out string look)
        {
            made = null;
            look = null;
            JObject j;
            byte[] plain = Without(repx, out j);
            if (j == null || j["v"]?.Type != JTokenType.Integer || (int)j["v"] != 1) return false;
            if (!string.Equals((string)j["h"], Hash(plain), StringComparison.Ordinal)) return false;
            made = j["made"] as JObject;
            look = ((string)j["look"] ?? "").Trim();
            if (look.Length == 0) look = null;
            return made != null && made["plan"] is JObject;
        }

        // the file without its recipe (as it was before the recipe went in), and the recipe's JSON (null: none, or unreadable)
        static byte[] Without(byte[] repx, out JObject recipe)
        {
            recipe = null;
            if (repx == null) return repx;
            byte[] head = Encoding.ASCII.GetBytes(Head), tail = Encoding.ASCII.GetBytes(Tail);
            int start = IndexOf(repx, head, 0, Window);
            if (start < 0) return repx;
            int end = IndexOf(repx, tail, start + head.Length, repx.Length);
            if (end < 0) return repx;
            try
            {
                string b64 = Encoding.ASCII.GetString(repx, start + head.Length, end - start - head.Length);
                recipe = JObject.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(b64)));
            }
            catch (Exception)
            {
                recipe = null;
                return repx;
            }
            var plain = new byte[repx.Length - (end + tail.Length - start)];
            Buffer.BlockCopy(repx, 0, plain, 0, start);
            Buffer.BlockCopy(repx, end + tail.Length, plain, start, repx.Length - end - tail.Length);
            return plain;
        }

        // just after the XML declaration (<?xml ... ?>), else after the byte-order mark, else at the start
        static int AfterDeclaration(byte[] b)
        {
            int bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF ? 3 : 0;
            if (b.Length > bom + 5 && b[bom] == (byte)'<' && b[bom + 1] == (byte)'?')
            {
                int close = IndexOf(b, Encoding.ASCII.GetBytes("?>"), bom, Window);
                if (close > 0) return close + 2;
            }
            return bom;
        }

        static string Hash(byte[] b)
        {
            return MecWise.Blazor.Api.Services.AzureSearchPlugins.ReportDesignPlugin.ShortHash(b);
        }

        // where needle starts in hay at or after from, starting no later than before; -1 when it isn't there
        static int IndexOf(byte[] hay, byte[] needle, int from, int before)
        {
            int last = Math.Min(before, hay.Length - needle.Length);
            for (int i = Math.Max(0, from); i <= last; i++)
            {
                int k = 0;
                while (k < needle.Length && hay[i + k] == needle[k]) k++;
                if (k == needle.Length) return i;
            }
            return -1;
        }
    }
}
