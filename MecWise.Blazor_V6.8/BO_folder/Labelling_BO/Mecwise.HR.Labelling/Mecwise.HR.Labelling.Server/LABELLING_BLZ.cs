#region "Imports"
using MecWise.Blazor.Api.DataAccess;
using MecWise.Blazor.Api.Services;
using MecWise.Blazor.Common;
using Newtonsoft.Json.Linq;
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
#endregion

namespace Mecwise.HR.Labelling.Server
{
    // Server side of the Tile Labelling screen (TRN_LABEL_BLZ). The contract with the client and the
    // JavaScript is ..\SPEC.md; read it before changing any shape below.
    //
    // One TRN_LABEL row = one photo. Its TRN_LABEL_DETL rows are its tiles (640px, 20% overlap, cut by
    // tools\label_import.py), and TRN_LABEL_BOX holds the boxes, one row per box, on the 0-1000 scale of
    // the TILE. GPT drew the first boxes (SRC AI); a person checks every tile, fixing, deleting and
    // adding boxes. Once every tile is checked the photo is DONE (worked out on every save - there is no
    // Submit), which makes it part of the next YOLO training set.
    //
    // The classes come from TRN_LABEL_CLS (RUN_NO = the use case, LINE_NO = their order) and are shared
    // by every photo of the use case; the Manage classes pop-up edits them through GetClasses/SaveClasses.
    //
    // Called from the client through Session.ExecServerFuncAsync(
    //     "Mecwise.HR.Labelling.Server", "LABELLING_BLZ", "<function>", ...).
    // The platform builds the type name as "<assembly>.<class>", so this namespace must stay exactly
    // equal to the assembly name. It picks the method by name and argument count, so there are no
    // overloads; and an exception reaches the browser only as an empty answer, so every function
    // catches and answers with a message instead.
    //
    // Security: WHO is calling comes from the authenticated session only (ClientSession), never from
    // the arguments, and every function first checks the caller's rights on this screen's module.
    // Writes are plain SQL on this module's own columns rather than the designer's UP_ procedures,
    // which rewrite every column of the row - see the same choice in INSPECTION_BLZ.
    //
    // Bringing photos in from the cloud, and exporting the DONE photos for training (both on the screen opened with
    // New), are in LABELLING_BLZ_CLOUD.cs.
    public partial class LABELLING_BLZ : ScreenService
    {
        const string ScreenId = "TRN_LABEL_BLZ";
        const string FallbackModuleId = "TRN-LABEL";

        // TRN_LABEL_CLS rows: one class list per use case, keyed under these.
        const string DocClass = "LCS";
        const string DeptClass = "GEN";

        // TRN_LABEL.LBL_STS
        const string STS_TO_DO = "TO_DO";
        const string STS_IN_PROGRESS = "IN_PROGRESS";
        const string STS_DONE = "DONE";               // every tile checked: ready for the next training set

        // TRN_LABEL_DETL.TILE_STS
        const string T_TO_DO = "TO_DO";               // not checked by a person yet
        const string T_HAS_BOXES = "HAS_BOXES";       // checked, at least one box
        const string T_NO_OBJECTS = "NO_OBJECTS";     // checked, nothing to box
        const string T_NO_PLANTS = "NO_PLANTS";       // mostly ground: the import skipped it, counts as done

        // TRN_LABEL_BOX.SRC
        const string SRC_AI = "AI";
        const string SRC_AI_EDIT = "AI_EDIT";
        const string SRC_PERSON = "PERSON";

        // TRN_LABEL_BOX.RSRV_CHAR_1 (NVARCHAR(100), free until 16 Nov 2026; the user's pick, so no database change): the AIs'
        // note on a box several AIs labelled (the 3-AI build) - "<agree>/<of> <ai>[=<class>],...": how many AIs gave the
        // box's name, how many were asked, and who drew it, with what each called it when that differs from the box's name,
        // e.g. "3/3 gpt,gemini-4-argon,qwen3.8-flash" or "1/3 gpt,gemini-4-argon=brown_spot". Written by the import from
        // labels.json (tiling_job/10), kept as it is by every save of an AI box; Tile Labelling shows Likely / Maybe / Check.
        const int MaxAiNote = 100;
        static readonly Regex AiNotePattern = new Regex(
            @"^[0-9]{1,2}/[0-9]{1,2} [A-Za-z0-9._-]{1,40}(=[A-Za-z0-9_-]{1,50})?(,[A-Za-z0-9._-]{1,40}(=[A-Za-z0-9_-]{1,50})?)*$");

        // TRN_LABEL_BOX.RSRV_CHAR_2 (NVARCHAR(100), free until 17 Nov 2026; no database change): "OUT" on an AI box that is
        // left out of training. Tile Labelling's Use ticks (Likely / Maybe / Check) belong to each tile: unticking a group
        // leaves that tile's AI boxes of the group out - kept in store, so ticking it again brings them back (the user's
        // design, mock VFfTqctcC3bQ7uf8Fe4sY5). Only a box straight from the AIs, with their note, can be left out; a box
        // a person drew, moved or renamed is always used. A left-out box doesn't count anywhere: not for the tile's
        // status, the photo's progress, the Export tab's counts or the export itself. It still counts as "used" for a
        // class (Manage classes), so a class can't be deleted while left-out boxes have it.
        const string BOX_OUT = "OUT";

        private static bool IsOut(JObject row)
        {
            return row != null && (row["RSRV_CHAR_2"].ToStr() ?? "").Trim().ToUpperInvariant() == BOX_OUT;
        }

        // The SQL condition for a box in use (alias b), as IsOut.
        private const string InUseSql = "ISNULL(b.RSRV_CHAR_2, N'') <> N'" + BOX_OUT + "'";

        // A note as it may be stored: one that doesn't read right, or doesn't fit, is no note.
        private static string CleanAiNote(string note)
        {
            note = (note ?? "").Trim();
            if (note.Length == 0 || note.Length > MaxAiNote || !AiNotePattern.IsMatch(note)) return "";
            string[] counts = note.Substring(0, note.IndexOf(' ')).Split('/');
            int agree = counts[0].ToInt(), of = counts[1].ToInt();
            return of >= 2 && agree >= 1 && agree <= of ? note : "";
        }

        // The note of a labels.json box from tiling_job/10 ({cls, box, agree, of, ais: [{model, cls}]}), "" for a box without
        // them (one AI). An AI is its model id's last part ("gpt", "gemini-4-argon"). When it is too long: first without
        // the names that differ, then with fewer AIs from the end - so it always fits the column.
        internal static string AiNoteOf(JObject box)
        {
            JArray ais = box == null ? null : box["ais"] as JArray;
            if (ais == null) return "";
            int agree = box["agree"].ToInt(), of = box["of"].ToInt();
            string cls = box["cls"].ToStr().Trim();
            List<string[]> members = ais.OfType<JObject>()
                .Select(a => new[] { a["model"].ToStr().Trim().Split('/').Last().Trim(), a["cls"].ToStr().Trim() })
                .Where(a => a[0].Length > 0).ToList();
            if (members.Count == 0 || of < 2 || of > 99 || agree < 1 || agree > of) return "";
            Func<bool, int, string> text = (names, n) => agree.ToString(CultureInfo.InvariantCulture) + "/" + of.ToString(CultureInfo.InvariantCulture) + " " +
                string.Join(",", members.Take(n).Select(a => names && a[1].Length > 0 && a[1] != cls ? a[0] + "=" + a[1] : a[0]));
            string note = text(true, members.Count);
            if (note.Length > MaxAiNote) note = text(false, members.Count);
            for (int n = members.Count - 1; note.Length > MaxAiNote && n >= 1; n--) note = text(false, n);
            return CleanAiNote(note);
        }

