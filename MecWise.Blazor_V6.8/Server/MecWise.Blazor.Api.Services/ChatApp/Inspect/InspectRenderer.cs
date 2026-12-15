using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>
    /// The HTML panel shown under the agent's reply: annotated image, findings table, JSON.
    /// </summary>
    /// <remarks>
    /// Rules that shaped this:
    /// - The chat renders replies as raw HTML (MarkupString), so this is plain inline-styled HTML.
    /// - No &lt;pre&gt; or &lt;code&gt; anywhere: when "Show Query" is off the service strips every
    ///   such block from the reply, and the JSON would vanish with it. A white-space:pre-wrap div
    ///   reads the same and survives.
    /// - The image is an inline data URI. The history builder replaces inline images with a short
    ///   placeholder before the model sees past turns, so this never costs tokens later.
    /// - The admin's "Show result as" picks what comes first; "Also offer" adds the others below.
    /// </remarks>
    public static class InspectRenderer
    {

        /// <param name="thumbs">
        /// Base64 JPEGs, one per finding IN ORDER, for the table's crop column; null entries and a
        /// null list are both fine - the column is simply left out. See InspectImaging.CropThumbnail.
        /// </param>
        /// <param name="verifyLine">The double-check's one-line summary (see InspectVerifier), shown under the heading; null when it did not run.</param>
        public static string Render(InspectTask task, string imageName, JObject result, string annotatedJpegBase64,
                                    int inputTokens, int outputTokens, long elapsedMs, string consensusNote = null,
                                    IList<InspectBox> boxes = null, string cleanJpegBase64 = null,
                                    IList<string> thumbs = null, string verifyLine = null)
        {
            var findings = result?["findings"] as JArray ?? new JArray();
            string summary = result?["summary"]?.ToString() ?? string.Empty;

            // Exactly what the admin ticked, in one fixed order: picture, table, JSON, file. Nothing is
            // added on top - ticking only JSON gives only JSON. (Settled 7-Sep-2026: replaces the earlier
            // "first presenter + extras" reading; the "always append table+json" rule went on 4-Sep.)
            var order = new List<string>();
            foreach (string p in new[] { "image", "table", "json", "file" })
            {
                if (task.Presenters.Contains(p)) order.Add(p);
            }

            // Box positions travel with the panel as data attributes (0-1000 scale) so the chat page's
            // script (chat.js) can light a box up from its table row, and open the full-size viewer on
            // it, without any inline script — the site's CSP forbids that.
            string boxesJson = BoxesAttribute(boxes);

            var sb = new StringBuilder();
            sb.Append("<div class=\"aipal-inspect\" data-aipal-boxes=\"").Append(Enc(boxesJson)).Append("\" style=\"margin-top:12px;padding-top:10px;border-top:1px solid rgba(0,0,0,.15);\">");
            sb.Append("<div style=\"font-size:11px;font-weight:600;color:#555;margin:0 0 6px 0;\">Inspection: ")
              .Append(Enc(task.Name)).Append(" &middot; ").Append(Enc(imageName ?? "image"))
              .Append(" &middot; ").Append(findings.Count).Append(findings.Count == 1 ? " finding" : " findings")
              .Append("</div>");
            // The double-check's summary sits under the findings table it sums up, outside the
            // collapsible part so it stays in view; with no table ticked, under this heading.
            bool verifyUnderTable = order.Contains("table");
            if (!string.IsNullOrWhiteSpace(verifyLine) && !verifyUnderTable) AppendVerifyLine(sb, verifyLine);

            bool first = true;
            foreach (string presenter in order)
            {
                bool primary = first;
                first = false;
                switch (presenter)
                {
                    case "image":
                        if (!string.IsNullOrEmpty(annotatedJpegBase64))
                        {
                            // Plain image, not clickable. An inline onclick viewer was tried on 4-Sep-2026 and is
                            // blocked by the site's Content-Security-Policy (script-src has no 'unsafe-inline' /
                            // 'unsafe-hashes'), which is right and stays. Full-size viewing belongs in the chat
                            // page (wire ".aipal-inspect img" to the same viewer uploads use) — a client change.
                            sb.Append("<div style=\"margin:6px 0;\"><img class=\"aipal-inspect-image\" tabindex=\"0\" src=\"data:image/jpeg;base64,").Append(annotatedJpegBase64)
                              .Append("\" alt=\"").Append(Enc(imageName ?? "inspected image"))
                              .Append("\" style=\"max-width:100%;height:auto;border-radius:6px;border:1px solid rgba(0,0,0,.15);display:block;\" />");
                            if (!string.IsNullOrEmpty(cleanJpegBase64))
                            {
                                // The clean copy for the page's viewer; never shown on its own.
                                sb.Append("<img class=\"aipal-inspect-clean\" alt=\"\" hidden style=\"display:none;\" src=\"data:image/jpeg;base64,").Append(cleanJpegBase64).Append("\" />");
                            }
                            sb.Append("</div>");
                        }
                        break;
                    case "table":
                        AppendTable(sb, task, findings, primary, thumbs);
                        if (!string.IsNullOrWhiteSpace(verifyLine)) AppendVerifyLine(sb, verifyLine);
                        break;
                    case "json":
                        AppendJson(sb, result, primary);
                        break;
                    case "file":
                        // Not wired yet: the export engine exists (SQLDocumentGenerationService) but the
                        // chat has no download path for agent replies. Say so rather than fail silently.
                        sb.Append("<div style=\"font-size:11px;color:#777;margin:4px 0;\">File export is not available in this version.</div>");
                        break;
                }
            }

            sb.Append("<div style=\"font-size:10px;color:#999;margin-top:6px;\">")
              .Append("Positions are approximate. ")
              .Append(string.IsNullOrWhiteSpace(consensusNote) ? "" : Enc(consensusNote) + " ")
              .Append(elapsedMs > 0 ? (elapsedMs / 1000.0).ToString("0.0") + "s &middot; " : "")
              .Append(inputTokens + outputTokens > 0 ? (inputTokens + outputTokens) + " tokens" : "")
              .Append("</div>");
            sb.Append("</div>");
            return sb.ToString();
        }

        private static void AppendTable(StringBuilder sb, InspectTask task, JArray findings, bool open, IList<string> thumbs = null)
        {
            var columns = task.FieldNames;
            string positionField = task.PositionFieldName;

            sb.Append("<details").Append(open ? " open" : "").Append(" style=\"margin:6px 0;\">")
              .Append("<summary style=\"cursor:pointer;font-size:12px;font-weight:600;\">Findings table</summary>");
            if (findings.Count == 0)
            {
                sb.Append("<div style=\"font-size:12px;color:#666;margin:4px 0;\">No findings.</div></details>");
                return;
            }

            bool showCrop = thumbs != null && thumbs.Any(t => !string.IsNullOrEmpty(t));

            sb.Append("<div style=\"overflow-x:auto;\"><table style=\"border-collapse:collapse;font-size:12px;margin:4px 0;\">");
            sb.Append("<tr>").Append(Th("#"));
            if (showCrop) sb.Append(Th("crop"));
            foreach (string c in columns) sb.Append(Th(c == positionField ? "position" : c));
            bool showAgreed = findings.OfType<JObject>().Any(f => f[InspectConsensus.AgreedField] != null);
            bool showCheck = findings.OfType<JObject>().Any(f => (f[InspectVerifier.Field] as JObject)?["outcome"]?.ToString() != null
                                                                && (string)f[InspectVerifier.Field]["outcome"] != InspectVerifier.NotChecked);
            sb.Append(Th("confidence"));
            if (showAgreed) sb.Append(Th("agreed"));
            if (showCheck)
            {
                foreach (string k in InspectVerifier.CheckerKeys) sb.Append(Th(InspectVerifier.NameOf(k)));
                sb.Append(Th(InspectVerifier.NameOf("hermes")));
            }
            sb.Append("</tr>");

            int i = 0;
            foreach (var f in findings.OfType<JObject>())
            {
                i++;
                string box = BoxCsv(f, positionField);
                var check = showCheck ? f[InspectVerifier.Field] as JObject : null;
                // Every row that goes to a person is highlighted - a split between the checkers, a
                // disputed name, or Hermes's doubt - so the eye finds them first. On the row, not the
                // cells, so chat.js's hover colour still shows.
                string split = check != null && (check["outcome"]?.ToString() == InspectVerifier.NeedsReview || Split(check))
                    ? " style=\"background:rgba(245,158,11,.12);\"" : "";
                sb.Append(box == null ? "<tr" + split + ">" : "<tr class=\"aipal-inspect-row\" data-aipal-n=\"" + i + "\" data-aipal-box=\"" + box + "\" tabindex=\"0\" role=\"button\"" + split + ">")
                  .Append(Td(i.ToString()));
                if (showCrop)
                {
                    string t = i - 1 < thumbs.Count ? thumbs[i - 1] : null;
                    sb.Append("<td style=\"border:1px solid rgba(0,0,0,.12);padding:3px;\">");
                    if (!string.IsNullOrEmpty(t))
                    {
                        // Sized in CSS rather than cropped small, so the picture stays sharp on a
                        // high-DPI screen and in the zoomed viewer.
                        sb.Append("<img src=\"data:image/jpeg;base64,").Append(t)
                          .Append("\" alt=\"finding ").Append(i)
                          .Append("\" style=\"width:48px;height:48px;object-fit:cover;border-radius:3px;display:block;\">");
                    }
                    sb.Append("</td>");
                }
                foreach (string c in columns)
                {
                    sb.Append(Td(Cell(f[c])));
                }
                sb.Append(Td(Confidence(f[InspectTask.ConfidenceField])));
                if (showAgreed) sb.Append(Td(Cell(f[InspectConsensus.AgreedField])));
                if (showCheck) AppendCheckCells(sb, f[InspectVerifier.Field] as JObject);
                sb.Append("</tr>");
            }
            sb.Append("</table></div></details>");
        }

        private const string CellStyle = "padding:4px 8px;border-bottom:1px solid rgba(0,0,0,.08);vertical-align:top;min-width:90px;";
        private const string SmallStyle = "font-size:10px;color:#777;line-height:1.3;margin-top:2px;";
        private const int NoteChars = 90;

        private static void AppendVerifyLine(StringBuilder sb, string verifyLine)
        {
            sb.Append("<div style=\"font-size:12px;color:#333;margin:4px 0 6px 0;\">").Append(Enc(verifyLine)).Append("</div>");
        }

        /// <summary>The line under a reply once the spots went to the Inspection Review screen (its own class: chat.js only wires up ".aipal-inspect" panels).</summary>
        public static string ReviewLine(string runNo, int cards)
        {
            return "<div class=\"aipal-inspect-review\" style=\"margin-top:10px;padding-top:8px;border-top:1px solid rgba(0,0,0,.15);font-size:12px;color:#333;\">" +
                   "Sent to Inspection Review as <b>" + Enc(runNo) + "</b> &middot; " + cards + (cards == 1 ? " spot" : " spots") + " for a person to check.</div>";
        }

        /// <summary>One cell per checker (✔ disease seen / ✘ healthy or not plant / ? unclear / – no answer), then Hermes's decision.</summary>
        private static void AppendCheckCells(StringBuilder sb, JObject check)
        {
            string outcome = check?["outcome"]?.ToString();
            if (check == null || outcome == InspectVerifier.NotChecked)
            {
                sb.Append("<td colspan=\"").Append(InspectVerifier.CheckerKeys.Length + 1).Append("\" style=\"").Append(CellStyle).Append("color:#999;\">not checked</td>");
                return;
            }

            foreach (string k in InspectVerifier.CheckerKeys)
            {
                var a = check[k] as JObject;
                string verdict = a?["verdict"]?.ToString() ?? "";
                if (verdict == InspectVerifier.NotNeeded)
                {
                    // The tie-breaker on a finding the first two settled.
                    sb.Append("<td style=\"").Append(CellStyle).Append("color:#999;\">not needed</td>");
                    continue;
                }
                string mark, color, text;
                switch (verdict)
                {
                    case "diseased":
                        mark = "✔"; color = "#15803d";
                        text = Join(a["issue"]?.ToString(), a["severity"]?.ToString() == "none" ? null : a["severity"]?.ToString());
                        if (text.Length == 0) text = "diseased";
                        break;
                    case "healthy": mark = "✘"; color = "#b91c1c"; text = "healthy"; break;
                    case "not_plant": mark = "✘"; color = "#b91c1c"; text = "not plant"; break;
                    case "unclear": mark = "?"; color = "#b45309"; text = "unclear"; break;
                    case "unavailable": mark = "–"; color = "#999"; text = "unavailable"; break;
                    default: mark = "–"; color = "#999"; text = "no answer"; break;
                }
                // The note in small print under the verdict; the full text on hover only when it had
                // to be shortened, so a short note is not stored twice in the reply.
                // A column that is unavailable on every row gives its reason once, in the summary line.
                string note = (a?["note"]?.ToString() ?? "").Trim();
                bool showNote = note.Length > 0 && verdict != "unavailable";
                sb.Append("<td style=\"").Append(CellStyle).Append("\"")
                  .Append(showNote && note.Length > NoteChars ? " title=\"" + Enc(note) + "\"" : "").Append('>')
                  .Append("<span style=\"color:").Append(color).Append(";font-weight:600;\">").Append(Enc(mark)).Append("</span> ").Append(Enc(text));
                if (showNote)
                {
                    sb.Append("<div style=\"").Append(SmallStyle).Append("\">").Append(Enc(Short(note, NoteChars))).Append("</div>");
                }
                sb.Append("</td>");
            }

            var h = check["hermes"] as JObject;
            string label, chip;
            switch (outcome)
            {
                case InspectVerifier.Accepted: label = "accepted (YOLO sure)"; chip = "#0f766e"; break;
                case InspectVerifier.Confirmed: label = "confirmed"; chip = "#15803d"; break;
                case InspectVerifier.FalseAlarm: label = "likely false alarm"; chip = "#6b7280"; break;
                default: label = "to a person"; chip = "#b45309"; break;
            }
            string reason = (h?["reason"]?.ToString() ?? "").Trim();
            sb.Append("<td style=\"").Append(CellStyle).Append("\"")
              .Append(reason.Length > NoteChars ? " title=\"" + Enc(reason) + "\"" : "").Append('>')
              .Append("<span style=\"color:").Append(chip).Append(";font-weight:600;\">").Append(Enc(label)).Append("</span>");
            if (outcome == InspectVerifier.Confirmed)
            {
                string what = Join(h?["issue"]?.ToString(), h?["severity"]?.ToString() == "none" ? null : h?["severity"]?.ToString());
                if (what.Length > 0) sb.Append("<div style=\"font-size:11px;\">").Append(Enc(what)).Append("</div>");
            }
            if (reason.Length > 0)
            {
                sb.Append("<div style=\"").Append(SmallStyle).Append("\">").Append(Enc(Short(reason, NoteChars))).Append("</div>");
            }
            sb.Append("</td>");
        }

        /// <summary>True when the checkers that answered did not all see the same thing (disease vs no disease).</summary>
        private static bool Split(JObject check)
        {
            bool sick = false, well = false;
            foreach (string k in InspectVerifier.CheckerKeys)
            {
                string v = (check[k] as JObject)?["verdict"]?.ToString();
                if (v == "diseased") sick = true;
                else if (v == "healthy" || v == "not_plant") well = true;
            }
            return sick && well;
        }

        private static string Join(string a, string b)
        {
            return string.Join(" · ", new[] { a, b }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }

        private static string Short(string s, int max)
        {
            s = (s ?? "").Trim();
            return s.Length <= max ? s : s.Substring(0, max) + "…";
        }

        private static void AppendJson(StringBuilder sb, JObject result, bool open)
        {
            sb.Append("<details").Append(open ? " open" : "").Append(" style=\"margin:6px 0;\">")
              .Append("<summary style=\"cursor:pointer;font-size:12px;font-weight:600;\">JSON</summary>")
              .Append("<div style=\"white-space:pre-wrap;font-family:Consolas,monospace;font-size:11px;background:rgba(0,0,0,.04);padding:8px;border-radius:4px;margin:4px 0;\">")
              .Append(Enc(result?.ToString(Formatting.Indented) ?? "{}"))
              .Append("</div></details>");
        }

        /// <summary>"x1,y1,x2,y2" on the 0-1000 scale, or null when the finding has no usable box.</summary>
        private static string BoxCsv(JObject f, string positionField)
        {
            if (positionField == null) return null;
            var arr = f[positionField] as JArray;
            if (arr == null || arr.Count != 4) return null;
            var parts = new List<string>();
            foreach (var t in arr)
            {
                double d;
                if (!double.TryParse(t.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out d)) return null;
                parts.Add(((int)Math.Round(d)).ToString());
            }
            return string.Join(",", parts);
        }

        /// <summary>JSON list of {n, box:[x1,y1,x2,y2], label, color, dashed} for every drawn box, n = its table row number; what chat.js needs to draw the same boxes itself.</summary>
        private static string BoxesAttribute(IList<InspectBox> boxes)
        {
            var list = new JArray();
            if (boxes == null) return "[]";
            foreach (var b in boxes)
            {
                list.Add(new JObject
                {
                    ["n"] = b.Number,
                    ["box"] = new JArray((int)Math.Round(b.X1), (int)Math.Round(b.Y1), (int)Math.Round(b.X2), (int)Math.Round(b.Y2)),
                    ["label"] = b.Label ?? string.Empty,
                    ["color"] = "#" + b.Color.Red.ToString("x2") + b.Color.Green.ToString("x2") + b.Color.Blue.ToString("x2"),
                    ["dashed"] = b.Dashed
                });
            }
            return list.ToString(Formatting.None);
        }

        private static string Cell(JToken value)
        {
            if (value == null || value.Type == JTokenType.Null) return "";
            if (value is JArray a)
            {
                return string.Join(", ", a.Select(x => x.Type == JTokenType.Float ? ((double)x).ToString("0") : x.ToString()));
            }
            if (value.Type == JTokenType.Boolean) return (bool)value ? "yes" : "no";
            if (value.Type == JTokenType.Float) return ((double)value).ToString("0.##");
            return value.ToString();
        }

        private static string Confidence(JToken value)
        {
            if (value == null) return "";
            double d;
            if (!double.TryParse(value.ToString(), out d)) return value.ToString();
            if (d <= 1.0) d *= 100;
            return d.ToString("0") + "%";
        }

        private static string Th(string s)
        {
            return "<th style=\"text-align:left;padding:4px 8px;border-bottom:1px solid rgba(0,0,0,.2);font-size:11px;text-transform:uppercase;letter-spacing:.04em;color:#666;\">" + Enc(s) + "</th>";
        }

        private static string Td(string s)
        {
            return "<td style=\"padding:4px 8px;border-bottom:1px solid rgba(0,0,0,.08);vertical-align:top;\">" + Enc(s) + "</td>";
        }

        private static string Enc(string s)
        {
            return WebUtility.HtmlEncode(s ?? string.Empty);
        }
    }
}
