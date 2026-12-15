#region "Imports"
using MecWise.Blazor.Common;
using MecWise.Blazor.Components;
using Microsoft.JSInterop;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Linq;
using System.Threading.Tasks;
#endregion

namespace Mecwise.HR.Labelling.Client
{
    // Client side of the Tile Labelling screen (TRN_LABEL_BLZ). One record = one photo. The contract with
    // the server and the JavaScript is ..\SPEC.md.
    // Program ID on the form: Mecwise.HR.Labelling.Client.LABELLING_BLZ
    //
    // Fields on the screen (Form Builder):
    //   DOC_TYPE, DEPT_CODE, RUN_NO, IMG_NAME, USE_CASE, PROGRESS   read-only header fields
    //   LIT_LABEL   literal - TRN_LABEL_BLZ.js draws the photo, the tile editor, the panel and the tile list into it
    //
    // Who does what:
    //   server (Mecwise.HR.Labelling.Server)  reads the photo, its tiles and boxes, checks rights, saves
    //                                         tiles, works out the photo's status, edits the class list
    //   TRN_LABEL_BLZ.js                       draws the screen, keeps the labeller's work and decides what
    //                                         to save - every save goes through SaveTilesFromJs, one at a time
    //   this class                             the glue between the two, plus the title bar and the toasts
    //
    // Save is the title bar's own Save: ValidEntryAsync asks the JS to save everything (it marks nothing done:
    // only a tile's "Done" tick does, the user's call on 8 Oct 2026) and returns false, which stops the
    // platform's normal header save - the header is read-only here, and writing it back would undo the status
    // and progress the server keeps. The toast then says how far the photo is from training.
    //
    // There is no Submit (the user's call, as on the review screen): every save works the photo's status
    // out on the server - TO_DO, IN_PROGRESS, and DONE once every tile is ticked Done.
    //
    // Opened with New (the + New on the Labelling list), the screen has no photo: it is the "Labelling · Import &
    // export" page, tabs the user made with the Form Builder's Tab Field (SPEC.md "Import from cloud", "Export for
    // training" and "Training runs"):
    //   Import from the cloud   IMPORT_USE_CASE (OnChange ImportUseCaseChanged), LIT_IMPORT - brings new photos in
    //                           (step 4 of the training pipeline). The user's design of 19 Oct 2026: TRN_LABEL_BLZ.js
    //                           draws the folders, the open folder's photos to tick and the import summary into
    //                           LIT_IMPORT; its Import button calls ImportFromJs. (Until then: Folder and Image
    //                           dropdowns and an Import button.)
    //   Export for training     EXPORT_USE_CASE (OnChange ExportUseCaseChanged), BTN_EXPORT (OnClick
    //                           CloudExportClick), LIT_EXPORT - packs a use case's DONE photos into the next training
    //                           zip in the cloud (step 5)
    // The tabs are hidden when a photo is open, and the photo's header fields and LIT_LABEL are hidden in New.
    // Each photo on the Import tab shows a thumbnail, and the photo shows bigger while the mouse is on it (the user's
    // design of 14 Oct 2026): TRN_LABEL_BLZ.js draws the pictures this class fetches.
    //
    // The Agent page (step 2 of the agent plan, 22 Oct 2026, the user's design: a big popup): New's Agent button
    // (BTN_AGENT, OnClick AgentClick) opens this same form as a popup of itself (AgentPage), which shows the training
    // tabs - Get photos ready (LIT_PHOTOS; step 3), Build training set (the Export tab) and Train the model (Training
    // runs) - for a use case of the agents' Training data rows (AGENT_USE_CASE, OnChange AgentUseCaseChanged, from the
    // server's GetAgentUseCases), and ⚙ AI settings (BTN_AI_SETTINGS, OnClick AiSettingsClick) opens that use case's
    // agent row in the same popup, showing only its training settings; Return comes back. New itself keeps Import only.
    // The settings live on the agent row: Train the model takes its epochs from there. A form without BTN_AGENT (the
    // Form Builder steps not done yet) keeps every tab on New, as before.
    // Get photos ready (step 3, 23 Oct 2026): the use case's cloud batches with work left (GetPhotoBatches), drawn by
    // TRN_LABEL_BLZ.js into LIT_PHOTOS - Filter, the user's check (put back / take out) and Label with this run's photos,
    // with GPT's boxes or tiles only (PhotosRunFromJs / PhotosCheckFromJs). The server leaves an order for the cloud's
    // photo job and rings its doorbell; the tab follows the run. When the popup closes, New's Import tab looks again.
    public class LABELLING_BLZ : Screen
    {
        #region "Declare Variable"
        const string SERVER_ASM = "Mecwise.HR.Labelling.Server";
        const string SERVER_CLS = "LABELLING_BLZ";
        const string LIT_ID = "LIT_LABEL";

        const string JS_MOUNT = "trnLabel.mount";
        const string JS_IS_MOUNTED = "trnLabel.isMounted";
        const string JS_SAVE_ALL = "trnLabel.saveAll";

        JObject? _data;             // what the server sent for this photo (null while a photo is loading)
        string _dataJson = "";      // the same, serialised once per load (it carries the photo)
        string _loadedKey = "";     // which record _data belongs to
        int _version;               // a new number per load, so the JS knows a redraw is new data (see LoadLabellingAsync)
        int _loadSeq;               // bumped per load request; an older request's answer is dropped
        DotNetObjectReference<LABELLING_BLZ>? _jsRef;
        bool _busy;
        string _progress = "";

        // Import from cloud (opened with New): the user's design of 19 Oct 2026 - a Use case dropdown, and the rest drawn
        // by TRN_LABEL_BLZ.js into LIT_IMPORT: the use case's folders, the open folder's photos (tick the new ones; the
        // ones already here are greyed) and the import summary with the Import button (ImportFromJs).
        const string FLD_IMPORT_USE_CASE = "IMPORT_USE_CASE";
        static readonly string[] ImportFieldIds = { FLD_IMPORT_USE_CASE };
        static readonly string[] PhotoFieldIds = { "DOC_TYPE", "DEPT_CODE", "RUN_NO", "IMG_NAME", "USE_CASE", "PROGRESS" };
        const string JS_IMPORT_MOUNT = "trnLabel.importMount";
        const string JS_IMPORT_NOTE = "trnLabel.importNote";
        const string JS_IMPORT_IS_MOUNTED = "trnLabel.importIsMounted";
        const string JS_IMPORT_PROGRESS = "trnLabel.importProgress";

        JArray _cloudFolders = new JArray(); // what GetCloudFolders sent: the folders, each with its photos
        bool _cloudLoaded;                   // asked once per opening with New
        bool _cloudOk;                       // the folders could be read
        string _cloudMessage = "";           // why not, or that importing isn't allowed here
        bool _cloudReadOnly;                 // may see the folders, but not add photos
        bool _importing;
        bool _importStop;                    // Cancel import was pressed: no further photo is started
        string _importUseCase = "";          // the Use case dropdown's pick
        string _folderKey = "";              // the open folder, as the JS last said
        string _importStamp = "";            // this drawing of the tab, for the JS
        bool _importShown;                   // the tab's drawing is meant to be on screen (AfterRenderAsync puts it back)
        const string LIT_IMPORT = "LIT_IMPORT";

        // The photos' pictures: every photo's picture is an <i class="tl-th tl-th-<id>">. The thumbnails are fetched a few
        // at a time and handed to TRN_LABEL_BLZ.js, which draws them there and, while the mouse is on one, shows the big
        // picture it asks GetCloudPictureFromJs for.
        const string JS_THUMBS = "trnLabel.importThumbs";
        const string JS_THUMBS_CLEAR = "trnLabel.importClear";
        const int ThumbsPerCall = 8;         // the server's limit per GetCloudThumbs call
        readonly Dictionary<string, string> _thumbIds = new Dictionary<string, string>(StringComparer.Ordinal);      // folder key/image folder -> id
        readonly Dictionary<string, JObject> _thumbImages = new Dictionary<string, JObject>(StringComparer.Ordinal); // id -> useCaseFolder, batch, folder, file
        readonly HashSet<string> _thumbsAsked = new HashSet<string>(StringComparer.Ordinal);                         // ids asked for, or on the way
        string _thumbTag = NewThumbTag();    // part of every id, new per load: the browser keeps the pictures between loads
        int _thumbSeq;                       // bumped per folder pick: an older pick stops asking
        bool _thumbsSent;                    // the browser holds pictures from this load

        // Export for training (opened with New, second tab)
        const string FLD_USE_CASE = "EXPORT_USE_CASE";
        const string BTN_EXPORT = "BTN_EXPORT";
        const string LIT_EXPORT = "LIT_EXPORT";
        // its right side, "2. Train" (the user's design, 16 Oct 2026): Export & start training. Training always starts
        // fresh, from RF-DETR's own weights: the design's Start from field was taken out again the same day (the user's
        // call - every export holds all the photos, so there is nothing to continue from).
        const string FLD_RUN_NAME = "EXPORT_RUN_NAME";
        const string FLD_EPOCHS = "EXPORT_EPOCHS";
        const string FLD_IMG_SIZE = "EXPORT_IMG_SIZE";
        const string BTN_ADVANCED = "BTN_ADVANCED";
        const string BTN_EXPORT_TRAIN = "BTN_EXPORT_TRAIN";
        const string LIT_TRAIN = "LIT_TRAIN";
        static readonly string[] ExportFieldIds = { FLD_USE_CASE, BTN_EXPORT, FLD_RUN_NAME, BTN_ADVANCED, BTN_EXPORT_TRAIN };
        // the third tab, Training runs (16 Oct 2026): TRN_LABEL_BLZ.js draws it into LIT_RUNS from GetTrainingRuns
        const string FLD_RUNS_USE_CASE = "RUNS_USE_CASE";
        const string LIT_RUNS = "LIT_RUNS";
        const string JS_RUNS_MOUNT = "trnLabel.runsMount";
        const string JS_RUNS_NOTE = "trnLabel.runsNote";
        const string JS_RUNS_IS_MOUNTED = "trnLabel.runsIsMounted";
        const string JS_TRAIN_PLAN = "trnLabel.trainPlan";      // Build training set's "Models for this run" (30 Nov 2026)
        static readonly string[] RunsFieldIds = { FLD_RUNS_USE_CASE };
        const int RunsPollSeconds = 10;
        const int RunsPollMax = 6 * 360;     // at most 6 hours of asking after a run that is going

        JArray _useCases = new JArray();     // what GetExportInfo sent: each use case, its DONE photos and versions
        bool _exportLoaded;                  // asked once per opening with New, and again after each export
        bool _exportReadOnly;                // may see the use cases, but not export
        bool _exportConfigured;              // the cloud key is there
        string _exportMessage = "";          // why the tab can't be used, when it can't
        string _exportError = "";            // what went wrong with the last export, until something else is picked
        bool _exporting;
        string _useCaseKey = "";
        bool _advanced;                      // the Epochs / Image size row is showing
        bool _trainingOpen = true;           // before 18:00: Export & start training may start one
        string _trainingNote = "";           // why it may not, after 18:00
        JObject? _trainPanel;                // what the last Export / Export & start training did, for LIT_TRAIN
        JObject? _runs;                      // what GetTrainingRuns sent for _runsUseCase
        string _runsUseCase = "";
        string _runsStamp = "";              // this drawing of the runs tab, for the JS
        int _runsSeq;                        // bumped per load: an older load, or its polling, stops

        const string NewPageTitle = "Labelling · Import & export";
        string? _titleBeforeNew;             // the screen's own title, while New shows the page's

        // The Agent page (see the note at the top)
        const string BTN_AGENT = "BTN_AGENT";
        const string FLD_AGENT_USE_CASE = "AGENT_USE_CASE";
        const string BTN_AI_SETTINGS = "BTN_AI_SETTINGS";
        const string LIT_PHOTOS = "LIT_PHOTOS";
        const string AgentPageTitle = "Labelling agent";
        const int AgentPopupWidth = 1600;
        // the agent row's screen, its keys, and the flag that shows only its training settings
        const string AgentRowScreen = "AGENTIC_AI_DETL_BLZ";
        const string AgentRowKeys = "COMP_CODE,DOC_TYPE,DEPT_CODE,RUN_NO,LINE_NO";
        const string AgentRowParentKeys = "COMP_CODE,DOC_TYPE,DEPT_CODE,RUN_NO";
        const string TrainOnlyFlag = "TRAINONLY";
        JArray _agentUseCases = new JArray(); // GetAgentUseCases: [{useCase, docType, deptCode, runNo, lineNo, name, epochs}]
        bool _agentLoaded;                    // asked once per opening of the Agent page
        string _agentMessage = "";            // why there is nothing to pick, when there isn't
        string _agentUseCase = "";            // the Use case box's pick, which the Export and Training runs tabs follow
        static string s_lastAgentUseCase = "";// the last pick, so coming back from ⚙ AI settings opens on it again
        // Get photos ready (step 3, 23 Oct 2026): TRN_LABEL_BLZ.js draws it into LIT_PHOTOS from GetPhotoBatches
        const string JS_PHOTOS_MOUNT = "trnLabel.photosMount";
        const string JS_PHOTOS_NOTE = "trnLabel.photosNote";
        const string JS_PHOTOS_IS_MOUNTED = "trnLabel.photosIsMounted";
        const int PhotosPollSeconds = 10;
        const int PhotosPollMax = 6 * 60;     // at most an hour of asking after a run that is going
        JObject? _photos;                     // what GetPhotoBatches sent for _agentUseCase
        string _photosStamp = "";             // this drawing of the tab, for the JS
        int _photosSeq;                       // bumped per load: an older load, or its polling, stops
        string _photosBatch = "";             // the batch open on the tab
        // The runs started from Get photos ready that haven't finished yet (order file -> [use case, batch]) and the folder
        // Open Bring into Labelling asked for live in MecWise's session store, Session.Items, which every screen shares:
        // MecWise gives each screen its own copy of this class, statics included, so New never saw a static the Agent
        // page set (26 Oct 2026). Only framework types go in, so either copy can read what the other put there. A message
        // says when each run finishes - from the Agent page while it is open, else from New (the user's choice, 23 Oct).
        const string ItemWatchedRuns = "TRN_LABEL_BLZ.watchedRuns";   // Dictionary<string, string[]>
        const string ItemOpenImport = "TRN_LABEL_BLZ.openImport";     // string[] {use case, batch}
        const string ItemAgentUseCase = "TRN_LABEL_BLZ.agentUseCase"; // string: New's use case when it opened the Agent page
        static bool s_watchingRuns;           // this copy's New is following them (after the Agent page closed)
        const int RunsWatchSeconds = 15;
        const int RunsWatchMax = 8 * 60;      // at most two hours
        const int RunsWatchGrace = 4;         // looks in the first minute after the Agent page closes, even with none listed
        #endregion

        #region "Screen Events"
        protected override async Task<object> LoadAsync()
        {
            // Photos arrive from the import script; nothing is created or deleted here.
            SetTitleBarMenuVisible(FieldTitleBarMenuItemType.New, false);
            SetTitleBarMenuVisible(FieldTitleBarMenuItemType.Delete, false);

            // A (re)load of the screen. Until the new photo is in, Save must not act on the one
            // that was on screen before.
            _data = null;
            _loadedKey = "";
            _cloudLoaded = false;
            _cloudFolders = new JArray();
            _cloudOk = false;
            _cloudMessage = "";
            _folderKey = "";
            _importUseCase = "";
            _importStamp = "";
            _importShown = false;
            _exportLoaded = false;
            _useCases = new JArray();
            _useCaseKey = "";
            _exportError = "";
            _advanced = false;
            _trainPanel = null;
            _runs = null;
            _runsUseCase = "";
            _runsSeq++;
            _agentLoaded = false;
            _agentUseCases = new JArray();
            _agentMessage = "";
            _agentUseCase = "";
            _photos = null;
            _photosStamp = "";
            _photosSeq++;
            _photosBatch = "";
            ResetThumbs();
            return await base.LoadAsync();
        }