        // Compare AIs (23 Nov 2026, the user's design - prototype https://claude.ai/artifact/1bdWBEqiW6X7GLFmCmyfJn): Tile
        // Labelling shows the open tile once per AI, each picture with the boxes that AI drew itself. The import of a
        // tiling_job/11 photo keeps them in two spare columns, empty until then - so no database change:
        //   TRN_LABEL_DETL.FORM_TEXT (NVARCHAR(2000))  the tile's spots as the cloud job made them, each AI with its own
        //       box: {"v":1,"ais":[ai...],"cls":[code...],"failed":[ai...],"spots":[[spot,[ai,cls,x1,y1,x2,y2]...]...]} -
        //       ai / cls are places in the two lists, failed the AIs that didn't answer for the tile, the boxes whole
        //       numbers on the tile's 0-1000 scale; {"v":1,"cut":true} when they didn't fit. Written once by the import
        //       and never by a save, so the pictures stay as the AIs drew them whatever the labeller does on the tile.
        //   TRN_LABEL_BOX.RSRV_CHAR_3 (NVARCHAR(100))  the spot number of a box from the AIs ("3"), kept by every save
        //       of an AI box (as its note is), so the popup can find a spot's box on the tile.
        static readonly Regex SpotPattern = new Regex("^[1-9][0-9]{0,2}$");
        static readonly Regex AiIdPattern = new Regex("^[A-Za-z0-9._-]{1,40}$");
        const int MaxAiViews = 2000;      // TRN_LABEL_DETL.FORM_TEXT is NVARCHAR(2000)

        private static string CleanSpot(string spot)
        {
            spot = (spot ?? "").Trim();
            return SpotPattern.IsMatch(spot) ? spot : "";
        }

        // A stored box's spot: only a box with the AIs' note has one.
        private static string SpotOf(JObject row)
        {
            return CleanAiNote(row["RSRV_CHAR_1"].ToStr()).Length > 0 ? CleanSpot(row["RSRV_CHAR_3"].ToStr()) : "";
        }

        const int MaxRemark = 4000;                    // TRN_LABEL_DETL.REMARKS is NVARCHAR(4000)
        const int MaxBoxesPerTile = 300;
        const double MinBoxSide = 0.006;              // of the tile: about 4 px of a 640px tile
        const long MaxPhotoBytes = 60L * 1024 * 1024;  // drone photos run 5-20 MB
        const long MaxTileBytes = 4L * 1024 * 1024;    // a 640px tile is ~100-200 KB
        const int PhotoMaxEdge = 1600;                 // the overview photo is sent at most this wide/tall
        static readonly string[] ImageExtensions = { ".jpg", ".jpeg", ".png", ".webp", ".bmp" };
        static readonly Regex CodePattern = new Regex("^[A-Za-z0-9_-]{1,50}$");
        static readonly Regex ColourPattern = new Regex("^#[0-9A-Fa-f]{6}$");

        // The colours the Manage classes pop-up offers; a class with no valid colour gets one by position.
        static readonly string[] Palette =
        {
            "#00C8FF", "#FFE800", "#FF3B30", "#2E62A8", "#E07A3A",
            "#1F8A70", "#6E45A8", "#D6409F", "#8BC34A", "#8A8F98"
        };

        #region "Identity and rights"

        private string CallerUserId { get { return ClientSession == null ? "" : ClientSession.UserID.ToStr().Trim(); } }
        private string CallerComp { get { return ClientSession == null ? "" : ClientSession.CompCode.ToStr().Trim(); } }

        // The company a record is read under: the session's, with the screen's key only as a fallback.
        private string CompFor(string compCodeFromScreen)
        {
            return string.IsNullOrEmpty(CallerComp) ? compCodeFromScreen.ToStr().Trim() : CallerComp;
        }

        static string _moduleId;
        private string ModuleId()
        {
            string cached = _moduleId;
            if (!string.IsNullOrEmpty(cached)) return cached;
            try
            {
                string id = DB.GetAValue("SELECT MDULE_ID FROM %<:DBOWNER>EPF_SCRN WHERE SCRN_ID = %s", ScreenId).ToStr().Trim();
                if (!string.IsNullOrEmpty(id)) { _moduleId = id; return id; }
            }
            catch { }
            return FallbackModuleId;
        }

        // One call can ask more than once (read + write); the rights row is fetched once per call.
        string _rights;
        private bool HasRight(char right)
        {
            if (string.IsNullOrEmpty(CallerUserId)) return false;
            if (_rights == null)
            {
                try
                {
                    JArray rows = DB.GetRows("exec %<:DBOWNER>UP_SC_CHK_MDULE_ACCESS %s, %s", CallerUserId, ModuleId());
                    _rights = (rows == null || rows.Count == 0) ? "" : rows[0]["RIGHTS"].ToStr().ToUpper();
                }
                catch
                {
                    _rights = "";   // any doubt is a refusal
                }
            }
            return _rights.IndexOf(char.ToUpper(right)) >= 0;
        }

        #endregion

        #region "Load"

