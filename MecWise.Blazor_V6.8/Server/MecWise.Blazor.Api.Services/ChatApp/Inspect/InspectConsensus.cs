using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>
    /// Turns several answers for the SAME photo into one steady list: a finding is kept only when
    /// enough runs reported it (same label, same rough place), and its box is the median of the
    /// boxes those runs gave.
    /// </summary>
    /// <remarks>
    /// Why (settled with Betsy 7-Sep-2026, frames 0040 and 0051): the vision model is random per
    /// call. On the same drone frame three runs gave 2, 3 and 5 findings, and on a healthy field
    /// every run invented a different low-confidence "mild sign". Nothing in the request can switch
    /// that off (no seed, no temperature on this model), so the plugin asks N times in parallel and
    /// shows the majority. Boxes were already landing on the right plant, so they only get averaged.
    ///
    /// Matching is deliberately loose: the label key is the first short text/choice value of the
    /// finding (lower-cased), and two boxes match when they overlap by IoU &gt;= 0.3 or one centre
    /// lies inside the other. Findings without a box match on the label alone.
    ///
    /// 10-Sep-2026: a post-vote tidy-up (same-spot fold + found/possible tier) was built, deployed
    /// and then reverted at Betsy's request the same day; the vote alone is the product.
    /// </remarks>
    public static class InspectConsensus
    {
        public const string AgreedField = "agreed";

        private const double IouThreshold = 0.3;

        public class Merged
        {
            public JObject Result;
            public int RunsUsed;
            public int Needed;
            public int Dropped;
        }

        /// <summary>
        /// Merge the successful runs. With one run the result is passed through untouched (agreed 1/1).
        /// </summary>
        public static Merged Merge(InspectTask task, IList<JObject> runs)
        {
            var usable = (runs ?? new List<JObject>()).Where(r => r != null).ToList();
            if (usable.Count == 0) throw new ArgumentException("no runs to merge");

            int needed = usable.Count >= 2 ? 2 : 1;
            string posField = task.PositionFieldName;
            var labelFields = task.FieldNames.Where(n => n != posField && n != InspectTask.ConfidenceField).ToList();

            var clusters = new List<Cluster>();
            for (int r = 0; r < usable.Count; r++)
            {
                var findings = usable[r]["findings"] as JArray ?? new JArray();
                int order = 0;
                foreach (var f in findings.OfType<JObject>())
                {
                    var m = new Member
                    {
                        Run = r,
                        Order = order++,
                        Finding = f,
                        Key = LabelKey(f, labelFields),
                        Box = BoxOf(f, posField),
                        Confidence = ConfidenceOf(f)
                    };
                    Cluster best = null;
                    double bestScore = -1;
                    foreach (var c in clusters)
                    {
                        if (c.Key != m.Key || c.Members.Any(x => x.Run == r)) continue;
                        double score = c.Overlap(m);
                        if (score > bestScore) { bestScore = score; best = c; }
                    }
                    if (best != null && bestScore >= 0)
                    {
                        best.Members.Add(m);
                    }
                    else
                    {
                        clusters.Add(new Cluster { Key = m.Key, Members = new List<Member> { m } });
                    }
                }
            }

            var kept = clusters.Where(c => c.Members.Count >= needed)
                               .OrderByDescending(c => c.Members.Count)
                               .ThenByDescending(c => c.Members.Max(x => x.Confidence))
                               .ThenBy(c => c.Members.Min(x => x.Run * 1000 + x.Order))
                               .ToList();

            var merged = new JArray();
            foreach (var c in kept)
            {
                var rep = c.Members.OrderByDescending(x => x.Confidence).First();
                var f = (JObject)rep.Finding.DeepClone();
                var boxes = c.Members.Where(x => x.Box != null).Select(x => x.Box).ToList();
                if (posField != null && boxes.Count > 0)
                {
                    f[posField] = new JArray(
                        (int)Math.Round(Median(boxes.Select(b => b[0]))),
                        (int)Math.Round(Median(boxes.Select(b => b[1]))),
                        (int)Math.Round(Median(boxes.Select(b => b[2]))),
                        (int)Math.Round(Median(boxes.Select(b => b[3]))));
                }
                f[InspectTask.ConfidenceField] = Math.Round(c.Members.Average(x => x.Confidence), 2);
                f[AgreedField] = c.Members.Count + "/" + usable.Count;
                merged.Add(f);
            }

            // The summary from the run whose count is closest to what survived.
            JObject summarySource = usable.OrderBy(u => Math.Abs(((u["findings"] as JArray)?.Count ?? 0) - merged.Count))
                                          .First();
            var result = new JObject
            {
                ["summary"] = summarySource["summary"]?.ToString() ?? string.Empty,
                ["findings"] = merged
            };
            return new Merged { Result = result, RunsUsed = usable.Count, Needed = needed, Dropped = clusters.Count - kept.Count };
        }

        /// <summary>The matching key the vote uses for a finding: its first short text/choice value, lower-cased ("" when it has none).</summary>
        public static string LabelKeyOf(InspectTask task, JObject f)
        {
            string posField = task.PositionFieldName;
            var labelFields = task.FieldNames.Where(n => n != posField && n != InspectTask.ConfidenceField).ToList();
            return LabelKey(f, labelFields);
        }

        // ---- internals ----

        private class Member
        {
            public int Run;
            public int Order;
            public JObject Finding;
            public string Key;
            public double[] Box;
            public double Confidence;
        }

        private class Cluster
        {
            public string Key;
            public List<Member> Members;

            // >= 0 means "matches"; -1 means "does not". Label-only findings match any same-key cluster.
            public double Overlap(Member m)
            {
                var withBox = Members.Where(x => x.Box != null).ToList();
                if (m.Box == null || withBox.Count == 0) return 0;
                double best = -1;
                foreach (var x in withBox)
                {
                    double iou = Iou(x.Box, m.Box);
                    if (iou >= IouThreshold || CentreInside(x.Box, m.Box) || CentreInside(m.Box, x.Box))
                    {
                        best = Math.Max(best, iou);
                    }
                }
                return best;
            }
        }

        private static string LabelKey(JObject f, List<string> labelFields)
        {
            foreach (string n in labelFields)
            {
                var v = f[n];
                if (v == null || v.Type == JTokenType.Null || v.Type == JTokenType.Array || v.Type == JTokenType.Object) continue;
                if (v.Type == JTokenType.Boolean) { if ((bool)v) return n; continue; }
                string s = v.ToString().Trim();
                if (s.Length == 0 || s.Length > 40) continue;
                return s.ToLowerInvariant();
            }
            return string.Empty;
        }

        private static double[] BoxOf(JObject f, string posField)
        {
            if (posField == null) return null;
            var arr = f[posField] as JArray;
            if (arr == null || arr.Count != 4) return null;
            var b = new double[4];
            for (int i = 0; i < 4; i++)
            {
                double d;
                if (!double.TryParse(arr[i].ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out d)) return null;
                b[i] = d;
            }
            // normalise so x1<=x2, y1<=y2
            if (b[0] > b[2]) { double t = b[0]; b[0] = b[2]; b[2] = t; }
            if (b[1] > b[3]) { double t = b[1]; b[1] = b[3]; b[3] = t; }
            return b;
        }

        private static double ConfidenceOf(JObject f)
        {
            double c;
            var v = f[InspectTask.ConfidenceField];
            if (v == null || !double.TryParse(v.ToString(), NumberStyles.Any, CultureInfo.InvariantCulture, out c)) return 0;
            return c > 1 ? c / 100.0 : c;
        }

        private static double Iou(double[] a, double[] b)
        {
            double ix = Math.Max(0, Math.Min(a[2], b[2]) - Math.Max(a[0], b[0]));
            double iy = Math.Max(0, Math.Min(a[3], b[3]) - Math.Max(a[1], b[1]));
            double inter = ix * iy;
            double union = Area(a) + Area(b) - inter;
            return union <= 0 ? 0 : inter / union;
        }

        private static double Area(double[] b)
        {
            return Math.Max(0, b[2] - b[0]) * Math.Max(0, b[3] - b[1]);
        }

        private static bool CentreInside(double[] outer, double[] inner)
        {
            double cx = (inner[0] + inner[2]) / 2, cy = (inner[1] + inner[3]) / 2;
            return cx >= outer[0] && cx <= outer[2] && cy >= outer[1] && cy <= outer[3];
        }

        private static double Median(IEnumerable<double> values)
        {
            var v = values.OrderBy(x => x).ToList();
            if (v.Count == 0) return 0;
            int mid = v.Count / 2;
            return v.Count % 2 == 1 ? v[mid] : (v[mid - 1] + v[mid]) / 2.0;
        }
    }
}