        protected override async Task<object> ShowRecAsync()
        {
            // Opened with New: no photo here - the Import & export page. Each tab asks the server once; when the
            // platform shows the screen again, the dropdowns are only filled again from what came back.
            if (ScrnMode == ScreenMode.Add)
            {
                ShowNewPage(true);
                SetTitleBarMenuVisible(FieldTitleBarMenuItemType.New, false);
                SetTitleBarMenuVisible(FieldTitleBarMenuItemType.Delete, false);
                SetTitleBarMenuVisible(FieldTitleBarMenuItemType.Save, false);
                if (AgentPage())
                {
                    await ShowAgentPageAsync();
                    return await Task.FromResult<object>(true);
                }
                if (_cloudLoaded) await ShowImportAsync();
                else await LoadCloudAsync();
                if (HasAgentButton()) return await Task.FromResult<object>(true);   // the training tabs are on the Agent page
                if (_exportLoaded)
                {
                    FillUseCases();
                    ShowExportSummary();
                    FillTrainDefaults();
                    ShowTrainNote();
                }
                else await LoadExportAsync();
                // the Training runs tab: read in the background, so the page shows without waiting for it
                FillRunsUseCases();
                if (_runs != null) await ShowRunsAsync();
                else _ = LoadRunsAsync();
                return await Task.FromResult<object>(true);
            }
            ShowNewPage(false);

            // The platform can show the same record more than once: it re-shows it when its background
            // refresh of the cached record comes back. Reloading then would redraw the screen and throw away
            // work not saved yet, so only a different record (or the first one) is loaded.
            if (RecordFetched && (_data == null || RecordKey() != _loadedKey))
            {
                await LoadLabellingAsync();
            }
            // The platform rebuilds the title bar's items with the screen, so New and Delete are hidden again.
            SetTitleBarMenuVisible(FieldTitleBarMenuItemType.New, false);
            SetTitleBarMenuVisible(FieldTitleBarMenuItemType.Delete, false);
            return await Task.FromResult<object>(true);
        }

        protected override async Task<object> AfterRenderAsync()
        {
            // A redraw of the screen can take the Literal's contents with it. isMounted puts the drawn screen
            // back if it can (keeping unsaved work); the full data is only sent again when that is not possible.
            if (_data != null)
            {
                FieldLiteral? lit = Literal();
                if (lit != null && !await Session.ExecJSAsync<bool>(JS_IS_MOUNTED, lit.ElementID, _version))
                {
                    await MountAsync();
                }
            }
            // the same for the Import tab's drawing and the Training runs tab's
            if (_importShown && ScrnMode == ScreenMode.Add)
            {
                FieldLiteral? importLit = ImportLiteral();
                if (importLit != null && await Session.ExecJSAsync<string>(JS_IMPORT_IS_MOUNTED, importLit.ElementID, _importStamp) == "no")
                {
                    await ShowImportAsync();
                }
            }
            if (_runs != null && ScrnMode == ScreenMode.Add)
            {
                FieldLiteral? runsLit = NoteLiteral(LIT_RUNS);
                if (runsLit != null)
                {
                    bool mounted = true;
                    try { mounted = await Session.ExecJSAsync<bool>(JS_RUNS_IS_MOUNTED, runsLit.ElementID, _runsStamp); } catch { }
                    if (!mounted) await ShowRunsAsync();
                }
            }
            if (_photos != null && ScrnMode == ScreenMode.Add)
            {
                FieldLiteral? photosLit = NoteLiteral(LIT_PHOTOS);
                if (photosLit != null)
                {
                    string mounted = "yes";
                    try { mounted = await Session.ExecJSAsync<string>(JS_PHOTOS_IS_MOUNTED, photosLit.ElementID, _photosStamp) ?? "yes"; } catch { }
                    if (mounted == "no") await ShowPhotosAsync();
                }
            }
            return await base.AfterRenderAsync();
        }

        // The title bar's Save.
        protected override async Task<bool> ValidEntryAsync()
        {
            if (ScrnMode == ScreenMode.Add)
            {
                // Nothing is typed in here: photos come in through Import, and go out through Export (the title bar's
                // Save is hidden in New).
                Session.ToastMessage("Nothing to save here - use Import or Export.", ToastMessageType.info);
                return false;
            }
            await SaveAsync();
            return false;   // saved already - skip the platform's header save (see the note at the top)
        }
        #endregion

        #region "Called from TRN_LABEL_BLZ.js"
        // Every save of tiles. The JSON goes back to the JS as it came from the server; null means the call
        // itself failed (the JS keeps the tiles and retries on the next Save).
        [JSInvokable]
        public async Task<string?> SaveTilesFromJs(string tilesJson)
        {
            if (_data == null) return null;
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "SaveTiles",
                Comp(), Doc(), Dept(), Run(), tilesJson ?? "[]");
            if (res == null) return null;
            if (res["ok"].ToBool()) ShowHeader(res["status"].ToStr(), res["progress"].ToStr());
            return res.ToString(Formatting.None);
        }