        /// <summary>
        /// Everything the screen needs to draw one photo, in one round trip (the tile images come one by
        /// one through GetTile, as the labeller opens them).
        ///   denied / found / readOnly / message
        ///   header   runNo, batchId, file, useCase, status, aiModel, progress, split
        ///   photo    img (the whole photo, shrunk, as a data URI), w, h, error
        ///   grid     cols, rows, imgW, imgH
        ///   tiles[]  no, row, col, x, y, w, h (px in the photo), status, remark, aiBoxes, checkedBy,
        ///            boxes[] {cls, box [x1,y1,x2,y2] as fractions of the tile, src, ai (the AIs' note), out,
        ///                     spot (a box from the AIs: its spot number for Compare AIs, "" without)}
        ///   classes[] code, name, colour, active, used (boxes with this class across the use case)
        /// </summary>
        public JObject GetLabelling(string compCode, string docType, string deptCode, string runNo)
        {
            JObject result = new JObject { ["denied"] = false, ["found"] = false, ["readOnly"] = true, ["message"] = "" };
            try
            {
                if (!HasRight('S'))
                {
                    result["denied"] = true;
                    return result;
                }

                string comp = CompFor(compCode);
                JObject header = GetHeader(comp, docType, deptCode, runNo);
                if (header == null) return result;
                result["found"] = true;

                string useCase = header["USE_CASE"].ToStr().Trim();
                List<JObject> tiles = GetTiles(comp, docType, deptCode, runNo);
                List<JObject> boxes = GetBoxes(comp, docType, deptCode, runNo);
                Dictionary<int, List<JObject>> boxesByTile = boxes
                    .GroupBy(b => b["TILE_NO"].ToInt())
                    .ToDictionary(g => g.Key, g => g.OrderBy(b => b["LINE_NO"].ToInt()).ToList());

                JArray tileList = new JArray();
                foreach (JObject t in tiles)
                {
                    int no = t["LINE_NO"].ToInt();
                    JArray tileBoxes = new JArray();
                    List<JObject> mine;
                    if (boxesByTile.TryGetValue(no, out mine))
                    {
                        foreach (JObject b in mine)
                        {
                            double[] f = FractionsOf(b["BOX"].ToStr());
                            if (f == null) continue;   // a box that makes no sense can't be drawn; it isn't sent
                            tileBoxes.Add(new JObject
                            {
                                ["cls"] = b["CLS_CODE"].ToStr().Trim(),
                                ["box"] = new JArray(f.Select(v => Math.Round(v, 5))),
                                ["src"] = NormSrc(b["SRC"].ToStr()),
                                ["ai"] = CleanAiNote(b["RSRV_CHAR_1"].ToStr()),  // the AIs' note (3-AI build), "" without
                                ["out"] = IsOut(b),                              // left out of training (the tile's Use ticks)
                                ["spot"] = SpotOf(b)                             // its spot for Compare AIs, "" without
                            });
                        }
                    }

                    tileList.Add(new JObject
                    {
                        ["no"] = no,
                        ["row"] = t["TILE_ROW"].ToInt(),
                        ["col"] = t["TILE_COL"].ToInt(),
                        ["x"] = t["X0"].ToInt(),
                        ["y"] = t["Y0"].ToInt(),
                        ["w"] = t["TILE_W"].ToInt(),
                        ["h"] = t["TILE_H"].ToInt(),
                        ["status"] = NormTileStatus(t["TILE_STS"].ToStr()),
                        ["remark"] = t["REMARKS"].ToStr(),
                        ["aiBoxes"] = t["AI_BOX_CNT"].ToInt(),
                        ["checkedBy"] = t["CHK_BY"].ToStr().Trim(),
                        ["boxes"] = tileBoxes
                    });
                }

                string photoPath = header["SRC_IMG_PATH"].ToStr().Trim();
                string photoError;
                int photoW, photoH;
                string photo = PhotoDataUri(photoPath, out photoW, out photoH, out photoError);

                result["header"] = new JObject
                {
                    ["runNo"] = header["RUN_NO"].ToStr().Trim(),
                    ["batchId"] = header["BATCH_ID"].ToStr().Trim(),
                    ["file"] = header["IMG_NAME"].ToStr().Trim(),
                    ["useCase"] = useCase,
                    ["status"] = NormStatus(header["LBL_STS"].ToStr()),
                    ["aiModel"] = header["AI_MODEL"].ToStr().Trim(),
                    ["progress"] = ProgressText(tiles, boxes.Count),
                    ["split"] = header["DATA_SPLIT"].ToStr().Trim()
                };
                result["photo"] = new JObject { ["img"] = photo, ["w"] = photoW, ["h"] = photoH, ["error"] = photoError };
                result["grid"] = new JObject
                {
                    ["cols"] = header["TILE_COLS"].ToInt(),
                    ["rows"] = header["TILE_ROWS"].ToInt(),
                    ["imgW"] = header["IMG_W"].ToInt(),
                    ["imgH"] = header["IMG_H"].ToInt()
                };
                result["tiles"] = tileList;
                result["classes"] = ClassesJson(comp, useCase, boxes);
                result["readOnly"] = !HasRight('U');
            }
            catch (Exception ex)
            {
                LogError("GetLabelling", ex);
                result["found"] = false;
                result["message"] = "This photo could not be loaded: " + ex.Message;
            }
            return result;
        }

        /// <summary>One tile's image, as stored by the import (about 640x640): ok, no, img, w, h, error.</summary>
        public JObject GetTile(string compCode, string docType, string deptCode, string runNo, string tileNo)
        {
            JObject result = new JObject { ["ok"] = false, ["no"] = tileNo.ToInt(), ["img"] = "", ["w"] = 0, ["h"] = 0, ["error"] = "" };
            try
            {
                if (!HasRight('S'))
                {
                    result["error"] = "No access";
                    return result;
                }
                string comp = CompFor(compCode);
                JObject tile = DB.GetARow(
                    "SELECT IMG_PATH, TILE_W, TILE_H FROM %<:DBOWNER>TRN_LABEL_DETL " +
                    "WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s AND LINE_NO = %s",
                    comp, docType, deptCode, runNo, tileNo.ToInt().ToString(CultureInfo.InvariantCulture));
                if (tile == null)
                {
                    result["error"] = "Tile not found";
                    return result;
                }

                string error;
                string img = ImageDataUri(tile["IMG_PATH"].ToStr().Trim(), MaxTileBytes, out error);
                result["img"] = img;
                result["w"] = tile["TILE_W"].ToInt();
                result["h"] = tile["TILE_H"].ToInt();
                result["error"] = error;
                result["ok"] = img.Length > 0;
            }
            catch (Exception ex)
            {
                LogError("GetTile", ex);
                result["error"] = "Tile could not be read";
            }
            return result;
        }

        /// <summary>
        /// Compare AIs: one tile as each AI saw it - the spots the cloud job made, each AI with the box it drew itself, as
        /// the import kept them (TRN_LABEL_DETL.FORM_TEXT, see SpotPattern). Look only.
        ///   ok, no, of (how many AIs were asked), failed [ai] (those that didn't answer for this tile),
        ///   spots [{spot, cls, box [x1,y1,x2,y2] fractions of the tile, agree, ais [{model, cls, box}]}] top to bottom,
        ///   message (why there is nothing to show, when ok is false)
        /// A spot's name is the one most of its AIs gave (a tie goes to the AI earlier in the list), agree how many gave
        /// it, its box their average - as the cloud job decided them (label_common.spots).
        /// </summary>
        public JObject GetAiViews(string compCode, string docType, string deptCode, string runNo, string tileNo)
        {
            JObject result = new JObject { ["ok"] = false, ["no"] = tileNo.ToInt(), ["message"] = "" };
            try
            {
                if (!HasRight('S'))
                {
                    result["message"] = "You don't have access to this photo.";
                    return result;
                }
                string comp = CompFor(compCode);
                JObject tile = DB.GetARow(
                    "SELECT TILE_STS, FORM_TEXT FROM %<:DBOWNER>TRN_LABEL_DETL " +
                    "WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s AND LINE_NO = %s",
                    comp, docType, deptCode, runNo, tileNo.ToInt().ToString(CultureInfo.InvariantCulture));
                if (tile == null)
                {
                    result["message"] = "This tile could not be found.";
                    return result;
                }
                bool cut;
                JObject views = AiViewsOf(tile["FORM_TEXT"].ToStr(), out cut);
                if (views == null)
                {
                    result["message"] = cut ? "This tile had too many AI boxes to keep each AI's own."
                        : NormTileStatus(tile["TILE_STS"].ToStr()) == T_NO_PLANTS ? "The AIs didn't look at this tile: it was set aside as Nothing to check."
                        : "This photo was labelled before each AI's own boxes were kept, so there is nothing to compare.";
                    return result;
                }
                result["ok"] = true;
                result["of"] = views["of"];
                result["failed"] = views["failed"];
                result["spots"] = views["spots"];
            }
            catch (Exception ex)
            {
                LogError("GetAiViews", ex);
                result["message"] = "The AIs' boxes could not be read.";
            }
            return result;
        }

