using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SkiaSharp;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>
    /// Runs the vision calls for one inspection and hands back ONE merged result, whichever way the
    /// photo was looked at: the whole photo in one go (default), or the photo cut into pieces with
    /// each piece inspected at full detail ("pieces" mode, asked for by the user's words).
    /// </summary>
    /// <remarks>
    /// Pieces (10-Sep-2026): a 4096x3072 drone frame shrunk to 1600px loses the leaf-level detail;
    /// cutting it into ~1100px pieces keeps it. Each piece gets the same labelled grid and the same
    /// vote as the whole photo, its boxes are mapped back onto the full frame, then:
    ///   1. pieces overlap by <see cref="PieceOverlap"/> of their size, so a plant on a border is seen
    ///      whole by at least one piece;
    ///   2. rows from different pieces with the SAME label whose boxes overlap or touch are joined
    ///      into one row with the union box (<see cref="MergeAcrossPieces"/>) - and for a row shape
    ///      with no box, same label = same row;
    ///   3. the frame's list is ordered like a whole-photo vote: most agreed first, then most confident.
    /// A plant wider than the overlap band that gets DIFFERENT labels from the two sides can still be
    /// listed twice; that is the known limit of this version.
    /// It costs (pieces x runs) calls instead of (runs), so it is opt-in per request, never the
    /// default, and only applies to photos at least <see cref="MinLongEdgeForPieces"/> px long.
    /// </remarks>
    public static class InspectRunner
    {
        public class Outcome
        {
            public JObject Result;
            public int InputTokens;
            public int OutputTokens;
            public long ElapsedMs;
            /// <summary>1 for the whole photo.</summary>
            public int Pieces;
            public int Calls;
            /// <summary>Findings per raw run, for the log: "3/2/4" for the whole photo; "r1c1 0/0/0>0 · r1c2 1/1/1>1 ..." for pieces.</summary>
            public string RunCounts;
            public int Dropped;
            /// <summary>Pieces only: rows from neighbouring pieces joined into one because they were the same thing seen from both sides of a border.</summary>
            public int Joined;
            public int RunsUsed;
            public int Needed;
            /// <summary>The raw answers (whole photo only) so the log can keep them.</summary>
            public List<JObject> RawRuns = new List<JObject>();
            /// <summary>Footer sentence for the panel.</summary>
            public string Note;
        }

        /// <summary>Below this long edge a photo has nothing to gain from pieces.</summary>
        public const int MinLongEdgeForPieces = 2000;
        private const int PieceTargetEdge = 1100;
        private const double PieceOverlap = 0.15;
        private const int MaxCols = 4;
        private const int MaxRows = 3;
        /// <summary>Boxes from neighbouring pieces this close (0-1000 units) count as touching.</summary>
        private const double AbutUnits = 8;
        private const int MaxSummaryChars = 700;

        // Process-wide, so two users asking for pieces at once do not double the burst on the endpoint.
        private const int MaxConcurrentCalls = 8;
        private static readonly SemaphoreSlim Throttle = new SemaphoreSlim(MaxConcurrentCalls);

        /// <summary>The whole photo, shrunk to modelMaxEdge, asked runsPerImage times and voted.</summary>
        public static async Task<Outcome> WholeAsync(InspectVisionClient client, string endpoint, string apiKey, string deployment,
                                                     InspectTask task, string instructions, JObject schema, string schemaName,
                                                     SKBitmap original, int modelMaxEdge, int runsPerImage)
        {
            byte[] gridJpeg;
            using (SKBitmap forModel = InspectImaging.Fit(original, modelMaxEdge))
            {
                gridJpeg = InspectImaging.WithGrid(forModel);
            }
            string userText = "Inspect this image for the task \"" + task.Name + "\".";

            var sw = Stopwatch.StartNew();
            var calls = new List<Task<InspectVisionClient.Outcome>>();
            for (int i = 0; i < runsPerImage; i++)
            {
                calls.Add(client.AnalyzeAsync(endpoint, apiKey, deployment, instructions, userText, gridJpeg, schema, schemaName));
            }
            try { await Task.WhenAll(calls); } catch { /* per-call failures are read off each task below */ }
            sw.Stop();

            var o = new Outcome { Pieces = 1, Calls = calls.Count, ElapsedMs = sw.ElapsedMilliseconds };
            var counts = new List<string>();
            Exception firstFailure = null;
            var runs = Collect(calls, counts, o, ref firstFailure);
            if (runs.Count == 0) throw firstFailure ?? new Exception("the vision model returned no answer");

            InspectConsensus.Merged merged = InspectConsensus.Merge(task, runs);
            o.Result = merged.Result;
            o.RawRuns = runs;
            o.RunCounts = string.Join("/", counts);
            o.Dropped = merged.Dropped;
            o.RunsUsed = merged.RunsUsed;
            o.Needed = merged.Needed;
            o.Note = merged.RunsUsed > 1
                ? merged.RunsUsed + " runs, findings agreed by at least " + merged.Needed + "."
                : (runsPerImage > 1 ? "1 run only (the other calls failed)." : null);
            return o;
        }

        /// <summary>The photo cut into up to 4x3 overlapping pieces; each piece gridded, asked runsPerPiece times and voted; boxes mapped back to the full frame.</summary>
        public static async Task<Outcome> PiecesAsync(InspectVisionClient client, string endpoint, string apiKey, string deployment,
                                                      InspectTask task, string instructions, JObject schema, string schemaName,
                                                      SKBitmap original, int modelMaxEdge, int runsPerPiece)
        {
            int W = original.Width, H = original.Height;
            int cols = Clamp((int)Math.Round(W / (double)PieceTargetEdge), 1, MaxCols);
            int rows = Clamp((int)Math.Round(H / (double)PieceTargetEdge), 1, MaxRows);
            int pw = W / cols, ph = H / rows;
            int overlap = (int)Math.Round(PieceOverlap * Math.Min(pw, ph));
            string posField = task.PositionFieldName;
            string userText = "Inspect this piece of the image for the task \"" + task.Name + "\".";

            // 1. Prepare every piece first (crop + grid + wording). Nothing is sent until all of them
            //    exist, so an image error cannot leave half the calls running for nothing.
            var pieces = new List<Piece>();
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < cols; c++)
                {
                    int x1 = Math.Max(0, c * pw - overlap);
                    int y1 = Math.Max(0, r * ph - overlap);
                    int x2 = c == cols - 1 ? W : Math.Min(W, (c + 1) * pw + overlap);
                    int y2 = r == rows - 1 ? H : Math.Min(H, (r + 1) * ph + overlap);
                    var p = new Piece { Name = "r" + (r + 1) + "c" + (c + 1), X = x1, Y = y1, Width = x2 - x1, Height = y2 - y1 };
                    using (SKBitmap crop = InspectImaging.Crop(original, p.X, p.Y, p.Width, p.Height))
                    using (SKBitmap fit = InspectImaging.Fit(crop, modelMaxEdge))
                    {
                        p.Jpeg = InspectImaging.WithGrid(fit);
                    }
                    p.Instructions = instructions +
                        "\nThis image is ONE PIECE of a larger photo (row " + (r + 1) + " of " + rows + ", column " + (c + 1) + " of " + cols + "; pieces overlap a little at their edges). " +
                        "Report only what is visible in this piece; the grid coordinates are for this piece. If nothing relevant is in this piece, return an empty findings list.";
                    pieces.Add(p);
                }
            }

            // 2. Send everything, throttled.
            var sw = Stopwatch.StartNew();
            foreach (var p in pieces)
            {
                Piece piece = p;
                for (int i = 0; i < runsPerPiece; i++)
                {
                    piece.Calls.Add(Throttled(() => client.AnalyzeAsync(endpoint, apiKey, deployment, piece.Instructions, userText, piece.Jpeg, schema, schemaName)));
                }
            }
            try { await Task.WhenAll(pieces.SelectMany(p => p.Calls)); } catch { /* per-call failures are read off each task below */ }
            sw.Stop();

            // 3. Vote per piece, map boxes back to the frame, collect.
            var o = new Outcome { Pieces = pieces.Count, Calls = pieces.Sum(p => p.Calls.Count), ElapsedMs = sw.ElapsedMilliseconds };
            var combined = new JArray();
            var countsText = new List<string>();
            var summaries = new List<string>();
            var thinPieces = new List<string>();
            Exception firstFailure = null;
            int piecesAnswered = 0;
            foreach (var p in pieces)
            {
                var counts = new List<string>();
                var runs = Collect(p.Calls, counts, o, ref firstFailure);
                if (runs.Count == 0)
                {
                    countsText.Add(p.Name + " x");
                    continue;
                }
                piecesAnswered++;
                if (runs.Count < 2 && runsPerPiece >= 2) thinPieces.Add(p.Name);
                InspectConsensus.Merged merged = InspectConsensus.Merge(task, runs);
                o.Dropped += merged.Dropped;
                var kept = merged.Result["findings"] as JArray ?? new JArray();
                countsText.Add(p.Name + " " + string.Join("/", counts) + ">" + kept.Count);
                string summary = merged.Result["summary"]?.ToString();
                if (kept.Count > 0 && !string.IsNullOrWhiteSpace(summary)) summaries.Add(p.Name + ": " + summary.Trim());

                foreach (var f in kept.OfType<JObject>())
                {
                    if (posField != null)
                    {
                        var box = f[posField] as JArray;
                        double bx1, by1, bx2, by2;
                        if (box != null && box.Count == 4 && Num(box[0], out bx1) && Num(box[1], out by1) && Num(box[2], out bx2) && Num(box[3], out by2))
                        {
                            // piece 0-1000 -> full frame 0-1000
                            f[posField] = new JArray(
                                (int)Math.Round((p.X + bx1 / 1000.0 * p.Width) / W * 1000),
                                (int)Math.Round((p.Y + by1 / 1000.0 * p.Height) / H * 1000),
                                (int)Math.Round((p.X + bx2 / 1000.0 * p.Width) / W * 1000),
                                (int)Math.Round((p.Y + by2 / 1000.0 * p.Height) / H * 1000));
                        }
                    }
                    combined.Add(f);
                }
            }
            if (piecesAnswered == 0) throw firstFailure ?? new Exception("the vision model returned no answer");

            // 4. Join what neighbouring pieces both saw, then order the frame's list the way the vote
            //    orders a whole photo: most agreed first, then most confident.
            o.Joined = MergeAcrossPieces(task, combined, posField);
            var ordered = combined.OfType<JObject>().OrderByDescending(f => Agreed(f)).ThenByDescending(f => Conf(f)).ToList();
            combined.Clear();
            foreach (var f in ordered) combined.Add(f);
            var result = new JObject { ["summary"] = string.Empty, ["findings"] = combined };
            result["summary"] = BuildSummary(pieces.Count, piecesAnswered, summaries, combined.Count);

            o.Result = result;
            o.RunCounts = string.Join(" · ", countsText);
            o.RunsUsed = runsPerPiece;
            o.Needed = runsPerPiece >= 2 ? 2 : 1;
            var note = new StringBuilder();
            note.Append(pieces.Count).Append(" pieces x ").Append(runsPerPiece).Append(" runs each, findings agreed by at least ").Append(o.Needed).Append(" within a piece.");
            if (piecesAnswered < pieces.Count) note.Append(' ').Append(pieces.Count - piecesAnswered).Append(" piece(s) got no answer.");
            if (thinPieces.Count > 0) note.Append(" Answered once only (not voted): ").Append(string.Join(", ", thinPieces)).Append('.');
            o.Note = note.ToString();
            return o;
        }

        /// <summary>
        /// The trained YOLO model instead of the vision model: one call to the local service,
        /// no grid, no vote. Returns the same Outcome shape as the two above.
        /// </summary>
        /// <remarks>
        /// No consensus here, deliberately. The vote exists because the vision model answers
        /// differently each time it is asked; YOLO is deterministic, so asking three times would
        /// cost three times as much and return the same boxes. RunsUsed/Needed are 1 and the
        /// panel says so.
        ///
        /// The service does its own tiling at full resolution - that is the whole point of it, and
        /// why the photo is sent whole rather than cut up here (see InspectYoloClient).
        /// </remarks>
        public static async Task<Outcome> YoloAsync(InspectTask task, SKBitmap original, string fileName, double? conf = null)
        {
            var sw = Stopwatch.StartNew();
            byte[] jpeg = InspectImaging.EncodeJpeg(original, 92);
            JObject reply = await InspectYoloClient.DetectAsync(jpeg, fileName, conf);
            sw.Stop();

            string serviceNote;
            JObject result = InspectYoloClient.ToResult(task, reply, out serviceNote);
            var findings = result["findings"] as JArray ?? new JArray();

            var o = new Outcome
            {
                Result = result,
                Pieces = 1,
                Calls = 1,
                ElapsedMs = sw.ElapsedMilliseconds,
                RunsUsed = 1,
                Needed = 1,
                // No tokens: the model runs locally and costs nothing per call.
                InputTokens = 0,
                OutputTokens = 0,
                RunCounts = findings.Count.ToString(),
            };

            var note = new StringBuilder("Trained model (no vote - it answers the same way every time).");
            int tiles = reply["tiles"]?.Value<int>() ?? 0;
            if (tiles > 0) note.Append(' ').Append(tiles).Append(" tiles at full resolution.");
            if (!string.IsNullOrWhiteSpace(serviceNote)) note.Append(' ').Append(serviceNote);
            o.Note = note.ToString();
            return o;
        }

        // ---- internals ----

        private class Piece
        {
            public string Name;
            public int X, Y, Width, Height;
            public byte[] Jpeg;
            public string Instructions;
            public List<Task<InspectVisionClient.Outcome>> Calls = new List<Task<InspectVisionClient.Outcome>>();
        }

        private static async Task<InspectVisionClient.Outcome> Throttled(Func<Task<InspectVisionClient.Outcome>> call)
        {
            await Throttle.WaitAsync();
            try { return await call(); }
            finally { Throttle.Release(); }
        }

        /// <summary>Reads the finished calls: successful answers go to the list, tokens are summed, failures become "x".</summary>
        private static List<JObject> Collect(List<Task<InspectVisionClient.Outcome>> calls, List<string> counts, Outcome o, ref Exception firstFailure)
        {
            var runs = new List<JObject>();
            foreach (var call in calls)
            {
                if (call.Status == TaskStatus.RanToCompletion && call.Result != null && call.Result.Result != null)
                {
                    runs.Add(call.Result.Result);
                    o.InputTokens += call.Result.InputTokens;
                    o.OutputTokens += call.Result.OutputTokens;
                    counts.Add(((call.Result.Result["findings"] as JArray)?.Count ?? 0).ToString());
                }
                else
                {
                    if (firstFailure == null) firstFailure = call.Exception?.GetBaseException() ?? new Exception("the vision model returned no answer");
                    counts.Add("x");
                }
            }
            return runs;
        }

        /// <summary>
        /// Rows from different pieces that carry the same label and whose boxes overlap or touch are
        /// one thing seen from both sides of a border: keep the surer row, give it the union box.
        /// Without a box field, same label = same row. Returns how many rows were joined.
        /// </summary>
        private static int MergeAcrossPieces(InspectTask task, JArray combined, string posField)
        {
            var rows = combined.OfType<JObject>()
                               .Select(f => new { F = f, Key = InspectConsensus.LabelKeyOf(task, f), Conf = Conf(f), Box = Box(f, posField) })
                               .OrderByDescending(r => r.Conf)
                               .ToList();
            var kept = new List<JObject>();
            var keptBoxes = new List<double[]>();
            var keptKeys = new List<string>();
            int joined = 0;
            foreach (var r in rows)
            {
                int hit = -1;
                if (r.Key.Length > 0)
                {
                    for (int i = 0; i < kept.Count; i++)
                    {
                        if (keptKeys[i] != r.Key) continue;
                        if (posField == null) { hit = i; break; }
                        if (r.Box == null || keptBoxes[i] == null) continue;
                        if (Touch(r.Box, keptBoxes[i])) { hit = i; break; }
                    }
                }
                if (hit < 0)
                {
                    kept.Add(r.F); keptBoxes.Add(r.Box); keptKeys.Add(r.Key);
                    continue;
                }
                joined++;
                if (posField != null && r.Box != null && keptBoxes[hit] != null)
                {
                    var u = new[] { Math.Min(r.Box[0], keptBoxes[hit][0]), Math.Min(r.Box[1], keptBoxes[hit][1]), Math.Max(r.Box[2], keptBoxes[hit][2]), Math.Max(r.Box[3], keptBoxes[hit][3]) };
                    keptBoxes[hit] = u;
                    kept[hit][posField] = new JArray((int)Math.Round(u[0]), (int)Math.Round(u[1]), (int)Math.Round(u[2]), (int)Math.Round(u[3]));
                }
            }
            combined.Clear();
            foreach (var f in kept) combined.Add(f);
            return joined;
        }

        private static bool Touch(double[] a, double[] b)
        {
            double gapX = Math.Max(a[0], b[0]) - Math.Min(a[2], b[2]);   // negative = overlap on x
            double gapY = Math.Max(a[1], b[1]) - Math.Min(a[3], b[3]);
            return gapX <= AbutUnits && gapY <= AbutUnits;
        }

        private static int Agreed(JObject f)
        {
            string s = f[InspectConsensus.AgreedField]?.ToString();
            if (string.IsNullOrEmpty(s)) return 1;
            int slash = s.IndexOf('/');
            int n;
            return int.TryParse(slash > 0 ? s.Substring(0, slash) : s, out n) ? n : 1;
        }

        private static string BuildSummary(int pieces, int answered, List<string> pieceSummaries, int findings)
        {
            var sb = new StringBuilder();
            sb.Append("Inspected in ").Append(pieces).Append(" pieces");
            if (answered < pieces) sb.Append(" (").Append(pieces - answered).Append(" without an answer)");
            sb.Append(": ").Append(findings).Append(findings == 1 ? " finding." : " findings.");
            foreach (string s in pieceSummaries)
            {
                if (sb.Length + s.Length + 1 > MaxSummaryChars) { sb.Append(" ..."); break; }
                sb.Append(' ').Append(s);
            }
            return sb.ToString();
        }

        private static double Conf(JObject f)
        {
            double d;
            var v = f[InspectTask.ConfidenceField];
            if (v == null || !double.TryParse(v.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out d)) return 0;
            return d > 1 ? d / 100.0 : d;
        }

        private static double[] Box(JObject f, string posField)
        {
            if (posField == null) return null;
            var arr = f[posField] as JArray;
            if (arr == null || arr.Count != 4) return null;
            var b = new double[4];
            for (int i = 0; i < 4; i++) { if (!Num(arr[i], out b[i])) return null; }
            if (b[0] > b[2]) { double t = b[0]; b[0] = b[2]; b[2] = t; }
            if (b[1] > b[3]) { double t = b[1]; b[1] = b[3]; b[3] = t; }
            return b;
        }

        private static bool Num(JToken t, out double d)
        {
            d = 0;
            return t != null && double.TryParse(t.ToString(), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out d);
        }

        private static int Clamp(int v, int min, int max)
        {
            return v < min ? min : (v > max ? max : v);
        }
    }
}
