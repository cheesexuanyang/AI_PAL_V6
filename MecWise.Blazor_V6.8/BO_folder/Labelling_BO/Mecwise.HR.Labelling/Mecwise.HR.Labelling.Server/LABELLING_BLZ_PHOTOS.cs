#region "Imports"
using MecWise.Blazor.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
#endregion

namespace Mecwise.HR.Labelling.Server
{
    // Get photos ready: the Agent page's first tab (step 3 of the agent plan, 23 Oct 2026). SPEC.md, "Get photos ready".
    //
    // What the user did in the Azure portal, now from MecWise, one batch at a time: start the filter run, check what it
    // decided (put a photo it left out back, take one it kept out), start the label run for some of the photos - with
    // GPT's boxes or tiles only. MecWise leaves an order in orders/photos/ and rings the doorbell (the queue
    // photo-orders); the photo job (tools\tiling_job.py --orders, tiling_job/7) runs it and keeps
    // orders/photos/status/<order file> up to date, which is how this tab follows it. The check is kept in
    // filterimages/<UC>/<batch>/_review/check.json, which both label runs honour: nothing here moves or deletes a photo.
    // Uploading stays in the portal: a batch shows up here once raw/<UC>/<batch>/ has photos, and leaves once every
    // photo to label is labelled (Bring into Labelling, on New, takes it from there).
    public partial class LABELLING_BLZ
    {
        const string RawPrefix = "raw/";
        const string FilterPrefix = "filterimages/";
        const string ReviewFolder = "_review/";
        const string FilterSummaryFile = "filter.json";
        const string CheckFile = "check.json";
        const string ThumbsFolder = "thumbs/";
        const string NotesFolder = "notes/";
        const string PhotoOrdersPrefix = "orders/photos/";
        const string PhotoStatusPrefix = "orders/photos/status/";
        const string PhotoQueue = "photo-orders";
        const string PhotoOrderFormat = "mecwise-photo-order/1";
        const string PhotoCheckFormat = "mecwise-photo-check/1";
        // MaxPhotosPerRun (100, the settings' limit) is also tiling_job.MAX_ORDER_PHOTOS
        const int DefaultPhotosPerRun = 20;                 // the row's "Label at most this many photos per run", when unset
        const int PhotoOrderMissedMinutes = 5;               // the job takes an order within about 30 seconds
        const int PhotoRunStaleMinutes = 30;                 // a run whose status hasn't moved this long has stopped
        const double FilterCostPerPhoto = 0.002;             // what a photo has cost so far (19 Oct: $0.06 for 30 photos)
        const double LabelCostPerPhoto = 0.25;               // with GPT's boxes (19 Oct: $5.64 for 23 photos)
        const double WholeCostPerPhoto = 0.01;               // a photo kept whole: one GPT look (a 640 px tile cost ~$0.005, 26 Oct)
        const double LabelMinutesPerPhoto = 1.0, TilesMinutesPerPhoto = 0.2, FilterSecondsPerPhoto = 3.0;
        const double WholeMinutesPerPhoto = 0.2;             // one GPT look a photo instead of ~42
        // Several AIs (the 3-AI build, 16 Nov 2026): a photo's cost and time follow its AIs (PhotoEstimate). A zoomed AI
        // asks 4 times a tile; the job asks 32 at a time (tiling_job --ai-workers), each call about 20 seconds - the first
        // 3-AI run on 16 Nov: one PADDY photo of 42 tiles, 378 calls, $1.29, about 4 minutes from the press.
        const double DefaultTilesPerPhoto = 42, AiCallSeconds = 20, AiCallsAtOnce = 32;
        static readonly Regex PhotoStepPattern = new Regex("^(filter|label)_([0-9]{14})\\.json$");