        // A tile's AI spots as the import keeps them -> GetAiViews' of, failed and spots; null when there are none, they
        // don't read right, or they didn't fit (cut).
        private static JObject AiViewsOf(string text, out bool cut)
        {
            cut = false;
            text = (text ?? "").Trim();
            if (text.Length == 0 || text[0] != '{') return null;
            JObject j;
            try { j = JObject.Parse(text); }
            catch { return null; }
            if (j["v"].ToInt() != 1) return null;
            if (j["cut"] != null && j["cut"].Type == JTokenType.Boolean && (bool)j["cut"])
            {
                cut = true;
                return null;
            }
            List<string> ais = (j["ais"] as JArray ?? new JArray()).Select(x => x.ToStr().Trim()).ToList();
            List<string> codes = (j["cls"] as JArray ?? new JArray()).Select(x => x.ToStr().Trim()).ToList();
            if (ais.Count < 2 || ais.Any(a => !AiIdPattern.IsMatch(a)) || codes.Any(c => !CodePattern.IsMatch(c))) return null;

            JArray failed = new JArray();
            foreach (JToken f in j["failed"] as JArray ?? new JArray())
            {
                int i = f.Type == JTokenType.Integer ? f.ToInt() : -1;
                if (i >= 0 && i < ais.Count && !failed.Any(x => x.ToStr() == ais[i])) failed.Add(ais[i]);
            }

            JArray spots = new JArray();
            foreach (JArray s in (j["spots"] as JArray ?? new JArray()).OfType<JArray>())
            {
                if (s.Count < 2) continue;
                string spot = CleanSpot(s[0].ToStr());
                // its AIs, each once, in the order they were asked: (place in ais, class, box as fractions)
                List<Tuple<int, string, double[]>> members = new List<Tuple<int, string, double[]>>();
                foreach (JArray m in s.Skip(1).OfType<JArray>())
                {
                    if (m.Count != 6 || m[0].Type != JTokenType.Integer || m[1].Type != JTokenType.Integer) continue;
                    int a = m[0].ToInt(), c = m[1].ToInt();
                    if (a < 0 || a >= ais.Count || c < 0 || c >= codes.Count || members.Any(x => x.Item1 == a)) continue;
                    double[] box = FractionsOf(string.Join(",", m.Skip(2).Select(v => v.ToStr())));
                    if (box == null) continue;
                    members.Add(Tuple.Create(a, codes[c], box));
                }
                if (members.Count == 0) continue;
                members.Sort((x, y) => x.Item1.CompareTo(y.Item1));

                string top = null;
                int topCount = 0;
                foreach (Tuple<int, string, double[]> x in members)
                {
                    int n = members.Count(y => y.Item2 == x.Item2);
                    if (top == null || n > topCount) { top = x.Item2; topCount = n; }
                }
                double[] mean = Enumerable.Range(0, 4).Select(i => members.Average(x => x.Item3[i])).ToArray();
                spots.Add(new JObject
                {
                    ["spot"] = spot,
                    ["cls"] = top,
                    ["box"] = new JArray(mean.Select(v => Math.Round(v, 5))),
                    ["agree"] = topCount,
                    ["ais"] = new JArray(members.Select(x => new JObject
                    {
                        ["model"] = ais[x.Item1],
                        ["cls"] = x.Item2,
                        ["box"] = new JArray(x.Item3.Select(v => Math.Round(v, 5)))
                    }))
                });
            }
            return new JObject { ["of"] = ais.Count, ["failed"] = failed, ["spots"] = spots };
        }

        #endregion

        #region "Save"