        [JSInvokable]
        public async Task<string> GetTileFromJs(string tileNo)
        {
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetTile",
                Comp(), Doc(), Dept(), Run(), tileNo ?? "");
            return res == null
                ? new JObject { ["ok"] = false, ["error"] = "the server did not answer" }.ToString(Formatting.None)
                : res.ToString(Formatting.None);
        }

        // Compare AIs (23 Nov 2026): the tile's spots with each AI's own box (server GetAiViews), as JSON.
        [JSInvokable]
        public async Task<string> GetAiViewsFromJs(string tileNo)
        {
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetAiViews",
                Comp(), Doc(), Dept(), Run(), tileNo ?? "");
            return res == null
                ? new JObject { ["ok"] = false, ["message"] = "The server did not answer - try again." }.ToString(Formatting.None)
                : res.ToString(Formatting.None);
        }

        [JSInvokable]
        public async Task<string> GetClassesFromJs()
        {
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetClasses", Comp(), UseCase());
            return res == null
                ? new JObject { ["ok"] = false, ["message"] = "The classes could not be loaded." }.ToString(Formatting.None)
                : res.ToString(Formatting.None);
        }

        [JSInvokable]
        public async Task<string> SaveClassesFromJs(string classesJson)
        {
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "SaveClasses",
                Comp(), UseCase(), classesJson ?? "[]");
            return res == null
                ? new JObject { ["ok"] = false, ["message"] = "The classes could not be saved - please try again." }.ToString(Formatting.None)
                : res.ToString(Formatting.None);
        }

        // The big picture for the Import tab's photo the mouse is on (server GetCloudPicture), as JSON.
        [JSInvokable]
        public async Task<string> GetCloudPictureFromJs(string id)
        {
            if (!_thumbImages.TryGetValue(id ?? "", out JObject? image))
            {
                return new JObject { ["ok"] = false, ["message"] = "That photo isn't on the page any more." }.ToString(Formatting.None);
            }
            JObject res = image["kind"].ToStr() == "photo"
                // a photo on Get photos ready: from raw/ (it may not be labelled yet)
                ? await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetPhotoPicture",
                    Comp(), image["useCase"].ToStr(), image["batch"].ToStr(), image["file"].ToStr())
                : await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetCloudPicture",
                    Comp(), image["useCaseFolder"].ToStr(), image["batch"].ToStr(), image["folder"].ToStr(), image["file"].ToStr());
            return res == null
                ? new JObject { ["ok"] = false, ["message"] = "The server did not answer." }.ToString(Formatting.None)
                : res.ToString(Formatting.None);
        }

        // The Import tab: the folder the user opened. Its photos' thumbnails are fetched.
        [JSInvokable]
        public void ImportFolderFromJs(string key)
        {
            if (!_cloudFolders.OfType<JObject>().Any(f => f["key"].ToStr() == (key ?? ""))) return;
            _folderKey = key ?? "";
            _ = LoadThumbsAsync();
        }

        // The Import tab's Import button: the ticked photos of the open folder, as a JSON list of their cloud folder names.
        // { ok, message, kind } back: ok once the photos are in and the page has moved on (one photo opens, two or more go
        // back to the list), else what to say in the summary (kind info or error).
        [JSInvokable]
        public async Task<string> ImportFromJs(string key, string picksJson)
        {
            JObject answer = await ImportPicksAsync(key ?? "", picksJson ?? "[]");
            return answer.ToString(Formatting.None);
        }

        // The Import tab's Cancel import (the Import button while an import runs): the photo being imported finishes, the
        // rest aren't started, and what came in stays in (the user's call, 19 Oct 2026).
        [JSInvokable]
        public void CancelImportFromJs()
        {
            if (_importing) _importStop = true;
        }

        // Train the model's Use this model (30 Nov 2026): keeps a finished model of a run as the use case's model in use, on
        // its agent row (server UseTrainedModel), says so, and reads the agent rows and the runs again so every tab shows
        // it. { ok, message, modelInUse, inUse } back.
        [JSInvokable]
        public async Task<string> UseModelFromJs(string version, string model)
        {
            string useCase = _runsUseCase;
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "UseTrainedModel", Comp(), useCase, version ?? "", model ?? "");
            if (res == null) res = new JObject { ["ok"] = false, ["message"] = "The server did not answer - try again." };
            Session.ToastMessage(res["message"].ToStr(), res["ok"].ToBool() ? ToastMessageType.success : ToastMessageType.error);
            if (res["ok"].ToBool() && !ScreenLeft())
            {
                if (AgentPage()) await LoadAgentAsync();
                await LoadExportAsync();
                await LoadRunsAsync();
                Refresh();
            }
            return res.ToString(Formatting.None);
        }

        // Compare their boxes (30 Nov 2026): the run's test tiles with your labels and each model's boxes (server
        // GetRunBoxes). Says why when there is nothing to show.
        [JSInvokable]
        public async Task<string> RunBoxesFromJs(string version)
        {
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetRunBoxes", Comp(), _runsUseCase, version ?? "");
            if (res == null) res = new JObject { ["ok"] = false, ["message"] = "The server did not answer - try again." };
            if (!res["ok"].ToBool()) Session.ToastMessage(res["message"].ToStr(), ToastMessageType.info);
            return res.ToString(Formatting.None);
        }

        // One test tile's picture for Compare their boxes (server GetRunTile).
        [JSInvokable]
        public async Task<string> RunTileFromJs(string version, string tile)
        {
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetRunTile", Comp(), _runsUseCase, version ?? "", tile ?? "");
            return res == null
                ? new JObject { ["ok"] = false, ["message"] = "The server did not answer." }.ToString(Formatting.None)
                : res.ToString(Formatting.None);
        }

        // "Tiles done · boxes" in the header follows the work as it happens.
        [JSInvokable]
        public void ProgressFromJs(string text)
        {
            ShowHeader("", text);
        }

        [JSInvokable]
        public void ToastFromJs(string message, string kind)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            ToastMessageType type = kind == "error" ? ToastMessageType.error
                : kind == "warning" ? ToastMessageType.warning
                : kind == "success" ? ToastMessageType.success
                : ToastMessageType.info;
            Session.ToastMessage(message, type);
        }
        #endregion

        #region "Import from cloud (opened with New)"

        // Use case (Form Builder: OnChange = ImportUseCaseChanged): that use case's folders on the tab.
        public async Task ImportUseCaseChanged(object sender, object e)
        {
            _importUseCase = GetFieldValue<string>(FLD_IMPORT_USE_CASE).ToStr();
            _folderKey = "";
            await ShowImportAsync();
        }

        // Import (the tab's own button, drawn by the JS): the ticked photos of the open folder, one server call per photo
        // so the summary can say how far it has got. One photo opens straight away; after two or more the screen goes back
        // to the list, where the new photos are (as with the old "All images"; the user's call, 19 Oct 2026). Cancel import
        // (CancelImportFromJs) lets the photo on its way finish and starts no other; the page stays, and says how many came
        // in. {ok, message, kind}: ok when the page has moved on; else what to show in the summary (kind info or error).
        private async Task<JObject> ImportPicksAsync(string key, string picksJson)
        {
            if (_importing || _exporting) return ImportAnswer("An import or an export is running - wait for it to finish.", "info");
            if (_cloudReadOnly) return ImportAnswer("Importing needs the right to add photos here.", "info");
            JObject? folder = _cloudFolders.OfType<JObject>().FirstOrDefault(f => key.Length > 0 && f["key"].ToStr() == key);
            if (folder == null) return ImportAnswer("That folder isn't on the page any more. Press Return, then + New.", "error");
            HashSet<string> picks;
            try
            {
                picks = new HashSet<string>(JArray.Parse(picksJson).Select(t => t.ToStr()), StringComparer.Ordinal);
            }
            catch
            {
                picks = new HashSet<string>(StringComparer.Ordinal);
            }
            // only photos still to import, in the folder's own order
            List<JObject> images = (folder["images"] as JArray ?? new JArray()).OfType<JObject>()
                .Where(i => picks.Contains(i["folder"].ToStr())).ToList();
            if (images.Count == 0) return ImportAnswer("Tick the photos to import first.", "info");
            _folderKey = key;

            _importing = true;
            _importStop = false;
            EnableImportFields();
            EnableExportFields();
            int done = 0, already = 0;    // brought in now / in the list before (nothing written)
            string lastRun = "", error = "";
            List<string> notes = new List<string>();
            try
            {
                for (int k = 0; k < images.Count; k++)
                {
                    if (ScreenLeft()) return ImportAnswer("", "");   // the screen was left: the rest stay in the cloud for next time
                    if (_importStop) break;                           // Cancel import: no further photo is started
                    string file = images[k]["file"].ToStr();
                    await ImportProgressAsync("Importing " + (k + 1) + " of " + images.Count + " · " + file, k, images.Count);
                    JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "ImportCloudImage",
                        Comp(), folder["useCaseFolder"].ToStr(), folder["batch"].ToStr(), images[k]["folder"].ToStr());
                    if (res == null)
                    {
                        error = "The server did not answer while importing " + file + ".";
                        break;
                    }
                    if (!res["ok"].ToBool())
                    {
                        error = res["message"].ToStr();
                        break;
                    }
                    lastRun = res["runNo"].ToStr();
                    if (res["already"].ToBool())
                    {
                        already++;   // e.g. another tab brought it in a moment earlier: nothing new was written
                        continue;
                    }
                    done++;
                    string note = res["message"].ToStr();
                    if (note.Length > 0 && !notes.Contains(note)) notes.Add(note);
                }
            }
            finally
            {
                _importing = false;
            }
            if (ScreenLeft()) return ImportAnswer("", "");

            string extra = notes.Count > 0 ? " " + string.Join(" ", notes) : "";
            string alreadyText = already == 0 ? ""
                : already == 1 ? " 1 was already in the list." : " " + already + " were already in the list.";
            if (error.Length > 0)
            {
                // Whatever came in before the problem shows as imported once the folders are read again.
                Session.ToastMessage(error, ToastMessageType.error);
                await ReloadCloudAsync();
                return ImportAnswer((done > 0 ? Plural(done, "image", "images") + " came in before this. " : "") + error, "error");
            }
            if (_importStop)
            {
                // Stopped by the user: what came in stays in, and shows as imported once the folders are read again.
                int came = done + already, rest = images.Count - came;
                string text = came == 0 ? "Import stopped before any photo came in."
                    : rest == 0 ? (images.Count == 1 ? "The photo" : "All " + images.Count + " photos") + " came in before the import could stop."
                    : "Import stopped: " + came + " of " + images.Count + " photos came in. The other " + rest +
                      (rest == 1 ? " is" : " are") + " still in the cloud.";
                await ReloadCloudAsync();
                return ImportAnswer(text + (done > 0 ? extra : ""), "info");
            }

            if (images.Count == 1)
            {
                // Already there (another tab, a second click): say so, and open the photo that is in the list.
                if (already == 1) Session.ToastMessage(images[0]["file"].ToStr() + " is already in the Labelling list.", ToastMessageType.info);
                else Session.ToastMessage("Image added to the Labelling list." + extra, ToastMessageType.success);
                await OpenPhotoAsync(lastRun);
                return ImportAnswer("", "");
            }
            if (done == 0) Session.ToastMessage("These images are already in the Labelling list.", ToastMessageType.info);
            else Session.ToastMessage(Plural(done, "image", "images") + " added to the Labelling list." + alreadyText + extra, ToastMessageType.success);
            await HistoryBack();
            return ImportAnswer("", "");
        }

        private static JObject ImportAnswer(string message, string kind)
        {
            return new JObject { ["ok"] = message.Length == 0, ["message"] = message, ["kind"] = kind };
        }

        // The folders read again after an import that stopped early, so what came in shows as imported.
        private async Task ReloadCloudAsync()
        {
            _cloudLoaded = false;
            await LoadCloudAsync();
            EnableExportFields();
            Refresh();
        }

        // One server call: the cloud folders and their photos (SPEC.md, GetCloudFolders), then the tab is drawn.
        private async Task LoadCloudAsync()
        {
            _cloudLoaded = true;
            await ImportNoteAsync("Looking for folders in the cloud...");

            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetCloudFolders", Comp());
            if (ScreenLeft()) return;
            if (res == null)
            {
                _cloudOk = false;
                _cloudFolders = new JArray();
                _cloudReadOnly = true;
                _cloudMessage = "The cloud folders could not be loaded. Press Return, then + New to try again.";
            }
            else
            {
                _cloudOk = res["ok"].ToBool();
                _cloudFolders = res["folders"] as JArray ?? new JArray();
                _cloudReadOnly = res["readOnly"].ToBool();
                _cloudMessage = !_cloudOk ? res["message"].ToStr()
                    : _cloudReadOnly ? "You can see the cloud folders, but importing needs the right to add photos here."
                    : "";
            }
            await ShowImportAsync();
        }

        // The Use case dropdown: the use cases with folders in the cloud. It starts on the first with photos to import.
        private void FillImportUseCases()
        {
            List<string> cases = _cloudFolders.OfType<JObject>().Select(f => f["useCase"].ToStr())
                .Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            FieldSelect? field = SelectField(FLD_IMPORT_USE_CASE);
            if (field != null)
            {
                field.PlaceHolder = cases.Count > 0 ? "Pick a use case" : "Nothing in the cloud yet";
                field.Items.Clear();
                foreach (string u in cases) field.AddItem(u, u);
            }
            if (!cases.Contains(_importUseCase, StringComparer.OrdinalIgnoreCase))
            {
                _importUseCase = cases.FirstOrDefault(u => FoldersOf(u).Any(f => f["left"].ToInt() > 0)) ?? cases.FirstOrDefault() ?? "";
            }
            SetFieldValue(FLD_IMPORT_USE_CASE, _importUseCase);
            EnableImportFields();
        }

        private List<JObject> FoldersOf(string useCase)
        {
            return _cloudFolders.OfType<JObject>()
                .Where(f => useCase.Length > 0 && string.Equals(f["useCase"].ToStr(), useCase, StringComparison.OrdinalIgnoreCase)).ToList();
        }

        // Hands the use case's folders to the JS, which draws the tab into LIT_IMPORT (beside the Literal's own content,
        // which stays empty: a node of Blazor's removed by the JS crashed Blazor's next redraw on 16 Oct 2026). The open
        // folder stays open; at first it is the newest folder with photos to import.
        private async Task ShowImportAsync()
        {
            FillImportUseCases();
            FieldLiteral? lit = ImportLiteral();
            if (lit == null) return;
            List<JObject> folders = FoldersOf(_importUseCase);
            if (!folders.Any(f => f["key"].ToStr() == _folderKey))
            {
                _folderKey = (folders.FirstOrDefault(f => f["left"].ToInt() > 0) ?? folders.FirstOrDefault())?["key"].ToStr() ?? "";
            }
            JArray list = new JArray(folders.Select(f => new JObject
            {
                ["key"] = f["key"].ToStr(),
                ["useCase"] = f["useCase"].ToStr(),
                ["batch"] = f["batch"].ToStr(),
                ["total"] = f["total"].ToInt(),
                ["left"] = f["left"].ToInt(),
                ["photos"] = new JArray(PhotosOf(f).Select(p => new JObject
                {
                    ["id"] = ThumbId(f, p),
                    ["folder"] = p["folder"].ToStr(),
                    ["file"] = p["file"].ToStr(),
                    ["tiles"] = p["tiles"].ToInt(),
                    ["imported"] = p["imported"].ToBool()
                }))
            }));
            JObject data = new JObject
            {
                ["ok"] = _cloudOk,
                ["message"] = _cloudMessage,
                ["readOnly"] = _cloudReadOnly,
                ["useCase"] = _importUseCase,
                ["folder"] = _folderKey,
                ["busy"] = _importing,
                ["folders"] = list
            };
            _importStamp = Guid.NewGuid().ToString("N");
            _jsRef ??= DotNetObjectReference.Create(this);
            string? drawn = await Session.ExecJSAsync<string>(JS_IMPORT_MOUNT, lit.ElementID, _importStamp, data.ToString(Formatting.None), _jsRef);
            if (drawn == null)
            {
                // an older TRN_LABEL_BLZ.js in the browser's cache: it can't draw this tab
                _importShown = false;
                lit.Caption = NoteHtml("The screen's code is out of date: press Ctrl+F5 to reload it.");
                Refresh();
                return;
            }
            _importShown = true;
            if (_folderKey.Length > 0) _ = LoadThumbsAsync();
        }

        // Every photo the folder shows (photos[]); a server from before 19 Oct sends only the ones to import (images[]).
        private static IEnumerable<JObject> PhotosOf(JObject folder)
        {
            return ((folder["photos"] as JArray) ?? (folder["images"] as JArray) ?? new JArray()).OfType<JObject>();
        }

        // A line in place of the tab's drawing (looking for folders), through the JS (see ShowImportAsync).
        private async Task ImportNoteAsync(string text)
        {
            FieldLiteral? lit = ImportLiteral();
            if (lit == null) return;
            _importShown = false;
            string? drawn = await Session.ExecJSAsync<string>(JS_IMPORT_NOTE, lit.ElementID, text);
            if (drawn == null)
            {
                lit.Caption = NoteHtml(text);
                Refresh();
            }
        }

        // "Importing 2 of 3 · <file>" in the import summary, with its bar.
        private async Task ImportProgressAsync(string text, int done, int total)
        {
            FieldLiteral? lit = ImportLiteral();
            if (lit != null) await Session.ExecJSAsync<string>(JS_IMPORT_PROGRESS, lit.ElementID, text, done, total);
        }

        // LIT_IMPORT; a form without it gets the tab in LIT_LABEL, which then shows on New (ShowNewPage).
        private FieldLiteral? ImportLiteral()
        {
            return NoteLiteral(LIT_IMPORT) ?? Literal();
        }

        private void EnableImportFields()
        {
            SetFieldDisable(FLD_IMPORT_USE_CASE, _importing || _exporting || !_cloudFolders.OfType<JObject>().Any());
        }

        // New shows the Import & export page and not the photo; a photo shows its header and drawing, not the page.
        // With the Agent button on the form, New keeps Import (and the button) and the Agent page has the training tabs.
        private void ShowNewPage(bool newPage)
        {
            bool agent = newPage && AgentPage();
            bool split = HasAgentButton();                     // the training tabs live on the Agent page
            bool importPage = newPage && !agent;
            bool trainingPage = newPage && (agent || !split);
            bool agentBox = agent && Fields.Search(FLD_AGENT_USE_CASE) != null;   // the Agent page's own Use case box drives the tabs
            foreach (string id in ImportFieldIds) SetFieldVisible(id, importPage);
            foreach (string id in ExportFieldIds) SetFieldVisible(id, trainingPage);
            foreach (string id in RunsFieldIds) SetFieldVisible(id, trainingPage && !agentBox);
            if (agentBox) SetFieldVisible(FLD_USE_CASE, false);
            SetFieldVisible(BTN_AGENT, importPage);
            SetFieldVisible(FLD_AGENT_USE_CASE, agent);
            SetFieldVisible(BTN_AI_SETTINGS, agent);
            foreach (string id in PhotoFieldIds) SetFieldVisible(id, !newPage);
            ShowAdvanced(trainingPage && !agent && _advanced); // Epochs / Image size stay folded away until asked for
            if (agent) SetFieldVisible(BTN_ADVANCED, false);   // the Agent page trains with the agent row's epochs
            if (newPage) StyleExportButtons();
            if (newPage && split) ShowTabPages(agent);

            // The tabs as a whole, and LIT_LABEL (the photo's drawing) - which a form without LIT_IMPORT still needs
            // on New, for Import's notes.
            Field? tabs = CloudTabs();
            if (tabs != null) tabs.Visible = newPage;
            FieldLiteral? photo = Literal();
            if (photo != null) photo.Visible = !newPage || NoteLiteral(LIT_IMPORT) == null;
            ShowPageTitle(newPage);
            if (!newPage && _thumbsSent) _ = ClearThumbsAsync();   // a photo is open: the Import tab's pictures can go
        }

        #region "Pictures of the Import tab's photos"

        // The open folder's thumbnails (every photo it shows), a few per server call so they fill in as they come, each
        // asked for once (one whose picture couldn't be made is asked for again the next time the folder is opened).
        // Opening another folder stops the asking for this one; answers already on the way are still used.
        private async Task LoadThumbsAsync()
        {
            try
            {
                JObject? folder = SelectedFolder();
                if (folder == null) return;
                int seq = ++_thumbSeq;
                List<JObject> todo = PhotosOf(folder).Where(i => !_thumbsAsked.Contains(ThumbId(folder, i))).ToList();
                for (int k = 0; k < todo.Count && seq == _thumbSeq && !ScreenLeft(); k += ThumbsPerCall)
                {
                    List<JObject> group = todo.Skip(k).Take(ThumbsPerCall).ToList();
                    foreach (JObject i in group) _thumbsAsked.Add(ThumbId(folder, i));
                    JArray ask = new JArray(group.Select(i => new JObject { ["folder"] = i["folder"].ToStr(), ["file"] = i["file"].ToStr() }));
                    JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetCloudThumbs",
                        Comp(), folder["useCaseFolder"].ToStr(), folder["batch"].ToStr(), ask.ToString(Formatting.None));

                    JObject map = new JObject();
                    foreach (JObject t in (res?["thumbs"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        JObject? image = group.FirstOrDefault(i => i["folder"].ToStr() == t["folder"].ToStr());
                        if (image != null) map[ThumbId(folder, image)] = t["thumb"].ToStr();
                    }
                    foreach (JObject i in group.Where(i => map[ThumbId(folder, i)] == null)) _thumbsAsked.Remove(ThumbId(folder, i));
                    if (map.Count > 0) await SendThumbsAsync(map);
                    if (res == null || !res["ok"].ToBool()) return;   // the server or the cloud isn't answering: again on the next pick
                }
            }
            catch { }   // the pictures are a help, not a must: the tab works without them
        }

        // Thumbnails to the browser, by id. The first lot of a load also drops whatever an earlier load left there.
        private async Task SendThumbsAsync(JObject map)
        {
            try
            {
                _jsRef ??= DotNetObjectReference.Create(this);
                await Session.ExecJSAsync(JS_THUMBS, map.ToString(Formatting.None), _jsRef, !_thumbsSent);
                _thumbsSent = true;
            }
            catch { }   // an older TRN_LABEL_BLZ.js still in the browser's cache: no pictures
        }

        private async Task ClearThumbsAsync()
        {
            _thumbsSent = false;
            try
            {
                await Session.ExecJSAsync(JS_THUMBS_CLEAR);
            }
            catch { }
        }

        // A new load of the screen: new ids, nothing asked for yet.
        private void ResetThumbs()
        {
            _thumbSeq++;
            _thumbIds.Clear();
            _thumbImages.Clear();
            _thumbsAsked.Clear();
            _thumbTag = NewThumbTag();
            if (_thumbsSent) _ = ClearThumbsAsync();
        }

        // The id in a photo's picture classes ("tl-th tl-th-<id>"): this load's tag and a number, one per folder and photo.
        private string ThumbId(JObject folder, JObject image)
        {
            string key = folder["key"].ToStr() + "/" + image["folder"].ToStr();
            if (!_thumbIds.TryGetValue(key, out string? id))
            {
                id = _thumbTag + "-" + (_thumbIds.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                _thumbIds[key] = id;
                _thumbImages[id] = new JObject
                {
                    ["useCaseFolder"] = folder["useCaseFolder"].ToStr(),
                    ["batch"] = folder["batch"].ToStr(),
                    ["folder"] = image["folder"].ToStr(),
                    ["file"] = image["file"].ToStr()
                };
            }
            return id;
        }

        private static string NewThumbTag()
        {
            return Random.Shared.Next(0x10000, 0x100000).ToString("x", System.Globalization.CultureInfo.InvariantCulture);
        }

        #endregion

        #region "The Agent page (a popup of this form, from New's Agent button)"

        // True on the Agent page: this form opened as a popup of itself (AgentClick). Read by name: SCRN_TYPE and
        // CALLER_SCRN_ID may be newer than the MecWise.Blazor.Components.dll this project compiles against.
        private bool AgentPage()
        {
            try
            {
                object? type = typeof(Screen).GetProperty("SCRN_TYPE")?.GetValue(this);
                object? caller = typeof(Screen).GetProperty("CALLER_SCRN_ID")?.GetValue(this);
                return type != null && type.ToString() == "Popup" && caller is string c && c == SCRN_ID;
            }
            catch { return false; }
        }

        // The form has the Agent button: the training tabs live on the Agent page, and New keeps Import only.
        private bool HasAgentButton()
        {
            return Fields.Search(BTN_AGENT) != null;
        }

        // Agent (Form Builder: OnClick = AgentClick, on New): the Agent page - this form again, as a big popup. New isn't
        // reloaded when it closes; its Import tab looks again (photos labelled meanwhile show up), and opens the folder
        // Open Bring into Labelling asked for.
        public async Task AgentClick(object sender, object e)
        {
            if (_importing)
            {
                Session.ToastMessage("Wait for the import to finish, then open the agent.", ToastMessageType.info);
                return;
            }
            string keys = string.IsNullOrWhiteSpace(FIELD_KEYS) ? "COMP_CODE,DOC_TYPE,DEPT_CODE,RUN_NO,LINE_NO" : FIELD_KEYS;
            OpenImportTake();   // an old ask from an earlier Agent page is forgotten
            // the Agent page opens on the use case New shows (27 Oct 2026: it opened on the first in its list, CAR_DAMAGE,
            // while New showed PADDY); it is its own copy of this class, so the use case goes through the session store
            SessionItems()[ItemAgentUseCase] = _importUseCase ?? "";
            Action closed = () => { _ = AfterAgentClosedAsync(); };
            // By name: the overload with a title, a width and no reload of New on close is newer than the
            // MecWise.Blazor.Components.dll this project compiles against. Without it, the platform's plain popup.
            System.Reflection.MethodInfo? open = typeof(Screen).GetMethods().FirstOrDefault(m =>
                m.Name == "OpenPopupScreenAsync" && m.GetParameters().Length == 10 &&
                m.GetParameters()[0].ParameterType == typeof(string) && m.GetParameters()[1].ParameterType == typeof(ScreenMode) &&
                m.GetParameters()[7].ParameterType == typeof(Action) && m.GetParameters()[8].ParameterType == typeof(int));
            if (open?.Invoke(this, new object?[] { SCRN_ID, ScreenMode.Add, keys, PARENT_KEYS ?? "", "", AgentPageTitle, false, closed, AgentPopupWidth, true }) is Task opening)
            {
                await opening;
                return;
            }
            await OpenPopupScreenAsync(SCRN_ID, ScreenMode.Add, keys, PARENT_KEYS ?? "", "");
        }

        // MecWise's session store, shared by every screen (see ItemWatchedRuns).
        private Dictionary<string, object> SessionItems()
        {
            if (Session.Items == null) Session.Items = new Dictionary<string, object>();
            return Session.Items;
        }

        // The folder Open Bring into Labelling asked for ([use case, batch]), taken off the session store: null if none.
        private string[]? OpenImportTake()
        {
            Dictionary<string, object> items = SessionItems();
            if (!items.TryGetValue(ItemOpenImport, out object? found)) return null;
            items.Remove(ItemOpenImport);
            return found is string[] want && want.Length == 2 ? want : null;
        }

        // The use case New showed when it opened the Agent page, taken off the session store: "" if none.
        private string AgentUseCaseTake()
        {
            Dictionary<string, object> items = SessionItems();
            if (!items.TryGetValue(ItemAgentUseCase, out object? found)) return "";
            items.Remove(ItemAgentUseCase);
            return found as string ?? "";
        }

        // New, once the Agent page has closed: the Import tab reads the cloud again, and opens the folder Open Bring into
        // Labelling asked for.
        private async Task AfterAgentClosedAsync()
        {
            try
            {
                if (ScreenLeft() || ScrnMode != ScreenMode.Add || AgentPage()) return;
                _ = WatchRunsAsync();   // runs still going (or one just started): New says when they finish
                string[]? want = OpenImportTake();
                if (want != null)
                {
                    _importUseCase = want[0];
                    _folderKey = want[0] + "/" + want[1];
                }
                await LoadCloudAsync();
                if (want != null)
                {
                    JObject? f = _cloudFolders.OfType<JObject>().FirstOrDefault(x =>
                        string.Equals(x["useCase"].ToStr(), want[0], StringComparison.OrdinalIgnoreCase) && x["batch"].ToStr() == want[1]);
                    if (f != null && _folderKey != f["key"].ToStr())
                    {
                        _importUseCase = f["useCase"].ToStr();
                        _folderKey = f["key"].ToStr();
                        await ShowImportAsync();
                    }
                }
            }
            catch { }   // New still works as it was; its Import tab just didn't look again
        }

        // The Agent page: the use cases of the agents' Training data rows, then the Build training set and Train the
        // model tabs for the one picked. Each asks the server once per opening; a redraw only fills them again.
        private async Task ShowAgentPageAsync()
        {
            if (!_agentLoaded) await LoadAgentAsync();
            else FillAgentUseCases();
            if (_photos != null) await ShowPhotosAsync();
            else _ = LoadPhotosAsync();
            if (_exportLoaded)
            {
                FillUseCases();
                ShowExportSummary();
                ShowTrainNote();
            }
            else await LoadExportAsync();
            FillRunsUseCases();
            if (_runs != null) await ShowRunsAsync();
            else _ = LoadRunsAsync();
        }

        private async Task LoadAgentAsync()
        {
            _agentLoaded = true;
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetAgentUseCases", Comp());
            _agentUseCases = res?["useCases"] as JArray ?? new JArray();
            _agentMessage = res == null ? "The use cases could not be loaded. Close this window and press Agent again."
                : !res["ok"].ToBool() ? res["message"].ToStr()
                : _agentUseCases.Count == 0 ? "No use case has a Training data row yet. Add one to the Labelling agent in Agentic AI Configuration (Source Type Training Data)."
                : "";
            FillAgentUseCases();
        }

        // The Use case box: one item per Training data row. Opened from New, it starts on the use case New shows when that
        // one has a row; then on the last pick (coming back from ⚙ AI settings), else the first. The Export and Training
        // runs tabs follow it.
        private void FillAgentUseCases()
        {
            FieldSelect? field = SelectField(FLD_AGENT_USE_CASE);
            if (field != null)
            {
                field.PlaceHolder = _agentUseCases.Count > 0 ? "Pick a use case" : "No use cases yet";
                field.Items.Clear();
                foreach (JObject u in _agentUseCases.OfType<JObject>()) field.AddItem(u["useCase"].ToStr(), u["useCase"].ToStr());
            }
            // taken once (so ⚙ AI settings' Return keeps the pick), and only once the use cases are there to pick from
            string fromNew = AgentPage() && _agentUseCases.Count > 0 ? AgentUseCaseTake() : "";
            if (AgentRow(fromNew) != null)
            {
                _agentUseCase = AgentRow(fromNew)!["useCase"].ToStr();
                s_lastAgentUseCase = _agentUseCase;
            }
            if (AgentRow(_agentUseCase) == null)
            {
                _agentUseCase = AgentRow(s_lastAgentUseCase) != null ? AgentRow(s_lastAgentUseCase)!["useCase"].ToStr()
                    : _agentUseCases.Count > 0 ? _agentUseCases[0]["useCase"].ToStr() : "";
            }
            SetFieldValue(FLD_AGENT_USE_CASE, _agentUseCase);
            SetFieldDisable(FLD_AGENT_USE_CASE, _agentUseCases.Count == 0);
            SetFieldDisable(BTN_AI_SETTINGS, _agentUseCase.Length == 0);
            FollowAgentUseCase();
        }

        // Use case (Form Builder: OnChange = AgentUseCaseChanged): the Export and Training runs tabs follow it.
        public async Task AgentUseCaseChanged(object sender, object e)
        {
            _agentUseCase = GetFieldValue<string>(FLD_AGENT_USE_CASE).ToStr();
            s_lastAgentUseCase = _agentUseCase;
            _exportError = "";
            FollowAgentUseCase();
            SetFieldDisable(BTN_AI_SETTINGS, _agentUseCase.Length == 0);
            _photos = null;
            _photosBatch = "";
            _ = LoadPhotosAsync();
            ShowExportSummary();
            ShowTrainNote();
            EnableExportFields();
            Refresh();
            await LoadRunsAsync();
        }

        // The Export tab's and Training runs tab's own Use case boxes (hidden here) take the Agent page's pick.
        private void FollowAgentUseCase()
        {
            _useCaseKey = _agentUseCase;
            _runsUseCase = _agentUseCase;
            SetFieldValue(FLD_USE_CASE, _useCaseKey);
            SetFieldValue(FLD_RUNS_USE_CASE, _runsUseCase);
        }

        private JObject? AgentRow(string useCase)
        {
            return string.IsNullOrEmpty(useCase) ? null
                : _agentUseCases.OfType<JObject>().FirstOrDefault(u => string.Equals(u["useCase"].ToStr(), useCase, StringComparison.OrdinalIgnoreCase));
        }

        // The epochs Train the model uses on the Agent page: the use case's agent row's (100 when it has none).
        private string AgentEpochs()
        {
            string epochs = AgentRow(_agentUseCase)?["epochs"].ToStr() ?? "";
            return epochs.Length > 0 ? epochs : "100";
        }

        // ⚙ AI settings (Form Builder: OnClick = AiSettingsClick): the picked use case's agent row, in this popup, showing
        // only its training settings (TRAINONLY=1, read by the agent row's BO). Its Return comes back here.
        public async Task AiSettingsClick(object sender, object e)
        {
            JObject? row = AgentRow(_agentUseCase);
            if (row == null)
            {
                Session.ToastMessage(_agentMessage.Length > 0 ? _agentMessage : "Pick a use case first.", ToastMessageType.info);
                return;
            }
            if (_exporting || _importing)
            {
                Session.ToastMessage("Wait for the export to finish, then open the AI settings.", ToastMessageType.info);
                return;
            }
            s_lastAgentUseCase = _agentUseCase;
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["COMP_CODE"] = row["compCode"].ToStr().Length > 0 ? row["compCode"].ToStr() : Comp(),
                ["DOC_TYPE"] = row["docType"].ToStr(), ["DEPT_CODE"] = row["deptCode"].ToStr(),
                ["RUN_NO"] = row["runNo"].ToStr(), ["LINE_NO"] = row["lineNo"].ToStr()
            };
            string param = string.Join(",", AgentRowKeys.Split(',').Select(k => values[k].Replace(",", "%comma%")));
            await NavigateToAsync(AgentRowUri(param), true);
        }

        // The agent row's address, as the platform's Screen.BuildUri builds one for going on inside a popup: the other
        // query values carried over (SCRN_TYPE=Popup among them, without which the row would load as a main screen and
        // its Return would leave the popup), MODE/KEYS/PARENT_KEYS/PARAM replaced; plus TRAINONLY=1.
        private string AgentRowUri(string param)
        {
            UriBuilder uriBuilder = new UriBuilder(ToAbsoluteUri("EpfScreen/" + AgentRowScreen));
            var query = System.Web.HttpUtility.ParseQueryString(uriBuilder.Query);
            try
            {
                var current = System.Web.HttpUtility.ParseQueryString(new Uri(CURRENT_URL).Query);
                foreach (string? key in current.AllKeys)
                {
                    if (key == null || new[] { "MODE", "KEYS", "PARENT_KEYS", "PARAM", "RETURN", "CALLER_SCRN_ID", "RELOAD" }.Contains(key)) continue;
                    query[key] = current[key];
                }
            }
            catch { }
            query["MODE"] = ((int)ScreenMode.Update).ToString(System.Globalization.CultureInfo.InvariantCulture);
            query["KEYS"] = AgentRowKeys;
            query["PARENT_KEYS"] = AgentRowParentKeys;
            query["PARAM"] = param;
            query[TrainOnlyFlag] = "1";
            uriBuilder.Query = query.ToString();
            return uriBuilder.Uri.ToString();
        }

        #region "Get photos ready (the Agent page's first tab, step 3)"

        // The use case's cloud batches with work left (server GetPhotoBatches), drawn by the JS into LIT_PHOTOS. While a
        // run is waiting or going, the tab reads them again every few seconds.
        private async Task LoadPhotosAsync()
        {
            int seq = ++_photosSeq;
            FieldLiteral? lit = NoteLiteral(LIT_PHOTOS);
            if (lit == null) return;
            if (_agentUseCase.Length == 0)
            {
                _photos = null;
                await PhotosNoteAsync(_agentMessage.Length > 0 ? _agentMessage : "Pick a use case.");
                return;
            }
            if (_photos == null) await PhotosNoteAsync("Looking for " + _agentUseCase + " photos in the cloud...");
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetPhotoBatches", Comp(), _agentUseCase);
            if (seq != _photosSeq || ScreenLeft()) return;
            _photos = res ?? new JObject
            {
                ["ok"] = false, ["useCase"] = _agentUseCase, ["batches"] = new JArray(),
                ["message"] = "The cloud batches could not be read. Close this window and press Agent again."
            };
            await ShowPhotosAsync();
            await NotifyFinishedRunsAsync();
            if (PhotosRunning()) _ = PollPhotosAsync(seq);
        }

        // The runs waiting or going in what the server sent, kept for the message when they finish.
        private void RememberRuns()
        {
            string uc = _photos?["useCase"].ToStr() ?? "";
            foreach (JObject b in (_photos?["batches"] as JArray ?? new JArray()).OfType<JObject>())
            {
                if (b["run"] is JObject r && (r["state"].ToStr() == "waiting" || r["state"].ToStr() == "running") && r["order"].ToStr().Length > 0)
                {
                    WatchedRuns()[r["order"].ToStr()] = new[] { uc, b["batch"].ToStr() };
                }
            }
        }

        // The watched runs, order file -> [use case, batch], in the session store that New and the Agent page share.
        private Dictionary<string, string[]> WatchedRuns()
        {
            Dictionary<string, object> items = SessionItems();
            if (items.TryGetValue(ItemWatchedRuns, out object? found) && found is Dictionary<string, string[]> runs) return runs;
            Dictionary<string, string[]> made = new Dictionary<string, string[]>(StringComparer.Ordinal);
            items[ItemWatchedRuns] = made;
            return made;
        }

        // A message for each watched run that has finished (or stopped) since the last look; each is said once, by the
        // screen that takes it off the list.
        private async Task NotifyFinishedRunsAsync()
        {
            Dictionary<string, string[]> watched = WatchedRuns();
            foreach (KeyValuePair<string, string[]> w in watched.ToList())
            {
                JObject st;
                try
                {
                    st = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetPhotoRunStatus", Comp(), w.Key);
                }
                catch { continue; }
                if (st == null || !st["ok"].ToBool()) continue;              // a blip: ask again next time
                string state = st["state"].ToStr();
                if (state == "waiting" || state == "running") continue;
                if (!watched.Remove(w.Key) || state == "gone") continue;   // the other screen said it already, or it's gone
                Session.ToastMessage(RunDoneText(st, w.Value[0], w.Value[1]), state == "finished" ? ToastMessageType.success : ToastMessageType.error);
            }
        }

        // "PADDY / 2026-10-23b: 4 photos labelled ($1.08). They're waiting in Import from the cloud." and the like.
        private static string RunDoneText(JObject st, string useCase, string batch)
        {
            string where = useCase + " / " + batch + ": ", step = st["step"].ToStr(), text = st["text"].ToStr().Trim().TrimEnd('.');
            if (st["state"].ToStr() != "finished")
            {
                return where + "the " + step + " run stopped" + (text.Length > 0 ? " (" + text + ")" : "") + ". Open Prepare batches to try again.";
            }
            if (step == "filter")
            {
                return where + "filter finished: " + Math.Max(0, st["kept"].ToInt()) + " kept, " + Math.Max(0, st["dropped"].ToInt()) + " left out. Your check is next.";
            }
            double cost = st.Value<double?>("cost") ?? 0;
            int n = st["done"].ToInt();
            // without GPT's boxes nothing is labelled yet: the photos are only sent on (26 Oct 2026, was "labelled (tiles only)")
            return where + n + (n == 1 ? " photo" : " photos") +
                   (cost > 0 ? " labelled ($" + cost.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")" : " sent to Labelling (no GPT boxes)") +
                   ". They're waiting in Import from the cloud.";
        }

        // New, after the Agent page has closed: it keeps an eye on the runs that were still going, and says when each
        // finishes. Only while New is open (leave the page and the tab shows the outcome next time instead).
        private async Task WatchRunsAsync()
        {
            if (s_watchingRuns) return;
            s_watchingRuns = true;
            try
            {
                // the first minute even with nothing listed: a run started just before the Agent page closed is listed
                // as soon as the server answers its Start
                for (int i = 0; i < RunsWatchMax; i++)
                {
                    if (i >= RunsWatchGrace && WatchedRuns().Count == 0) return;
                    await Task.Delay(RunsWatchSeconds * 1000);
                    if (ScreenLeft() || ScrnMode != ScreenMode.Add) return;
                    await NotifyFinishedRunsAsync();
                }
            }
            catch { }
            finally
            {
                s_watchingRuns = false;
            }
        }

        private bool PhotosRunning()
        {
            return (_photos?["batches"] as JArray ?? new JArray()).OfType<JObject>().Any(b =>
                b["run"] is JObject r && (r["state"].ToStr() == "waiting" || r["state"].ToStr() == "running"));
        }

        // Every few seconds while a run waits or goes: everything again (a handful of small files in the cloud).
        private async Task PollPhotosAsync(int seq)
        {
            for (int i = 0; i < PhotosPollMax; i++)
            {
                await Task.Delay(PhotosPollSeconds * 1000);
                if (seq != _photosSeq || ScreenLeft() || ScrnMode != ScreenMode.Add || _photos == null) return;
                JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetPhotoBatches", Comp(), _agentUseCase);
                if (seq != _photosSeq || ScreenLeft()) return;
                if (res == null || !res["ok"].ToBool()) continue;       // a blip: ask again next time
                _photos = res;
                await ShowPhotosAsync();
                await NotifyFinishedRunsAsync();
                if (!PhotosRunning()) return;
            }
        }

        // Hands the batches to the JS (each photo with its thumbnail's id). The Literal's own content stays empty: the JS
        // draws beside it, as on the other tabs.
        private async Task ShowPhotosAsync()
        {
            FieldLiteral? lit = NoteLiteral(LIT_PHOTOS);
            if (lit == null || _photos == null) return;
            if (!string.IsNullOrEmpty(lit.Caption))
            {
                lit.Caption = "";
                Refresh();
            }
            RememberRuns();
            JObject data = (JObject)_photos.DeepClone();
            string uc = data["useCase"].ToStr();
            foreach (JObject b in (data["batches"] as JArray ?? new JArray()).OfType<JObject>())
            {
                foreach (JObject it in (b["items"] as JArray ?? new JArray()).OfType<JObject>())
                {
                    it["id"] = PhotoThumbId(uc, b["batch"].ToStr(), it["file"].ToStr());
                }
            }
            data["batch"] = _photosBatch;
            _photosStamp = Guid.NewGuid().ToString("N");
            _jsRef ??= DotNetObjectReference.Create(this);
            string? drawn = null;
            try
            {
                drawn = await Session.ExecJSAsync<string>(JS_PHOTOS_MOUNT, lit.ElementID, _photosStamp, data.ToString(Formatting.None), _jsRef);
            }
            catch { }
            if (drawn == null)
            {
                // an older TRN_LABEL_BLZ.js in the browser's cache: it can't draw this tab
                _photos = null;
                lit.Caption = NoteHtml("The screen's code is out of date: press Ctrl+F5 to reload it.");
                Refresh();
                return;
            }
            _ = LoadPhotoThumbsAsync();
        }

        // A line in place of the tab's drawing (while it reads the cloud, or why it can't), through the JS.
        private async Task PhotosNoteAsync(string text)
        {
            FieldLiteral? lit = NoteLiteral(LIT_PHOTOS);
            if (lit == null) return;
            string? drawn = null;
            try
            {
                drawn = await Session.ExecJSAsync<string>(JS_PHOTOS_NOTE, lit.ElementID, text);
            }
            catch { }
            if (drawn == null)
            {
                lit.Caption = NoteHtml(text);
                Refresh();
            }
        }

        // The thumbnail id of a photo of a cloud batch in raw/ (the same pictures as the Import tab's: big on hover).
        private string PhotoThumbId(string useCase, string batch, string file)
        {
            string key = "photo:" + useCase + "/" + batch + "/" + file;
            if (!_thumbIds.TryGetValue(key, out string? id))
            {
                id = _thumbTag + "-" + (_thumbIds.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
                _thumbIds[key] = id;
                _thumbImages[id] = new JObject { ["kind"] = "photo", ["useCase"] = useCase, ["batch"] = batch, ["file"] = file };
            }
            return id;
        }

        // The open batch's thumbnails (the first batch until one is picked), a few per server call, each asked for once.
        private async Task LoadPhotoThumbsAsync()
        {
            try
            {
                JObject? batch = (_photos?["batches"] as JArray ?? new JArray()).OfType<JObject>()
                    .FirstOrDefault(b => b["batch"].ToStr() == _photosBatch)
                    ?? (_photos?["batches"] as JArray ?? new JArray()).OfType<JObject>().FirstOrDefault();
                if (batch == null) return;
                string uc = _photos!["useCase"].ToStr(), name = batch["batch"].ToStr();
                int seq = ++_thumbSeq;
                List<string> todo = (batch["items"] as JArray ?? new JArray()).OfType<JObject>().Select(i => i["file"].ToStr())
                    .Where(f => !_thumbsAsked.Contains(PhotoThumbId(uc, name, f))).ToList();
                for (int k = 0; k < todo.Count && seq == _thumbSeq && !ScreenLeft(); k += ThumbsPerCall)
                {
                    List<string> group = todo.Skip(k).Take(ThumbsPerCall).ToList();
                    foreach (string f in group) _thumbsAsked.Add(PhotoThumbId(uc, name, f));
                    JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetPhotoThumbs",
                        Comp(), uc, name, new JArray(group).ToString(Formatting.None));
                    JObject map = new JObject();
                    foreach (JObject t in (res?["thumbs"] as JArray ?? new JArray()).OfType<JObject>())
                    {
                        if (group.Contains(t["file"].ToStr())) map[PhotoThumbId(uc, name, t["file"].ToStr())] = t["thumb"].ToStr();
                    }
                    foreach (string f in group.Where(f => map[PhotoThumbId(uc, name, f)] == null)) _thumbsAsked.Remove(PhotoThumbId(uc, name, f));
                    if (map.Count > 0)
                    {
                        _jsRef ??= DotNetObjectReference.Create(this);
                        // never "drop the earlier ones": New's Import tab, under this popup, shows its pictures the same way
                        await Session.ExecJSAsync(JS_THUMBS, map.ToString(Formatting.None), _jsRef, false);
                    }
                    if (res == null || !res["ok"].ToBool()) return;
                }
            }
            catch { }   // the pictures are a help, not a must
        }

        // The batch the user opened on the tab: its thumbnails are fetched.
        [JSInvokable]
        public void PhotosBatchFromJs(string batch)
        {
            _photosBatch = batch ?? "";
            _ = LoadPhotoThumbsAsync();
        }

        // Look again (a batch uploaded in the portal meanwhile, or after a message).
        [JSInvokable]
        public async Task PhotosRefreshFromJs()
        {
            await LoadPhotosAsync();
        }

        // Your check: the whole list of photos put back and taken out (server SavePhotoCheck). The tab is drawn again with
        // what the cloud then holds. The server's answer goes back to the JS ({ok, message}).
        [JSInvokable]
        public async Task<string> PhotosCheckFromJs(string batch, string putBackJson, string takenOutJson)
        {
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "SavePhotoCheck",
                Comp(), _agentUseCase, batch ?? "", putBackJson ?? "[]", takenOutJson ?? "[]")
                ?? new JObject { ["ok"] = false, ["message"] = "The server did not answer. Try again." };
            if (res["ok"].ToBool()) await LoadPhotosAsync();
            return res.ToString(Formatting.None);
        }

        // Filter, or Label with this run's photos and GPT's boxes or tiles only (server StartPhotoRun): the order and its
        // doorbell. The tab is drawn again and follows the run.
        [JSInvokable]
        public async Task<string> PhotosRunFromJs(string batch, string step, string filesJson, string preLabel)
        {
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "StartPhotoRun",
                Comp(), _agentUseCase, batch ?? "", step ?? "", filesJson ?? "[]", preLabel ?? "")
                ?? new JObject { ["ok"] = false, ["message"] = "The server did not answer. Try again in a moment." };
            if (res["ok"].ToBool())
            {
                // watched from now on (by its file name, as GetPhotoRunStatus takes it), so New can still say when it
                // finishes when the Agent page is closed straight after Start
                string order = res["order"].ToStr();
                order = order.Substring(order.LastIndexOf('/') + 1);
                if (order.Length > 0) WatchedRuns()[order] = new[] { _agentUseCase, batch ?? "" };
                await LoadPhotosAsync();
            }
            return res.ToString(Formatting.None);
        }

        // Open Bring into Labelling: the popup closes, and New's Import tab opens on this batch's folder.
        [JSInvokable]
        public async Task PhotosOpenImportFromJs(string batch)
        {
            SessionItems()[ItemOpenImport] = new[] { _agentUseCase, batch ?? "" };
            await ClosePopupScreenAsync();
        }

        #endregion

        // The tab pages: New shows Import only; the Agent page the training tabs, open on the first of them.
        private void ShowTabPages(bool agent)
        {
            FieldTabPage? import = TabPageOf(FLD_IMPORT_USE_CASE) ?? TabPageOf(LIT_IMPORT);
            foreach (FieldTabPage? page in new[] { TabPageOf(LIT_PHOTOS), TabPageOf(LIT_EXPORT), TabPageOf(LIT_RUNS) })
            {
                if (page != null && page != import) page.Visible = agent;
            }
            if (import == null) return;
            import.Visible = !agent;
            FieldTabContainer? tabs = import.TabContainer;
            if (tabs?.TabPages == null) return;
            FieldTabPage? open = tabs.TabPages.FirstOrDefault(p => p.ID == tabs.ActiveTabPageId);
            if (open == null || !open.Visible)
            {
                FieldTabPage? first = tabs.TabPages.FirstOrDefault(p => p.Visible);
                if (first != null) tabs.ActiveTabPageId = first.ID;
            }
        }

        // The tab page a field sits in, or null.
        private FieldTabPage? TabPageOf(string fieldId)
        {
            FieldContainer? container = (Fields.Search(fieldId) ?? Fields.Search(fieldId + " "))?.ParentContainer;
            for (int depth = 0; container != null && depth < 20; depth++)
            {
                if (container is FieldTabPage page) return page;
                container = container.ParentContainer;
            }
            return null;
        }

        #endregion

        // The Tab Field that holds the Import and Export tabs. It keeps the name the Form Builder gave it
        // (tabField_...), so it is found from inside instead: the first tab page above the Import tab's Use case box.
        private Field? CloudTabs()
        {
            Field? inside = Fields.Search(FLD_IMPORT_USE_CASE) ?? Fields.Search(LIT_IMPORT) ?? Fields.Search(BTN_EXPORT);
            FieldContainer? container = inside?.ParentContainer;
            for (int depth = 0; container != null && depth < 20; depth++)
            {
                if (container is FieldTabPage page) return page.TabContainer;
                container = container.ParentContainer;
            }
            return null;
        }

        // "Labelling · Import & export" while New is open ("Labelling agent" on the Agent page); the screen's own title
        // when a photo is.
        private void ShowPageTitle(bool newPage)
        {
            string now = TitleText();
            string title = AgentPage() ? AgentPageTitle : NewPageTitle;
            if (newPage)
            {
                if (_titleBeforeNew == null && now != title) _titleBeforeNew = now;
                if (now != title) SetTitleText(title);
            }
            else if (_titleBeforeNew != null && now == title)
            {
                SetTitleText(_titleBeforeNew);
            }
        }

        // The title bar's text. Read and set by name: Screen.SetTitleBarText is newer than the
        // MecWise.Blazor.Components.dll this project compiles against, and the title bar itself isn't public.
        private string TitleText()
        {
            try
            {
                object? bar = typeof(Screen).GetField("_titleBar", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(this);
                return bar?.GetType().GetProperty("TitleText")?.GetValue(bar) as string ?? "";
            }
            catch { return ""; }
        }

        private void SetTitleText(string text)
        {
            try
            {
                System.Reflection.MethodInfo? set = GetType().GetMethod("SetTitleBarText", new[] { typeof(string) });
                if (set != null)
                {
                    set.Invoke(this, new object[] { text });
                    return;
                }
                object? bar = typeof(Screen).GetField("_titleBar", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(this);
                bar?.GetType().GetProperty("TitleText")?.SetValue(bar, text);
            }
            catch { }   // the title is a nicety: the page works without it
        }

        private JObject? SelectedFolder()
        {
            return _cloudFolders.OfType<JObject>().FirstOrDefault(f => f["key"].ToStr() == _folderKey && _folderKey.Length > 0);
        }

        private FieldSelect? SelectField(string id)
        {
            return Fields.Search(id) as FieldSelect;
        }

        // True once the platform has cancelled this screen (it was left). Read by name: Screen.IsCancel is newer than
        // the MecWise.Blazor.Components.dll this project compiles against; where it is missing, nothing counts as left.
        private bool ScreenLeft()
        {
            try { return GetType().GetProperty("IsCancel")?.GetValue(this) is bool left && left; }
            catch { return false; }
        }

        // Opens the photo that just came in, as the list would open it (the same keys and parameters). No history
        // entry, so Return still goes back to the list.
        private async Task OpenPhotoAsync(string runNo)
        {
            string keys = string.IsNullOrWhiteSpace(FIELD_KEYS) ? "COMP_CODE,DOC_TYPE,DEPT_CODE,RUN_NO,LINE_NO" : FIELD_KEYS;
            Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["COMP_CODE"] = Comp(), ["DOC_TYPE"] = "TLB", ["DEPT_CODE"] = "GEN", ["RUN_NO"] = runNo, ["LINE_NO"] = "10"
            };
            string param = string.Join(",", keys.Split(',').Select(k => values.TryGetValue(k.Trim(), out string? v) ? v.Replace(",", "%comma%") : ""));
            State?.Delete();
            await NavigateToAsync(RecordUri(ScreenMode.Update, keys, PARENT_KEYS, param), false);
        }

        // This screen's address for a record, built the way the platform's Screen.BuildUri builds it (other query values
        // carried over, MODE/KEYS/PARENT_KEYS/PARAM replaced) plus RELOAD=1 - as the review screen's Previous/Next do it,
        // because BuildUri is newer than the MecWise.Blazor.Components.dll this project compiles against.
        private string RecordUri(ScreenMode mode, string keys, string parentKeys, string param)
        {
            UriBuilder uriBuilder = new UriBuilder(ToAbsoluteUri("EpfScreen/" + SCRN_ID));
            var query = System.Web.HttpUtility.ParseQueryString(uriBuilder.Query);
            try
            {
                var current = System.Web.HttpUtility.ParseQueryString(new Uri(CURRENT_URL).Query);
                foreach (string? key in current.AllKeys)
                {
                    if (key == null || new[] { "MODE", "KEYS", "PARENT_KEYS", "PARAM", "RETURN", "CALLER_SCRN_ID", "RELOAD" }.Contains(key)) continue;
                    query[key] = current[key];
                }
            }
            catch { }   // no current address to carry over - the values below are all it needs
            query["MODE"] = ((int)mode).ToString(System.Globalization.CultureInfo.InvariantCulture);
            query["KEYS"] = keys;
            query["PARENT_KEYS"] = string.IsNullOrWhiteSpace(parentKeys) ? keys : parentKeys;
            query["PARAM"] = param;
            query["RELOAD"] = "1";
            uriBuilder.Query = query.ToString();
            return uriBuilder.Uri.ToString();
        }

        private static string NoteHtml(string text)
        {
            return "<div style='padding:10px 2px;color:#5F697F;'>" + System.Net.WebUtility.HtmlEncode(text) + "</div>";
        }

        // A line over a thin bar that is doneSteps of totalSteps full, e.g. "Importing 2 of 3 · DJI_..._0018_Z.jpg".
        private static string ProgressHtml(string text, int doneSteps, int totalSteps)
        {
            int pct = (int)Math.Round(100.0 * Math.Max(0, doneSteps) / Math.Max(1, totalSteps));
            return "<div style='padding:10px 2px;color:#1F1B24;'>" + System.Net.WebUtility.HtmlEncode(text) +
                   "<div style='margin-top:6px;max-width:560px;height:6px;background:#EEE9F4;border-radius:3px;overflow:hidden;'>" +
                   "<div style='height:100%;width:" + pct + "%;background:#6E45A8;'></div></div></div>";
        }

        // A tab's Literal (LIT_IMPORT, LIT_EXPORT, LIT_RUNS); Import falls back to LIT_LABEL on a form without LIT_IMPORT.
        private FieldLiteral? NoteLiteral(string id)
        {
            return (Fields.Search(id) as FieldLiteral) ?? (Fields.Search(id + " ") as FieldLiteral);
        }

        private void SetExportNote(string html)
        {
            FieldLiteral? literal = NoteLiteral(LIT_EXPORT);
            // On the Agent page the tab's own Use case box, which carries the "1. Dataset" heading (TRN_LABEL_BLZ.js), is
            // hidden: the heading goes over the note instead, in the same look.
            if (literal != null) literal.Caption = (AgentPage() ? DatasetHeadingHtml : "") + (html ?? "");
        }

        // The note under it starts with 10px of padding, the same gap the stylesheet's heading leaves.
        const string DatasetHeadingHtml = "<div style='margin:0;color:#24212B;font-weight:700;font-size:14px;" +
                                          "text-decoration:underline;text-underline-offset:3px;'>1. Dataset</div>";

        private static string Plural(int n, string one, string many)
        {
            return n + " " + (n == 1 ? one : many);
        }

        #endregion

        #region "Export for training (opened with New, second tab)"

        // Use case (Form Builder: OnChange = ExportUseCaseChanged): what an export of it would hold now.
        public async Task ExportUseCaseChanged(object sender, object e)
        {
            _useCaseKey = GetFieldValue<string>(FLD_USE_CASE).ToStr();
            _exportError = "";
            ShowExportSummary();
            FillTrainDefaults();
            ShowTrainNote();
            EnableExportFields();
            Refresh();
            await Task.CompletedTask;
        }

        // Export only (Form Builder: OnClick = CloudExportClick): every DONE photo of the use case into the next zip in
        // the cloud (RunExportAsync). LIT_TRAIN then says it was not sent for training.
        public async Task CloudExportClick(object sender, object e)
        {
            JObject? useCase = ExportableUseCase();
            if (useCase == null) return;
            ExportResult r = await RunExportAsync(useCase);
            if (r.Left) return;
            if (r.Error.Length > 0)
            {
                _exportError = r.Error;
                Session.ToastMessage(r.Error, ToastMessageType.error);
            }
            else
            {
                Session.ToastMessage(r.Message, ToastMessageType.success);
                _trainPanel = new JObject { ["kind"] = "exported", ["useCase"] = r.UseCase, ["version"] = r.Version, ["photos"] = r.Photos };
            }
            // Read again: the version just made is now the last export, and the next one moves up.
            await LoadExportAsync();
            EnableImportFields();
            Refresh();
        }

        // Export & start training (OnClick = CloudExportTrainClick): the same export, then the server leaves an order for
        // the training job and rings its doorbell (StartTraining). Azure starts the job within about a minute; it turns
        // the GPU VM on, trains, and turns it off (BO_folder\Training\TRAIN_JOB.md).
        public async Task CloudExportTrainClick(object sender, object e)
        {
            JObject? useCase = ExportableUseCase();
            if (useCase == null) return;
            string name = useCase["useCase"].ToStr();
            if (!_trainingOpen)
            {
                Session.ToastMessage(_trainingNote, ToastMessageType.info);
                return;
            }
            if (useCase["lastRun"] is JObject run && run["running"].ToBool())
            {
                Session.ToastMessage(name + " " + run["version"].ToStr() + " is still training. Start the next one when it's finished.", ToastMessageType.info);
                return;
            }
            // the Agent page trains with the agent row's epochs (⚙ AI settings); New's tab with its own Epochs box
            string epochs = AgentPage() ? AgentEpochs() : FieldText(FLD_EPOCHS, "100"), size = FieldText(FLD_IMG_SIZE, "640");
            if (!int.TryParse(epochs, out int ep) || ep < 1 || ep > 300)
            {
                if (AgentPage())
                {
                    Session.ToastMessage("The epochs on " + name + "'s agent row must be a whole number from 1 to 300. Change them in ⚙ AI settings.", ToastMessageType.info);
                    return;
                }
                ShowAdvanced(true);
                Session.ToastMessage("Epochs: a whole number from 1 to 300, please.", ToastMessageType.info);
                return;
            }
            if (!int.TryParse(size, out int px) || px < 320 || px > 1280 || px % 32 != 0)
            {
                ShowAdvanced(true);
                Session.ToastMessage("Image size: a multiple of 32 from 320 to 1280, please (640 is the tile size).", ToastMessageType.info);
                return;
            }
            string from = "";                            // always a fresh start
            string runName = FieldText(FLD_RUN_NAME, "");

            ExportResult r = await RunExportAsync(useCase);
            if (r.Left) return;
            if (r.Error.Length == 0)
            {
                SetTrainNote(ProgressHtml("Sending " + name + " " + r.Version + " to the training robot...", 1, 2));
                Refresh();
                JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "StartTraining", Comp(), name, r.Version,
                    from, ep.ToString(System.Globalization.CultureInfo.InvariantCulture), px.ToString(System.Globalization.CultureInfo.InvariantCulture), runName);
                if (ScreenLeft()) return;
                if (res != null && res["ok"].ToBool())
                {
                    bool rang = res["rang"].ToBool();
                    _trainPanel = new JObject
                    {
                        ["kind"] = "started", ["useCase"] = name, ["version"] = r.Version, ["photos"] = r.Photos, ["rang"] = rang,
                        ["message"] = res["message"].ToStr(), ["models"] = res["models"].ToInt()
                    };
                    Session.ToastMessage(rang ? name + " " + r.Version + " exported and sent for training." : res["message"].ToStr(),
                                         rang ? ToastMessageType.success : ToastMessageType.info);
                    _runsUseCase = name;                    // the Training runs tab follows the run that was just started
                    FillRunsUseCases();
                    _ = LoadRunsAsync();
                }
                else
                {
                    string why = res == null ? "the server did not answer" : res["message"].ToStr();
                    _trainPanel = new JObject { ["kind"] = "notStarted", ["useCase"] = name, ["version"] = r.Version, ["photos"] = r.Photos, ["message"] = why };
                    Session.ToastMessage("Exported as " + name + " " + r.Version + ", but the training wasn't started: " + why, ToastMessageType.error);
                }
            }
            else
            {
                _exportError = r.Error;
                Session.ToastMessage(r.Error, ToastMessageType.error);
            }
            await LoadExportAsync();
            EnableImportFields();
            Refresh();
        }

        // Both buttons: the use case on screen, when it can be exported; otherwise says why and gives null.
        private JObject? ExportableUseCase()
        {
            if (_exporting || _importing) return null;
            _useCaseKey = GetFieldValue<string>(FLD_USE_CASE).ToStr();
            JObject? useCase = SelectedUseCase();
            if (useCase == null)
            {
                Session.ToastMessage(AgentPage() && _useCaseKey.Length > 0 ? "There are no " + _useCaseKey + " photos in the Labelling list yet."
                                     : "Pick a use case first.", ToastMessageType.info);
                return null;
            }
            if (!_exportConfigured || _exportReadOnly)
            {
                Session.ToastMessage(_exportMessage.Length > 0 ? _exportMessage : "Exporting isn't possible here.", ToastMessageType.info);
                return null;
            }
            if (useCase["done"].ToInt() == 0)
            {
                Session.ToastMessage("No " + useCase["useCase"].ToStr() + " photo is Done yet. A photo goes in once every one of its tiles is ticked Done.", ToastMessageType.info);
                return null;
            }
            return useCase;
        }

        private sealed class ExportResult
        {
            public bool Left;                    // the page was left half way: nothing was committed
            public string Error = "";
            public string Message = "";          // FinishExport's, on success
            public string UseCase = "", Version = "";
            public int Photos;
        }

        // Every DONE photo of the use case into the next zip in the cloud. One server call starts it, one per photo packs
        // it (so the bar moves and nothing times out), and the last puts it in the cloud. Leaving the page half way
        // leaves nothing in the cloud.
        private async Task<ExportResult> RunExportAsync(JObject useCase)
        {
            string name = useCase["useCase"].ToStr();
            ExportResult r = new ExportResult { UseCase = name };
            _exporting = true;
            _exportError = "";
            EnableExportFields();
            EnableImportFields();
            try
            {
                SetExportNote(ProgressHtml("Getting " + name + " ready...", 0, 1));
                Refresh();
                JObject start = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "StartExport", Comp(), name);
                if (start == null) r.Error = "The server did not answer while starting the export.";
                else if (!start["ok"].ToBool()) r.Error = start["message"].ToStr();
                else
                {
                    string buildId = start["buildId"].ToStr();
                    string version = start["version"].ToStr();
                    JArray photos = start["photos"] as JArray ?? new JArray();
                    int steps = photos.Count + 1;
                    for (int k = 0; k < photos.Count && r.Error.Length == 0; k++)
                    {
                        if (ScreenLeft())   // the page was left: nothing was committed, so nothing appears in the cloud
                        {
                            r.Left = true;
                            return r;
                        }
                        string file = photos[k]["file"].ToStr();
                        SetExportNote(ProgressHtml("Packing " + (k + 1) + " of " + photos.Count + " · " + file, k, steps));
                        Refresh();
                        JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "ExportPhoto",
                            Comp(), buildId, k.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        if (res == null) r.Error = "The server did not answer while packing " + file + ".";
                        else if (!res["ok"].ToBool()) r.Error = res["message"].ToStr();
                    }
                    if (r.Error.Length == 0)
                    {
                        if (ScreenLeft())
                        {
                            r.Left = true;
                            return r;
                        }
                        SetExportNote(ProgressHtml("Putting " + name + " " + version + " in the cloud...", photos.Count, steps));
                        Refresh();
                        JObject finish = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "FinishExport", Comp(), buildId);
                        if (finish == null) r.Error = "The server did not answer while putting " + name + " " + version + " in the cloud.";
                        else if (!finish["ok"].ToBool()) r.Error = finish["message"].ToStr();
                        else
                        {
                            r.Message = finish["message"].ToStr();
                            r.Version = finish["version"].ToStr().Length > 0 ? finish["version"].ToStr() : version;
                            r.Photos = finish["photos"].ToInt();
                        }
                    }
                }
            }
            finally
            {
                _exporting = false;
            }
            r.Left = ScreenLeft();
            return r;
        }

        // One server call: each use case, what an export of it would hold now, and its versions (SPEC.md, GetExportInfo).
        private async Task LoadExportAsync()
        {
            _exportLoaded = true;
            if (_useCases.Count == 0) SetExportNote(NoteHtml("Counting the Done photos..."));
            Refresh();

            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetExportInfo", Comp());
            if (res == null)
            {
                _useCases = new JArray();
                _exportConfigured = false;
                _exportMessage = "The use cases could not be loaded. Press Return, then + New to try again.";
            }
            else
            {
                _useCases = res["useCases"] as JArray ?? new JArray();
                _exportReadOnly = res["readOnly"].ToBool();
                _exportConfigured = res["configured"].ToBool();
                _trainingOpen = res["trainingOpen"] == null || res["trainingOpen"].ToBool();
                _trainingNote = res["trainingNote"].ToStr();
                _exportMessage = res["denied"].ToBool() || !res["ok"].ToBool() || !_exportConfigured ? res["message"].ToStr()
                    : _useCases.Count == 0 ? "There are no photos in the Labelling list yet."
                    : _exportReadOnly ? "You can see the use cases, but exporting needs the right to add photos here."
                    : res["message"].ToStr();   // e.g. the cloud couldn't be read to find the versions
            }
            FillUseCases();
            ShowExportSummary();
            FillTrainDefaults();
            ShowTrainNote();
            Refresh();
        }

        private void FillUseCases()
        {
            FieldSelect? field = SelectField(FLD_USE_CASE);
            if (field != null)
            {
                field.PlaceHolder = _useCases.Count > 0 ? "Pick a use case" : "No photos yet";
                field.Items.Clear();
                foreach (JObject u in _useCases.OfType<JObject>()) field.AddItem(u["useCase"].ToStr(), u["text"].ToStr());
            }
            if (AgentPage()) _useCaseKey = _agentUseCase;     // the Agent page's Use case box decides
            else if (SelectedUseCase() == null) _useCaseKey = _useCases.Count == 1 ? _useCases[0]["useCase"].ToStr() : "";
            SetFieldValue(FLD_USE_CASE, _useCaseKey);
            EnableExportFields();
        }

        // The Export tab's note (the user's design, 16 Oct 2026). For the picked use case: four cards (photos ready,
        // tiles included, boxes, new since the last training), how many photos are kept back for testing, the boxes per
        // class as bars with a warning for a class that falls far behind, then which version an export makes.
        // Otherwise, what to do.
        private void ShowExportSummary()
        {
            if (_exporting) return;
            JObject? u = SelectedUseCase();
            List<string> lines = new List<string>();
            if (_exportError.Length > 0) lines.Add(LineHtml(_exportError, "#B3261E"));

            if (u == null)
            {
                string why = AgentPage() && _agentMessage.Length > 0 ? _agentMessage
                    : AgentPage() && _useCaseKey.Length > 0 ? "There are no " + _useCaseKey + " photos in the Labelling list yet. Bring some in with + New."
                    : _exportMessage.Length > 0 ? _exportMessage
                    : "Pick a use case. Every photo whose tiles are all ticked Done goes in; tiles marked Nothing to check stay out.";
                lines.Add(LineHtml(why, ""));
                SetExportNote(NotesHtml(lines));
                return;
            }

            string name = u["useCase"].ToStr();
            int done = u["done"].ToInt();
            string next = u["next"].ToStr();
            lines.Add(DatasetCardsHtml(u));

            JArray perClass = u["perClass"] as JArray ?? new JArray();
            if (done == 0)
            {
                lines.Add(LineHtml("No " + name + " photo is Done yet. A photo goes in once every one of its tiles is ticked Done.", "#1F1B24"));
            }
            else
            {
                int val = u["valPhotos"].ToInt();
                lines.Add("<div style='margin-top:8px;color:#24212B;'>Kept back for testing: " +
                          (val > 0 ? "<b>" + Html(Plural(val, "photo", "photos")) + "</b>"
                                   : "<span style='color:#8A5300;'>none yet (about 1 photo in 5 is, as more are labelled)</span>") + "</div>");
                if (perClass.Count > 0) lines.Add(ClassBarsHtml(perClass));
            }

            JObject? last = u["last"] as JObject;
            string version = next.Length > 0 ? "An export now makes " + name + " " + next + ". " : "";
            if (last != null)
            {
                string text = "Last export: " + last["version"].ToStr();
                if (last["atText"].ToStr().Length > 0) text += " · " + last["atText"].ToStr();
                lines.Add("<div style='margin-top:10px;'>" + Html(version + text + ".") + "</div>");
            }
            else if (next.Length > 0)
            {
                lines.Add("<div style='margin-top:10px;'>" + Html(version + "Last export: none yet.") + "</div>");
            }

            if (_exportMessage.Length > 0) lines.Add(LineHtml(_exportMessage, "#8A5A00"));
            SetExportNote(NotesHtml(lines));
        }

        // The four cards over the dataset: one row of four, or two rows of two when the tab is narrow (never 3 + 1),
        // as two pairs that sit side by side when both fit.
        private static string DatasetCardsHtml(JObject u)
        {
            int photos = u["photos"].ToInt(), done = u["done"].ToInt(), notDone = Math.Max(0, photos - done);
            int classes = (u["perClass"] as JArray ?? new JArray()).Count;
            int fresh = u["newPhotos"].ToInt();
            JObject? training = u["training"] as JObject;
            string trained = training == null ? "not trained yet"
                : "last trained " + (training["atText"].ToStr().Length > 0 ? training["atText"].ToStr() : training["version"].ToStr());
            const string pair = "<div style='display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:8px;'>";
            return "<div style='display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,300px),1fr));gap:8px;'>" +
                   pair +
                   CardHtml("Photos ready", Num(done), "", notDone > 0 ? Num(notDone) + " still being labelled" : "every photo is Done") +
                   CardHtml("Tiles included", Num(u["tiles"].ToInt()), "", Num(u["noPlantsTiles"].ToInt()) + " \"Nothing to check\" left out") +
                   "</div>" + pair +
                   CardHtml("Boxes", Num(u["boxes"].ToInt()), "", "across " + Plural(classes, "class", "classes")) +
                   CardHtml("New since last training", fresh >= 0 ? Num(fresh) : "–", fresh == 1 ? "photo" : "photos", trained) +
                   "</div></div>";
        }

        private static string CardHtml(string label, string number, string unit, string below)
        {
            return "<div style='border:1px solid #DED8E7;border-radius:4px;padding:9px 10px;min-width:0;background:#FFFFFF;'>" +
                   "<div style='font-size:11px;color:#686272;'>" + Html(label) + "</div>" +
                   "<div style='font-size:22px;font-weight:700;color:#24212B;margin:2px 0;'>" + Html(number) +
                   (unit.Length > 0 ? " <span style='font-size:15px;'>" + Html(unit) + "</span>" : "") + "</div>" +
                   "<div style='font-size:11px;color:#686272;'>" + Html(below) + "</div></div>";
        }

        // Boxes per class: a bar each, in the class colour, longest = the class with the most boxes. A class with no
        // boxes, or far fewer than the biggest (under a quarter of it), gets a line saying so.
        private static string ClassBarsHtml(JArray perClass)
        {
            List<JObject> rows = perClass.OfType<JObject>().ToList();
            int max = Math.Max(1, rows.Max(r => r["boxes"].ToInt()));
            System.Text.StringBuilder html = new System.Text.StringBuilder(
                "<div style='border:1px solid #DED8E7;border-radius:4px;margin-top:10px;overflow:hidden;background:#FFFFFF;'>" +
                "<div style='background:#E8DEF3;color:#24212B;font-size:12px;font-weight:700;padding:7px 10px;'>Boxes per class</div>");
            foreach (JObject r in rows)
            {
                int n = r["boxes"].ToInt();
                string colour = SafeColour(r["colour"].ToStr());
                string pct = (100.0 * n / max).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
                html.Append("<div style='display:grid;grid-template-columns:12px minmax(80px,150px) minmax(0,1fr) 52px;gap:10px;" +
                            "align-items:center;padding:7px 10px;border-top:1px solid #DED8E7;font-size:12.5px;color:#24212B;'>" +
                            "<span style='width:11px;height:11px;border-radius:2px;background:" + colour + ";'></span>" +
                            "<span style='min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;'>" + Html(r["name"].ToStr()) + "</span>" +
                            "<span style='height:7px;background:#F1EFF4;border-radius:4px;overflow:hidden;'>" +
                            "<span style='display:block;height:100%;width:" + pct + "%;background:" + colour + ";border-radius:4px;'></span></span>" +
                            "<span style='text-align:right;font-weight:700;'>" + Num(n) + "</span></div>");
            }

            List<string> none = rows.Where(r => r["boxes"].ToInt() == 0).Select(r => r["name"].ToStr()).ToList();
            List<string> few = max < 20 ? new List<string>()
                : rows.Where(r => r["boxes"].ToInt() > 0 && r["boxes"].ToInt() * 4 < max).Select(r => r["name"].ToStr()).ToList();
            List<string> warnings = new List<string>();
            if (none.Count > 0) warnings.Add(JoinNames(none) + (none.Count == 1 ? " has" : " have") + " no boxes yet, so the model can't learn " + (none.Count == 1 ? "it." : "them."));
            if (few.Count > 0) warnings.Add(JoinNames(few) + (few.Count == 1 ? " has" : " have") + " far fewer boxes than the others. The model may miss " +
                                            (few.Count == 1 ? "it" : "them") + ", so label a few more if you can.");
            if (warnings.Count > 0)
            {
                html.Append("<div style='border-top:1px solid #DED8E7;padding:8px 10px;font-size:12px;color:#8A5300;'>" + Html(string.Join(" ", warnings)) + "</div>");
            }
            return html.Append("</div>").ToString();
        }

        private static string JoinNames(List<string> names)
        {
            return names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[names.Count - 1];
        }

        // A class colour from Manage classes ("#RRGGBB"), or grey if it isn't one, before it goes into a style.
        private static string SafeColour(string colour)
        {
            return System.Text.RegularExpressions.Regex.IsMatch(colour ?? "", "^#[0-9A-Fa-f]{6}$") ? colour! : "#8E879A";
        }

        private static string Num(int n)
        {
            return n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string Html(string text)
        {
            return System.Net.WebUtility.HtmlEncode(text ?? "");
        }

        private void EnableExportFields()
        {
            bool busy = _exporting || _importing;
            SetFieldDisable(FLD_USE_CASE, busy || _useCases.Count == 0);
            SetFieldDisable(BTN_EXPORT, busy || _exportReadOnly || !_exportConfigured || _useCases.Count == 0);
            bool running = SelectedUseCase()?["lastRun"] is JObject run && run["running"].ToBool();
            // none of the models would finish before the VM switches itself off (30 Nov 2026)
            bool tooLate = SelectedUseCase()?["train"] is JObject plan && plan["fit"].ToInt() == 0;
            SetFieldDisable(BTN_EXPORT_TRAIN, busy || _exportReadOnly || !_exportConfigured || _useCases.Count == 0 || !_trainingOpen || running || tooLate);
            foreach (string id in new[] { FLD_RUN_NAME, FLD_EPOCHS, FLD_IMG_SIZE, BTN_ADVANCED }) SetFieldDisable(id, busy);
            if (AgentPage())
            {
                SetFieldDisable(FLD_AGENT_USE_CASE, busy || _agentUseCases.Count == 0);
                SetFieldDisable(BTN_AI_SETTINGS, busy || _agentUseCase.Length == 0);
            }
        }

        #region "Export & start training (the tab's right side)"

        // Epochs 100 and Image size 640 when empty (train_rfdetr.py's own defaults).
        private void FillTrainDefaults()
        {
            if (FieldText(FLD_EPOCHS, "").Length == 0) SetFieldValue(FLD_EPOCHS, "100");
            if (FieldText(FLD_IMG_SIZE, "").Length == 0) SetFieldValue(FLD_IMG_SIZE, "640");
        }

        // Advanced settings (Form Builder: OnClick = AdvancedClick): shows or folds away Epochs and Image size.
        public async Task AdvancedClick(object sender, object e)
        {
            ShowAdvanced(!_advanced);
            Refresh();
            await Task.CompletedTask;
        }

        private void ShowAdvanced(bool show)
        {
            _advanced = show;
            SetFieldVisible(FLD_EPOCHS, show);
            SetFieldVisible(FLD_IMG_SIZE, show);
            // and their row (a Column Field holding just the two), so no empty box is left behind
            string row = Fields.Search(FLD_EPOCHS)?.ParentFieldID ?? "";
            if (row.Length > 0 && Fields.Search(FLD_IMG_SIZE)?.ParentFieldID == row && Fields.Search(FLD_RUN_NAME)?.ParentFieldID != row)
            {
                Field? box = Fields.Search(row);
                if (box != null) box.Visible = show;
            }
            Field? button = Fields.Search(BTN_ADVANCED);
            if (button != null) button.Description = show ? "▾ Hide advanced settings" : "▸ Advanced settings";
        }

        // The user's design for the right side's buttons, in the theme's own classes: Export Only white with a purple
        // edge (btn-outline-primary), Advanced settings a link (btn-link; TRN_LABEL_BLZ.js makes it purple and adds the
        // "1. Dataset" / "2. Train" headings). A button without a btn- class gets btn-primary from the platform.
        private void StyleExportButtons()
        {
            SetButtonClass(BTN_EXPORT, "btn-outline-primary");
            SetButtonClass(BTN_ADVANCED, "btn-link");
        }

        private void SetButtonClass(string id, string btnClass)
        {
            Field? f = Fields.Search(id);
            if (f == null) return;
            List<string> classes = (f.StyleClass ?? "").Split(' ').Where(c => c.Length > 0 && !c.StartsWith("btn-")).ToList();
            classes.Add(btnClass);
            f.StyleClass = string.Join(" ", classes);
        }

        // LIT_TRAIN, under the two buttons: what the last button press did (for the use case on screen), or else a run
        // that is going, the last run, and the 18:00 rule.
        private void ShowTrainNote()
        {
            if (_exporting) return;
            JObject? u = SelectedUseCase();
            List<string> lines = new List<string>();
            JObject? p = _trainPanel;
            if (u != null && p != null && p["useCase"].ToStr() == u["useCase"].ToStr())
            {
                string label = p["useCase"].ToStr() + " " + p["version"].ToStr();
                switch (p["kind"].ToStr())
                {
                    case "started":
                        bool rang = p["rang"].ToBool();
                        int models = p["models"].ToInt();
                        lines.Add(TitleHtml("Training run " + label + " started" + (models > 1 ? " · " + models + " models, one after another" : "")));
                        lines.Add(StepHtml(true, "Dataset exported (" + Plural(p["photos"].ToInt(), "photo", "photos") + ")"));
                        lines.Add(StepHtml(rang, rang ? "Sent to the training robot" : "Saved for the training robot"));
                        lines.Add(StepHtml(false, "Waiting for training to begin (about a minute)"));
                        // the server's own words: how many models, about how long, and any that won't fit before 7 pm
                        lines.Add(SmallHtml(rang ? p["message"].ToStr() + " You can close this screen." : p["message"].ToStr()));
                        break;
                    case "notStarted":
                        lines.Add(TitleHtml("Exported as " + label));
                        lines.Add(LineHtml("Not sent for training: " + p["message"].ToStr(), "#B3261E"));
                        break;
                    default:
                        lines.Add(LineHtml("Dataset exported as " + label + ". Not sent for training.", "#1F1B24"));
                        break;
                }
            }
            else if (u != null)
            {
                JObject? run = u["lastRun"] as JObject;
                if (run != null && run["running"].ToBool())
                {
                    lines.Add(TitleHtml("Training " + u["useCase"].ToStr() + " " + run["version"].ToStr()));
                    lines.Add(LineHtml(run["message"].ToStr(), "#1F1B24"));
                    lines.Add(SmallHtml("As of " + run["updatedText"].ToStr() + ". The next training can start once it's finished."));
                }
                else
                {
                    if (!_trainingOpen) lines.Add(LineHtml(_trainingNote, "#8A5300"));
                    if (run != null) lines.Add(SmallHtml(LastRunText(u["useCase"].ToStr(), run)));
                    else if (_trainingOpen) lines.Add(SmallHtml("Export & start training exports, then the training robot starts within about a minute."));
                    if (AgentPage())
                    {
                        bool several = ((u["train"] as JObject)?["models"] as JArray)?.Count > 1;
                        lines.Add(SmallHtml((several ? "Each model trains for up to " : "Trains for up to ") + AgentEpochs() + " epochs, as set in ⚙ AI settings."));
                        lines.Add(SmallHtml(ModelInUseText(u)));
                    }
                }
            }
            SetTrainNote(lines.Count > 0 ? NotesHtml(lines) : "");
            _ = ShowTrainPlanAsync(u);
        }

        // Build training set's "Models for this run" (30 Nov 2026): the agent row's models and what a run started now would
        // do (GetExportInfo's "train"), drawn by TRN_LABEL_BLZ.js at the top of LIT_TRAIN's column; and the button says how
        // many models it trains, and can't be pressed when none would finish before the VM switches off.
        private async Task ShowTrainPlanAsync(JObject? u)
        {
            JObject? plan = u?["train"] as JObject;
            Field? button = Fields.Search(BTN_EXPORT_TRAIN);
            int fit = plan?["fit"].ToInt() ?? 0;
            bool running = u?["lastRun"] is JObject run && run["running"].ToBool();
            if (button != null)
            {
                string caption = plan == null || !_trainingOpen || running ? "Export & start training"
                    : fit == 0 ? "Export & train (too late today)"
                    : "Export & train " + fit + (fit == 1 ? " model" : " models");
                if (button.Description != caption)
                {
                    button.Description = caption;
                    Refresh();
                }
            }
            FieldLiteral? lit = NoteLiteral(LIT_TRAIN);
            if (lit == null) return;
            JObject? shown = plan == null ? null : (JObject)plan.DeepClone();
            if (shown != null)
            {
                shown["open"] = _trainingOpen;
                shown["running"] = running;
            }
            try
            {
                await Session.ExecJSAsync(JS_TRAIN_PLAN, lit.ElementID, shown == null ? "" : shown.ToString(Formatting.None));
            }
            catch
            {
                // an older TRN_LABEL_BLZ.js in the browser's cache: the notes and the button still say enough
            }
        }

        // "Model in use: v8 · RF-DETR Medium (mAP50 0.40)." from the agent row (⚙ AI settings, or Use this model)
        private string ModelInUseText(JObject u)
        {
            string text = AgentRow(_agentUseCase)?["modelInUse"].ToStr() ?? "";
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(text, "^v([0-9]{1,6})(?:/([a-z0-9-]{1,40}))?$");
            if (!m.Success) return "Model in use: none yet (Use this model, on Train the model).";
            string version = "v" + m.Groups[1].Value, model = m.Groups[2].Success && m.Groups[2].Value.Length > 0 ? m.Groups[2].Value : "rfdetr-medium";
            JObject? found = (u["models"] as JArray ?? new JArray()).OfType<JObject>()
                .FirstOrDefault(x => x["version"].ToStr() == version && (x["model"].ToStr().Length == 0 ? "rfdetr-medium" : x["model"].ToStr()) == model);
            string name = found?["modelName"].ToStr() ?? "";
            if (name.Length == 0) name = model == "rfdetr-medium" ? "RF-DETR Medium" : model == "rfdetr-large" ? "RF-DETR Large" : model;
            string score = found?["map50"] is JValue s && s.Type != JTokenType.Null
                ? " (mAP50 " + s.Value<double>().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")" : "";
            return "Model in use: " + version + " · " + name + score + ".";
        }

        private static string LastRunText(string useCase, JObject run)
        {
            string label = "Last training: " + useCase + " " + run["version"].ToStr();
            if (run["stage"].ToStr() == "finished")
            {
                string score = run["map50"] is JValue s && s.Type != JTokenType.Null
                    ? " · mAP50 " + s.Value<double>().ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "";
                string best = run["bestName"].ToStr();
                if (best.Length > 0 && score.Length > 0) score = " · best " + best + ", mAP50" + score.Substring(" · mAP50".Length);
                return label + ", finished " + run["updatedText"].ToStr() + score + ".";
            }
            if (run["stopped"].ToBool()) return label + " stopped answering (" + run["message"].ToStr() + ").";
            return label + " didn't finish: " + (run["error"].ToStr().Length > 0 ? run["error"].ToStr() : run["message"].ToStr());
        }

        private void SetTrainNote(string html)
        {
            FieldLiteral? literal = NoteLiteral(LIT_TRAIN);
            if (literal != null) literal.Caption = html ?? "";
        }

        private static string TitleHtml(string text)
        {
            return "<div style='font-weight:700;color:#24212B;margin-bottom:4px;'>" + Html(text) + "</div>";
        }

        // One step of a started run: done (a green tick) or still to come (an open circle)
        private static string StepHtml(bool done, string text)
        {
            return "<div style='color:" + (done ? "#24212B" : "#686272") + ";'><span style='display:inline-block;width:18px;color:" +
                   (done ? "#2E8049" : "#8E879A") + ";font-weight:700;'>" + (done ? "✓" : "○") + "</span>" + Html(text) + "</div>";
        }

        private static string SmallHtml(string text)
        {
            return "<div style='font-size:12px;color:#686272;margin-top:6px;'>" + Html(text) + "</div>";
        }

        // A field's text, or the fallback when it is empty
        private string FieldText(string id, string fallback)
        {
            string v = GetFieldValue<string>(id).ToStr().Trim();
            return v.Length > 0 ? v : fallback;
        }

        #endregion

        #region "Training runs (the third tab, drawn by TRN_LABEL_BLZ.js)"

        // The tab's Use case dropdown: the Export tab's use cases; starts on the one picked there.
        private void FillRunsUseCases()
        {
            FieldSelect? field = SelectField(FLD_RUNS_USE_CASE);
            if (field != null)
            {
                field.PlaceHolder = _useCases.Count > 0 ? "Pick a use case" : "No photos yet";
                field.Items.Clear();
                foreach (JObject u in _useCases.OfType<JObject>()) field.AddItem(u["useCase"].ToStr(), u["useCase"].ToStr());
            }
            bool known = _useCases.OfType<JObject>().Any(u => u["useCase"].ToStr() == _runsUseCase);
            if (AgentPage()) _runsUseCase = _agentUseCase;    // the Agent page's Use case box decides
            else if (!known) _runsUseCase = _useCaseKey.Length > 0 ? _useCaseKey : _useCases.Count > 0 ? _useCases[0]["useCase"].ToStr() : "";
            SetFieldValue(FLD_RUNS_USE_CASE, _runsUseCase);
            SetFieldDisable(FLD_RUNS_USE_CASE, _useCases.Count == 0);
        }

        // Use case (Form Builder: OnChange = RunsUseCaseChanged)
        public async Task RunsUseCaseChanged(object sender, object e)
        {
            _runsUseCase = GetFieldValue<string>(FLD_RUNS_USE_CASE).ToStr();
            await LoadRunsAsync();
        }

        // One server call for the use case's runs, then the JS draws them. While one is going, PollRunsAsync keeps it
        // fresh. An older load (another use case picked, the page left) stops at its next step.
        private async Task LoadRunsAsync()
        {
            int seq = ++_runsSeq;
            if (_runsUseCase.Length == 0)
            {
                _runs = null;
                await SetRunsNoteAsync(_useCases.Count == 0 ? "There are no photos in the Labelling list yet." : "Pick a use case.");
                return;
            }
            if (_runs == null) await SetRunsNoteAsync("Reading the training runs...");
            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetTrainingRuns", Comp(), _runsUseCase, "");
            if (seq != _runsSeq || ScreenLeft()) return;
            _runs = res ?? new JObject { ["ok"] = false, ["message"] = "The training runs could not be loaded. Press Return, then + New to try again." };
            await ShowRunsAsync();
            if (_runs["running"].ToBool()) _ = PollRunsAsync(seq);
        }

        // Every few seconds while a run is going: that run alone from the server, into what is on screen. Once it ends,
        // everything is read again (the new model then shows in the table, and in the Export tab's numbers).
        private async Task PollRunsAsync(int seq)
        {
            for (int i = 0; i < RunsPollMax; i++)
            {
                await Task.Delay(RunsPollSeconds * 1000);
                if (seq != _runsSeq || ScreenLeft() || ScrnMode != ScreenMode.Add || _runs == null) return;
                JObject? going = (_runs["runs"] as JArray ?? new JArray()).OfType<JObject>().FirstOrDefault(r => r["running"].ToBool());
                if (going == null) return;
                JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetTrainingRuns", Comp(), _runsUseCase, going["version"].ToStr());
                if (seq != _runsSeq || ScreenLeft()) return;
                JObject? fresh = (res?["runs"] as JArray)?.OfType<JObject>().FirstOrDefault();
                if (fresh == null) continue;                // a blip: ask again next time
                if (!fresh["running"].ToBool())
                {
                    await LoadRunsAsync();                  // it ended: the whole list again, and the Export tab
                    await LoadExportAsync();
                    return;
                }
                going.Replace(fresh);
                await ShowRunsAsync();
            }
        }

        // Hands the runs to the JS, which draws into LIT_RUNS. The Literal's own content is always empty: the JS draws
        // beside it, and a note of Blazor's that the JS had removed crashed Blazor's next redraw (16 Oct 2026).
        private async Task ShowRunsAsync()
        {
            FieldLiteral? lit = NoteLiteral(LIT_RUNS);
            if (lit == null || _runs == null) return;
            _runsStamp = Guid.NewGuid().ToString("N");
            try
            {
                // with this BO's reference (30 Nov 2026): Use this model and Compare their boxes call back into it
                _jsRef ??= DotNetObjectReference.Create(this);
                await Session.ExecJSAsync(JS_RUNS_MOUNT, lit.ElementID, _runsStamp, _runs.ToString(Formatting.None), _jsRef);
            }
            catch
            {
                _runs = null;           // an older TRN_LABEL_BLZ.js in the browser's cache: nothing to re-mount
                lit.Caption = NoteHtml("The screen's code is out of date: press Ctrl+F5 to reload it.");
                Refresh();
            }
        }

        // A line in place of the drawing, through the JS as well (the Literal stays empty, see ShowRunsAsync).
        private async Task SetRunsNoteAsync(string text)
        {
            FieldLiteral? lit = NoteLiteral(LIT_RUNS);
            if (lit == null) return;
            try
            {
                await Session.ExecJSAsync(JS_RUNS_NOTE, lit.ElementID, text);
            }
            catch
            {
                lit.Caption = NoteHtml(text);
                Refresh();
            }
        }

        #endregion

        private JObject? SelectedUseCase()
        {
            return _useCases.OfType<JObject>().FirstOrDefault(u => _useCaseKey.Length > 0 && u["useCase"].ToStr() == _useCaseKey);
        }

        // One line of a note; colour "" = the muted note colour.
        private static string LineHtml(string text, string colour)
        {
            return "<div" + (colour.Length > 0 ? " style='color:" + colour + ";'" : "") + ">" + System.Net.WebUtility.HtmlEncode(text) + "</div>";
        }

        private static string NotesHtml(List<string> lines)
        {
            return "<div style='padding:10px 2px;color:#5F697F;line-height:1.55;'>" + string.Join("", lines) + "</div>";
        }

        #endregion

        #region "Helper Functions"

        // One server call for the photo, then hand it to the JS to draw.
        private async Task LoadLabellingAsync()
        {
            // Loads can overlap (the platform re-showing the record, a new record); only the newest counts.
            int seq = ++_loadSeq;
            string key = RecordKey();

            JObject res = await Session.ExecServerFuncAsync<JObject>(SERVER_ASM, SERVER_CLS, "GetLabelling",
                Comp(), Doc(), Dept(), Run());

            if (seq != _loadSeq) return;

            if (res == null)
            {
                Session.ToastMessage("Could not load this photo and its tiles.", ToastMessageType.error);
                return;
            }
            if (res["denied"].ToBool())
            {
                ShowMessage("You do not have access to labelling.");
                return;
            }
            if (!res["found"].ToBool())
            {
                string why = res["message"].ToStr();
                ShowMessage(string.IsNullOrEmpty(why) ? "This photo could not be found." : why);
                return;
            }

            _data = res;
            _loadedKey = key;
            _dataJson = res.ToString(Formatting.None);
            // A random number, not a count: every photo opened from the list gets a new copy of this screen (its code
            // loaded afresh, so even a static count starts again), while the JS keeps its drawing under the Literal's
            // element id - the same for every photo (TRN_LABEL_BLZ__LIT_LABEL). A count that started at 1 again made
            // the JS put the previous photo back, still saving to that photo.
            int next;
            do { next = Random.Shared.Next(1, int.MaxValue); } while (next == _version);
            _version = next;
            _progress = "";
            ShowHeader(res["header"]?["status"].ToStr() ?? "", res["header"]?["progress"].ToStr() ?? "");

            SetLiteral("");   // the JS draws into the empty Literal
            Refresh();
            await MountAsync();
        }

        private async Task MountAsync()
        {
            FieldLiteral? lit = Literal();
            if (lit == null)
            {
                Session.ToastMessage("This screen is missing its LIT_LABEL field - add it in the Form Builder.", ToastMessageType.error);
                return;
            }
            _jsRef ??= DotNetObjectReference.Create(this);
            await Session.ExecJSAsync(JS_MOUNT, lit.ElementID, _version, _dataJson, _jsRef);
        }

        // Save: the JS sends whatever is not saved yet and answers {ok, saved, nothing, message, status, progress}.
        private async Task<bool> SaveAsync()
        {
            // Every way out says why - a Save that silently does nothing is impossible to report.
            FieldLiteral? lit = ReadyToWrite();
            if (lit == null) return false;

            _busy = true;
            try
            {
                JObject? r = ParseJson(await Session.ExecJSAsync<string>(JS_SAVE_ALL, lit.ElementID));
                if (r == null)
                {
                    Session.ToastMessage("Could not save - please try again.", ToastMessageType.error);
                    return false;
                }
                ShowHeader(r["status"].ToStr(), r["progress"].ToStr());
                string message = r["message"].ToStr();
                if (!r["ok"].ToBool())
                {
                    Session.ToastMessage(string.IsNullOrEmpty(message) ? "Could not save - please try again." : message,
                        r["readOnly"].ToBool() ? ToastMessageType.info : ToastMessageType.error);
                    return false;
                }

                // How far the photo is from training: "left" = tiles not ticked Done yet (an older cached JS
                // doesn't send it - then the photo's status decides).
                JToken? leftToken = r["left"];
                bool knowsLeft = leftToken != null && leftToken.Type != JTokenType.Null;
                int left = knowsLeft ? leftToken.ToInt() : 0;
                bool allDone = knowsLeft ? left == 0 : r["status"].ToStr() == "DONE";
                string where = allDone
                    ? "Every tile is done, so this photo is Done - it goes into the next training set."
                    : knowsLeft
                        ? left + (left == 1 ? " tile" : " tiles") + " still to do - this photo goes to training once " + (left == 1 ? "it is" : "they are") + " done."
                        : "Some tiles are still to do.";

                if (r["nothing"].ToBool())
                {
                    Session.ToastMessage("Nothing new to save. " + where, ToastMessageType.info);
                }
                else if (!string.IsNullOrEmpty(message))
                {
                    Session.ToastMessage("Saved. " + message + " " + where, ToastMessageType.warning);
                }
                else
                {
                    Session.ToastMessage("Saved. " + where, allDone ? ToastMessageType.success : ToastMessageType.info);
                }
                return true;
            }
            finally
            {
                _busy = false;
            }
        }

        // The checks before a Save. Returns the Literal, or null after saying why not.
        private FieldLiteral? ReadyToWrite()
        {
            if (_busy)
            {
                Session.ToastMessage("Still saving - wait a moment, then try again.", ToastMessageType.info);
                return null;
            }
            if (_data == null)
            {
                Session.ToastMessage("This photo hasn't finished loading, so nothing was saved. Refresh the page (F5) and try again.", ToastMessageType.warning);
                return null;
            }
            if (_data["readOnly"].ToBool())
            {
                Session.ToastMessage("You can only view these labels, so nothing was saved.", ToastMessageType.info);
                return null;
            }
            FieldLiteral? lit = Literal();
            if (lit == null)
            {
                Session.ToastMessage("This screen is missing its LIT_LABEL field - add it in the Form Builder.", ToastMessageType.error);
            }
            return lit;
        }

        // Keeps the header's status and "Tiles done · boxes" fields in step with the work.
        private void ShowHeader(string status, string progress)
        {
            bool changed = false;
            if (!string.IsNullOrEmpty(status) && DataSource != null && DataSource["LBL_STS"].ToStr() != status)
            {
                SetFieldValue("LBL_STS", status);
                DataSource["LBL_STS"] = status;
                changed = true;
            }
            if (!string.IsNullOrEmpty(progress) && progress != _progress)
            {
                _progress = progress;
                SetFieldValue("PROGRESS", progress);
                if (DataSource != null) DataSource["PROGRESS"] = progress;
                changed = true;
            }
            if (changed) Refresh();
        }

        private static JObject? ParseJson(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JObject.Parse(json); } catch { return null; }
        }

        private void ShowMessage(string text)
        {
            _data = null;
            SetLiteral("<div style='padding:16px;color:#5F697F;'>" + System.Net.WebUtility.HtmlEncode(text) + "</div>");
            Refresh();
        }

        // Tolerates the name having been saved with a trailing space in the Form Builder (it was: "LIT_LABEL ").
        private FieldLiteral? Literal()
        {
            return (Fields.Search(LIT_ID) as FieldLiteral) ?? (Fields.Search(LIT_ID + " ") as FieldLiteral);
        }

        private void SetLiteral(string html)
        {
            FieldLiteral? literal = Literal();
            if (literal != null)
            {
                literal.Caption = html ?? "";
            }
        }

        // Record keys. Read from the loaded record first (works even when the key fields are hidden),
        // falling back to the screen fields. The company is only a hint: the server pins it to the session.
        private string Comp()
        {
            string v = DataSource != null ? DataSource["COMP_CODE"].ToStr() : "";
            return string.IsNullOrEmpty(v) ? Session.CompCode : v;
        }
        private string Doc() { return KeyValue("DOC_TYPE"); }
        private string Dept() { return KeyValue("DEPT_CODE"); }
        private string Run() { return KeyValue("RUN_NO"); }
        private string RecordKey() { return string.Join("|", Comp(), Doc(), Dept(), Run()); }

        private string UseCase()
        {
            string v = _data?["header"]?["useCase"].ToStr() ?? "";
            return string.IsNullOrEmpty(v) ? KeyValue("USE_CASE") : v;
        }

        private string KeyValue(string column)
        {
            string v = DataSource != null ? DataSource[column].ToStr() : "";
            if (string.IsNullOrEmpty(v)) v = GetFieldValue<string>(column).ToStr();
            return v.Trim();
        }

        #endregion
    }
}