        /// <summary>
        /// The Get photos ready tab: a use case's batches that still have work, each with its photos and what has
        /// happened to them. Needs S; the buttons need I (readOnly says so).
        ///   out: ok, message, readOnly, useCase, folder (the use case's folder in raw/), filterOn, gptBoxes,
        ///        photosPerRun (the agent row's), maxPerRun, estimate {filterPerPhoto, labelPerPhoto, labelMinutes,
        ///        tilesMinutes}, batches [{batch, photos, stage (uploaded | filtering | check | labelling | ready),
        ///        filtered, kept, dropped, putBack, takenOut, toLabel, labelled, left, spent, question,
        ///        run {state (waiting | running | finished | failed), step, done, total, current, message, at, late},
        ///        items [{file, stem, gpt (kept | dropped | checking | ""), note, putBack, takenOut, toLabel,
        ///        labelled}]}], newest batch first
        /// </summary>
        public JObject GetPhotoBatches(string compCode, string useCase)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["readOnly"] = true, ["batches"] = new JArray() };
            try
            {
                if (!HasRight('S'))
                {
                    result["message"] = "You do not have access to labelling.";
                    return result;
                }
                result["readOnly"] = !HasRight('I');
                string uc = (useCase ?? "").Trim().ToUpperInvariant();
                if (!UseCaseFolderPattern.IsMatch(uc))
                {
                    result["message"] = "Pick a use case first.";
                    return result;
                }
                result["useCase"] = uc;

                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                PhotoSettings set = ReadPhotoSettings(cloud, CompFor(compCode), uc);
                result["filterOn"] = set.FilterOn;
                result["gptBoxes"] = set.GptBoxes;
                result["cut"] = set.Whole ? "whole" : "tiles";
                result["photosPerRun"] = set.PhotosPerRun;
                result["maxPerRun"] = MaxPhotosPerRun;
                result["estimate"] = PhotoEstimate(cloud, set);
                // who draws the first boxes, for the tab's words ("GPT, Gemini 4 Argon and Qwen 3.8 Flash draw first boxes")
                result["ais"] = new JArray(set.Ais.OfType<JObject>().Select(a => AiName(a["model"].ToStr())));

                string folder = RawFolderOf(cloud, uc);
                result["folder"] = folder ?? uc;
                if (folder == null)
                {
                    result["ok"] = true;
                    return result;
                }
                List<string> waiting = cloud.Files(PhotoOrdersPrefix).Where(f => f.IndexOf('/') < 0).ToList();
                List<string> statuses = cloud.Files(PhotoStatusPrefix).Where(f => f.IndexOf('/') < 0).ToList();
                JArray batches = new JArray();
                foreach (string batch in cloud.Folders(RawPrefix + folder + "/").Where(b => BatchPattern.IsMatch(b))
                                              .OrderByDescending(b => b, StringComparer.OrdinalIgnoreCase))
                {
                    PhotoBatch pb = ReadPhotoBatch(cloud, folder, batch, set, waiting, statuses);
                    if (pb != null && !pb.Finished) batches.Add(pb.ToJson());
                }
                result["batches"] = batches;
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("GetPhotoBatches", ex);
                result["message"] = "The batches could not be read: " + CleanMessage(ex) + ".";
            }
            return result;
        }

        /// <summary>
        /// Thumbnails for the cards of a batch, for up to 8 photos: from the filter run's small pictures when they are
        /// there, else from the label run's preview, else from the photo in raw/ itself (slower, so they fill in as they
        /// come). filesJson: ["photo.jpg", ...]. out: ok, message, thumbs [{file, thumb (a JPEG data URI)}].
        /// </summary>
        public JObject GetPhotoThumbs(string compCode, string useCase, string batch, string filesJson)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["thumbs"] = new JArray() };
            try
            {
                if (!HasRight('S'))
                {
                    result["message"] = "You do not have access to labelling.";
                    return result;
                }
                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                string folder = RawFolderOf(cloud, (useCase ?? "").Trim());
                List<string> files = PhotoFilesAsked(filesJson, MaxThumbsPerCall);
                batch = (batch ?? "").Trim();
                if (folder == null || !BatchPattern.IsMatch(batch) || files == null)
                {
                    result["message"] = "That batch or photo name is not valid.";
                    return result;
                }
                JObject[] made = new JObject[files.Count];
                Exception[] failed = new Exception[files.Count];
                Parallel.For(0, files.Count, new ParallelOptions { MaxDegreeOfParallelism = CloudParallel }, k =>
                {
                    try
                    {
                        string file = files[k];
                        Shrunk thumb = ThumbStore.GetOrMake(cloud.ContainerUrl + "/" + RawPrefix + folder + "/" + batch + "/" + file,
                                                            () => MakePhotoThumb(cloud, folder, batch, file));
                        if (thumb != null) made[k] = new JObject { ["file"] = file, ["thumb"] = JpegDataUri(thumb.Jpeg) };
                    }
                    catch (Exception ex)
                    {
                        failed[k] = ex;
                    }
                });
                foreach (Exception ex in failed.Where(x => x != null)) LogError("GetPhotoThumbs", ex);
                result["thumbs"] = new JArray(made.Where(x => x != null));
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("GetPhotoThumbs", ex);
                result["message"] = "The thumbnails could not be read: " + CleanMessage(ex);
            }
            return result;
        }

        /// <summary>
        /// The big picture of one photo of a batch (at most 600 x 450), from the photo in raw/, while the mouse is on its
        /// card. out: ok, message, picture (a JPEG data URI), width, height.
        /// </summary>
        public JObject GetPhotoPicture(string compCode, string useCase, string batch, string file)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["picture"] = "", ["width"] = 0, ["height"] = 0 };
            try
            {
                if (!HasRight('S'))
                {
                    result["message"] = "You do not have access to labelling.";
                    return result;
                }
                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                string folder = RawFolderOf(cloud, (useCase ?? "").Trim());
                batch = (batch ?? "").Trim();
                file = (file ?? "").Trim();
                if (folder == null || !BatchPattern.IsMatch(batch) || !RawPhotoName(file))
                {
                    result["message"] = "That batch or photo name is not valid.";
                    return result;
                }
                string name = RawPrefix + folder + "/" + batch + "/" + file;
                Shrunk picture = PictureStore.GetOrMake(cloud.ContainerUrl + "/" + name, () =>
                {
                    byte[] photo = cloud.Get(name);
                    return photo != null && photo.Length <= MaxPhotoBytes ? Shrink(photo, PictureWidth, PictureHeight, 0, PictureQuality) : null;
                });
                if (picture == null)
                {
                    result["message"] = file + " could not be read from the cloud.";
                    return result;
                }
                result["picture"] = JpegDataUri(picture.Jpeg);
                result["width"] = picture.W;
                result["height"] = picture.H;
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("GetPhotoPicture", ex);
                result["message"] = "The photo could not be read: " + CleanMessage(ex);
            }
            return result;
        }

        /// <summary>
        /// Your check: the photos the filter left out that are to be labelled after all (putBackJson) and the ones it kept
        /// that are not (takenOutJson), as the whole new list each time - kept in
        /// filterimages/<UC>/<batch>/_review/check.json. A labelled photo can't change any more. Needs I.
        ///   out: ok, message, putBack [files], takenOut [files]
        /// </summary>
        public JObject SavePhotoCheck(string compCode, string useCase, string batch, string putBackJson, string takenOutJson)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["putBack"] = new JArray(), ["takenOut"] = new JArray() };
            try
            {
                if (!HasRight('I'))
                {
                    result["message"] = "You do not have permission to change the photos to label.";
                    return result;
                }
                List<string> putBack = PhotoFilesAsked(putBackJson, 10000, true), takenOut = PhotoFilesAsked(takenOutJson, 10000, true);
                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                string uc = (useCase ?? "").Trim().ToUpperInvariant();
                string folder = RawFolderOf(cloud, uc);
                batch = (batch ?? "").Trim();
                if (folder == null || !BatchPattern.IsMatch(batch) || putBack == null || takenOut == null)
                {
                    result["message"] = "That batch or photo name is not valid.";
                    return result;
                }
                PhotoSettings set = ReadPhotoSettings(cloud, CompFor(compCode), uc);
                PhotoBatch pb = ReadPhotoBatch(cloud, folder, batch, set, new List<string>(), new List<string>());
                if (pb == null)
                {
                    result["message"] = "raw/" + folder + "/" + batch + "/ isn't in the cloud any more.";
                    return result;
                }
                if (set.FilterOn && !pb.Filtered)
                {
                    result["message"] = "Filter the photos first: there is nothing to check yet.";
                    return result;
                }
                string trouble = CheckTrouble(pb, putBack, takenOut);
                if (trouble.Length > 0)
                {
                    result["message"] = trouble;
                    return result;
                }

                JObject doc = new JObject
                {
                    ["format"] = PhotoCheckFormat,
                    ["put_back"] = new JArray(putBack.OrderBy(f => f, StringComparer.OrdinalIgnoreCase)),
                    ["taken_out"] = new JArray(takenOut.OrderBy(f => f, StringComparer.OrdinalIgnoreCase)),
                    ["by"] = CallerUserId,
                    ["site"] = SiteName(),
                    ["at"] = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                };
                string name = CheckFileName(folder, batch), etag, ignored;
                byte[] data = Encoding.UTF8.GetBytes(doc.ToString(Formatting.Indented));
                bool saved = cloud.Get(name, out etag) == null ? cloud.TryCreate(name, data, out ignored) : cloud.TryReplace(name, data, etag, out ignored);
                if (!saved)
                {
                    result["message"] = "Someone changed this batch's check a moment ago. Look again, then change it.";
                    return result;
                }
                result["putBack"] = doc["put_back"];
                result["takenOut"] = doc["taken_out"];
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("SavePhotoCheck", ex);
                result["message"] = "The check could not be saved: " + CleanMessage(ex) + ".";
            }
            return result;
        }

        /// <summary>
        /// Filter or Label: an order for the photo job and its doorbell. step "filter" (the whole batch) or "label"
        /// (filesJson: this run's photos, at most 100, each one to label and not labelled yet; preLabel "gpt" for GPT's
        /// boxes, "none" for tiles only). One run per batch at a time: while one waits or works, a second is refused - and
        /// an order the job hasn't taken after 5 minutes rings the doorbell again instead. Needs I.
        ///   out: ok, message, order, rang
        /// </summary>
        public JObject StartPhotoRun(string compCode, string useCase, string batch, string step, string filesJson, string preLabel)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["order"] = "", ["rang"] = false };
            try
            {
                if (!HasRight('I'))
                {
                    result["message"] = "You do not have permission to start a run in the cloud.";
                    return result;
                }
                step = (step ?? "").Trim().ToLowerInvariant();
                preLabel = (preLabel ?? "").Trim().ToLowerInvariant();
                if (step != "filter" && step != "label")
                {
                    result["message"] = "Unknown step.";
                    return result;
                }
                if (step == "label" && preLabel != "gpt" && preLabel != "none")
                {
                    result["message"] = "Pick With AI boxes or No AI boxes.";
                    return result;
                }
                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                string uc = (useCase ?? "").Trim().ToUpperInvariant();
                string folder = RawFolderOf(cloud, uc);
                batch = (batch ?? "").Trim();
                if (folder == null || !BatchPattern.IsMatch(batch))
                {
                    result["message"] = "That batch is not valid.";
                    return result;
                }
                PhotoSettings set = ReadPhotoSettings(cloud, CompFor(compCode), uc);
                List<string> waiting = cloud.Files(PhotoOrdersPrefix).Where(f => f.IndexOf('/') < 0).ToList();
                List<string> statuses = cloud.Files(PhotoStatusPrefix).Where(f => f.IndexOf('/') < 0).ToList();
                PhotoBatch pb = ReadPhotoBatch(cloud, folder, batch, set, waiting, statuses);
                if (pb == null)
                {
                    result["message"] = "raw/" + folder + "/" + batch + "/ isn't in the cloud any more.";
                    return result;
                }

                // one run per batch at a time; an order the job never took is rung for again instead
                if (pb.Run != null && pb.Run.State == "waiting")
                {
                    if (!pb.Run.Late)
                    {
                        result["message"] = "A " + pb.Run.Step + " run of this batch is already waiting for the cloud. It starts within about a minute.";
                        return result;
                    }
                    cloud.PutQueueMessage(PhotoQueue, PhotoOrdersPrefix + pb.Run.Order);
                    result["order"] = PhotoOrdersPrefix + pb.Run.Order;
                    result["rang"] = true;
                    result["ok"] = true;
                    result["message"] = "The cloud hadn't started the " + pb.Run.Step + " run yet, so it was woken again.";
                    return result;
                }
                if (pb.Run != null && pb.Run.State == "running")
                {
                    result["message"] = "The " + pb.Run.Step + " run of this batch is still going (" + pb.Run.Done + " of " + pb.Run.Total +
                                        "). Wait for it to finish.";
                    return result;
                }
                if (pb.Finished)
                {
                    result["message"] = "Every photo of this batch is already labelled. Bring them in with + New.";
                    return result;
                }

                JArray photos = null;
                if (step == "filter")
                {
                    if (!set.FilterOn)
                    {
                        result["message"] = uc + " has the photo filter off: label the photos straight away.";
                        return result;
                    }
                    if (pb.Filtered)
                    {
                        result["message"] = "This batch is already filtered.";
                        return result;
                    }
                }
                else
                {
                    if (set.FilterOn && !pb.Filtered)
                    {
                        result["message"] = "Filter the photos first.";
                        return result;
                    }
                    List<string> files = PhotoFilesAsked(filesJson, MaxPhotosPerRun);
                    if (files == null)
                    {
                        result["message"] = "Tick between 1 and " + MaxPhotosPerRun + " photos to label.";
                        return result;
                    }
                    HashSet<string> open = new HashSet<string>(pb.Items.Where(i => i.ToLabel && !i.Labelled).Select(i => i.File), StringComparer.Ordinal);
                    List<string> wrong = files.Where(f => !open.Contains(f)).ToList();
                    if (wrong.Count > 0)
                    {
                        result["message"] = Plural(wrong.Count, "photo isn't", "photos aren't") + " to label any more (" + string.Join(", ", wrong.Take(3)) +
                                            (wrong.Count > 3 ? ", ..." : "") + "). Look again.";
                        return result;
                    }
                    photos = new JArray(files);
                }

                DateTime utc = DateTime.UtcNow;
                JObject order = new JObject
                {
                    ["format"] = PhotoOrderFormat,
                    ["step"] = step,
                    ["use_case"] = uc,
                    ["use_case_folder"] = folder,
                    ["batch"] = batch,
                    ["by"] = CallerUserId,
                    ["site"] = SiteName(),
                    ["company"] = CompFor(compCode),
                    ["at"] = utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)
                };
                if (photos != null)
                {
                    order["photos"] = photos;
                    order["pre_label"] = preLabel;
                }
                string orderName = PhotoOrdersPrefix + folder + "_" + batch + "_" + step + "_" + utc.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + ".json";
                string ignored;
                if (!cloud.TryCreate(orderName, Encoding.UTF8.GetBytes(order.ToString(Formatting.Indented)), out ignored))
                {
                    result["message"] = "An order for this batch was made a moment ago. Wait a minute, then try again.";
                    return result;
                }
                result["order"] = orderName;
                try
                {
                    cloud.PutQueueMessage(PhotoQueue, orderName);
                    result["rang"] = true;
                    result["message"] = step == "filter"
                        ? "The filter run is on its way: GPT checks " + Plural(pb.Photos, "photo", "photos") + ". It starts within about a minute."
                        : (preLabel == "gpt" ? "The label run is on its way: " + Plural(photos.Count, "photo", "photos") + " with the AIs' boxes"
                                             : "The run is on its way: " + Plural(photos.Count, "photo", "photos") + " to send to Labelling, no AI boxes") +
                          ". It starts within about a minute.";
                }
                catch (Exception ex)
                {
                    LogError("StartPhotoRun (doorbell)", ex);
                    result["message"] = "The order is saved, but the cloud could not be woken (" + CleanMessage(ex) + "). Press the button again in a few minutes.";
                }
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("StartPhotoRun", ex);
                result["message"] = "The run could not be started: " + CleanMessage(ex) + ".";
            }
            return result;
        }

        /// <summary>
        /// How one run is getting on, by its order's file name (a batch's run.order in GetPhotoBatches), for the message
        /// when it finishes - also once its batch has left the tab, and after the Agent page has closed. Needs S.
        ///   out: ok, message, state (waiting | running | finished | failed | gone), step, done, total, kept, dropped,
        ///        cost, text (the job's own line)
        /// </summary>
        public JObject GetPhotoRunStatus(string compCode, string order)
        {
            JObject result = new JObject { ["ok"] = false, ["message"] = "", ["state"] = "gone" };
            try
            {
                if (!HasRight('S'))
                {
                    result["message"] = "You do not have access to labelling.";
                    return result;
                }
                order = (order ?? "").Trim();
                Match m = Regex.Match(order, "^[A-Za-z0-9_-]{1,10}_.+_(filter|label)_[0-9]{14}\\.json$");
                if (!m.Success || order.IndexOfAny(new[] { '/', '\\' }) >= 0 || order.Length > 200)
                {
                    result["message"] = "That run is not valid.";
                    return result;
                }
                string why;
                CloudStore cloud = CloudStore.Open(out why);
                if (cloud == null)
                {
                    result["message"] = why;
                    return result;
                }
                result["step"] = m.Groups[1].Value;
                JObject st = ParseJson(cloud.Get(PhotoStatusPrefix + order));
                if (st == null)
                {
                    // the job takes the order (deletes it) a moment before it writes the first status: a young order
                    // with neither is being taken, not gone (26 Oct 2026: "gone" dropped the run's message silently)
                    DateTime made;
                    bool young = DateTime.TryParseExact(order.Substring(order.Length - 19, 14), "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                                                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out made)
                                 && DateTime.UtcNow - made < TimeSpan.FromMinutes(10);
                    result["state"] = young || cloud.Get(PhotoOrdersPrefix + order) != null ? "waiting" : "gone";
                    result["ok"] = true;
                    return result;
                }
                string state = st["state"].ToStr();
                DateTime updated = StatusTime(st["updated"]);
                if (state == "running" && updated != DateTime.MinValue && DateTime.UtcNow - updated > TimeSpan.FromMinutes(PhotoRunStaleMinutes))
                {
                    state = "failed";
                    st["message"] = "no news from the cloud for " + PhotoRunStaleMinutes + " minutes";
                }
                result["state"] = state == "running" || state == "finished" || state == "failed" ? state : "failed";
                result["done"] = st["done"].ToInt();
                result["total"] = st["total"].ToInt();
                result["kept"] = st["kept"] == null || st["kept"].Type == JTokenType.Null ? -1 : st["kept"].ToInt();
                result["dropped"] = st["dropped"] == null || st["dropped"].Type == JTokenType.Null ? -1 : st["dropped"].ToInt();
                result["cost"] = Math.Round(PhotoNum(st["cost_usd"]), 4);
                result["text"] = st["message"].ToStr();
                result["ok"] = true;
            }
            catch (Exception ex)
            {
                LogError("GetPhotoRunStatus", ex);
                result["message"] = "The run could not be read: " + CleanMessage(ex) + ".";
            }
            return result;
        }

        #region "Get photos ready: reading a batch"

        private sealed class PhotoSettings
        {
            public string UseCase;
            public bool FilterOn, GptBoxes, Whole;      // Whole: "Cut photos into tiles" off (26 Oct 2026)
            public int PhotosPerRun;
            public string Question;
            public JArray Ais = GptOnlyAis();           // which AIs draw first boxes (the cloud file's "ais", 16 Nov 2026)
        }

        private sealed class PhotoRun
        {
            public string State, Step, Order, Current, Message, At;
            public int Done, Total;
            public bool Late;                     // waiting longer than the job ever takes: its doorbell was missed
            public double Cost;

            public JObject ToJson()
            {
                return new JObject
                {
                    ["state"] = State, ["step"] = Step, ["done"] = Done, ["total"] = Total, ["current"] = Current ?? "",
                    ["message"] = Message ?? "", ["at"] = At ?? "", ["late"] = Late, ["cost"] = Math.Round(Cost, 4),
                    ["order"] = Order ?? ""
                };
            }
        }

        private sealed class PhotoItem
        {
            public string File, Stem, Gpt = "", Note = "";
            public bool PutBack, TakenOut, ToLabel, Labelled;
        }

        private sealed class PhotoBatch
        {
            public string Batch, Stage, Question;
            public int Photos;
            public bool Filtered, Finished;
            public double Spent;
            public PhotoRun Run;
            public List<PhotoItem> Items = new List<PhotoItem>();

            public JObject ToJson()
            {
                int toLabel = Items.Count(i => i.ToLabel), labelled = Items.Count(i => i.ToLabel && i.Labelled);
                return new JObject
                {
                    ["batch"] = Batch, ["photos"] = Photos, ["stage"] = Stage, ["filtered"] = Filtered,
                    ["kept"] = Items.Count(i => i.Gpt == "kept"), ["dropped"] = Items.Count(i => i.Gpt == "dropped"),
                    ["putBack"] = Items.Count(i => i.PutBack), ["takenOut"] = Items.Count(i => i.TakenOut),
                    ["toLabel"] = toLabel, ["labelled"] = labelled, ["left"] = toLabel - labelled,
                    ["spent"] = Math.Round(Spent, 2), ["question"] = Question ?? "",
                    ["run"] = Run == null ? null : Run.ToJson(),
                    ["items"] = new JArray(Items.Select(i => new JObject
                    {
                        ["file"] = i.File, ["stem"] = i.Stem, ["gpt"] = i.Gpt, ["note"] = i.Note, ["putBack"] = i.PutBack,
                        ["takenOut"] = i.TakenOut, ["toLabel"] = i.ToLabel, ["labelled"] = i.Labelled
                    }))
                };
            }
        }

        // The use case's settings for the tab: the photo filter and GPT's boxes as the cloud job will see them
        // (config/<UC>.json; without one, the agent row's), and the row's photos per run.
        private PhotoSettings ReadPhotoSettings(CloudStore cloud, string comp, string uc)
        {
            PhotoSettings set = new PhotoSettings { UseCase = uc, FilterOn = false, GptBoxes = true, PhotosPerRun = DefaultPhotosPerRun, Question = "" };
            JArray rows;
            JObject row = null;
            if (TrainRows(comp).TryGetValue(uc, out rows)) row = rows.OfType<JObject>().FirstOrDefault();
            if (row != null)
            {
                int per = row["photosPerRun"].ToStr().Length > 0 ? FormInt(row["photosPerRun"]) : DefaultPhotosPerRun;
                set.PhotosPerRun = per >= 1 && per <= MaxPhotosPerRun ? per : DefaultPhotosPerRun;
                set.FilterOn = row["filterOn"].ToBool();
                set.GptBoxes = row["gptBoxes"] == null || row["gptBoxes"].Type == JTokenType.Null || row["gptBoxes"].ToBool();
                set.Whole = CutOf(row["cut"]) == "whole";
            }
            JObject cfg = ParseJson(cloud.Get("config/" + uc + ".json"));
            if (cfg != null)
            {
                set.Question = cfg["photo_check"].ToStr().Trim();
                set.FilterOn = set.Question.Length > 0;
                set.GptBoxes = !string.Equals(cfg["pre_label"].ToStr().Trim(), "none", StringComparison.OrdinalIgnoreCase);
                set.Whole = CutOf(cfg["cut"]) == "whole";
                set.Ais = AisOf(cfg["ais"]);
            }
            return set;
        }

        // What a photo costs and takes, from the use case's last filtered and last labelled batches when there are
        // any (else what PADDY's have cost).
        private JObject PhotoEstimate(CloudStore cloud, PhotoSettings set)
        {
            // a photo kept whole is one GPT look instead of one per tile (about 42 for a drone photo): its own starting figure
            double filter = FilterCostPerPhoto, label = set.Whole ? WholeCostPerPhoto : LabelCostPerPhoto;
            double minutes = set.Whole ? WholeMinutesPerPhoto : LabelMinutesPerPhoto, tilesPerPhoto = 0;
            try
            {
                string folder = RawFolderOf(cloud, set.UseCase);
                if (folder != null)
                {
                    foreach (string batch in cloud.Folders(FilterPrefix + folder + "/").OrderByDescending(b => b, StringComparer.OrdinalIgnoreCase).Take(3))
                    {
                        JObject f = ParseJson(cloud.Get(FilterPrefix + folder + "/" + batch + "/" + ReviewFolder + FilterSummaryFile));
                        int n = f == null ? 0 : (f["kept"] as JArray ?? new JArray()).Count + (f["dropped"] as JArray ?? new JArray()).Count;
                        if (n > 0 && f["cost_usd"].ToStr().Length > 0) { filter = Math.Max(0.0005, PhotoNum(f["cost_usd"]) / n); break; }
                    }
                    foreach (string batch in cloud.Folders(CloudPrefix + folder + "/").OrderByDescending(b => b, StringComparer.OrdinalIgnoreCase).Take(5))
                    {
                        JObject d = ParseJson(cloud.Get(CloudPrefix + folder + "/" + batch + "/" + CloudDoneFile));
                        JObject totals = d == null ? null : d["totals"] as JObject;
                        int n = totals == null ? 0 : totals["photos"].ToInt();
                        if (n > 0 && tilesPerPhoto == 0 && totals["tiles"].ToInt() > 0) tilesPerPhoto = (double)totals["tiles"].ToInt() / n;
                        if (n > 0 && d["pre_label"].ToStr() == "gpt" && PhotoNum(totals["cost_usd"]) > 0) { label = PhotoNum(totals["cost_usd"]) / n; break; }
                    }
                }
            }
            catch (Exception ex)
            {
                LogError("PhotoEstimate", ex);
            }
            // Several AIs (16 Nov 2026): the cost and time follow the AIs a photo is labelled with, not the last finished
            // batch's (GPT alone's until a whole 3-AI batch is done) - each AI's cost of a tile seen once or zoomed (AiModels,
            // today's prices) times the photo's tiles (the last batch's, else a drone photo's 42), and its calls' time.
            if (set.GptBoxes && !IsGptOnly(set.Ais))
            {
                double tiles = set.Whole ? 1 : (tilesPerPhoto > 0 ? tilesPerPhoto : DefaultTilesPerPhoto);
                double perTile = 0;
                int calls = 0;
                DateTime now = DateTime.UtcNow;
                foreach (JObject a in set.Ais.OfType<JObject>())
                {
                    bool zoom = FormBool(a["zoom"]);
                    perTile += (double)AiTileCost(a["model"].ToStr(), zoom, now);
                    calls += zoom ? 4 : 1;
                }
                label = perTile * tiles;
                minutes = Math.Max(WholeMinutesPerPhoto, calls * tiles * AiCallSeconds / AiCallsAtOnce / 60.0);
            }
            return new JObject
            {
                ["filterPerPhoto"] = Math.Round(filter, 4), ["labelPerPhoto"] = Math.Round(label, 3),
                ["labelMinutes"] = Math.Round(minutes, 2), ["tilesMinutes"] = TilesMinutesPerPhoto,
                ["filterSeconds"] = FilterSecondsPerPhoto
            };
        }

        // The use case's folder in raw/ as it is spelt there, or null when it has none (or the name isn't a use case's).
        private static string RawFolderOf(CloudStore cloud, string useCase)
        {
            useCase = (useCase ?? "").Trim();
            if (!UseCaseFolderPattern.IsMatch(useCase)) return null;
            return cloud.Folders(RawPrefix).FirstOrDefault(f => string.Equals(f, useCase, StringComparison.OrdinalIgnoreCase));
        }

        private static string CheckFileName(string folder, string batch)
        {
            return FilterPrefix + folder + "/" + batch + "/" + ReviewFolder + CheckFile;
        }

        // Everything the tab shows about one batch, read from the cloud. waiting / statuses: the names directly in
        // orders/photos/ and orders/photos/status/ (read once for all batches). Null when the batch has no photos.
        private PhotoBatch ReadPhotoBatch(CloudStore cloud, string folder, string batch, PhotoSettings set, List<string> waiting, List<string> statuses)
        {
            string raw = RawPrefix + folder + "/" + batch + "/";
            List<string> rawFiles = cloud.Files(raw).Where(f => f.IndexOf('/') < 0 && RawPhotoName(f))
                                         .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            if (rawFiles.Count == 0) return null;
            PhotoBatch pb = new PhotoBatch { Batch = batch, Photos = rawFiles.Count, Question = set.Question };

            // what the filter run decided, and the check
            string filterDir = FilterPrefix + folder + "/" + batch + "/";
            JObject summary = set.FilterOn ? ParseJson(cloud.Get(filterDir + ReviewFolder + FilterSummaryFile)) : null;
            pb.Filtered = summary != null;
            Dictionary<string, string[]> gpt = new Dictionary<string, string[]>(StringComparer.Ordinal);   // file -> [kept|dropped, note]
            if (summary != null)
            {
                foreach (JObject k in (summary["kept"] as JArray ?? new JArray()).OfType<JObject>()) gpt[k["file"].ToStr()] = new[] { "kept", k["note"].ToStr() };
                foreach (JObject d in (summary["dropped"] as JArray ?? new JArray()).OfType<JObject>()) gpt[d["file"].ToStr()] = new[] { "dropped", d["note"].ToStr() };
                pb.Spent += PhotoNum(summary["cost_usd"]);
            }
            JObject check = ParseJson(cloud.Get(CheckFileName(folder, batch)));
            HashSet<string> putBack = CheckList(check, "put_back"), takenOut = CheckList(check, "taken_out");
            HashSet<string> inFilter = set.FilterOn && pb.Filtered
                ? new HashSet<string>(cloud.Files(filterDir).Where(f => f.IndexOf('/') < 0 && RawPhotoName(f)), StringComparer.Ordinal)
                : new HashSet<string>(StringComparer.Ordinal);

            // labelled: the photos whose labels.json is there
            HashSet<string> labelled = new HashSet<string>(cloud.Files(CloudPrefix + folder + "/" + batch + "/")
                .Where(f => f.EndsWith("/" + CloudLabelsFile, StringComparison.Ordinal) && f.IndexOf('/') == f.LastIndexOf('/'))
                .Select(f => f.Substring(0, f.IndexOf('/'))), StringComparer.Ordinal);
            pb.Finished = cloud.Get(CloudPrefix + folder + "/" + batch + "/" + CloudDoneFile) != null;

            foreach (string file in rawFiles)
            {
                PhotoItem it = new PhotoItem { File = file, Stem = Path.GetFileNameWithoutExtension(SafePhotoName(file)) };
                string[] g;
                if (gpt.TryGetValue(file, out g)) { it.Gpt = g[0]; it.Note = g[1]; }
                if (!set.FilterOn)
                {
                    it.TakenOut = takenOut.Contains(file);
                    it.ToLabel = !it.TakenOut;
                }
                else if (pb.Filtered)
                {
                    it.PutBack = putBack.Contains(file) && !inFilter.Contains(file);
                    it.TakenOut = takenOut.Contains(file) && (inFilter.Contains(file) || it.PutBack);
                    it.ToLabel = (inFilter.Contains(file) || it.PutBack) && !takenOut.Contains(file);
                }
                it.Labelled = labelled.Contains(it.Stem);
                pb.Items.Add(it);
            }
            if (!pb.Finished && (!set.FilterOn || pb.Filtered) && !pb.Items.Any(i => i.ToLabel && !i.Labelled) && pb.Items.Any(i => i.Labelled))
            {
                pb.Finished = true;           // every photo to label is labelled (the job writes _done.json on its next look)
            }

            // the batch's runs: an order still waiting, else its newest status
            pb.Run = ReadPhotoRun(cloud, folder, batch, waiting, statuses, pb);
            if (pb.Run != null && pb.Run.Step == "filter" && pb.Run.State == "running" && set.FilterOn && !pb.Filtered)
            {
                // the filter's notes come one photo at a time: the cards show them as they come
                List<string> notes = cloud.Files(filterDir + ReviewFolder + NotesFolder).Where(f => f.EndsWith(".json", StringComparison.Ordinal)).ToList();
                JObject[] read = new JObject[notes.Count];
                Parallel.For(0, notes.Count, new ParallelOptions { MaxDegreeOfParallelism = CloudParallel },
                             k => read[k] = ParseJson(cloud.Get(filterDir + ReviewFolder + NotesFolder + notes[k])));
                Dictionary<string, JObject> byFile = read.Where(n => n != null).GroupBy(n => n["file"].ToStr()).ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
                foreach (PhotoItem it in pb.Items)
                {
                    JObject n;
                    if (byFile.TryGetValue(it.File, out n)) { it.Gpt = n["keep"].ToBool() ? "kept" : "dropped"; it.Note = n["note"].ToStr(); }
                    else it.Gpt = "checking";
                }
            }
            pb.Spent += statuses.Where(s => OwnRunFile(s, folder, batch) == "label").Select(s => ParseJson(cloud.Get(PhotoStatusPrefix + s)))
                                .Where(s => s != null).Sum(s => PhotoNum(s["cost_usd"]));

            int left = pb.Items.Count(i => i.ToLabel && !i.Labelled);
            pb.Stage = pb.Run != null && (pb.Run.State == "waiting" || pb.Run.State == "running")
                ? (pb.Run.Step == "filter" ? "filtering" : "labelling")
                : set.FilterOn && !pb.Filtered ? "uploaded"
                : pb.Items.Any(i => i.Labelled) ? "ready"
                : set.FilterOn ? "check" : "uploaded";
            return pb;
        }

        // An order of this batch still in orders/photos/ (waiting for the job), else the newest status of its runs.
        private PhotoRun ReadPhotoRun(CloudStore cloud, string folder, string batch, List<string> waiting, List<string> statuses, PhotoBatch pb)
        {
            DateTime utcNow = DateTime.UtcNow;
            string order = waiting.Where(w => OwnRunFile(w, folder, batch) != null).OrderBy(w => w, StringComparer.Ordinal).LastOrDefault();
            if (order != null)
            {
                DateTime at = RunFileTime(order);
                return new PhotoRun
                {
                    State = "waiting", Step = OwnRunFile(order, folder, batch), Order = order, At = UtcText(at),
                    Late = utcNow - at > TimeSpan.FromMinutes(PhotoOrderMissedMinutes),
                    Message = "Waiting for the cloud to start (within about a minute)."
                };
            }
            string newest = statuses.Where(s => OwnRunFile(s, folder, batch) != null)
                                    .OrderBy(s => RunFileTime(s)).ThenBy(s => s, StringComparer.Ordinal).LastOrDefault();
            if (newest == null) return null;
            JObject st = ParseJson(cloud.Get(PhotoStatusPrefix + newest));
            if (st == null) return null;
            DateTime updated = StatusTime(st["updated"]);
            PhotoRun run = new PhotoRun
            {
                State = st["state"].ToStr(), Step = OwnRunFile(newest, folder, batch), Order = newest, Done = st["done"].ToInt(),
                Total = st["total"].ToInt(), Current = st["current"].ToStr(), Message = st["message"].ToStr(),
                At = UtcText(updated), Cost = PhotoNum(st["cost_usd"])
            };
            if (run.State == "running" && updated != DateTime.MinValue && utcNow - updated > TimeSpan.FromMinutes(PhotoRunStaleMinutes))
            {
                run.State = "failed";
                run.Message = "The run stopped: no news from the cloud for " + PhotoRunStaleMinutes + " minutes. Press the button again; the photos already done are kept.";
            }
            if (run.State != "waiting" && run.State != "running" && run.State != "finished" && run.State != "failed") run.State = "failed";
            return run;
        }

        // "filter" / "label" when name is one of this batch's order or status files (<folder>_<batch>_<step>_<stamp>.json), else null.
        private static string OwnRunFile(string name, string folder, string batch)
        {
            string head = folder + "_" + batch + "_";
            if (!name.StartsWith(head, StringComparison.Ordinal)) return null;
            Match m = PhotoStepPattern.Match(name.Substring(head.Length));
            return m.Success ? m.Groups[1].Value : null;
        }

        private static DateTime RunFileTime(string name)
        {
            DateTime at;
            Match m = Regex.Match(name, "_([0-9]{14})\\.json$");
            return m.Success && DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                       DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out at) ? at : DateTime.MinValue;
        }

        private static string UtcText(DateTime utc)
        {
            return utc == DateTime.MinValue ? "" : utc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        }

        // A time in a status file, in UTC (MinValue when there is none). Json.NET reads an ISO time as a date, which it
        // may turn into local time, so both kinds are handled.
        private static DateTime StatusTime(JToken t)
        {
            if (t == null || t.Type == JTokenType.Null) return DateTime.MinValue;
            if (t.Type == JTokenType.Date)
            {
                DateTime d = (DateTime)t;
                return d.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(d, DateTimeKind.Utc) : d.ToUniversalTime();
            }
            DateTime parsed;
            return DateTime.TryParse(t.ToStr(), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed)
                ? parsed : DateTime.MinValue;
        }

        private static HashSet<string> CheckList(JObject check, string field)
        {
            return new HashSet<string>((check == null ? new JArray() : check[field] as JArray ?? new JArray())
                                       .Select(t => t.ToStr().Trim()).Where(f => f.Length > 0), StringComparer.Ordinal);
        }

        // What is wrong with a new check, "" when nothing: a photo put back must be one the filter left out, one taken out
        // one it kept (or one put back), neither may be labelled already, and a photo can't be both.
        private static string CheckTrouble(PhotoBatch pb, List<string> putBack, List<string> takenOut)
        {
            Dictionary<string, PhotoItem> items = pb.Items.ToDictionary(i => i.File, StringComparer.Ordinal);
            foreach (string f in putBack.Concat(takenOut))
            {
                PhotoItem it;
                if (!items.TryGetValue(f, out it)) return f + " isn't one of this batch's photos.";
                if (it.Labelled) return f + " is already labelled, so it can't change any more.";
            }
            string both = putBack.Intersect(takenOut, StringComparer.Ordinal).FirstOrDefault();
            if (both != null) return both + " can't be put back and taken out at once.";
            string notDropped = putBack.FirstOrDefault(f => items[f].Gpt == "kept");
            if (notDropped != null) return notDropped + " was kept by the filter: it is labelled anyway.";
            return "";
        }

        // A photo's thumbnail: the filter run's small picture, else the label run's preview, else the photo itself.
        private static Shrunk MakePhotoThumb(CloudStore cloud, string folder, string batch, string file)
        {
            string stem = Path.GetFileNameWithoutExtension(SafePhotoName(file));
            byte[] small = cloud.Get(FilterPrefix + folder + "/" + batch + "/" + ReviewFolder + ThumbsFolder + stem + ".jpg");
            Shrunk thumb = small != null ? Shrink(small, ThumbWidth, ThumbHeight, 0, ThumbQuality) : null;
            if (thumb != null) return thumb;
            byte[] preview = cloud.Get(CloudPrefix + folder + "/" + batch + "/" + stem + "/" + CloudPreviewFile);
            thumb = preview != null && preview.Length <= MaxPreviewBytes ? Shrink(preview, ThumbWidth, ThumbHeight, PreviewBarHeight, ThumbQuality) : null;
            if (thumb != null) return thumb;
            byte[] photo = cloud.Get(RawPrefix + folder + "/" + batch + "/" + file);
            return photo != null && photo.Length <= MaxPhotoBytes ? Shrink(photo, ThumbWidth, ThumbHeight, 0, ThumbQuality) : null;
        }

        // The photo files a screen sends, ["a.jpg", ...]: between 1 and max of them (0 allowed when allowNone), each a
        // .jpg / .jpeg name without a folder. Null when the list doesn't fit that.
        private static List<string> PhotoFilesAsked(string filesJson, int max, bool allowNone = false)
        {
            try
            {
                JArray list = JArray.Parse(string.IsNullOrWhiteSpace(filesJson) ? "[]" : filesJson);
                List<string> files = list.Select(t => t.Type == JTokenType.String ? ((string)t).Trim() : null).ToList();
                if (files.Any(f => f == null || !RawPhotoName(f))) return null;
                files = files.Distinct(StringComparer.Ordinal).ToList();
                if ((files.Count == 0 && !allowNone) || files.Count > max) return null;
                return files;
            }
            catch
            {
                return null;
            }
        }

        // A photo file name as uploaded to raw/<UC>/<batch>/: a .jpg or .jpeg, no folder, no control characters.
        private static bool RawPhotoName(string file)
        {
            if (string.IsNullOrEmpty(file) || file.Length > 200 || file.IndexOfAny(new[] { '/', '\\' }) >= 0 || file.Any(char.IsControl)) return false;
            string ext = Path.GetExtension(file).ToLowerInvariant();
            return ext == ".jpg" || ext == ".jpeg";
        }

        // A number from a cloud file's JSON (0 when it isn't one).
        private static double PhotoNum(JToken t)
        {
            double d;
            return t != null && double.TryParse(t.ToStr(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : 0;
        }

        // label_import.safe_name: the name the label run gives a photo's folder (letters, digits, . _ - kept; the rest _).
        private static string SafePhotoName(string name)
        {
            string keep = new string(Path.GetFileName(name ?? "").Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '_' || c == '-' ? c : '_').ToArray()).Trim('.', '_');
            if (keep.Length > 120) keep = keep.Substring(keep.Length - 120);
            return keep.Length > 0 ? keep : "photo.jpg";
        }

        #endregion
    }
}