        /// <summary>
        /// Saves tiles the labeller has worked on: their boxes, status and remark. Each tile is one
        /// transaction - its boxes are replaced as a whole - and tiles whose content did not change are
        /// skipped, so they keep who checked them and when. Afterwards the photo's progress and status are
        /// worked out again from what is now stored.
        /// tilesJson: [{no, status, remark, boxes:[{cls, box:[x1,y1,x2,y2] fractions of the tile, src, ai (the AIs' note),
        ///             out (true = left out of training; only for an AI box with a note),
        ///             spot (its spot for Compare AIs; only for a box with a note, kept as it came)}]}]
        /// result:    ok, saved (tiles written), status, progress, message, tiles:[{no, status}]
        /// </summary>
        public JObject SaveTiles(string compCode, string docType, string deptCode, string runNo, string tilesJson)
        {
            JObject result = new JObject { ["ok"] = false, ["saved"] = 0, ["status"] = "", ["progress"] = "", ["message"] = "", ["tiles"] = new JArray() };
            try
            {
                if (!HasRight('U'))
                {
                    result["message"] = "You do not have permission to change labels.";
                    return result;
                }

                string comp = CompFor(compCode);
                JObject header = GetHeader(comp, docType, deptCode, runNo);
                if (header == null)
                {
                    result["message"] = "This photo could not be found.";
                    return result;
                }

                JArray incoming;
                try { incoming = JArray.Parse(string.IsNullOrWhiteSpace(tilesJson) ? "[]" : tilesJson); }
                catch
                {
                    result["message"] = "The labels could not be read. Please try again.";
                    return result;
                }

                string useCase = header["USE_CASE"].ToStr().Trim();
                Dictionary<string, bool> classes = GetClassRows(comp, useCase)
                    .GroupBy(c => c["CLS_CODE"].ToStr().Trim(), StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.First()["ACTIVE"].ToStr().Trim().ToUpperInvariant() != "N", StringComparer.Ordinal);

                // Only this photo's own tiles can be touched, whatever numbers arrive.
                Dictionary<int, JObject> current = GetTiles(comp, docType, deptCode, runNo).ToDictionary(t => t["LINE_NO"].ToInt());
                Dictionary<int, List<JObject>> currentBoxes = GetBoxes(comp, docType, deptCode, runNo)
                    .GroupBy(b => b["TILE_NO"].ToInt())
                    .ToDictionary(g => g.Key, g => g.OrderBy(b => b["LINE_NO"].ToInt()).ToList());

                string user = CallerUserId;
                int saved = 0;
                List<string> problems = new List<string>();
                JArray tileResults = new JArray();
                HashSet<int> seen = new HashSet<int>();

                foreach (JObject item in incoming.OfType<JObject>())
                {
                    int no = item["no"].ToInt();
                    JObject tile;
                    if (!seen.Add(no) || !current.TryGetValue(no, out tile)) continue;

                    List<JObject> before;
                    if (!currentBoxes.TryGetValue(no, out before)) before = new List<JObject>();
                    HashSet<string> codesBefore = new HashSet<string>(before.Select(b => b["CLS_CODE"].ToStr().Trim()), StringComparer.Ordinal);

                    // The boxes as they will be stored. A box with a class this use case doesn't have, or a
                    // retired class it didn't already have, is left out rather than failing the whole tile.
                    List<StoredBox> after = new List<StoredBox>();
                    foreach (JObject b in (item["boxes"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        if (after.Count >= MaxBoxesPerTile) break;
                        string cls = b["cls"].ToStr().Trim();
                        bool active;
                        if (!classes.TryGetValue(cls, out active))
                        {
                            problems.Add("tile " + no + ": class '" + cls + "' is not in the class list");
                            continue;
                        }
                        if (!active && !codesBefore.Contains(cls))
                        {
                            problems.Add("tile " + no + ": class '" + cls + "' is switched off (not Active)");
                            continue;
                        }
                        string box = StoredBoxOf(b["box"] as JArray);
                        if (box == null) continue;
                        string src = NormSrc(b["src"].ToStr());
                        // an AI box keeps the AIs' note it came with; a person's box has none
                        string note = src == SRC_PERSON ? "" : CleanAiNote(b["ai"].ToStr());
                        // left out of training: only a box straight from the AIs, with their note (the tile's Use ticks)
                        JToken outFlag = b["out"];
                        bool left = src == SRC_AI && note.Length > 0 && outFlag != null && outFlag.Type == JTokenType.Boolean && (bool)outFlag;
                        // its spot for Compare AIs: kept with the note, moved or renamed or not (a person's box has none)
                        string spot = note.Length > 0 ? CleanSpot(b["spot"].ToStr()) : "";
                        after.Add(new StoredBox { Cls = cls, Box = box, Src = src, Ai = note, Out = left, Spot = spot });
                    }

                    string oldStatus = NormTileStatus(tile["TILE_STS"].ToStr());
                    // a left-out box doesn't count: a Done tile with none in use is "no objects"
                    string status = SettleTileStatus(NormTileStatus(item["status"].ToStr()), after.Count(x => !x.Out), oldStatus);
                    string remark = CleanRemark(item["remark"].ToStr());

                    bool unchanged = status == oldStatus
                        && remark == tile["REMARKS"].ToStr()
                        && after.Select(x => x.Key).SequenceEqual(before.Select(x => StoredBox.KeyOf(x)));
                    if (!unchanged)
                    {
                        WriteTile(comp, docType, deptCode, runNo, no, after, status, remark, user);
                        saved++;
                    }
                    tileResults.Add(new JObject { ["no"] = no, ["status"] = status });
                }

                // Decide from what is in the database now, not from what arrived.
                List<JObject> tilesAfter = GetTiles(comp, docType, deptCode, runNo);
                int boxCount = CountBoxes(comp, docType, deptCode, runNo);
                string progress = ProgressText(tilesAfter, boxCount);
                string statusAfter = SetHeader(comp, docType, deptCode, runNo, header, tilesAfter, progress, user);

                result["ok"] = true;
                result["saved"] = saved;
                result["status"] = statusAfter;
                result["progress"] = progress;
                result["tiles"] = tileResults;
                if (problems.Count > 0) result["message"] = "Not saved: " + string.Join("; ", problems.Distinct().Take(5)) + ".";
            }
            catch (Exception ex)
            {
                LogError("SaveTiles", ex);
                result["ok"] = false;
                result["message"] = "Could not save: " + ex.Message;
            }
            return result;
        }

        // A value placeholder for the SET part of an UPDATE. DB.SqlExpr turns "COL = %s" with an empty value
        // into "COL IS NULL" (meant for WHERE clauses), which is a syntax error after SET; wrapped like this
        // it becomes ISNULL(NULL, N'') = '' instead. Checked against ePlatform.CommonClasses.EPSession.SqlExpr.
        private const string SetValue = "ISNULL(%s, N'')";

        private class StoredBox
        {
            public string Cls;
            public string Box;
            public string Src;
            public string Ai = "";      // the AIs' note (RSRV_CHAR_1)
            public bool Out;            // left out of training (RSRV_CHAR_2 = OUT)
            public string Spot = "";    // its spot for Compare AIs (RSRV_CHAR_3), only with a note
            public string Key { get { return Cls + "|" + Box + "|" + Src + "|" + Ai + "|" + (Out ? BOX_OUT : "") + "|" + Spot; } }

            public static string KeyOf(JObject row)
            {
                return row["CLS_CODE"].ToStr().Trim() + "|" + row["BOX"].ToStr().Trim() + "|" + NormSrc(row["SRC"].ToStr()) + "|" +
                       CleanAiNote(row["RSRV_CHAR_1"].ToStr()) + "|" + (IsOut(row) ? BOX_OUT : "") + "|" + SpotOf(row);
            }
        }

        // One tile, in one transaction: its boxes replaced as a whole, then the tile row itself.
        private void WriteTile(string comp, string docType, string deptCode, string runNo, int no,
                               List<StoredBox> boxes, string status, string remark, string user)
        {
            string tileNo = no.ToString(CultureInfo.InvariantCulture);
            StringBuilder sql = new StringBuilder();
            List<object> args = new List<object>();

            sql.Append("SET XACT_ABORT ON; BEGIN TRAN; ");
            sql.Append("DELETE FROM %<:DBOWNER>TRN_LABEL_BOX WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s AND TILE_NO = ")
               .Append(tileNo).Append("; ");
            args.AddRange(new object[] { comp, docType, deptCode, runNo });

            for (int k = 0; k < boxes.Count; k++)
            {
                // RSRV_CHAR_1: the AIs' note; written only when there is one (a person's box keeps NULL there).
                // RSRV_CHAR_2: OUT when the box is left out of training; NULL otherwise.
                // RSRV_CHAR_3: the box's spot for Compare AIs; only with a note, NULL otherwise.
                bool note = !string.IsNullOrEmpty(boxes[k].Ai);
                bool left = note && boxes[k].Out;
                bool spot = note && !string.IsNullOrEmpty(boxes[k].Spot);
                sql.Append("INSERT INTO %<:DBOWNER>TRN_LABEL_BOX (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, TRNS_DATE, ")
                   .Append("TILE_NO, CLS_CODE, BOX, SRC, ").Append(note ? "RSRV_CHAR_1, " : "").Append(left ? "RSRV_CHAR_2, " : "")
                   .Append(spot ? "RSRV_CHAR_3, " : "")
                   .Append("CREA_DATE, CREA_BY, TIME_LOG, USER_LOG) ")
                   .Append("VALUES (%s, %s, %s, %s, ").Append((no * 1000 + k + 1).ToString(CultureInfo.InvariantCulture))
                   .Append(", dbo.GetLocDate(), ").Append(tileNo)
                   .Append(", %s, %s, %s, ").Append(note ? "%s, " : "").Append(left ? "N'" + BOX_OUT + "', " : "").Append(spot ? "%s, " : "")
                   .Append("dbo.GetLocDate(), %s, dbo.GetLocDate(), %s); ");
                args.AddRange(new object[] { comp, docType, deptCode, runNo, Fit(boxes[k].Cls, 50), boxes[k].Box, boxes[k].Src });
                if (note) args.Add(Fit(boxes[k].Ai, MaxAiNote));
                if (spot) args.Add(boxes[k].Spot);
                args.AddRange(new object[] { Fit(user, 30), Fit(user, 30) });
            }

            // Who checked it, and when - cleared again when a tile goes back to "to do".
            if (status == T_TO_DO)
            {
                sql.Append("UPDATE %<:DBOWNER>TRN_LABEL_DETL SET TILE_STS = " + SetValue + ", REMARKS = " + SetValue + ", ")
                   .Append("CHK_BY = NULL, CHK_DATE = NULL, TIME_LOG = dbo.GetLocDate(), USER_LOG = " + SetValue + " ");
                args.AddRange(new object[] { status, remark, Fit(user, 30) });
            }
            else
            {
                sql.Append("UPDATE %<:DBOWNER>TRN_LABEL_DETL SET TILE_STS = " + SetValue + ", REMARKS = " + SetValue + ", ")
                   .Append("CHK_BY = " + SetValue + ", CHK_DATE = dbo.GetLocDate(), TIME_LOG = dbo.GetLocDate(), USER_LOG = " + SetValue + " ");
                args.AddRange(new object[] { status, remark, Fit(user, 50), Fit(user, 30) });
            }
            sql.Append("WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s AND LINE_NO = ").Append(tileNo).Append("; ");
            args.AddRange(new object[] { comp, docType, deptCode, runNo });
            sql.Append("COMMIT;");

            DB.EPSession.ExecSQL(DB.SqlExpr(sql.ToString(), args.ToArray()));
        }

        // There is no Submit (the user's call, as on the review screen): every save works the photo's status
        // out from what is stored. TO_DO until a person has checked a tile; IN_PROGRESS once any tile is; DONE
        // once no tile is left to do - the photo then goes into the next training set. A done photo stays
        // editable; a tile put back to "to do" makes it IN_PROGRESS again. SUBMIT_ID says who completed it,
        // and is cleared again if it stops being done. Only written when the status or the progress changes.
        // Returns the status afterwards.
        private string SetHeader(string comp, string docType, string deptCode, string runNo, JObject header,
                                 List<JObject> tiles, string progress, string user)
        {
            string old = NormStatus(header["LBL_STS"].ToStr());
            string status = tiles.Count > 0 && tiles.All(t => NormTileStatus(t["TILE_STS"].ToStr()) != T_TO_DO) ? STS_DONE
                : tiles.Any(t =>
                {
                    string s = NormTileStatus(t["TILE_STS"].ToStr());
                    return s == T_HAS_BOXES || s == T_NO_OBJECTS;
                }) ? STS_IN_PROGRESS
                : STS_TO_DO;

            if (status == old && progress == header["PROGRESS"].ToStr()) return status;

            if (status == STS_DONE && old != STS_DONE)
            {
                DB.EPSession.ExecSQL(DB.SqlExpr(
                    "UPDATE %<:DBOWNER>TRN_LABEL SET LBL_STS = " + SetValue + ", PROGRESS = " + SetValue + ", SUBMIT_ID = " + SetValue + ", " +
                    "TIME_LOG = dbo.GetLocDate(), USER_LOG = " + SetValue + " " +
                    "WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s",
                    status, progress, Fit(user, 20), Fit(user, 30), comp, docType, deptCode, runNo));
            }
            else
            {
                // Still done: who completed it stays. Not done: nobody has.
                DB.EPSession.ExecSQL(DB.SqlExpr(
                    "UPDATE %<:DBOWNER>TRN_LABEL SET LBL_STS = " + SetValue + ", PROGRESS = " + SetValue + ", " +
                    (status == STS_DONE ? "" : "SUBMIT_ID = NULL, ") +
                    "TIME_LOG = dbo.GetLocDate(), USER_LOG = " + SetValue + " " +
                    "WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s",
                    status, progress, Fit(user, 30), comp, docType, deptCode, runNo));
            }
            return status;
        }

        // The status a tile ends up with, from what the screen asked for and the boxes it now has.
        // TO_DO may keep boxes (AI boxes nobody has checked yet). NO_PLANTS - set by the import for mostly
        // ground tiles - can't be asked for, only kept while the tile stays empty.
        private static string SettleTileStatus(string wanted, int boxCount, string oldStatus)
        {
            if (wanted == T_TO_DO) return T_TO_DO;
            if (boxCount > 0) return T_HAS_BOXES;
            if (wanted == T_NO_PLANTS && oldStatus == T_NO_PLANTS) return T_NO_PLANTS;
            return T_NO_OBJECTS;
        }

        #endregion

        #region "Classes (the Manage classes pop-up)"

        /// <summary>The use case's classes, in order, with how many boxes use each: ok, readOnly, useCase, classes[], message.</summary>
        public JObject GetClasses(string compCode, string useCase)
        {
            JObject result = new JObject { ["ok"] = false, ["readOnly"] = true, ["useCase"] = useCase.ToStr().Trim(), ["classes"] = new JArray(), ["message"] = "" };
            try
            {
                if (!HasRight('S'))
                {
                    result["message"] = "No access.";
                    return result;
                }
                string comp = CompFor(compCode);
                result["classes"] = ClassesJson(comp, useCase.ToStr().Trim(), null);
                result["readOnly"] = !HasRight('U');
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("GetClasses", ex);
                result["message"] = "The classes could not be loaded: " + ex.Message;
            }
            return result;
        }

        /// <summary>
        /// Replaces the use case's class list with the one from the pop-up, in its order.
        /// classesJson: [{code, name, colour, active, origCode}] - origCode is the code as loaded, "" for a new row.
        /// A class already used on boxes must stay, with the same code (it can be renamed, recoloured or
        /// deactivated). Codes are what training stores, so they are checked strictly.
        /// result: ok, message, classes[] (as GetClasses)
        /// </summary>
        public JObject SaveClasses(string compCode, string useCase, string classesJson)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["classes"] = new JArray() };
            try
            {
                if (!HasRight('U'))
                {
                    result["message"] = "You do not have permission to change the classes.";
                    return result;
                }

                string comp = CompFor(compCode);
                useCase = useCase.ToStr().Trim();
                if (useCase.Length == 0 || useCase.Length > 10)
                {
                    result["message"] = "This photo has no use case, so it has no class list to change.";
                    return result;
                }

                JArray incoming;
                try { incoming = JArray.Parse(string.IsNullOrWhiteSpace(classesJson) ? "[]" : classesJson); }
                catch
                {
                    result["message"] = "The classes could not be read. Please try again.";
                    return result;
                }

                List<JObject> list;
                List<string> errors = ClassListTrouble(comp, useCase, incoming, out list);
                if (errors.Count > 0)
                {
                    result["message"] = "Not saved: " + string.Join("; ", errors.Distinct().Take(6)) + ".";
                    result["classes"] = ClassesJson(comp, useCase, null);
                    return result;
                }

                string user = CallerUserId;
                StringBuilder sql = new StringBuilder();
                List<object> args = new List<object>();
                sql.Append("SET XACT_ABORT ON; BEGIN TRAN; ");
                sql.Append("DELETE FROM %<:DBOWNER>TRN_LABEL_CLS WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s; ");
                args.AddRange(new object[] { comp, DocClass, DeptClass, useCase });
                for (int i = 0; i < list.Count; i++)
                {
                    sql.Append("INSERT INTO %<:DBOWNER>TRN_LABEL_CLS (COMP_CODE, DOC_TYPE, DEPT_CODE, RUN_NO, LINE_NO, ")
                       .Append("CLS_CODE, CLS_NAME, COLOUR, ACTIVE, CREA_DATE, CREA_BY, TIME_LOG, USER_LOG) ")
                       .Append("VALUES (%s, %s, %s, %s, ").Append(((i + 1) * 10).ToString(CultureInfo.InvariantCulture))
                       .Append(", %s, %s, %s, %s, dbo.GetLocDate(), %s, dbo.GetLocDate(), %s); ");
                    args.AddRange(new object[]
                    {
                        comp, DocClass, DeptClass, useCase,
                        list[i]["code"].ToStr(), list[i]["name"].ToStr(), list[i]["colour"].ToStr(), list[i]["active"].ToBool() ? "Y" : "N",
                        Fit(user, 30), Fit(user, 30)
                    });
                }
                sql.Append("COMMIT;");
                DB.EPSession.ExecSQL(DB.SqlExpr(sql.ToString(), args.ToArray()));

                result["ok"] = true;
                result["message"] = "Classes saved.";
                result["classes"] = ClassesJson(comp, useCase, null);
            }
            catch (Exception ex)
            {
                LogError("SaveClasses", ex);
                result["message"] = "Could not save the classes: " + ex.Message;
            }
            return result;
        }

