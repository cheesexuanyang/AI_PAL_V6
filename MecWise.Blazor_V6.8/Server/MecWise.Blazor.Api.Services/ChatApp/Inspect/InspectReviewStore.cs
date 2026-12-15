using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MecWise.Blazor.Api.DataAccess;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>One spot a person should look at, as the Inspection Review screen wants it.</summary>
    public sealed class InspectReviewItem
    {
        /// <summary>The finding's row number in the chat's table, for the log.</summary>
        public int Number;
        /// <summary>The detector's label ("pest damage").</summary>
        public string Label;
        /// <summary>The detector's score, 0-1.</summary>
        public double Score;
        /// <summary>x1,y1,x2,y2 on the 0-1000 scale of the full photo.</summary>
        public int[] Box;
        /// <summary>The crop a reviewer sees (see InspectImaging.CropPadded); null when it could not be cut.</summary>
        public byte[] CropJpeg;
        /// <summary>The double-check's outcome, e.g. NEEDS_REVIEW.</summary>
        public string Result;
        /// <summary>What the checkers wrote, for the reviewer.</summary>
        public string Note;
    }

    /// <summary>
    /// A trained-model inspection waiting for the user's "yes": the photo, the spots that need a
    /// person, and what the chat said about it. Kept per conversation until sent or replaced.
    /// </summary>
    public sealed class InspectReviewPackage
    {
        public string TaskName;
        public string PhotoName;
        public byte[] PhotoBytes;
        public string ModelName;
        /// <summary>The double-check's summary line, stored with the photo.</summary>
        public string Summary;
        /// <summary>How many findings the detector reported in all.</summary>
        public int Found;
        public List<InspectReviewItem> Items = new List<InspectReviewItem>();
        public DateTime Created = DateTime.Now;
        /// <summary>The review record it became, once sent; a second "send" then repeats this instead of saving again.</summary>
        public string SentAs;
    }

    public sealed class InspectReviewSaved
    {
        public string RunNo;
        public int Cards;
        public string Error;
    }

    /// <summary>
    /// Hands a chat inspection to the Inspection Review screen (TRN_INSPECT_BLZ): one TRN_INSPECT row
    /// for the photo and one TRN_INSPECT_DETL row per spot a person should look at, with the photo
    /// and a crop of each spot filed under the upload folder, exactly as the screen reads them.
    /// </summary>
    /// <remarks>
    /// Decided with the user on 1-Oct-2026:
    /// - Only the spots the double-check sent "to a person" become cards. The ones it settled
    ///   (accepted, confirmed, likely false alarm) stay in the chat's result; they can join the
    ///   training set later, when the retrain step is built.
    /// - Nothing is pre-marked: VERDICT, CONFIDENCE and REMARKS are left for the reviewer. The
    ///   double-check's opinion goes in LLM_RESULT / LLM_NOTE, where the screen can show it later.
    /// - The user is asked first. The package waits here, per conversation, until they say yes.
    /// Row shapes follow make_demo_data.py (BO_folder\Inspection_BO\...\sql), which the screen was
    /// built against: DOC_TYPE FPR, LINE_NO 10 on the header and 10, 20, 30... on the spots, BOX as
    /// "x1,y1,x2,y2" on the 0-1000 scale, paths relative to the upload folder, REVW_STS PENDING.
    /// Photos from the same chat share BATCH_ID (the conversation's run number), which is what the
    /// screen's Previous / Next walk through.
    /// Plain INSERTs in one transaction rather than the designer's UP_ procedures, which want every
    /// column: see the same choice in INSPECTION_BLZ.cs. The run number comes from CP_RUN_NO like
    /// every other record.
    /// </remarks>
    public static class InspectReviewStore
    {
        public const string DocType = "FPR";
        public const string DefaultDept = "GEN";
        public const string StatusPending = "PENDING";
        public const string ResultNeedsReview = "NEEDS_REVIEW";
        /// <summary>Context around a spot's box in its crop, each side, as a share of the box's long edge (what the demo rows used).</summary>
        public const double CropPad = 0.35;
        public const int CropMaxPx = 1024;
        public const int CropQuality = 90;
        private const int LineStep = 10;

        // ---- the package waiting for "yes", per conversation ----

        private static readonly ConcurrentDictionary<string, InspectReviewPackage> Pending =
            new ConcurrentDictionary<string, InspectReviewPackage>(StringComparer.OrdinalIgnoreCase);
        private const int MaxPending = 32;

        /// <summary>Keep this conversation's latest inspection aside; it replaces any earlier one. Memory only, like the held originals in AgentService.</summary>
        public static void Remember(string conversationKey, InspectReviewPackage package)
        {
            if (string.IsNullOrWhiteSpace(conversationKey) || package == null) return;
            if (Pending.Count >= MaxPending && !Pending.ContainsKey(conversationKey)) Pending.Clear();
            Pending[conversationKey] = package;
        }

        public static InspectReviewPackage Waiting(string conversationKey)
        {
            InspectReviewPackage p;
            return !string.IsNullOrWhiteSpace(conversationKey) && Pending.TryGetValue(conversationKey, out p) ? p : null;
        }

        // ---- the save ----

        /// <summary>
        /// Files the photo and the crops and writes the rows. Returns the review record's run number.
        /// Throws on any failure; files already written for the failed record are removed again.
        /// </summary>
        public static InspectReviewSaved Save(DBHelper db, string compCode, string deptCode, string batchId,
                                              string userId, string empeId, string uploadFolder, InspectReviewPackage pkg)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (pkg == null || pkg.Items == null || pkg.Items.Count == 0) throw new InvalidOperationException("no spot needs a person, so there is nothing to send");
            if (pkg.PhotoBytes == null || pkg.PhotoBytes.Length == 0) throw new InvalidOperationException("the photo is no longer available");
            if (string.IsNullOrWhiteSpace(uploadFolder)) throw new InvalidOperationException("the upload folder is not known");
            string comp = Fit(compCode, 4);
            if (comp.Length == 0) throw new InvalidOperationException("no company code");
            string dept = Fit(deptCode, 3);
            if (dept.Length == 0) dept = DefaultDept;
            string user = Fit(string.IsNullOrWhiteSpace(userId) ? "unknown" : userId, 30);

            string runNo = NextRunNo(db, comp, dept);

            // Files first, so a row never points at a picture that is not there.
            string relDir = Path.Combine("inspect", runNo);
            string absDir = Path.Combine(uploadFolder, relDir);
            Directory.CreateDirectory(absDir);
            string photoFile = SafeFileName(pkg.PhotoName);
            try
            {
                File.WriteAllBytes(Path.Combine(absDir, photoFile), pkg.PhotoBytes);

                var sql = new StringBuilder();
                var args = new List<object>();
                sql.Append("SET XACT_ABORT ON; BEGIN TRAN; ");
                sql.Append("INSERT INTO %<:DBOWNER>TRN_INSPECT (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, EMPE_ID, TRNS_DATE, FORM_TEXT, ")
                   .Append("BATCH_ID, CASE_ID, MODEL_NAME, SRC_IMG_PATH, REVW_STS, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG) ")
                   .Append("VALUES (%s, %s, %s, %s, ").Append(LineStep).Append(", %s, dbo.GetLocDate(), %s, %s, %s, %s, %s, %s, dbo.GetLocDate(), %s, dbo.GetLocDate(), %s); ");
                args.AddRange(new object[]
                {
                    comp, DocType, dept, runNo, Fit(empeId, 15), Fit(pkg.Summary, 2000),
                    Fit(batchId, 50), Fit(pkg.TaskName, 50), Fit(string.IsNullOrWhiteSpace(pkg.ModelName) ? "trained model" : pkg.ModelName, 100),
                    Fit(Path.Combine(relDir, photoFile), 500), StatusPending, user, user
                });

                int n = 0;
                foreach (var it in pkg.Items)
                {
                    n++;
                    string cropFile = "img_" + n.ToString("0000", CultureInfo.InvariantCulture) + ".jpg";
                    string cropPath = "";
                    if (it.CropJpeg != null && it.CropJpeg.Length > 0)
                    {
                        File.WriteAllBytes(Path.Combine(absDir, cropFile), it.CropJpeg);
                        cropPath = Path.Combine(relDir, cropFile);
                    }
                    string box = it.Box != null && it.Box.Length == 4 ? string.Join(",", it.Box.Select(v => v.ToString(CultureInfo.InvariantCulture))) : "";
                    sql.Append("INSERT INTO %<:DBOWNER>TRN_INSPECT_DETL (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, EMPE_ID, TRNS_DATE, ")
                       .Append("IMG_PATH, BOX, PRED_LABEL, PRED_SCORE, LLM_RESULT, LLM_NOTE, VERDICT, CONFIDENCE, REMARKS, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG) ")
                       .Append("VALUES (%s, %s, %s, %s, ").Append(n * LineStep).Append(", %s, dbo.GetLocDate(), %s, %s, %s, ")
                       .Append(Math.Max(0, Math.Min(1, it.Score)).ToString("0.####", CultureInfo.InvariantCulture))
                       .Append(", %s, %s, '', '', '', dbo.GetLocDate(), %s, dbo.GetLocDate(), %s); ");
                    args.AddRange(new object[]
                    {
                        comp, DocType, dept, runNo, Fit(empeId, 15),
                        Fit(cropPath, 500), Fit(box, 50), Fit(it.Label, 100),
                        Fit(string.IsNullOrWhiteSpace(it.Result) ? ResultNeedsReview : it.Result, 50), Fit(it.Note, 4000), user, user
                    });
                }
                sql.Append("COMMIT;");

                db.EPSession.ExecSQL(db.SqlExpr(sql.ToString(), args.ToArray()));
                return new InspectReviewSaved { RunNo = runNo, Cards = n };
            }
            catch
            {
                try { Directory.Delete(absDir, true); } catch { /* the failure being reported matters more */ }
                throw;
            }
        }

        /// <summary>A fresh FPR run number from CP_RUN_NO; checked against the table, as AgentService does for hand-offs.</summary>
        private static string NextRunNo(DBHelper db, string comp, string dept)
        {
            for (int attempt = 0; attempt < 5; attempt++)
            {
                var p = new DBParameterCollection();
                p.Add("RET_VAL", 0, System.Data.ParameterDirection.Output);
                p.Add("CMD", "GN");
                p.Add("COMP_CODE", comp);
                p.Add("DOC_TYPE", DocType);
                p.Add("DEPT_CODE", dept);
                p.Add("RUN_NO", "", System.Data.ParameterDirection.Output);
                db.ExecProcedure("CP_RUN_NO", p);

                string runNo = Convert.ToString(p["RUN_NO"].Value ?? "").Trim();
                if (runNo.Length == 0) break;
                int taken = Convert.ToInt32(db.GetAValue(
                    "SELECT COUNT(*) FROM %<:DBOWNER>TRN_INSPECT WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s",
                    comp, DocType, dept, runNo) ?? 0);
                if (taken == 0) return runNo;
            }
            throw new InvalidOperationException("no running number for the review record (CP_RUN_NO, " + DocType + "/" + dept + ")");
        }

        /// <summary>The photo's own name where it is safe as a file name; "photo.jpg" when it is not usable at all.</summary>
        private static string SafeFileName(string name)
        {
            string file = Path.GetFileName((name ?? "").Trim());
            var sb = new StringBuilder();
            foreach (char c in file) sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-' ? c : '_');
            file = sb.ToString().Trim('.', '_');
            if (file.Length > 80) file = file.Substring(file.Length - 80);
            if (file.Length == 0 || file.IndexOf('.') < 0) file = (file.Length == 0 ? "photo" : file) + ".jpg";
            return file;
        }

        private static string Fit(string s, int max)
        {
            s = (s ?? "").Trim();
            return s.Length <= max ? s : s.Substring(0, max);
        }
    }
}