        // A class list as SaveClasses writes it, checked: what is wrong with it (none when it can be saved) and the list,
        // in its order, as it would be written. The agent row's Training data panel is checked with it too
        // (CheckTrainingSettings), so both places follow the same rules.
        private List<string> ClassListTrouble(string comp, string useCase, JArray incoming, out List<JObject> list)
        {
            List<string> errors = new List<string>();
            list = new List<JObject>();
            HashSet<string> codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int position = 0;
            foreach (JObject c in incoming.OfType<JObject>())
            {
                string code = c["code"].ToStr().Trim();
                string name = c["name"].ToStr().Trim();
                string colour = c["colour"].ToStr().Trim();
                bool active = c["active"] == null || c["active"].Type == JTokenType.Null || c["active"].ToBool();
                position++;

                if (!CodePattern.IsMatch(code))
                {
                    errors.Add(code.Length == 0
                        ? "row " + position + " needs a code"
                        : "code '" + code + "' can only use letters, digits, _ and - (at most 50)");
                    continue;
                }
                if (!codes.Add(code))
                {
                    errors.Add("code '" + code + "' is used twice");
                    continue;
                }
                if (name.Length == 0) name = code;
                if (name.Length > 100) name = name.Substring(0, 100);
                if (!ColourPattern.IsMatch(colour)) colour = Palette[(position - 1) % Palette.Length];
                list.Add(new JObject { ["code"] = code, ["name"] = name, ["colour"] = colour.ToUpperInvariant(), ["active"] = active });
            }

            // A class with boxes must still be there, under the same code.
            foreach (KeyValuePair<string, int> used in UsedCounts(comp, useCase).Where(u => u.Value > 0))
            {
                if (!list.Any(x => string.Equals(x["code"].ToStr(), used.Key, StringComparison.Ordinal)))
                {
                    errors.Add("'" + used.Key + "' is used on " + used.Value + (used.Value == 1 ? " box" : " boxes") +
                               ", so it can't be removed or recoded (untick Active instead)");
                }
            }
            if (list.Count > 0 && !list.Any(x => x["active"].ToBool())) errors.Add("at least one class must be active");
            if (list.Count == 0) errors.Add("the list can't be empty");
            return errors;
        }

        // The class list as the screen wants it. When the photo's own boxes are passed, a code they use that
        // is missing from the list is added (grey, inactive) so those boxes can still be shown.
        private JArray ClassesJson(string comp, string useCase, List<JObject> photoBoxes)
        {
            Dictionary<string, int> used = UsedCounts(comp, useCase);
            JArray list = new JArray();
            HashSet<string> listed = new HashSet<string>(StringComparer.Ordinal);
            int position = 0;
            foreach (JObject c in GetClassRows(comp, useCase))
            {
                string code = c["CLS_CODE"].ToStr().Trim();
                if (code.Length == 0 || !listed.Add(code)) continue;
                string colour = c["COLOUR"].ToStr().Trim();
                int n;
                list.Add(new JObject
                {
                    ["code"] = code,
                    ["name"] = c["CLS_NAME"].ToStr().Trim().Length > 0 ? c["CLS_NAME"].ToStr().Trim() : code,
                    ["colour"] = ColourPattern.IsMatch(colour) ? colour.ToUpperInvariant() : Palette[position % Palette.Length],
                    ["active"] = c["ACTIVE"].ToStr().Trim().ToUpperInvariant() != "N",
                    ["used"] = used.TryGetValue(code, out n) ? n : 0
                });
                position++;
            }

            if (photoBoxes != null)
            {
                foreach (string code in photoBoxes.Select(b => b["CLS_CODE"].ToStr().Trim()).Where(x => x.Length > 0).Distinct())
                {
                    if (listed.Contains(code)) continue;
                    listed.Add(code);
                    int n;
                    list.Add(new JObject
                    {
                        ["code"] = code, ["name"] = code, ["colour"] = "#999999", ["active"] = false,
                        ["used"] = used.TryGetValue(code, out n) ? n : 0
                    });
                }
            }
            return list;
        }

        private List<JObject> GetClassRows(string comp, string useCase)
        {
            JArray rows = DB.GetRows(
                "SELECT CLS_CODE, CLS_NAME, COLOUR, ACTIVE FROM %<:DBOWNER>TRN_LABEL_CLS " +
                "WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s ORDER BY LINE_NO",
                comp, DocClass, DeptClass, useCase);
            return rows == null ? new List<JObject>() : rows.OfType<JObject>().ToList();
        }

        // How many boxes use each class, across every photo of the use case (same company).
        private Dictionary<string, int> UsedCounts(string comp, string useCase)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
            JArray rows = DB.GetRows(
                "SELECT b.CLS_CODE, COUNT(*) AS CNT FROM %<:DBOWNER>TRN_LABEL_BOX b " +
                "JOIN %<:DBOWNER>TRN_LABEL h ON h.COMP_CODE = b.COMP_CODE AND h.DOC_TYPE = b.DOC_TYPE AND h.DEPT_CODE = b.DEPT_CODE AND h.RUN_NO = b.RUN_NO " +
                "WHERE h.COMP_CODE = %s AND h.USE_CASE = %s GROUP BY b.CLS_CODE",
                comp, useCase);
            if (rows == null) return counts;
            foreach (JObject r in rows.OfType<JObject>())
            {
                string code = r["CLS_CODE"].ToStr().Trim();
                if (code.Length > 0) counts[code] = r["CNT"].ToInt();
            }
            return counts;
        }

        #endregion

        #region "Images"

        // Images are sent as data URIs, so the browser never needs a link (or a login) to the files.
        // The paths come from the database, so they are only followed INSIDE the upload folder: this
        // must not become a way to read any file the web server can see. Paths are relative to it.
        private static FileInfo UploadedImage(string storedPath, long maxBytes, out string error)
        {
            error = "";
            if (string.IsNullOrWhiteSpace(storedPath))
            {
                error = "No image";
                return null;
            }

            string full;
            string root;
            try
            {
                root = Path.GetFullPath(UploadRoot()).TrimEnd('\\') + "\\";
                string p = storedPath.Trim().Replace('/', '\\');
                full = Path.GetFullPath(Path.IsPathRooted(p) ? p : Path.Combine(root, p.TrimStart('\\')));
            }
            catch
            {
                error = "Image path not valid";
                return null;
            }

            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                error = "Image is outside the upload folder";
                return null;
            }

            if (Array.IndexOf(ImageExtensions, Path.GetExtension(full).ToLowerInvariant()) < 0)
            {
                error = "Not an image file";
                return null;
            }

            try
            {
                FileInfo file = new FileInfo(full);
                if (!file.Exists)
                {
                    error = "Image not found";
                    return null;
                }
                if (file.Length > maxBytes)
                {
                    error = "Image too large";
                    return null;
                }
                return file;
            }
            catch
            {
                error = "Image could not be read";
                return null;
            }
        }

        // Set only by tests\server_harness.ps1, which runs this class outside IIS, where the upload
        // folder can't be worked out (ApiSetting needs an HttpContext).
        private static string _uploadRootForTests = null;

        private static string UploadRoot()
        {
            return string.IsNullOrEmpty(_uploadRootForTests) ? ApiSetting.UploadFolderAbsolutePath : _uploadRootForTests;
        }

        // A tile, as it is.
        private static string ImageDataUri(string storedPath, long maxBytes, out string error)
        {
            FileInfo file = UploadedImage(storedPath, maxBytes, out error);
            if (file == null) return "";
            try
            {
                return "data:" + MimeOf(file.Extension.ToLowerInvariant()) + ";base64," + Convert.ToBase64String(File.ReadAllBytes(file.FullName));
            }
            catch
            {
                error = "Image could not be read";
                return "";
            }
        }

        // The whole photo, shrunk to at most PhotoMaxEdge on its long side, for the overview with the tile
        // grid. The import stores photos upright, so - unlike the review screen - nothing is turned here,
        // and the tiles' pixel positions fit it as they are.
        private static string PhotoDataUri(string storedPath, out int width, out int height, out string error)
        {
            width = 0;
            height = 0;
            FileInfo file = UploadedImage(storedPath, MaxPhotoBytes, out error);
            if (file == null) return "";

            try
            {
                using (SKCodec codec = SKCodec.Create(file.FullName))
                {
                    if (codec == null)
                    {
                        error = "Image could not be read";
                        return "";
                    }

                    // Decode straight at a reduced size where the format allows it (JPEG does), which is
                    // far quicker and lighter than decoding all of a 10-20 megapixel photo.
                    SKImageInfo info = codec.Info;
                    float scale = Math.Min(1f, (float)PhotoMaxEdge / Math.Max(info.Width, info.Height));
                    SKSizeI decodeSize = codec.GetScaledDimensions(scale);
                    SKImageInfo decodeInfo = new SKImageInfo(decodeSize.Width, decodeSize.Height, SKColorType.Rgba8888, SKAlphaType.Premul);

                    using (SKBitmap decoded = SKBitmap.Decode(codec, decodeInfo) ?? SKBitmap.Decode(file.FullName))
                    {
                        if (decoded == null)
                        {
                            error = "Image could not be read";
                            return "";
                        }

                        int w = decoded.Width, h = decoded.Height;
                        if (Math.Max(w, h) > PhotoMaxEdge)
                        {
                            double ratio = (double)PhotoMaxEdge / Math.Max(w, h);
                            w = Math.Max(1, (int)Math.Round(w * ratio));
                            h = Math.Max(1, (int)Math.Round(h * ratio));
                        }

                        SKBitmap sized = (w == decoded.Width && h == decoded.Height)
                            ? decoded
                            : decoded.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                        try
                        {
                            using (SKImage image = SKImage.FromBitmap(sized ?? decoded))
                            using (SKData data = image.Encode(SKEncodedImageFormat.Jpeg, 80))
                            {
                                width = (sized ?? decoded).Width;
                                height = (sized ?? decoded).Height;
                                return "data:image/jpeg;base64," + Convert.ToBase64String(data.ToArray());
                            }
                        }
                        finally
                        {
                            if (sized != null && !ReferenceEquals(sized, decoded)) sized.Dispose();
                        }
                    }
                }
            }
            catch
            {
                error = "Image could not be read";
                return "";
            }
        }

        private static string MimeOf(string ext)
        {
            switch (ext)
            {
                case ".png": return "image/png";
                case ".webp": return "image/webp";
                case ".bmp": return "image/bmp";
                default: return "image/jpeg";
            }
        }

        #endregion

        #region "Boxes"

        // Stored "x1,y1,x2,y2" (0-1000 of the tile) -> fractions [x1,y1,x2,y2], or null if it makes no sense.
        private static double[] FractionsOf(string stored)
        {
            if (string.IsNullOrWhiteSpace(stored)) return null;
            string[] parts = stored.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 4) return null;
            double[] v = new double[4];
            for (int i = 0; i < 4; i++)
            {
                double d;
                if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out d)) return null;
                v[i] = Math.Min(Math.Max(d / 1000.0, 0), 1);
            }
            return (v[2] > v[0] && v[3] > v[1]) ? v : null;
        }

        // Fractions from the screen -> "x1,y1,x2,y2" on the 0-1000 scale, at most 1 decimal; null when the
        // box is not four numbers, or is smaller than MinBoxSide once clamped to the tile.
        private static string StoredBoxOf(JArray box)
        {
            if (box == null || box.Count != 4) return null;
            double[] v = new double[4];
            for (int i = 0; i < 4; i++)
            {
                double d;
                if (!double.TryParse(box[i].ToStr(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) || double.IsNaN(d) || double.IsInfinity(d)) return null;
                v[i] = Math.Min(Math.Max(d, 0), 1);
            }
            double x1 = Math.Min(v[0], v[2]), x2 = Math.Max(v[0], v[2]);
            double y1 = Math.Min(v[1], v[3]), y2 = Math.Max(v[1], v[3]);
            if (x2 - x1 < MinBoxSide || y2 - y1 < MinBoxSide) return null;
            return string.Join(",", new[] { x1, y1, x2, y2 }.Select(x => Math.Round(x * 1000, 1).ToString("0.#", CultureInfo.InvariantCulture)));
        }

        #endregion

        #region "Lookups and small helpers"

        private JObject GetHeader(string comp, string docType, string deptCode, string runNo)
        {
            // The base table, not the designer's SV_ view: a SELECT * view doesn't pick up new columns
            // until sp_refreshview is run.
            return DB.GetARow(
                "SELECT * FROM %<:DBOWNER>TRN_LABEL WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s",
                comp, docType, deptCode, runNo);
        }

        private List<JObject> GetTiles(string comp, string docType, string deptCode, string runNo)
        {
            JArray rows = DB.GetRows(
                "SELECT LINE_NO, TILE_ROW, TILE_COL, X0, Y0, TILE_W, TILE_H, IMG_PATH, TILE_STS, REMARKS, AI_BOX_CNT, CHK_BY " +
                "FROM %<:DBOWNER>TRN_LABEL_DETL WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s ORDER BY LINE_NO",
                comp, docType, deptCode, runNo);
            return rows == null ? new List<JObject>() : rows.OfType<JObject>().ToList();
        }

        private List<JObject> GetBoxes(string comp, string docType, string deptCode, string runNo)
        {
            JArray rows = DB.GetRows(
                "SELECT LINE_NO, TILE_NO, CLS_CODE, BOX, SRC, RSRV_CHAR_1, RSRV_CHAR_2, RSRV_CHAR_3 FROM %<:DBOWNER>TRN_LABEL_BOX " +
                "WHERE COMP_CODE = %s AND DOC_TYPE = %s AND DEPT_CODE = %s AND RUN_NO = %s ORDER BY LINE_NO",
                comp, docType, deptCode, runNo);
            return rows == null ? new List<JObject>() : rows.OfType<JObject>().ToList();
        }

        // The photo's boxes in use (a left-out box doesn't count) - the "boxes" of its progress.
        private int CountBoxes(string comp, string docType, string deptCode, string runNo)
        {
            return DB.GetAValue(
                "SELECT COUNT(*) FROM %<:DBOWNER>TRN_LABEL_BOX b WHERE b.COMP_CODE = %s AND b.DOC_TYPE = %s AND b.DEPT_CODE = %s AND b.RUN_NO = %s AND " + InUseSql,
                comp, docType, deptCode, runNo).ToInt();
        }

        // "6 / 42 · 37 boxes": tiles done (anything but TO_DO, so NO_PLANTS counts) of all tiles, and boxes.
        private static string ProgressText(List<JObject> tiles, int boxes)
        {
            int done = tiles.Count(t => NormTileStatus(t["TILE_STS"].ToStr()) != T_TO_DO);
            return done + " / " + tiles.Count + " · " + boxes + (boxes == 1 ? " box" : " boxes");
        }

        private static string NormStatus(string s)
        {
            s = (s ?? "").Trim().ToUpperInvariant();
            return (s == STS_IN_PROGRESS || s == STS_DONE) ? s : STS_TO_DO;
        }

        private static string NormTileStatus(string s)
        {
            s = (s ?? "").Trim().ToUpperInvariant();
            return (s == T_HAS_BOXES || s == T_NO_OBJECTS || s == T_NO_PLANTS) ? s : T_TO_DO;
        }

        private static string NormSrc(string s)
        {
            s = (s ?? "").Trim().ToUpperInvariant();
            return (s == SRC_AI || s == SRC_AI_EDIT) ? s : SRC_PERSON;
        }

        // Plain text, kept as typed: control characters out (line breaks stay), trimmed, capped at the column size.
        private static string CleanRemark(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c == '\n' || c == '\t' || !char.IsControl(c)) sb.Append(c);
            }
            string text = sb.ToString().Replace("\r", "").Trim();
            return text.Length > MaxRemark ? text.Substring(0, MaxRemark) : text;
        }

        // These functions catch their errors so they can answer with a message, which means the platform
        // never sees them; they are written to its error log here instead. ScreenService.WriteLog does the
        // same but is newer than the template DLLs this project compiles against.
        private void LogError(string function, Exception ex)
        {
            try
            {
                new ErrorLog().Log(new JObject
                {
                    ["Source"] = GetType().FullName + "." + function,
                    ["Success"] = false,
                    ["ExceptionMessage"] = ex.Message,
                    ["Exception"] = ex.ToString(),
                    ["CreatedDate"] = DateTime.Now
                });
            }
            catch { }   // logging must never turn an answer into a failure
        }

        // Column widths: SUBMIT_ID 20, USER_LOG / CREA_BY 30, CHK_BY 50. A longer id would fail the whole statement.
        private static string Fit(string s, int max)
        {
            s = s ?? "";
            return s.Length > max ? s.Substring(0, max) : s;
        }

        #endregion
    }
}
