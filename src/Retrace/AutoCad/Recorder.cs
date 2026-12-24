using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Internal.Windows;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Windows;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

using Retrace.Core;
using Retrace.Engine.Recordings;

namespace Retrace.AutoCad;

/// <summary>Subscribes to ribbon, command, prompt, dialog and document events and writes them to a SessionWriter.
/// Every handler is wrapped: a failure is logged to retrace.log and never reaches AutoCAD.</summary>
public sealed class Recorder
{
    public static readonly Recorder Instance = new();

    SessionWriter? _w;
    readonly RibbonMap _map = new();
    // SDI: opening a drawing replaces the drawing inside the same Document object, and the events hooked to the old drawing die with it. The drawing each hooked
    // document held when it was hooked: a different one means the hooks are dead, whatever order DocumentToBeDestroyed / DocumentCreated / DocumentActivated came in.
    readonly ChangeTracker _changes = new();   // what the step does to model space: the `objects` of an end event and the `r` marks
    readonly List<(int N, ObjectId[] Ids)> _pendingEnts = new();   // the objects an answer selected, whose extents are read from the timer (never in the prompt handler): the `e` marks
    readonly Dictionary<Document, IntPtr> _hookedDb = new();   // the documents hooked, with the drawing each held then
    readonly Dictionary<string, string?> _promptMsg = new();
    readonly Dictionary<string, string[]?> _promptKeywords = new();
    // one number per Prompting* event, stamped on its Prompted* results: AutoCAD fires many results per prompt as the mouse moves
    readonly Dictionary<string, int> _promptSeq = new();
    int _seq;
    // Prompts open right now. AutoCAD nests prompts (GetCorner runs a point prompt inside the corner prompt; GetDistance a point
    // prompt inside the distance prompt), each raising its own Prompted* event; only the outermost result is the user's answer.
    // Their kinds, outermost first: a point inside a corner prompt is GetCorner's inner point, a point or corner inside a selection prompt is a click or typed corner of that selection.
    readonly List<string> _kinds = new();
    readonly List<(string? Msg, long Tick, long Ms)> _selPrompts = new();   // per open selection prompt: its message, the input tick and the time when it was raised (the "prompting" event)
    bool _afterSelectionActivity;   // the newest prompt event written was part of a selection (a corner, a point at "Select objects:", a selection with objects): an empty result right after it ends that selection
    int _selQueries;   // selection results nobody asked for, since the recording started (see PostSel)
    // The points picked or typed at the point prompts that ran inside the open distance / angle prompt (GetDistance, GetAngle), in order; written as `picks` on that prompt's result (docs/recording-format.md).
    // Only noted here (no AutoCAD object is touched); the rules are in Core/DistancePicks. _dpTick: the input a point of such a prompt was credited to (a point counts only with an input behind it that nothing used yet; no claim is made).
    readonly Core.DistancePicks _dp = new();
    long _dpTick;
    int _openPrompts => _kinds.Count;
    // What was typed since the last prompt result or command start (see Core/TypedInput): the corners and keywords of a built-in selection.
    readonly TypedSelection _sel = new();
    // Real input vs noise: in AutoCAD Electrical 2026 something requests a point on every mouse move while a command waits
    // (each with its own Prompting event, echoing the command's message). A result counts as user input only if a click or
    // key press reached AutoCAD's message loop shortly before it and no earlier result has claimed that press.
    long _inputTick, _claimedTick, _lastInputMs = -100000;
    // Drag samples (a jig: AutoCAD raises a result for every mouse move and key press, and every millisecond or so in a jig that keeps sampling): a result of the same kind and message as the
    // one before, with nothing else recorded in between, is a candidate. It is claimed only by the input that ends the prompt (a mouse button, Enter, Space): a key typed on the way ("0" of "0,0")
    // would claim a sample with the mouse's resting position, and the person's Enter, the last sample, would be left unclaimed behind it. A candidate nothing claimed, at most
    // DragRuns.BurstGapMs after the one before, is flagged `drag: true`, unless nobody was at the mouse or keyboard since the one before (activity counter) or a LISP is running: a script, LISP or
    // menu macro that gives its own answers makes such bursts too, and they are not drag samples. The field is written (true or false) on every candidate, so a reader can tell a recording that
    // knows about drag samples from an older one (DragRuns).
    long _endTick;                 // the value of _inputTick when the newest input was one that ends a prompt: the left mouse button, Enter, Space (not the middle button (pan), not the right one (Enter or a menu, depending on the setup; the Enter it gives arrives as its own result))
    long _activity, _activityAtSample;   // counts mouse moves, buttons and key presses; its value at the newest sample
    bool _haveSample; string? _lastSampleKind, _lastSampleMsg, _lastSampleDoc; long _lastSampleMs;
    int _viewMouse, _viewMouseAtPoint;   // left button down / up in the drawing window, counted; and its value when the last click point was taken
    bool _lastInputMouse;  // the newest input was a mouse button (a pick), else a key (typed value + Enter)
    string? _claimedBy;     // "mouse" | "keys" for the last successful ClaimInput
    RibbonControl? _hookedRibbon;
    readonly List<RibbonTab> _hookedTabs = new();
    readonly List<INotifyCollectionChanged> _hookedPanelLists = new();
    bool _subscribed;
    System.Windows.Threading.DispatcherTimer? _modalTimer;

    // Screenshots. Handlers only queue a request (an integer and a string); the timer and Idle fulfil it after the UI has painted.
    readonly ShotService _shots = new();
    System.Windows.Threading.DispatcherTimer? _shotTimer;
    readonly DialogWatch _dlg = new();   // field values of the open modal dialogs
    readonly MenuWatch _menu = new();     // context menus (a right-click and the item chosen) in dialogs and palettes
    readonly PaletteWatch _pal = new();  // field values and button clicks in palette sets
    int _modalOpen;   // EnterModal minus LeaveModal: a dialog picture is only taken while one is open
    readonly ModalPairs _modals = new();   // which EnterModal a nested dialog found by its window had taken over (its LeaveModal closes that entry)

    // checkpoint names: where the last thing was done (a dialog, a ribbon button, a typed command) and how many checkpoints so far
    Checkpoints.CheckpointContext? _lastCtx;
    NativeAction? _lastNative;              // the last native palette action, for its checkpoint name once a native_value names it
    Checkpoints.CheckpointContext? _nativeCtx;   // its context: back in force after a window it opened closed by itself
    DrawingOpen.Tracker _startup = new();   // which LISP is a drawing's start-up (not the person's): no checkpoint name from it
    int _ctxCmdDepth, _ctxLispDepth;        // commands / LISP running, as the events say: a drawing opened inside one is that step's
    int _marks;
    // Behavior snapshot per document: the start (or first sight) of it, then its last checkpoint. What the next checkpoint in THAT document auto-detects against.
    readonly Dictionary<Document, BehaviorSnapshot> _snaps = new();
    // Documents the recording saw (activated / opened) that have no snapshot yet. Handlers only add here; OnIdle takes the snapshot (never in a handler).
    readonly HashSet<Document> _needSnap = new();

    // origin attribution: the last ribbon click that has not been matched to a command yet
    long _lastRibbonT = -100000;
    string? _lastRibbonId, _lastRibbonMacro;
    bool _lastRibbonConsumed = true;
    // the same for a button clicked in a palette set: a command that starts after it, with no other click or key press in between, is the
    // button's (SendStringToExecute), also after an awaited call; _lastPaletteTick is the input count at the click
    long _lastPaletteT = -100000, _lastPaletteTick;
    ShotService.Picture? _upShot; uint _upShotAt; bool _upShotApp;   // the window as it was at the last button-up in a menu pop-up of the application menu, held for the ribbon event that follows (1.5 s)
    string? _lastPaletteButton;
    uint _downMsgTime;        // the system time (ms) the last left button-down was posted: when the person pressed, not when the UI thread got round to it
    int _downX, _downY;       // the screen point of the last left button-down, when and in which window (setting showClickArrows)
    // the last left button-down in the drawing window (setting drawingClickArrows): its screen point (moved to the button-up's when that comes before the result: a drag), the window that took it and the input count it was
    int _pkX, _pkY; IntPtr _pkWnd; long _pkTick; bool _pkOk;
    bool _downInWpf;          // the last left button-down was in a WPF window (the ribbon, a drop-down menu), not in the drawing or a dialog: a ribbon click counts it as its press only then

    bool _lastPaletteConsumed = true;
    // the same for a click on a status bar item (event `statusbar_click`): the command it starts is claimed like a palette button's (origin "statusbar")
    long _lastStatusT = -100000, _lastStatusTick;
    string? _lastStatusLabel;
    bool _lastStatusConsumed = true;
    readonly Core.PaneClicks.LogGate _statusGate = new();   // the `status bar click not recorded` lines: one per reason, rate limited

    /// <summary>The checkpoint shortcut was pressed during a command: the checkpoint is taken when that command ends (see Commands.MarkFromKey).</summary>
    internal bool MarkPending { get; set; }
    /// <summary>What was at the cursor when the pending checkpoint was asked for.</summary>
    internal Checkpoints.CheckpointContext? PendingAt { get; set; }

    // Captured when a command starts. Prompt handlers must not call into the Editor/Document: with mouse picks that made
    // AutoCAD re-issue the prompt in a loop (LINE took no points, the cursor flickered until Esc; seen in R25.1).
    bool _inOwnCmd;
    int _ownNested;   // commands that started inside one of Retrace's own commands (RETRACERIBBON runs RIBBON): not the user's steps, so no cmd_start / cmd_end
    int _ownModal;   // dialogs Retrace's own commands opened (Settings, the test picker) that are open now: not part of the test
    Matrix3d _ucs = Matrix3d.Identity;
    readonly RecordZoomDriver _rz = new();   // setting recordZoom: the view follows what each command creates (zoomed before that command's result picture)
    ViewSpec? _view;   // the command document's active viewport view: read when a command starts and by the timer while a prompt is open (never in a prompt handler); stored with picks and clicks only while still current
    string? _viewKey;  // ViewControl.ViewKey() at that read: a plain system variable read in the result handler tells whether the view on screen is still this one
    Document? _cmdDocument;   // the document of the running command
    string? _cmdDoc;
    string? _lastTabId;

    public bool IsRecording => _w != null;

    /// <summary>How many recordings have been started in this session (a plain counter, bumped in <see cref="Start"/>): a start that replaces a running recording keeps <see cref="IsRecording"/> true, and this tells it from one recording.</summary>
    public int StartCount { get; private set; }
    /// <summary>About the steps a replay will show, recorded since this recording started: ribbon clicks and tab switches, commands at the top level, LISP calls, checkpoints,
    /// palette steps, clicks in native palettes and drawings opened outside a command; not a drawing's start-up LISP, nor a command nested in another
    /// (<see cref="StatusBoard.CountsAsStep"/>, <see cref="StepTally"/>). Dialogs are not counted. For the status board ("Rec 12").</summary>
    internal int StepCount => _tally.Count;
    readonly StepTally _tally = new();
    /// <summary>The text of the prompt the user is answering now (without its leading line break), or null when none is open.</summary>
    internal string? OpenPrompt => _openPrompts > 0 && !string.IsNullOrWhiteSpace(_lastPromptMsg) ? _lastPromptMsg.TrimStart('\n', '\r') : null;
    string? _lastPromptMsg;
    /// <summary>A modal dialog is open (EnterModal seen, or a dialog is being watched).</summary>
    internal bool ModalOpen => _modalOpen > 0 || _dlg.Top != IntPtr.Zero;
    public SessionWriter? Writer => _w;

    // ---- start / stop ------------------------------------------------------------------------

    public string Start(string? name)
    {
        if (_w != null) Stop();
        StartCount++;
        var header = new Dictionary<string, object?>
        {
            ["autocad"] = Try(() => AcApp.Version.ToString()),
            ["product"] = Try(() => AcApp.GetSystemVariable("PRODUCT")?.ToString()),
            ["locale"] = Try(() => AcApp.GetSystemVariable("LOCALE")?.ToString()),
            ["workspace"] = Try(() => AcApp.GetSystemVariable("WSCURRENT")?.ToString()),
            ["plugin"] = "Retrace " + (typeof(Recorder).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion ?? "?"),
        };
        var atStart = RetraceSettings.Load();
        if (atStart.UnreadableKeys.Count > 0) Log.Info("settings.json: could not read " + string.Join(", ", atStart.UnreadableKeys) + " (wrong type); those keep their defaults");
        header[SettingsHeader.Field] = SettingsHeader.Snapshot(atStart);   // additive: every setting (but the folder paths) as it is at record start, so a sent recording shows how the test was made
        header[RecordZoomRules.HeaderField] = atStart.RecordZoom;  // additive: which view setting this recording was made with (a replay notes a difference)
        Log.Safe("header sdi", () => header[SdiGuard.HeaderField] = Convert.ToInt32(AcApp.GetSystemVariable("SDI")));   // additive: the document mode the recording was made in (left out when it cannot be read)
        // a recording made in a new drawing: the template new drawings start from here, so RETRACERUN can start its drawing from the same one (it holds the layers etc.)
        Log.Safe("header template", () =>
        {
            var d = AcApp.DocumentManager.MdiActiveDocument;
            if (d != null && !d.IsNamedDrawing && Commands.QnewTemplate() is { } t) header["template"] = t;
        });
        _w = new SessionWriter(string.IsNullOrWhiteSpace(name) ? "test" : name!, header);
        BeginShots();
        _promptMsg.Clear();
        _kinds.Clear(); _selPrompts.Clear();
        _selQueries = 0;
        _sel.Reset();
        _lastCtx = null; _startup = new(); _ctxCmdDepth = 0; _ctxLispDepth = 0;
        _marks = 0;
        _tally.Reset();
        _lastRibbonConsumed = true;
        // initial drawing state, right after the header; read here (command/idle context), never in an event handler
        Log.Safe("initial state", () =>
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var digest = doc == null ? null : DrawingState.Read(doc);
            if (digest != null) Emit("state", CurDoc(), ("state", digest));
        });
        _snaps.Clear(); _needSnap.Clear();
        Log.Safe("initial behaviors", () =>
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var snap = doc == null ? null : Capture(doc, RetraceSettings.Load());
            if (snap == null || doc == null) return;
            _snaps[doc] = snap;
            WriteSnapshot(snap, BehaviorSnapshot.StartPath(Path.GetDirectoryName(_w!.Path)!));
        });
        Subscribe();
        SnapshotDocs();
        StatusBoardHost.RecordingStarted();
        return _w.Path;
    }

    /// <summary>Unsubscribes everything and closes the file WITHOUT a session_end event (AutoCAD is closing).
    /// Returns the session path, or null if not recording.</summary>
    public string? Detach()
    {
        var w = _w;
        Unsubscribe();
        if (w == null) return null;
        _shots.FlushDeferred();
        if (_late.Active) FinishLate(_late.Interrupted("the recording stopped", w.ElapsedMs), null);
        _shots.ReleaseAllShots();
        _shots.Drain(2000);   // pictures taken so far get their `shot` events; pending requests are dropped
        _shots.End();
        _w = null;
        var path = w.Path;
        w.Dispose();
        StatusBoardHost.Changed();
        return path;
    }

    public (string Path, int Events, long Ms)? Stop()
    {
        var w = _w;
        if (w == null) return null;
        Log.Safe("Stop palette", () => { EmitPalette(_pal.Flush(w.ElapsedMs, drop: true)); NativeTick(true); PaletteWatch.EndSession(); _upShot = null; _upShotApp = false; });
        Log.Safe("Stop views", () => CheckPendingViews(ViewControl.ViewKey()));
        // the pictures still queued (the last command's result) are taken now, and their `shot` events must land before session_end
        Log.Safe("Stop shots", () => { _shots.Pump(w.ElapsedMs, force: true); if (_late.Active) FinishLate(_late.Interrupted("the recording stopped", w.ElapsedMs), null); _shots.ReleaseAllShots(); _shots.Drain(); });
        // the counts of the basic check (setting `basicCheck`), always written: a recording made now can be basic-checked later
        Log.Safe("Stop end counts", () =>
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null || DrawingState.ReadCounts(doc) is not { } c) return;
            w.Event(BasicCheckRules.EndCountsEvent, CurDoc(), ("modelspace", c.ModelSpace), ("layers", c.Layers), ("layouts", c.Layouts));
        });
        Log.Safe("Stop", () => w.Event("session_end", CurDoc()));
        Unsubscribe();
        _shots.End();
        _w = null;
        var r = (w.Path, w.Events, w.ElapsedMs);
        w.Dispose();
        StatusBoardHost.Changed();
        return r;
    }

    static string? Try(Func<string?> f) { try { return f(); } catch { return null; } }
    static string? CurDoc() { try { var d = AcApp.DocumentManager.MdiActiveDocument; return d == null ? null : Path.GetFileName(d.Name); } catch { return null; } }
    static string? DocName(Document? d) { try { return d == null ? null : Path.GetFileName(d.Name); } catch { return null; } }
    static string? DocPath(Document? d) { try { return d is { IsNamedDrawing: true } ? d.Name : null; } catch { return null; } }

    /// <summary>Writes one event and queues its screenshot request (if the type gets one). Returns the event's n, 0 if not written.</summary>
    int Emit(string type, string? doc, params (string, object?)[] f)
    {
        var w = _w;
        if (w == null) return 0;
        try
        {
            var n = w.Event(type, doc, f);
            if (type is not ("prompt" or "shot" or "view_stale" or "state")) { _haveSample = false; _afterSelectionActivity = false; }   // something else happened: the next result starts a new prompt
            NoteContext(type, f);
            if (n > 0 && _lateBox is { } lbox && type is "palette_click" or "palette_values"
                && (f.FirstOrDefault(x => x.Item1 == "palette").Item2 as string == lbox.Opened.Name || f.FirstOrDefault(x => x.Item1 == "set").Item2 as string == lbox.Opened.Name))
            {
                _lateBox = null;
                _shots.NoteExtraBox(n, lbox.Opened.Name, lbox.Opened.Rect);
                Log.Info($"shot {n}: palette {lbox.Opened.Name} (appeared after the command ended) marked on this click's picture (opened)");
            }
            var input = type == "prompt" && f.Any(x => x.Item1 == "input" && x.Item2 is true);
            _shots.Request(ShotRules.For(type, n, input, w.ElapsedMs));
            return n;
        }
        catch (Exception ex) { Log.Error("Emit " + type, ex); return 0; }
    }

    /// <summary>Remembers where the last action happened, for the next checkpoint's automatic name. Data only.</summary>
    void NoteContext(string type, (string, object?)[] f)
    {
        string? F(string k) => f.FirstOrDefault(x => x.Item1 == k).Item2 as string;
        // the LISP AutoCAD runs while a drawing opens, and the commands inside it, are not what the person did: the readers leave
        // them out of the steps (DrawingOpen.StartupEvents, same tracker), so they name no checkpoint either
        var startupFlag = f.FirstOrDefault(x => x.Item1 == "startup").Item2 as bool?;
        if (_startup.Feed(type, _w?.ElapsedMs ?? 0, startupFlag)) return;
        _tally.Note(type == "context_menu" && F("palette") != null ? "palette_click" : type, F("origin"), _ctxCmdDepth, _ctxLispDepth, F("path"), F("id"), F("palette"), F("set"),
            _w?.ElapsedMs ?? -1, F("command"), f.FirstOrDefault(x => x.Item1 == "input").Item2 as bool?, f.FirstOrDefault(x => x.Item1 == "script").Item2 as bool?, F("macro"), F("firstLine"));   // before the depth moves; data only: the status board reads it on its timer
        switch (type)
        {
            case "cmd_start": _ctxCmdDepth++; break;
            case "cmd_end" or "cmd_cancel" or "cmd_fail": if (_ctxCmdDepth > 0) _ctxCmdDepth--; break;
            case "lisp_start": _ctxLispDepth++; break;
            case "lisp_end" or "lisp_cancel": if (_ctxLispDepth > 0) _ctxLispDepth--; break;
        }
        // the person did something else: a window that closes by itself from now on is not the native action's
        if (type is "ribbon" or "lisp_start" or "palette_values" or "palette_click" or "context_menu" or "doc_created" || (type == "cmd_start" && F("origin") != "palette") || type == "statusbar_click") _nativeCtx = null;
        switch (type)
        {
            // opened while no command or LISP ran: an "Open drawing" step (the readers' rule); inside OPEN it is that command's
            case "doc_created" when F("path") is { } opened && _ctxCmdDepth == 0 && _ctxLispDepth == 0:
                _lastCtx = new Checkpoints.CheckpointContext("open", null, Path.GetFileName(opened));
                break;
            case "ribbon": _lastCtx = new Checkpoints.CheckpointContext("ribbon", F("panel") ?? F("tab"), F("text") ?? F("id")); break;
            case "statusbar_click": _lastCtx = new Checkpoints.CheckpointContext("statusbar", null, Core.StatusBarWording.Label(F("text"), F("tooltip"), F("name"))); break;
            case "cmd_start" when F("origin") is not ("ribbon" or "palette" or "statusbar" or "dialog"): _lastCtx = new Checkpoints.CheckpointContext("command", null, F("command")); break;
            case "lisp_start": _lastCtx = new Checkpoints.CheckpointContext("command", null, "lisp"); break;
            case "modal_title": _lastCtx = new Checkpoints.CheckpointContext("dialog", F("title"), null); break;
            // a window a native palette action opened that closed by itself is no step for the readers (NativeAction.ClosedByItself):
            // the native action stays the checkpoint's context
            case "dialog_values" when _nativeCtx != null && F("closedWith") == null && f.FirstOrDefault(x => x.Item1 == "read").Item2 is null or 0:
                _lastCtx = _nativeCtx;
                break;
            case "dialog_values": _lastCtx = new Checkpoints.CheckpointContext("dialog", F("title") ?? _lastCtx?.Container, F("closedWith")); break;
            case "palette_values": _lastCtx = new Checkpoints.CheckpointContext("palette", F("palette"), null); break;
            case "palette_click": _lastCtx = new Checkpoints.CheckpointContext("palette", F("palette"), F("button")); break;
            case "context_menu" when F("palette") != null: _lastCtx = new Checkpoints.CheckpointContext("palette", F("palette"), f.FirstOrDefault(x => x.Item1 == "path").Item2 is List<string> menuPath ? string.Join(TreePath.Separator, menuPath) : null); break;
            case "native_click" or "native_select":
            {
                // the readers' rule (Checkpoints.ContextOf): where and what; an open that follows names the checkpoint after the drawing
                var na = new NativeAction(F("control") ?? "", F("action") ?? "", f.FirstOrDefault(x => x.Item1 == "path").Item2 as string[] ?? Array.Empty<string>(),
                    f.FirstOrDefault(x => x.Item1 == "index").Item2 as int? ?? 1, 0, F("label"), F("value"), f.FirstOrDefault(x => x.Item1 == "entry").Item2 as int? ?? 0);
                _lastCtx = _nativeCtx = new Checkpoints.CheckpointContext("control", F("palette"), na.Target, na.Describe() + $" in the {F("palette")} palette");
                _lastNative = na;
                break;
            }
            case "native_value" when _lastNative != null && _nativeCtx != null && F("value") is { } value:
            {
                // the entry's name, now known: as the readers name the step (if nothing else happened since)
                _lastNative = _lastNative with { Value = value };
                var named = _nativeCtx with { Control = _lastNative.Target, Description = _lastNative.Describe() + $" in the {_nativeCtx.Container} palette" };
                if (ReferenceEquals(_lastCtx, _nativeCtx)) _lastCtx = named;
                _nativeCtx = named;
                break;
            }
        }
    }

    // ---- screenshots -------------------------------------------------------------------------------------------------

    /// <summary>Called from RETRACERECORD / the resume, i.e. command or init context, where reading the main window handle is fine.</summary>
    void BeginShots()
    {
        var w = _w!;
        _modalOpen = 0; _ownModal = 0; MarkPending = false; _lastPaletteConsumed = true;
        CheckpointKey.Reload();
        var settings = RetraceSettings.Load();
        var enabled = settings.Screenshots;
        _dlg.Clear(); _modals.Clear(); _episodes.Clear();
        _dlg.Enabled = settings.DialogValues;
        _pal.Clear(); NativePalette.Clear(); PaletteClickDetect.NewSession(); PaletteWatch.NewSession(); _upShot = null; _upShotApp = false;
        _pal.Enabled = settings.DialogValues;
        _pal.Pictures = settings.Screenshots;
        _pal.Smart = _shots.Smart = settings.Screenshots && settings.SmartShots;   // screenshotMode smart: palette crops with surroundings, a ribbon click shows its tab row and panel
        _dlg.Clock = () => _w?.ElapsedMs ?? 0;
        _dlg.Confirmed = (n, h, pt, rect) =>
        {
            _shots.FlushDeferred();   // the click before OK has settled: the dialog shows what it did
            // the picture of the filled dialog points at the button that was clicked with the mouse (the point and the button's rectangle come from the dialog watch's own hook; a key press closing the dialog has none)
            if (pt is { } p) _shots.NoteClick(n, p.X, p.Y); else _shots.ForgetClick(n);   // an Enter after an earlier mouse OK gets no arrow
            if (rect is { } r) _shots.NoteTarget(n, r.Left, r.Top, r.Right, r.Bottom);
            _shots.DialogAfter(n, h);
        };
        _dlg.FieldBoxes = (n, boxes) => _shots.NoteFields(n, boxes.Select(b => (b.Key, new Core.PxRect(b.Rect.Left, b.Rect.Top, b.Rect.Right, b.Rect.Bottom))).ToList());
        _dlg.WantRects = settings.Screenshots;   // the rectangles are data of the `shot` events (marks), whatever testDocArrows says
        PaletteClickDetect.WantRects = settings.Screenshots;
        ToolbarControl.ForgetAsked();   // with the arrows off no rectangle is read
        _dlg.Picked = settings.Screenshots ? p => Log.Safe("dialog pick", () => EmitDialogPick(p)) : null;   // with pictures off nothing is read for a pick
        _dlg.Clicked = c => Log.Safe("dialog click", () => EmitDialogClick(c));
        _dlg.Main = MainWindowHandle();
        _menu.Enabled = settings.DialogValues;
        _menu.Clock = () => _w?.ElapsedMs ?? 0;
        _menu.DialogTop = () => _dlg.Top;
        _menu.PaletteSnap = spot => { try { return _pal.PictureNow(spot); } catch (Exception ex) { Log.Error("menu picture", ex); return null; } };
        _menu.Chosen = (choice, armed) => Log.Safe("context menu", () => EmitContextMenu(choice, armed));
        _menu.Start();
        _dlg.NestedOpened = e => { var n = 0; Log.Safe("nested dialog", () => n = EmitNestedOpened(e)); return n; };
        _dlg.NestedClosed = r => Log.Safe("nested dialog closed", () => { EmitDialogValues(r); Emit("modal_leave", CurDoc()); });
        _rz.Begin(settings.RecordZoom, Ask.ScriptOrLispBits());
        _shots.NowViewKey = ViewControl.ViewKey;
        _shots.NowView = () => ViewControl.Read(_cmdDocument ?? AcApp.DocumentManager.MdiActiveDocument);
        _shots.DrawingAreaNow = DrawingArea.Active;
        _shots.DrawingAreaCut = DrawingArea.CutCommandLine;
        _shots.Prepare = ReadPendingEntities;
        _pendingEnts.Clear();
        _cmdDocument = null;   // a document of an earlier recording is not this one's
        _changes.Ignore = () => _inOwnCmd;
        _shots.ObjectTouched = id => _changes.State(id);
        _shots.ExtraRecheck = (name, r) => { try { return PaletteSnapshot.Read().Any(p => !p.IsBar && p.Shown && (p.Name == name || p.Set == name) && p.Rect is { } pr && Math.Abs(pr.Left - r.Left) <= 3 && Math.Abs(pr.Top - r.Top) <= 3 && Math.Abs(pr.Right - r.Right) <= 3 && Math.Abs(pr.Bottom - r.Bottom) <= 3); } catch (Exception) { return false; } };
        ButtonNaming.NewSession();
        _shots.Hold = YoungModal;
        _shots.OpenedProbe = OpenedPaletteFor;
        _late.Clear(); _lateBox = null;
        _shots.LateWatching = n => _late.Active && _late.N == n;
        _shots.OpenedRecheck = (name, state) => { try { return !PaletteSnapshot.Read().Any(p => !p.IsBar && p.Shown && (p.Set.Length > 0 ? p.Set : p.Name) == name); } catch (Exception) { return true; } };
        _open.Clear(); _endBefore.Clear(); _nestedEnds.Clear(); _statusGate.Reset(); _lastStatusConsumed = true; _statusProbed = false; _lastStatusModel = null;
        _shots.Begin(w.Path, enabled, MainWindowHandle(), () => _modalOpen > 0, (n, file, what) =>
        {
            var ww = _w;   // pool thread: only the writer is touched
            if (ww != null) { try { ww.Event("shot", null, ShotFields(n, file, what)); } catch (Exception ex) { Log.Error("Emit shot", ex); } }
        });
    }

    static IntPtr MainWindowHandle()
    {
        try { return AcApp.MainWindow.Handle; } catch (Exception ex) { Log.Error("main window handle", ex); return IntPtr.Zero; }
    }

    /// <summary>Timer context: while a prompt is open (a pick or a click can come), keeps the view the next pick will be made in (it may have been zoomed or panned since the command started).
    /// The key (system variables that describe the view) is compared first; the Editor is asked only when it changed.</summary>
    void RefreshView(string? key)
    {
        if (_kinds.Count == 0 || _inOwnCmd || _modalOpen > 0 || key == null) return;
        if (_view != null && key == _viewKey) return;
        if (_cmdDocument is { } d && ViewControl.Read(d) is { } v) { _view = v; _viewKey = key; }
    }

    // A pick or click whose answer carries `view`: the handler (no AutoCAD call there) only notes the event number and the key of the last full read. The next timer tick compares that key with
    // the view system variables: if they differ, the view may have changed before the pick (a wheel zoom just before the click), and a `view_stale` event tells the readers to drop `view` of that answer.
    readonly List<(int N, string? Key)> _pendingViews = new();

    /// <summary>The fields of a `shot` event: its picture, whether it shows a palette opening, and what it shows as data (`size`, `area`, `view`, `marks`). Pool thread: only data.</summary>
    (string, object?)[] ShotFields(int n, string file, string what)
    {
        var f = new List<(string, object?)> { ("for", n), ("file", file), ("what", what) };
        if (_shots.OpenedName(n) is { } pal) f.Add(("opened", _shots.OpenedState(n) is { Length: > 0 } openState ? new Dictionary<string, object?> { ["palette"] = pal, ["state"] = openState } : new Dictionary<string, object?> { ["palette"] = pal }));
        foreach (var (k, v) in Core.ShotMarksJson.Fields(_shots.InfoFor(n))) f.Add((k, v));
        return f.ToArray();
    }

    void NotePickView(int n, object? value)
    {
        if (n > 0 && value is Dictionary<string, object?> d && d.ContainsKey("view")) _pendingViews.Add((n, _viewKey));
    }

    /// <summary>Timer context (or the stop): the view of the picks since the last tick is checked against <paramref name="key"/>; with no key (unreadable) every one is marked stale.</summary>
    void CheckPendingViews(string? key)
    {
        if (_pendingViews.Count == 0) return;
        var items = _pendingViews.ToArray();
        _pendingViews.Clear();
        foreach (var (n, k) in items)
            if (key == null || k == null || k != key) Emit("view_stale", _cmdDoc, ("for", n));
    }

    /// <summary>Setting recordZoom: the zoom of a command that created objects comes before its result picture. The pictures wait for it while it is about to happen (at most a second).</summary>
    long _holdSince;

    void PumpShots(long nowMs)
    {
        PollLate(nowMs);
        if (_rz.Active)
        {
            Log.Safe("record zoom", () => _rz.Pump(() => CheckPendingViews(ViewControl.ViewKey())));   // picks still waiting for their view check are judged against the view they were made in
            if (_rz.Waiting) { if (_holdSince == 0) _holdSince = nowMs; if (nowMs - _holdSince < RecordZoomDriver.HoldMs) return; }   // a picture waits for the zoom a second at most
            else _holdSince = 0;
        }
        _shots.Pump(nowMs);
    }

    void StartShotTimer()
    {
        if (_shotTimer != null) return;
        var t = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
        t.Tick += (_, _) => Log.Safe("shot timer", () => { var w = _w; if (w != null) { PumpShots(w.ElapsedMs); _dlg.Tick(w.ElapsedMs); _menu.Tick(w.ElapsedMs); _pal.Tick(w.ElapsedMs); NativeTick(false); var vk = _pendingViews.Count > 0 || _kinds.Count > 0 ? ViewControl.ViewKey() : null; CheckPendingViews(vk); RefreshView(vk); } });
        _shotTimer = t;
        t.Start();
    }

    void SnapshotDocs()
    {
        foreach (Document d in AcApp.DocumentManager) HookDocument(d);
        Emit("doc_active", CurDoc());
    }

    // ---- subscriptions -----------------------------------------------------------------------

    void Subscribe()
    {
        if (_subscribed) return;
        _subscribed = true;
        var dm = AcApp.DocumentManager;
        dm.DocumentActivated += OnDocActivated;
        dm.DocumentCreated += OnDocCreated;
        dm.DocumentToBeDestroyed += OnDocToBeDestroyed;
        AcApp.EnterModal += OnEnterModal;
        AcApp.LeaveModal += OnLeaveModal;
        AcApp.Idle += OnIdle; // used to attach to the ribbon once it exists
        ComponentManager.ItemExecuted += OnItemExecuted;
        AcApp.PreTranslateMessage += OnPreTranslate;
        TryHookRibbon();
        StartShotTimer();
    }

    void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        Log.Safe("Unsubscribe", () =>
        {
            var dm = AcApp.DocumentManager;
            dm.DocumentActivated -= OnDocActivated;
            dm.DocumentCreated -= OnDocCreated;
            dm.DocumentToBeDestroyed -= OnDocToBeDestroyed;
            AcApp.EnterModal -= OnEnterModal;
            AcApp.LeaveModal -= OnLeaveModal;
            AcApp.Idle -= OnIdle;
            ComponentManager.ItemExecuted -= OnItemExecuted;
            AcApp.PreTranslateMessage -= OnPreTranslate;
            foreach (var d in _hookedDb.Keys.ToList()) UnhookDocument(d);
            _changes.UnhookAll();
            UnhookRibbon(); _snaps.Clear(); _needSnap.Clear();
            _modalTimer?.Stop();
            _modalTimer = null;
            _shotTimer?.Stop();
            _shotTimer = null;
            _rz.Clear();
            _dlg.Clear(); _modals.Clear(); _episodes.Clear();   // also removes the dialog message hook
            _menu.Stop();
            _pal.Clear(); NativePalette.Clear();
        });
    }

    void OnIdle(object? s, EventArgs e)
    {
        if (_hookedRibbon == null) TryHookRibbon();
        if (_w == null) return;
        if (_shots.NeedsMainWindow) Log.Safe("main window", () => _shots.SetMainWindow(MainWindowHandle()));
        Log.Safe("shot idle", () => PumpShots(_w.ElapsedMs));
        if (_needSnap.Count > 0) Log.Safe("first behavior snapshot", TakeNeededSnapshot);
    }

    /// <summary>Idle context: the first snapshot of the active document when the recording first saw it, taken only while no command runs
    /// (a checkpoint taken first has already made one).</summary>
    void TakeNeededSnapshot()
    {
        var doc = AcApp.DocumentManager.MdiActiveDocument;
        if (doc == null || !_needSnap.Contains(doc)) return;
        if (_snaps.ContainsKey(doc)) { _needSnap.Remove(doc); return; }
        if (!string.IsNullOrEmpty(doc.CommandInProgress) || _w == null) return;
        _needSnap.Remove(doc);
        if (Capture(doc, RetraceSettings.Load()) is { } snap) _snaps[doc] = snap;
    }

    // ---- ribbon ------------------------------------------------------------------------------

    void TryHookRibbon()
    {
        Log.Safe("TryHookRibbon", () =>
        {
            var r = ComponentManager.Ribbon;
            if (r == null || ReferenceEquals(r, _hookedRibbon)) return;
            UnhookRibbon();
            _hookedRibbon = r;
            _map.Invalidate();
            (r.Tabs as INotifyCollectionChanged)?.CollectionChanged += OnTabsChanged;
            r.PropertyChanged += OnRibbonPropertyChanged;
            foreach (var t in r.Tabs) HookTab(t);
            _lastTabId = r.ActiveTab?.Id;
        });
    }

    void UnhookRibbon()
    {
        var r = _hookedRibbon;
        if (r == null) return;
        _hookedRibbon = null;
        Log.Safe("UnhookRibbon", () =>
        {
            (r.Tabs as INotifyCollectionChanged)?.CollectionChanged -= OnTabsChanged;
            r.PropertyChanged -= OnRibbonPropertyChanged;
            foreach (var t in _hookedTabs) { t.Activated -= OnTabActivated; }
            _hookedTabs.Clear();
            foreach (var pl in _hookedPanelLists) pl.CollectionChanged -= OnTabsChanged;
            _hookedPanelLists.Clear();
        });
    }

    void HookTab(RibbonTab t)
    {
        if (_hookedTabs.Contains(t)) return;
        _hookedTabs.Add(t);
        t.Activated += OnTabActivated; // fires when the tab becomes active; also covers contextual tabs
        if (t.Panels is INotifyCollectionChanged pl) { pl.CollectionChanged += OnTabsChanged; _hookedPanelLists.Add(pl); }
    }

    void OnTabsChanged(object? s, NotifyCollectionChangedEventArgs e)
    {
        Log.Safe("OnTabsChanged", () =>
        {
            _map.Invalidate();
            var r = _hookedRibbon;
            if (r == null) return;
            var live = new HashSet<RibbonTab>(r.Tabs);
            foreach (var gone in _hookedTabs.Where(t => !live.Contains(t)).ToList())   // a tab that left the ribbon (a repair rebuilt it): unhook the dead one
            {
                gone.Activated -= OnTabActivated;
                if (gone.Panels is INotifyCollectionChanged dead) { dead.CollectionChanged -= OnTabsChanged; _hookedPanelLists.Remove(dead); }
                _hookedTabs.Remove(gone);
            }
            foreach (var t in r.Tabs) HookTab(t);
        });
    }

    void OnRibbonPropertyChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "ActiveTab") Log.Safe("ActiveTab", () => EmitTab(_hookedRibbon?.ActiveTab));
    }

    void OnTabActivated(object? s, EventArgs e) => Log.Safe("TabActivated", () => EmitTab(s as RibbonTab));

    /// <summary>Retrace itself is about to activate this tab (setting recordStartTab): it is the known active tab from now on, so the switch is no `tab` event, no step and no picture.</summary>
    internal void NoteTabSwitch(string? tabId) => _lastTabId = tabId;

    void EmitTab(RibbonTab? t)
    {
        if (t == null || t.Id == _lastTabId) return;
        _lastTabId = t.Id;
        if (Plan.IsOwnTab(t.Id)) return;   // going to the Retrace tab to stop or mark is not part of the test
        Emit("tab", CurDoc(), ("id", t.Id), ("title", t.Title ?? t.Name));
    }

    void OnItemExecuted(object? sender, RibbonItemExecutedEventArgs e)
    {
        Log.Safe("ItemExecuted", () =>
        {
            var item = e.Item;
            if (item == null) return;
            if (OwnCommands.IsOwnCommand(item.Id)) return;   // Retrace's own buttons (also the Quick Access ones) are no part of the test; no map lookup, no ribbon walk for a click on them
            // only a text macro is a macro: buttons that run code (the Samples tab) carry an object here, whose ToString is its type name
            var macro = (item as RibbonCommandItem)?.CommandParameter as string;
            // the event args carry Tab/Panel directly; the id map is the fallback (and gives the path inside the panel)
            var loc = _map.Find(item.Id);
            if (loc == null) { _map.Invalidate(); loc = _map.Find(item.Id); }
            var tab = e.Tab; var panel = e.Panel;
            if (Plan.IsOwnRibbon(item.Id, tab?.Id ?? loc?.TabId)) return;   // Retrace' own buttons (Stop, Checkpoint...) are not part of the test
            _lastRibbonT = _w?.ElapsedMs ?? 0;
            _lastRibbonId = item.Id;
            _lastRibbonMacro = macro;
            _lastRibbonConsumed = false;
            // the picture of the click is taken now, with the button under the cursor and before the command's dialog covers the screen; the picture the scheduler would take 200 ms later is then not needed
            ShotService.Picture? clickPic = null;
            bool smartPic = false;
            // where the mouse was pressed for this click, read before the picture is taken (a drop-down closes, a palette opens)
            if (_shots.Enabled) _open.Click(PaletteSnapshot.Read(), _w?.ElapsedMs ?? 0);   // which palettes the click saw (the command it starts keeps them); read here, not in a command-start handler
            var down = Core.RibbonMark.FreshDown(_downX, _downY, _downMsgTime, unchecked((uint)Environment.TickCount), _downInWpf);
            // a button of the Quick Access Toolbar reports like a ribbon button: the visual that was under the mouse tells them apart (`bar`: "qat"; the ribbon has no field)
            var bar = TdocTargets.BarOf(item, down, out var barWhy, out var barButton);
            // a click in the application menu (the button-up in its pop-up was seen just before, and the menu was captured then): the step says "Application menu"
            bool upFresh = _upShotApp && unchecked((uint)Environment.TickCount - _upShotAt) <= 1500;
            if (!upFresh) _upShot = null;
            if (bar == null && upFresh) bar = "appmenu";
            var heldPic = bar == "appmenu" ? _upShot : null;
            _upShot = null; _upShotApp = false;   // used (or stale): never kept
            if (bar != null || (barWhy.Length > 0 && !barWhy.StartsWith("on the ribbon", StringComparison.Ordinal))) Log.Info($"ribbon click ({item.Id}): bar {bar ?? "ribbon"}: {barWhy}");
            if (_shots.Enabled)
            {
                var main = MainWindowHandle();
                // a Quick Access Toolbar click is always the whole window (the toolbar is outside any ribbon crop); smart zoom: the button, its panel and the tab row, as a 1:1 crop (SmartCrop); when its rectangles cannot be read the whole ribbon, and without a ribbon the window as before
                // the application menu: its picture is the one taken at the button-up while the menu was still open (PreTranslate), never a capture after it closed
                if (heldPic != null) { clickPic = heldPic; Log.Info($"ribbon click ({item.Id}): application menu; picture taken at the button-up, while the menu was open"); }
                else if (_shots.Smart && bar == null) { clickPic = SmartShots.RibbonPicture(item.Id, e.Parent?.Id, panel, main); smartPic = clickPic != null; }
                clickPic ??= ShotService.CaptureWindow(main)?.Pic;
            }
            var n0 = Emit("ribbon", CurDoc(),
                ("id", item.Id), ("text", RibbonMap.Label(item)), ("name", item.Name),
                ("macro", macro), ("itemType", item.GetType().Name),
                ("tabId", tab?.Id ?? loc?.TabId), ("tab", tab?.Title ?? loc?.TabTitle),
                ("panelId", panel?.Source?.Id ?? loc?.PanelId), ("panel", panel?.Source?.Title ?? loc?.PanelTitle), ("path", loc?.Path),
                ("parent", e.Parent == null ? null : RibbonMap.Label(e.Parent)),
                ("activeTab", bar == null ? _hookedRibbon?.ActiveTab?.Title : null), ("bar", bar));
            if (n0 > 0 && clickPic != null)
            {
                _shots.Suppress(n0);
                if (_shots.Enabled) NoteRibbonMark(n0, item, e.Parent, down, barButton, clickPic.HasOrigin ? new Core.PxRect(clickPic.Left, clickPic.Top, clickPic.Left + clickPic.SrcWidth, clickPic.Top + clickPic.SrcHeight) : null);
                _shots.Write(n0, "ribbon", clickPic, "window", keepSize: smartPic);
            }
        });
    }

    /// <summary>The green box and arrow of a ribbon click's picture (<see cref="Core.RibbonMark"/>): the clicked item's own rectangle, read now (the object the click ran, wherever it shows), else the button that holds it, else an
    /// arrow at the mouse-down point; when none is known nothing is drawn and retrace.log says why.</summary>
    void NoteRibbonMark(int n, RibbonItem item, RibbonItem? parent, (int X, int Y)? down, ScreenRect? qatButton, Core.PxRect? picture)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Core.PxRect? Rect(RibbonItem? it)
        {
            if (it == null) return null;
            var r = TdocTargets.ItemRectAnywhere(it, down);
            if (r == null && !string.IsNullOrEmpty(it.Id) && TdocTargets.RibbonItemRect(it.Id) is { Panel: false } byId) r = byId.Rect;   // the lookup by id, as before
            return r is { } s ? new Core.PxRect(s.Left, s.Top, s.Right, s.Bottom) : null;
        }
        // the button that holds the item is looked up only when the item's own rectangle is not used, and only when it is a button-like item (a row panel's rectangle is the whole row)
        var parentType = parent?.GetType().Name;
        var choice = Core.RibbonMark.Choose(qatButton is { } qb ? new Core.PxRect(qb.Left, qb.Top, qb.Right, qb.Bottom) : Rect(item),   // a Quick Access Toolbar click: the toolbar's own button, not the ribbon copy of the item
             () => parent != null && Core.RibbonMark.IsButtonLike(parentType) ? Rect(parent) : null, down, picture);
        switch (choice.Kind)
        {
            case Core.RibbonMarkKind.Box:
                _shots.NoteTarget(n, choice.Box.Left, choice.Box.Top, choice.Box.Right, choice.Box.Bottom);
                break;
            case Core.RibbonMarkKind.Point:
                _shots.NoteClick(n, choice.X, choice.Y);
                break;
        }
        // one line per ribbon click: what was marked, why not, how long the lookup took (the walk is over the visual trees of the ribbon and open pop-ups)
        var ms = clock.ElapsedMilliseconds;
        if (choice.Kind != Core.RibbonMarkKind.Box || ms > 30 || parent != null) Log.Info($"ribbon click {n} ({item.Id}): mark {choice.Kind.ToString().ToLowerInvariant()} ({choice.Reason}); mark lookup {ms} ms{(ms > 30 ? " (slow)" : "")}; item {item.GetType().Name}, parent {parentType ?? "none"}");
        else Log.Info($"ribbon click {n} ({item.Id}): mark box; mark lookup {ms} ms");
    }

    // ---- documents and commands --------------------------------------------------------------

    void OnDocActivated(object? s, DocumentCollectionEventArgs e) => Log.Safe("DocActivated", () => { HookDocument(e.Document); NeedSnapshot(e.Document); Emit("doc_active", DocName(e.Document)); });
    // path: the full path of a drawing opened from a file (null for a new, never saved one), so a replay can open it again
    void OnDocCreated(object? s, DocumentCollectionEventArgs e) => Log.Safe("DocCreated", () => { HookDocument(e.Document); NeedSnapshot(e.Document); Emit("doc_created", DocName(e.Document), ("path", DocPath(e.Document))); });
    void OnDocToBeDestroyed(object? s, DocumentCollectionEventArgs e) => Log.Safe("DocToBeDestroyed", () => { Emit("doc_closing", DocName(e.Document)); UnhookDocument(e.Document); _snaps.Remove(e.Document); _needSnap.Remove(e.Document); });

    /// <summary>Handler-safe: only notes that this document has no behavior snapshot yet (<see cref="OnIdle"/> takes it).</summary>
    void NeedSnapshot(Document? d)
    {
        if (d != null && !_snaps.ContainsKey(d)) _needSnap.Add(d);
    }

    void HookDocument(Document d)
    {
        if (d == null) return;
        if (_hookedDb.TryGetValue(d, out var held))
        {
            if (!SdiDocs.NeedsRehook(true, SdiDocs.DbId(d), held)) return;
            Log.Info($"recorder: {DocName(d)}: the drawing in this document was replaced (SDI); hooking it again");
            UnhookDocument(d);
            _snaps.Remove(d); _needSnap.Add(d);   // a new drawing: its own behavior snapshot, as DocumentToBeDestroyed would have discarded the old one
        }
        _hookedDb[d] = SdiDocs.DbId(d);
        Log.Safe("hook database", () => _changes.Hook(d));
        d.CommandWillStart += OnCmdStart;
        d.CommandEnded += OnCmdEnded;
        d.CommandCancelled += OnCmdCancelled;
        d.CommandFailed += OnCmdFailed;
        d.UnknownCommand += OnUnknown;
        d.LispWillStart += OnLispStart;
        d.LispEnded += OnLispEnded;
        d.LispCancelled += OnLispCancelled;
        HookEditor(d.Editor);
    }


    void UnhookDocument(Document d)
    {
        if (d == null || !_hookedDb.Remove(d)) return;
        Log.Safe("UnhookDocument", () =>
        {
            d.CommandWillStart -= OnCmdStart;
            d.CommandEnded -= OnCmdEnded;
            d.CommandCancelled -= OnCmdCancelled;
            d.CommandFailed -= OnCmdFailed;
            d.UnknownCommand -= OnUnknown;
            d.LispWillStart -= OnLispStart;
            d.LispEnded -= OnLispEnded;
            d.LispCancelled -= OnLispCancelled;
            UnhookEditor(d.Editor);
            _changes.Unhook(d);
        });
    }

    static bool IsOurs(string? cmd) => OwnCommands.IsOwnCommand(cmd);

    /// <summary>CMDACTIVE bit 4 at this moment: AutoCAD says a script (SCRIPT) is active. Written as `script` on cmd_start, lisp_start and cmd_unknown; null (left out) when the variable cannot be read.</summary>
    internal static bool? ScriptActive()
    {
        return Ask.ActiveBits() is { } active ? (active & 4) != 0 : null;
    }

    void OnCmdStart(object? s, CommandEventArgs e) => Log.Safe("CommandWillStart", () =>
    {
        var name = e.GlobalCommandName;
        if (!IsOurs(name) && _inOwnCmd) { _ownNested++; return; }
        if (IsOurs(name)) { _sel.OwnCommandStart(_ctxCmdDepth > 0 || _ctxLispDepth > 0); _inOwnCmd = true; return; }   // (typed inside a prompt, the keys of 'RETRACEMARK are in the selection buffer: unusable) leaves _openPrompts alone: an own command typed transparently ('RETRACESTATUS) runs inside the user's prompt
        _cmdStarts++;
        if (_late.Active) FinishLate(_late.Interrupted("another command started (" + name + ")", _w?.ElapsedMs ?? 0), null);
        _kinds.Clear(); _selPrompts.Clear(); _selPicks.Clear();
        _rz.Start(s as Document);
        _sel.CommandStart(_ctxCmdDepth > 0 || _ctxLispDepth > 0);   // a transparent command inside a prompt spoils the outer selection's text
        _cmdDoc = DocName(s as Document);
        _claimedTick = _inputTick; // the click/Enter that started the command answers no prompt
        try { if (s is Document d) _ucs = d.Editor.CurrentUserCoordinateSystem; } catch { _ucs = Matrix3d.Identity; }
        _cmdDocument = s as Document;
        _view = ViewControl.Read(_cmdDocument); _viewKey = _view == null ? null : ViewControl.ViewKey();
        var (origin, via) = Attribute(name);
        var atTop = _ctxCmdDepth == 0 && _ctxLispDepth == 0;
        // the top-level command a ribbon (or Quick Access Toolbar) click started keeps the palettes that click saw; a nested command changes nothing
        _open.CommandStart(name, origin is "ribbon" or "statusbar" or "dialog", _ctxCmdDepth, _ctxLispDepth, _w?.ElapsedMs ?? 0);
        var bits = Ask.ActiveBits();   // CMDACTIVE, read once: `script` (bit 4) and `active` come from it
        var startN = Emit("cmd_start", DocName(s as Document), ("command", name), ("origin", origin), ("via", via), ("script", (bool?)(bits is { } sb ? (sb & 4) != 0 : null)), ("active", bits));   // `active`: CMDACTIVE as the command starts (bit 32 LISP, bit 2 transparent): readers bound a LISP run with it (Core/LispRuns)
        if (atTop) _changes.Begin(s as Document);   // the database events from here to the end of this command are its result
        if (atTop && startN > 0) _shots.DropPicksBefore(startN);   // a click that no picture showed belongs to the command before
    });

    readonly Core.OpenedTracker _open = new();   // the palettes a ribbon click saw, kept for the top-level command / LISP it started (Core, tested)
    /// <summary>The palettes at the start of one top-level command, shared by every end event it wrote (a nested command's end and its own: the scheduler drops a second end picture that comes within 250 ms of the first, so any of them
    /// may be the one taken). The first of its pictures to be taken claims the box and caption.</summary>
    sealed class OpenGroup { public required List<Core.PaletteState> Before; public bool Claimed; public long EndedMs; public int Starts; }
    readonly Dictionary<int, OpenGroup> _endBefore = new();   // end event n -> its group
    readonly List<int> _nestedEnds = new();   // cmd_end events of commands nested in the one that is kept

    /// <summary>The palette that opened during the command whose end picture is event <paramref name="n"/>, asked when that picture is taken; null (and one retrace.log line saying why) when none did.</summary>
    Core.PaletteOpened? OpenedPaletteFor(int n)
    {
        if (!_endBefore.Remove(n, out var group) || group.Claimed) return null;
        var before = group.Before;
        var main = ShotService.WindowRect(MainWindowHandle());
        var after = PaletteSnapshot.Read();
        var d = Core.PaletteOpening.Decide(before, after, main);
        if (d.Opened == null) foreach (var p in after.Where(x => !x.IsBar && !x.Shown)) Log.Info($"end picture {n}: not shown: {p.Name} ({p.Set}): {p.Diag}");
        Log.Info($"end picture {n}: {(d.Opened == null ? "no palette box or caption, " : "palette opened, mark requested (a mark left out is logged as shot N), ")}{d.Reason}");
        if (d.Opened != null) group.Claimed = true;
        else ArmLate(n, before, group);
        return d.Opened;
    }

    // ---- a palette that shows up after the command ended (Core/LatePalette) ----------------------------------------------
    readonly Core.LatePaletteWatch _late = new();
    (Core.PaletteOpened Opened, long AtMs)? _lateBox;   // a palette that appeared before the person's click in it: its box goes on the click's own picture
    int _latePolls; long _lateReadMs;

    /// <summary>The end picture of event <paramref name="n"/> showed no opened palette: watch (on the shot timer and Idle, one palette read every 150 ms, at most 3 s) for one that appears right after. Only for a command a ribbon, Quick Access Toolbar or status bar click started (its group exists).</summary>
    void ArmLate(int n, List<Core.PaletteState> before, OpenGroup group)
    {
        if (_late.Active) FinishLate(_late.Interrupted("another end picture was taken", _w?.ElapsedMs ?? 0), null);
        // the end picture is taken about 200 ms after the command ended: a command that started meanwhile (a macro `^C^CCMD1;CMD2`) owns what appears now, not this one
        if (_cmdStarts != group.Starts || _ctxCmdDepth > 0 || _ctxLispDepth > 0 || _modalOpen > 0) { Log.Info($"end picture {n}: no late palette watch: another command started or a dialog opened after this one ended"); return; }
        _late.Begin(n, before, group.EndedMs); _latePolls = 0; _lateReadMs = 0;
    }
    int _cmdStarts;   // commands started so far (not nested ones of Retrace's own): the late-palette watch is not armed when one started after the command it would watch ended

    void PollLate(long nowMs)
    {
        if (_lateBox is { } lb && nowMs - lb.AtMs > 1500) { _lateBox = null; Log.Info($"palette {lb.Opened.Name}: box not drawn on the click's picture: no palette step was recorded for the click"); }
        if (!_late.Active || !_late.Due(nowMs)) return;
        if (_modalOpen > 0) { FinishLate(_late.Interrupted("a dialog opened", nowMs), null); return; }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var after = PaletteSnapshot.Read();
        _latePolls++; _lateReadMs += sw.ElapsedMilliseconds;
        (int, int)? cursor = PaletteReveal.GetCursorPos(out var cp) ? (cp.X, cp.Y) : null;
        if (_late.Poll(after, ShotService.WindowRect(MainWindowHandle()), nowMs, cursor) is { } o) FinishLate(o, after);
    }

    /// <summary>The person's input (a mouse button-down or a key) arrived while a palette is awaited: before anything reacts to it.</summary>
    void LateInput(uint m, IntPtr wParam, int x, int y)
    {
        if (!_late.Active) return;
        if (!Core.LateInputFilter.Counts(m, (long)wParam)) return;   // a mouse move, a button-up or a modifier key alone is not the person's next action
        bool click = Core.LateInputFilter.IsClient(m);
        var after = PaletteSnapshot.Read();
        FinishLate(_late.Input(after, ShotService.WindowRect(MainWindowHandle()), _w?.ElapsedMs ?? 0, click ? x : null, click ? y : null), after);
    }

    void FinishLate(Core.LateOutcome o, List<Core.PaletteState>? after)
    {
        int n = _late.N;
        try
        {
            var line = o.Line;
            if (o.Kind == Core.LateKind.Retake && o.Opened != null)
            {
                var page = after?.FirstOrDefault(p => !p.IsBar && (p.Name == o.Opened.Name || p.Set == o.Opened.Name));
                if (!_shots.Retake(n, o.Opened, page == null ? IntPtr.Zero : new IntPtr(page.Id))) line = $"end picture {n}: palette {o.Opened.Name} appeared {o.ElapsedMs} ms after the command ended, but the picture could not be retaken (the palette is not on screen as it was read, or the window cannot be captured): no box";
            }
            else if (o.Kind == Core.LateKind.ClickBox && o.Opened != null) _lateBox = (o.Opened, _w?.ElapsedMs ?? 0);
            Log.Info(line + (_latePolls > 0 ? $" ({_latePolls} palette reads, {_lateReadMs} ms in all)" : ""));
        }
        catch (Exception ex) { Log.Error("late palette", ex); }
        finally { _shots.ReleaseShot(n); }
    }

    /// <summary>A LISP expression a ribbon click ran has ended. A LISP's end gets no picture of its own, so one is asked for only when a palette is open now that was not at the click (the whole window, `lisp-end`; its box and caption are decided when it is
    /// taken, like a command's); otherwise one retrace.log line says why. A palette that shows only after the LISP has ended is not seen.</summary>
    void LispOpened(int n, List<Core.PaletteState> before)
    {
        var afterL = PaletteSnapshot.Read();
        var d = Core.PaletteOpening.Decide(before, afterL, ShotService.WindowRect(MainWindowHandle()));
        if (d.Opened == null) foreach (var p in afterL.Where(x => !x.IsBar && !x.Shown)) Log.Info($"lisp end {n}: not shown: {p.Name} ({p.Set}): {p.Diag}");
        if (d.Opened == null) { Log.Info($"lisp end {n}: no palette box or caption, no end picture taken for the LISP; {d.Reason}"); return; }
        _endBefore[n] = new OpenGroup { Before = before };
        _shots.Request(ShotRules.LispEnd(n, _w?.ElapsedMs ?? 0));
    }

    /// <summary>The end of an outermost command (<paramref name="outermostCmd"/>) or LISP run: what it did to model space (see <see cref="ChangeTracker.End"/>); null for a nested one (its objects belong to the run around it) or when it did nothing. Command context.</summary>
    ChangeTracker.StepObjects? EndObjects(Document? doc, bool outermostCmd)
    {
        try
        {
            bool outer = outermostCmd ? _ctxCmdDepth == 1 && _ctxLispDepth == 0 : _ctxLispDepth == 1 && _ctxCmdDepth == 0;
            if (!outer) Log.Info($"step objects: not outermost (cmd depth {_ctxCmdDepth}, lisp depth {_ctxLispDepth})");
            return outer ? _changes.End(doc) : null;
        }
        catch (Exception ex) { Log.Error("end objects", ex); return null; }
    }

    static object? ObjectsField(ChangeTracker.StepObjects? ob) => ob == null ? null : Core.ShotMarksJson.ObjectsJson(ob.Summary);
    static object? SpaceField(ChangeTracker.StepObjects? ob) => ob?.Space;
    static object? MadeField(ChangeTracker.StepObjects? ob) => Core.MadeObjects.ToJson(ob?.Made);

    /// <summary>What AutoCAD's own insert command placed (`inserts`), so that a replay can place it without the command's dialogs; null for every other command. Command context.</summary>
    object? InsertsField(Document? doc, string command)
    {
        if (doc == null || !Core.FileSteps.IsInsertCommand(command)) return null;
        try { return BlockInserts.Read(doc, _changes.NewBlocks(doc), _changes.InsertedFiles).Select(b => b.ToJson()).ToArray() is { Length: > 0 } a ? a : null; }
        catch (Exception ex) { Log.Error("inserts", ex); return null; }
    }

    /// <summary>The file a save command wrote (`saved`): a later step may use it. Null for every other command.</summary>
    static string? SavedField(Document? doc, string command)
    {
        if (doc == null || !Core.FileSteps.IsSaveCommand(command)) return null;
        try { return doc.Name is { } n && Path.IsPathRooted(n) ? n : null; } catch (Exception) { return null; }
    }

    /// <summary>The drawings an insert command loaded (`files`): the only trace of the file when the block was exploded as it was inserted.</summary>
    object? FilesField(string command) => Core.FileSteps.IsInsertCommand(command) && _changes.InsertedFiles.Count > 0 ? _changes.InsertedFiles.ToArray() : null;

    /// <summary>The boxes of what the step made or changed go to the shot service: the end picture of event <paramref name="n"/> shows them (`r` marks).</summary>
    void NoteEndObjects(int n, ChangeTracker.StepObjects? ob)
    {
        if (n > 0 && ob is { } o && o.Boxes.Count > 0) _shots.NoteResults(n, o.Boxes, o.Total);
    }

    /// <summary>Timer context, before pictures are taken: the extents of the objects the answers since the last tick selected (`e` marks).</summary>
    void ReadPendingEntities()
    {
        if (_pendingEnts.Count == 0) return;
        var items = _pendingEnts.ToArray();
        _pendingEnts.Clear();
        foreach (var (n, ids) in items)
        {
            var (boxes, total) = ChangeTracker.Boxes(_cmdDocument ?? AcApp.DocumentManager.MdiActiveDocument, ids);
            if (boxes.Count > 0) _shots.NoteEntities(n, boxes, total);
        }
    }

    void OnCmdEnded(object? s, CommandEventArgs e) => Log.Safe("CommandEnded", () => { if (!IsOurs(e.GlobalCommandName) && _ownNested > 0) { _ownNested--; return; } if (IsOurs(e.GlobalCommandName)) { _inOwnCmd = false; _ownNested = 0; TakePendingMark(); } else { _kinds.Clear(); _selPrompts.Clear(); _rz.End(s as Document); _rz.EndNow(s as Document, e.GlobalCommandName, null, () => CheckPendingViews(ViewControl.ViewKey())); var ob = EndObjects(s as Document, outermostCmd: true); var endN = Emit("cmd_end", DocName(s as Document), ("command", e.GlobalCommandName), ("objects", ObjectsField(ob)), ("space", SpaceField(ob)), ("made", MadeField(ob)), ("inserts", InsertsField(s as Document, e.GlobalCommandName)), ("files", FilesField(e.GlobalCommandName)), ("saved", SavedField(s as Document, e.GlobalCommandName))); NoteEndObjects(endN, ob); if (endN > 0 && _open.Keeping && _ctxCmdDepth > 0 && _ctxLispDepth == 0) _nestedEnds.Add(endN); if (_open.CommandEnd(e.GlobalCommandName, _ctxCmdDepth, _ctxLispDepth) is { } kept) { if (endN > 0) { var g = new OpenGroup { Before = kept.ToList(), EndedMs = _w?.ElapsedMs ?? 0, Starts = _cmdStarts }; _endBefore[endN] = g; foreach (var k in _nestedEnds) _endBefore[k] = g; } _nestedEnds.Clear(); } TakePendingMark(); } });
    void OnCmdCancelled(object? s, CommandEventArgs e) => Log.Safe("CommandCancelled", () => { if (!IsOurs(e.GlobalCommandName) && _ownNested > 0) { _ownNested--; return; } if (IsOurs(e.GlobalCommandName)) { _inOwnCmd = false; _ownNested = 0; TakePendingMark(); } else { _kinds.Clear(); _selPrompts.Clear(); _rz.End(s as Document); _rz.EndNow(s as Document, e.GlobalCommandName, null, () => CheckPendingViews(ViewControl.ViewKey())); var obc = EndObjects(s as Document, outermostCmd: true); var cancelN = Emit("cmd_cancel", DocName(s as Document), ("command", e.GlobalCommandName), ("objects", ObjectsField(obc)), ("space", SpaceField(obc)), ("made", MadeField(obc))); NoteEndObjects(cancelN, obc); _open.CommandAborted(e.GlobalCommandName, _ctxCmdDepth, _ctxLispDepth); if (!_open.Keeping) _nestedEnds.Clear(); TakePendingMark(); } });
    void OnCmdFailed(object? s, CommandEventArgs e) => Log.Safe("CommandFailed", () => { if (!IsOurs(e.GlobalCommandName) && _ownNested > 0) { _ownNested--; return; } if (IsOurs(e.GlobalCommandName)) { _inOwnCmd = false; _ownNested = 0; TakePendingMark(); } else { _kinds.Clear(); _selPrompts.Clear(); _rz.End(s as Document); _rz.EndNow(s as Document, e.GlobalCommandName, null, () => CheckPendingViews(ViewControl.ViewKey())); EndObjects(s as Document, outermostCmd: true); Emit("cmd_fail", DocName(s as Document), ("command", e.GlobalCommandName)); _open.CommandAborted(e.GlobalCommandName, _ctxCmdDepth, _ctxLispDepth); if (!_open.Keeping) _nestedEnds.Clear(); TakePendingMark(); } });

    /// <summary>A command ended: a checkpoint asked for during it is taken now, once AutoCAD has finished ending it (MarkFromKey waits again if
    /// another command is still running).</summary>
    void TakePendingMark()
    {
        if (!MarkPending || _w == null) return;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
            () => Log.Safe("pending checkpoint", () => { if (MarkPending) Commands.Instance.MarkFromKey(PendingAt); }));   // two ends in a row queue two calls
    }
    void OnUnknown(object? s, UnknownCommandEventArgs e) => Log.Safe("UnknownCommand", () => Emit("cmd_unknown", DocName(s as Document), ("command", e.GlobalCommandName), ("script", ScriptActive())));
    // startup: LISP AutoCAD runs while a drawing opens (no click or key since it opened), not the person's (DrawingOpen)
    void OnLispStart(object? s, LispWillStartEventArgs e) => Log.Safe("LispWillStart", () =>
    {
        _rz.Start(s as Document);
        _sel.LispStart(_ctxCmdDepth > 0 || _ctxLispDepth > 0);   // its own keys come before an ssget; typed inside a prompt (a replay's (handent ..)) it spoils the text
        _cmdDoc = DocName(s as Document);
        if (s is Document lispDoc) _cmdDocument = lispDoc;   // the picture's view is read from the drawing this run works in (a recording that only runs LISP has no command start to say it)
        _open.LispStart(_ctxCmdDepth, _ctxLispDepth, _w?.ElapsedMs ?? 0);   // a LISP command a ribbon macro ran keeps the click's palettes, like a command
        if (_ctxCmdDepth == 0 && _ctxLispDepth == 0 && !_inOwnCmd) _changes.Begin(s as Document);   // an outermost LISP run: the database events up to its lisp_end are its result (the commands inside do not restart it)
        Emit("lisp_start", _cmdDoc, ("firstLine", e.FirstLine), ("startup", _startup.IsStartupLisp(_w?.ElapsedMs ?? 0, _lastInputMs)), ("script", ScriptActive()));
    });
    void OnLispEnded(object? s, EventArgs e) => Log.Safe("LispEnded", () => { _rz.End(s as Document); _rz.EndNow(s as Document, null, null, () => CheckPendingViews(ViewControl.ViewKey())); var obl = EndObjects(s as Document, outermostCmd: false); var endN = Emit("lisp_end", DocName(s as Document), ("objects", ObjectsField(obl)), ("space", SpaceField(obl)), ("made", MadeField(obl))); NoteEndObjects(endN, obl); if (_open.LispEnd(_ctxCmdDepth, _ctxLispDepth) is { } kept && endN > 0) LispOpened(endN, kept.ToList()); if (endN > 0 && obl != null && !_endBefore.ContainsKey(endN)) _shots.Request(ShotRules.LispEnd(endN, _w?.ElapsedMs ?? 0)); });
    void OnLispCancelled(object? s, EventArgs e) => Log.Safe("LispCancelled", () => { _rz.End(s as Document); _rz.EndNow(s as Document, null, null, () => CheckPendingViews(ViewControl.ViewKey())); EndObjects(s as Document, outermostCmd: false); Emit("lisp_cancel", DocName(s as Document)); _open.LispAborted(_ctxCmdDepth, _ctxLispDepth); });

    /// <summary>"ribbon" if a ribbon click happened within 2 s and its macro contains the command name (or it has no macro
    /// and the command started within 1 s), else "typed/other".</summary>
    (string Origin, string? Via) Attribute(string command)
    {
        var now = _w?.ElapsedMs ?? 0;
        // built-in CUI buttons carry no macro (CommandParameter is null): then the first command within 1 s is the click's
        if (!_lastRibbonConsumed && now - _lastRibbonT <= 2000
            && (MacroMentions(_lastRibbonMacro, command) || (_lastRibbonMacro == null && now - _lastRibbonT <= 1000)))
        {
            _lastRibbonConsumed = true;
            return ("ribbon", _lastRibbonId);
        }
        if (Core.StatusBarMatch.Claim(_lastStatusConsumed, now, _lastStatusT, _inputTick, _lastStatusTick, _modalSinceStatus) is { } statusOrigin)
        {
            _lastStatusConsumed = true;
            return (statusOrigin, _lastStatusLabel);
        }
        if (Core.PaletteClaim.Claims(_lastPaletteConsumed, now, _lastPaletteT, _inputTick, _lastPaletteTick))
        {
            _lastPaletteConsumed = true;
            return ("palette", _lastPaletteButton);
        }
        return ("typed/other", null);
    }

    /// <summary>True if the (^C^C_-prefixed, ;-separated) menu macro contains the command.</summary>
    public static bool MacroMentions(string? macro, string command)
    {
        if (string.IsNullOrEmpty(macro) || string.IsNullOrEmpty(command)) return false;
        var m = macro.Replace("^C", " ", StringComparison.OrdinalIgnoreCase).Replace(";", " ").Replace("'", " ");
        foreach (var raw in m.Split(new[] { ' ', '\t', '\r', '\n', '(', ')', '"', '\\' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = raw.TrimStart('_', '.', '-', '*');
            if (t.Equals(command.TrimStart('_', '.', '-'), StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    // ---- modal dialogs -----------------------------------------------------------------------

    readonly List<ModalEpisode> _episodes = new();   // the modal states open now (EnterModal order): did a window other than the main window ever show in each?

    void OnEnterModal(object? s, EventArgs e) => Log.Safe("EnterModal", () =>
    {
        _modalSinceStatus = true;   // a status bar click that opened this dialog does not claim a command the dialog starts
        _shots.FlushDeferred();   // a click that opened this dialog: its picture is taken now, before the window shows (it would show the dialog later)
        _modalOpen++;
        if (_inOwnCmd || _ownModal > 0) { _ownModal++; return; }
        var token = _modals.Enter();
        var fg = Native.Foreground();
        var main = MainWindowHandle();
        bool mainInFront = main != IntPtr.Zero && Native.ForegroundWindow() == main;
        // `main`: the window in front IS AutoCAD's main window (readers tell a modal state with no dialog window of its own from a dialog by it, not by the title)
        var before = Native.VisibleHandles();   // a dialog of this modal state is a window that is not among these (a floating palette or a modeless form was there already)
        var nEnter = Emit("modal_enter", CurDoc(), ("title", fg?.Title), ("windowClass", fg?.Class), ("main", mainInFront));
        var watch = nEnter > 0 ? _dlg.Push(nEnter) : null;
        foreach (var older in _episodes) if (!older.WindowSeen) older.Abandon();   // the timer below replaces theirs: nothing more is known about them
        var episode = new ModalEpisode(nEnter, before) { StartMs = _w?.ElapsedMs ?? 0, InputTick = _inputTick, DlgInput = _dlg.InputCount, CanSeeInput = watch != null };
        _episodes.Add(episode);
        // the dialog is often not foreground yet at this instant: look again shortly after (every 100 ms for the first 1.5 s: the moment it is first seen decides whether it was a flash, see FlashDialog), and then every
        // 250 ms while the modal state is open (a slow dialog shows after a second or more)
        _modalTimer?.Stop();
        var disp = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background, disp) { Interval = TimeSpan.FromMilliseconds(100) };
        _modalTimer = timer;
        timer.Tick += (_, _) =>
        {
            if ((_w?.ElapsedMs ?? 0) - episode.StartMs > 1500) timer.Interval = TimeSpan.FromMilliseconds(250);
            Log.Safe("ModalTitle", () =>
            {
                if (!_episodes.Contains(episode)) { timer.Stop(); return; }   // left already
                // announced late: the dialog is one a button of another dialog opened, found by its window before AutoCAD said so. It is that dialog, not a second one: an alias tells the readers,
                // and there is no title or picture for the announcement. (Only when the announced window IS that dialog: another dialog that opens over it is a dialog of its own.)
                var announced = Native.ShownForegroundOfThisProcess(main);   // a form that is never seen (fully transparent, empty) is no window
                if (watch != null && announced != IntPtr.Zero && _dlg.MergeInto(watch, announced) is { } into)
                {
                    timer.Stop(); episode.WindowFound();
                    _modals.Adopt(token);
                    Emit("modal_alias", CurDoc(), ("for", nEnter), ("of", into));
                    return;
                }
                // the dialog: the foreground window of this process that is not the main window, else (another program is in front) the front dialog window among this process's own windows
                var dlgWnd = announced != IntPtr.Zero ? announced : Native.DialogWindow(main, default, episode.Before);
                if (dlgWnd == IntPtr.Zero) return;   // none yet: look again (it is written as `modal_nowindow` at the leave if none ever shows)
                timer.Stop(); episode.WindowFound();
                episode.SeenMs ??= _w?.ElapsedMs;
                var shotFor = nEnter;   // the dialog picture belongs to modal_title when a title arrives, else to modal_enter
                var title = fg?.Title;
                var shown = dlgWnd == announced ? (Native.Foreground() ?? (Title: Native.TitleOf(dlgWnd), Class: Native.ClassOf(dlgWnd))) : (Title: Native.TitleOf(dlgWnd), Class: Native.ClassOf(dlgWnd));
                if (shown.Title != fg?.Title || shown.Class != fg?.Class)
                {
                    var nTitle = Emit("modal_title", CurDoc(), ("title", shown.Title), ("windowClass", shown.Class), ("main", false));
                    if (nTitle > 0) { shotFor = nTitle; title = shown.Title; episode.TitleN = nTitle; }
                }
                if (watch != null && _w != null)
                {
                    _dlg.Resolve(watch, dlgWnd, shotFor, title, _w.ElapsedMs);   // (throws before the hook is installed when the window cannot be read: HookOk stays false, the dialog is never a flash)
                    episode.HookOk = _dlg.HookActive;
                }
                if (shotFor > 0 && _w != null) _shots.Request(ShotRules.Dialog(shotFor, _w.ElapsedMs, dlgWnd.ToInt64()));   // a picture only of a real dialog window
            });
        };
        timer.Start();
    });

    /// <summary>A dialog window is on screen that may still turn out to be a flash (seen for under <see cref="FlashDialog.ThresholdMs"/>, nobody has touched it): the shot service holds its pictures.</summary>
    bool YoungModal()
    {
        var w = _w;
        if (w == null || _episodes.Count == 0) return false;
        var ep = _episodes[^1];
        if (ep.N <= 0 || Touched(ep)) return false;
        // a dialog window is on screen that the modal timer has not looked at yet (it looks every 100 ms): wait for that, the time it counts from is the moment it was seen
        // (not for ever, and not for a state whose window was found already: one that merged into a dialog a button opened can never be a flash)
        if (ep.SeenMs == null)
            return !ep.WindowSeen && ep.CanSeeInput && w.ElapsedMs - ep.StartMs < FlashDialog.UnseenHoldMs
                && FlashDialog.HoldBeforeSeen(ep.StartMs, w.ElapsedMs, Native.ShownForegroundOfThisProcess(MainWindowHandle()) != IntPtr.Zero, ep.WindowSeen, ep.CanSeeInput, false);
        return FlashDialog.Young(ep.SeenMs, w.ElapsedMs, false, ep.HookOk);
    }

    /// <summary>A click or key press since this modal state began (the recorder's own count, and the dialog hook's, which sees a WinForms dialog's own loop).</summary>
    bool Touched(ModalEpisode ep) => _inputTick != ep.InputTick || _dlg.InputCount != ep.DlgInput;

    void OnLeaveModal(object? s, EventArgs e) => Log.Safe("LeaveModal", () =>
    {
        if (_modalOpen > 0) _modalOpen--;
        if (_ownModal > 0) { _ownModal--; return; }
        ModalEpisode? episode = null;
        if (_episodes.Count > 0) { episode = _episodes[^1]; _episodes.RemoveAt(_episodes.Count - 1); }
        if (_episodes.Count == 0) _modalTimer?.Stop();
        if (_modals.Leave())
        {
            if (_w != null && _dlg.LeaveAdopted(_w.ElapsedMs) is { } adopted) { EmitDialogValues(adopted); Emit("modal_leave", CurDoc()); }
            return;
        }
        // a dialog that opened and closed by itself within a fraction of a second, with nobody touching it: no step, no picture, one line in the log (FlashDialog)
        bool flash = _w != null && episode is { N: > 0 } && FlashDialog.IsFlash(episode.SeenMs, _w.ElapsedMs, Touched(episode), episode.HookOk);
        Log.Safe("dialog values", () =>
        {
            var r = _w == null ? null : _dlg.Close(_w.ElapsedMs);
            if (r == null || flash) return;
            EmitDialogValues(r);
        });
        if (flash)
        {
            _shots.CancelDialog(episode!.N, episode.TitleN);
            Log.Info($"dialog shown for {_w!.ElapsedMs - episode.SeenMs} ms with no click or key (under {FlashDialog.ThresholdMs} ms): not recorded as a step, no picture");
            Emit("modal_flash", CurDoc(), ("for", episode.N), ("ms", _w.ElapsedMs - episode.SeenMs));
            Emit("modal_leave", CurDoc());
            return;
        }
        // no window other than the main window showed while this modal state was open: say so, just before its leave (a dialog that shows late is written as any dialog is, and no marker)
        if (episode is { WindowlessAtLeave: true, N: > 0 }) Emit("modal_nowindow", CurDoc(), ("for", episode.N));
        Emit("modal_leave", CurDoc());
    });

    void EmitDialogValues(DialogWatch.Result r)
    {
        EmitDialogValuesEvent(r);
        _shots.ReleaseShot(r.ForN);   // the dialog is over: the `shot` event of its last "after" picture (a second OK after a validation message replaced the first) is written now
    }

    void EmitDialogValuesEvent(DialogWatch.Result r) =>
        Emit("dialog_values", CurDoc(), ("for", r.ForN), ("title", r.Title), ("source", r.Source), ("parent", r.ParentN), ("fields", FieldsJson(r.Changes, r.State)), ("rebuilt", r.Changes.Any(c => c.Rebuilt) ? true : null), ("state", StateJson(r.State)), ("read", r.Read),
            ("folder", r.Folder), ("closedWith", r.ClosedWith), ("button", r.ClosedBy), ("closeTab", r.CloseTab), ("statics", DialogStatics.ToJson(r.Statics)), ("truncated", r.Truncated), ("unsupported", WpfPresses.PartsToJson(r.Parts)));

    /// <summary>A dialog a button of another dialog opened (AutoCAD raised no <c>EnterModal</c> for it): its <c>modal_enter</c>, with the title it has, and its picture.
    /// Returns the event's number, which its <c>dialog_values</c> names as <c>for</c>.</summary>
    int EmitNestedOpened(DialogWatch.Entry e)
    {
        var w = _w;
        if (w == null || _inOwnCmd || _ownModal > 0) return 0;
        var n = Emit("modal_enter", CurDoc(), ("title", e.Title), ("windowClass", Native.ClassOf(e.Hwnd)));
        if (n > 0) _shots.Request(ShotRules.Dialog(n, w.ElapsedMs, e.Hwnd.ToInt64()));
        return n;
    }

    /// <summary>The <c>fields</c> of a dialog or palette event; <c>tab</c> only for a field on a tab (a dialog without tabs is written as before).</summary>
    static List<Dictionary<string, object?>> FieldsJson(IReadOnlyList<FieldChange> changes, IReadOnlyList<DialogField>? state = null)
    {
        // `order` is written for every change of an event that has a place anywhere (a change, or a field that did not change): decided here, not per read
        bool anyPlace = changes.Any(c => c.Place != null) || (state?.Any(f => f.Place != null) ?? false);
        return changes.Select(c =>
        {
            var d = new Dictionary<string, object?> { ["key"] = c.Key, ["label"] = c.Label, ["kind"] = c.Kind, ["before"] = c.Before, ["after"] = c.After };
            if (c.Tab.Length > 0) d["tab"] = c.Tab;
            if (c.Items != null) d["items"] = ListSelection.ToJson(c.Items);
            FieldPlace.Write(d, c.Place);
            if (anyPlace && c.Order > 0) d["order"] = c.Order;   // only in a dialog with fields no label or id tells apart: the order the person changed the fields in
            return d;
        }).ToList();
    }

    /// <summary>The <c>state</c> of a dialog event: the fields that did not change, with their value (<see cref="DialogState"/>); none (the property is left out) when the dialog had no field read.</summary>
    static List<Dictionary<string, object?>>? StateJson(IReadOnlyList<DialogField>? state) => state is { Count: > 0 } && DialogState.ToJson(state) is { Count: > 0 } json ? json : null;

    /// <summary>A push button (not OK / Cancel) pressed in a dialog: the fields changed so far, as they were just before its handler ran.</summary>
    void EmitDialogClick(DialogWatch.Click c)
    {
        if (c.Menu != null)
        {
            // a context menu choice in the dialog: a click with the menu in place of the button (`context_menu`, see docs/recording-format.md)
            Emit("context_menu", CurDoc(), new (string, object?)[] { ("for", c.ForN) }.Concat(c.Menu.ToFields()).Concat(new (string, object?)[]
                { ("fields", FieldsJson(c.Changes)), ("read", c.Read), ("tab", c.Tab.Length > 0 ? c.Tab : null), ("statics", DialogStatics.ToJson(c.Statics)) }).ToArray());
            return;
        }
        EmitDialogButton(c);
    }

    /// <summary>A tree / list item clicked in a dialog: its event (the picture is taken once the click has settled, so the list a tree selection filled is in it) and the item's rectangle for the frame and arrow.</summary>
    void EmitDialogPick(DialogWatch.Pick p)
    {
        var w = _w;
        if (w == null || !_shots.Enabled) return;
        _shots.FlushDeferred();   // the click before it has settled by now
        var n = Emit("dialog_pick", CurDoc(), ("for", p.ForN), ("kind", p.Kind), ("label", p.Label), ("item", p.Item), ("row", p.Row > 0 ? p.Row : null));
        if (n <= 0) return;
        if (_shots.Enabled && p.Rect is { } r) _shots.NoteTarget(n, r.Left, r.Top, r.Right, r.Bottom);
        _shots.DeferDialog(n, p.Dialog, w.ElapsedMs + ShotRules.ClickSettleMs, null, p.Reread is { } re ? () => re() is { } rr ? (rr.Left, rr.Top, rr.Right, rr.Bottom) : null : null);
    }

    void EmitDialogButton(DialogWatch.Click c)
    {
        _shots.FlushDeferred();   // the click before it has settled by now
        var n = EmitDialogButtonEvent(c);
        var w = _w;
        if (n <= 0 || w == null || !_shots.Enabled || c.Dialog == IntPtr.Zero || c.Kind == DialogClickKinds.DoubleClick) return;
        // the picture of the click: taken now, before the button's handler runs (a button that closes the dialog is shown as it was pressed), and again once the dialog has settled when it is still there
        if (c.Rect is { } r) _shots.NoteTarget(n, r.Left, r.Top, r.Right, r.Bottom);
        // a button that acts as the mouse goes down and opens a nested dialog: that dialog is over this one by now, so there is no press-time picture (the settled one is not taken either: the dialog is covered)
        _shots.DeferDialog(n, c.Dialog, w.ElapsedMs + ShotRules.ClickSettleMs, Native.IsEnabled(c.Dialog) ? _shots.CaptureDialogNow(c.Dialog) : null, null);
    }

    int EmitDialogButtonEvent(DialogWatch.Click c) =>
        Emit("dialog_click", CurDoc(), ("for", c.ForN), ("button", c.Button), ("id", c.Id), ("index", c.Index), ("fields", FieldsJson(c.Changes, c.State)), ("rebuilt", c.Changes.Any(x => x.Rebuilt) ? true : null), ("state", StateJson(c.State)), ("read", c.Read),
            ("tab", c.Tab.Length > 0 ? c.Tab : null), ("statics", DialogStatics.ToJson(c.Statics)),
            ("kind", c.Kind != DialogClickKinds.Click ? c.Kind : null), ("onDown", c.OnDown ? true : null), ("tree", c.Tree.Length > 0 ? c.Tree : null), ("path", c.Path.Length > 0 ? c.Path : null),
            ("treeLabel", c.TreeLabel.Length > 0 ? c.TreeLabel : null));

    // ---- prompts -----------------------------------------------------------------------------

    readonly Dictionary<Editor, List<Action>> _edUnhook = new();

    static void Hook<T>(List<Action> undo, T handler, Action<T> add, Action<T> remove)
    {
        add(handler);
        undo.Add(() => remove(handler));
    }

    void HookEditor(Editor ed)
    {
        if (_edUnhook.ContainsKey(ed)) return;
        var u = new List<Action>();
        _edUnhook[ed] = u;
        Hook<PromptPointOptionsEventHandler>(u, (s, e) => Pre("point", e.Options), h => ed.PromptingForPoint += h, h => ed.PromptingForPoint -= h);
        Hook<PromptPointResultEventHandler>(u, (s, e) => Post("point", e.Result, r => Wcs(((PromptPointResult)r).Value), ed), h => ed.PromptedForPoint += h, h => ed.PromptedForPoint -= h);
        Hook<PromptPointOptionsEventHandler>(u, (s, e) => Pre("corner", e.Options), h => ed.PromptingForCorner += h, h => ed.PromptingForCorner -= h);
        Hook<PromptPointResultEventHandler>(u, (s, e) => Post("corner", e.Result, r => Wcs(((PromptPointResult)r).Value), ed), h => ed.PromptedForCorner += h, h => ed.PromptedForCorner -= h);
        Hook<PromptDistanceOptionsEventHandler>(u, (s, e) => Pre("distance", e.Options), h => ed.PromptingForDistance += h, h => ed.PromptingForDistance -= h);
        Hook<PromptDoubleResultEventHandler>(u, (s, e) => Post("distance", e.Result, r => ((PromptDoubleResult)r).Value, ed), h => ed.PromptedForDistance += h, h => ed.PromptedForDistance -= h);
        Hook<PromptAngleOptionsEventHandler>(u, (s, e) => Pre("angle", e.Options), h => ed.PromptingForAngle += h, h => ed.PromptingForAngle -= h);
        Hook<PromptDoubleResultEventHandler>(u, (s, e) => Post("angle", e.Result, r => ((PromptDoubleResult)r).Value, ed), h => ed.PromptedForAngle += h, h => ed.PromptedForAngle -= h);
        Hook<PromptDoubleOptionsEventHandler>(u, (s, e) => Pre("double", e.Options), h => ed.PromptingForDouble += h, h => ed.PromptingForDouble -= h);
        Hook<PromptDoubleResultEventHandler>(u, (s, e) => Post("double", e.Result, r => ((PromptDoubleResult)r).Value, ed), h => ed.PromptedForDouble += h, h => ed.PromptedForDouble -= h);
        Hook<PromptIntegerOptionsEventHandler>(u, (s, e) => Pre("integer", e.Options), h => ed.PromptingForInteger += h, h => ed.PromptingForInteger -= h);
        Hook<PromptIntegerResultEventHandler>(u, (s, e) => Post("integer", e.Result, r => ((PromptIntegerResult)r).Value, ed), h => ed.PromptedForInteger += h, h => ed.PromptedForInteger -= h);
        Hook<PromptStringOptionsEventHandler>(u, (s, e) => Pre("string", e.Options), h => ed.PromptingForString += h, h => ed.PromptingForString -= h);
        Hook<PromptStringResultEventHandler>(u, (s, e) => Post("string", e.Result, r => r.StringResult, ed), h => ed.PromptedForString += h, h => ed.PromptedForString -= h);
        Hook<PromptKeywordOptionsEventHandler>(u, (s, e) => Pre("keyword", e.Options), h => ed.PromptingForKeyword += h, h => ed.PromptingForKeyword -= h);
        Hook<PromptStringResultEventHandler>(u, (s, e) => Post("keyword", e.Result, r => r.StringResult, ed), h => ed.PromptedForKeyword += h, h => ed.PromptedForKeyword -= h);
        Hook<PromptEntityOptionsEventHandler>(u, (s, e) => Pre("entity", e.Options), h => ed.PromptingForEntity += h, h => ed.PromptingForEntity -= h);
        Hook<PromptEntityResultEventHandler>(u, (s, e) => Post("entity", e.Result, r => Entity(((PromptEntityResult)r).ObjectId, ((PromptEntityResult)r).PickedPoint), ed), h => ed.PromptedForEntity += h, h => ed.PromptedForEntity -= h);
        Hook<PromptNestedEntityOptionsEventHandler>(u, (s, e) => Pre("nestedEntity", e.Options), h => ed.PromptingForNestedEntity += h, h => ed.PromptingForNestedEntity -= h);
        Hook<PromptNestedEntityResultEventHandler>(u, (s, e) => Post("nestedEntity", e.Result, r => Entity(((PromptNestedEntityResult)r).ObjectId, ((PromptNestedEntityResult)r).PickedPoint), ed), h => ed.PromptedForNestedEntity += h, h => ed.PromptedForNestedEntity -= h);
        Hook<PromptSelectionOptionsEventHandler>(u, (s, e) => PreSel(e.Options), h => ed.PromptingForSelection += h, h => ed.PromptingForSelection -= h);
        Hook<PromptSelectionResultEventHandler>(u, (s, e) => PostSel(e.Result, ed), h => ed.PromptedForSelection += h, h => ed.PromptedForSelection -= h);
    }

    void UnhookEditor(Editor ed)
    {
        if (!_edUnhook.Remove(ed, out var undo)) return;
        foreach (var a in undo) Log.Safe("UnhookEditor", a);
    }

    /// <summary>The window of the active drawing (its views are children of it); not the ribbon, a palette or the command line.</summary>
    static IntPtr DrawingWindow()
    {
        try { return AcApp.DocumentManager.MdiActiveDocument?.Window?.Handle ?? IntPtr.Zero; } catch { return IntPtr.Zero; }
    }

    // Runs for every UI-thread message: keep it allocation-free.
    void OnPreTranslate(object? s, PreTranslateMessageEventArgs e)
    {
        var m = e.Message.message;
        if (EvidenceKey.IsChord(m, e.Message.wParam)) return;   // the evidence camera's shortcut (the Evidence window handles it) is not the person's input
        if (m == 0x0200) { _activity++; if (_late.Active) _late.NoteCursor(e.Message.pt_x, e.Message.pt_y); return; }   // WM_MOUSEMOVE: somebody is at the mouse (a script that answers by itself moves nothing)
        if (CheckpointKey.TryHandle(m, e.Message.wParam, e.Message.lParam)) { e.Handled = true; return; }   // the shortcut is not user input
        if (_late.Active && _w != null) Log.Safe("late palette input", () => LateInput((uint)m, e.Message.wParam, e.Message.pt_x, e.Message.pt_y));   // before anything reacts to it
        if (m == 0x0201) { _downX = e.Message.pt_x; _downY = e.Message.pt_y; _downMsgTime = (uint)e.Message.time; _downInWpf = System.Windows.Interop.HwndSource.FromHwnd(e.Message.hwnd) != null; }   // where the person clicked, for the arrow of the step's picture
        if (m == 0x0202 && _w != null) HoldAppMenuShot(e.Message.hwnd, e.Message.lParam);
        else if (m == 0x0201 && _upShotApp && unchecked((uint)Environment.TickCount - _upShotAt) > 1500) { _upShot = null; _upShotApp = false; }   // nothing claimed the menu click: the held picture is let go
        if (m is 0x0201 or 0x0204 && _w != null && !_inOwnCmd && _modalOpen == 0) StatusBarInput(e.Message.hwnd, e.Message.pt_x, e.Message.pt_y, m == 0x0201 ? Core.StatusBarClick.Left : Core.StatusBarClick.Right);
        if (m is 0x0100 or 0x0201 or 0x0202 or 0x0203 && _pal.Enabled) PaletteInput(e.Message.hwnd, (uint)m, e.Message.wParam, e.Message.lParam);
        if (m == 0x0100 && _w != null && !_inOwnCmd) { if (Native.TypedChar((uint)(long)e.Message.wParam) is { } typedChar) _sel.Key(typedChar); }   // WM_KEYDOWN (no WM_CHAR reaches this handler)
        if (m is 0x0201 or 0x0202 && _w != null && !_inOwnCmd && Native.IsInside(DrawingWindow(), e.Message.hwnd))
        {
            if (m == 0x0201) { _pkOk = true; _pkX = e.Message.pt_x; _pkY = e.Message.pt_y; _pkWnd = e.Message.hwnd; _pkTick = _inputTick + 1; }   // the input count this press will have (counted below)
            else if (_pkOk && _pkTick == _inputTick) { _pkX = e.Message.pt_x; _pkY = e.Message.pt_y; }   // the button-up of that press
            _viewMouse++;
            if (m == 0x0201 && Native.ShiftOrCtrlDown()) _sel.ClickModifier();   // a deselect, sub-object or cycling pick: its point cannot stand for it
        }
        if (m is 0x0201 or 0x0203 or 0x0204) NativeInput(e.Message.hwnd, (uint)m, e.Message.lParam);
        // WM_KEYDOWN, WM_L/R/MBUTTONDOWN. Shift, Ctrl and Alt alone answer nothing (pressed for the checkpoint shortcut, they made an
        // AutoCAD Electrical mouse-move point look typed)
        if (m is 0x0201 or 0x0204 or 0x0207 || (m == 0x0100 && (long)e.Message.wParam is not (0x10 or 0x11 or 0x12 or (>= 0xA0 and <= 0xA5))))
        {
            _inputTick++;
            _lastInputMs = _w?.ElapsedMs ?? 0;
            _lastInputMouse = m != 0x0100;
            _activity++;
            _endTick = Core.DragRuns.EndsPrompt((uint)m, (long)e.Message.wParam) ? _inputTick : 0;   // the left button, Enter or Space ends a prompt; any other key, the middle (pan) and the right button do not
        }
    }

    /// <summary>A button-up in an application menu pop-up (before the menu handles it, so the menu is still open): the window is captured once and held for the ribbon event this click raises. Other mouse-ups cost one type-name check.</summary>
    void HoldAppMenuShot(IntPtr hwnd, IntPtr lParam)
    {
        try
        {
            if (System.Windows.Interop.HwndSource.FromHwnd(hwnd) == null) return;   // not a WPF window: nothing to look at
            var (menu, app) = PaneWindows.MenuPopupAt(hwnd, lParam);
            if (!menu || !app) return;
            Log.Info("application menu: button-up");
            _upShotAt = unchecked((uint)Environment.TickCount); _upShotApp = true;   // the step says "Application menu" whether or not pictures are on
            _upShot = _shots.Enabled ? ShotService.CaptureWindow(MainWindowHandle())?.Pic : null;
        }
        catch (Exception ex) { Log.Error("app menu shot", ex); }
    }

    /// <summary>A left or right button-down on the status bar (before the item handles it, so the picture still shows the bar as the person saw it and the step comes before the dialog or command the click opens): the item under the
    /// mouse is read from the bar's WPF tree (<see cref="StatusBarWatch"/>) and written as a `statusbar_click` event with its picture; a click that is not recorded is one rate-limited line in retrace.log. Items of AcadStatus and Retrace are left out.</summary>
    void StatusBarInput(IntPtr hwnd, int x, int y, string button)
    {
        var w = _w;
        if (w == null) return;
        try
        {
            bool onBar = StatusBarWatch.IsOnBar(x, y);
            // the bar window could not be resolved (another AutoCAD release builds it differently): a click in the bottom strip of the main window is still looked at, and the first click there writes one diagnostic line
            bool lowStrip = !onBar && StatusBarWatch.InLowStrip(x, y, MainWindowHandle());
            if (!onBar && !lowStrip && !(_statusProbed == false && StatusBarWatch.InApplicationFrame(hwnd))) return;
            if (!_statusProbed) { _statusProbed = true; Log.Info("status bar probe: " + StatusBarWatch.Probe(hwnd, x, y)); }
            if (!onBar && !lowStrip) return;
            var hit = StatusBarWatch.At(x, y, hwnd, onBar);
            if (hit.Item is not { } it) { if (onBar || hit.Problem != null && !hit.Problem.StartsWith("the point", StringComparison.Ordinal)) StatusNotRecorded(hit.Problem ?? "no item", w.ElapsedMs); return; }
            var (record, silent, reason) = Core.StatusBarMatch.Decide(it.Text, it.Tooltip, it.Own, it.Name, button);
            if (record && it.Text.Length == 0 && it.Tooltip.Length == 0 && it.Index < 0) { record = false; reason = "an add-in's item with no text, tool tip or place in the bar's list (a replay could not find it again)"; }
            if (!record) { if (!silent) StatusNotRecorded(reason ?? "not recorded", w.ElapsedMs); return; }
            // a double-click on an item is one click: the second press of the same item within the double-click time is not another step
            var now = Environment.TickCount64;
            if (ReferenceEquals(_lastStatusModel, it.Model) && now - _lastStatusPressAt <= 500) { _lastStatusPressAt = now; return; }
            _lastStatusModel = it.Model; _lastStatusPressAt = now;
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var click = new Core.StatusBarClick(Core.StatusBarMatch.Scrub(it.Text, profile), Core.StatusBarMatch.Scrub(it.Tooltip, profile), it.Index, it.Kind, false, "", "", button);
            if (_shots.Enabled) _open.Click(PaletteSnapshot.Read(), w.ElapsedMs);   // which palettes the click saw (the command it starts keeps them)
            var n = Emit("statusbar_click", CurDoc(), click.ToFields().ToArray());
            if (n <= 0) return;
            _lastStatusT = w.ElapsedMs; _lastStatusTick = _inputTick; _lastStatusLabel = click.Label; _lastStatusConsumed = false; _modalSinceStatus = false;
            string how = "no picture";
            if (_shots.Enabled)
            {
                var main = MainWindowHandle();
                ShotService.Picture? pic = null; bool smart = false;
                if (_shots.Smart && ShotService.WindowRect(main) is { } win && Core.StatusBarPicture.Crop(win, hit.Bar, it.Rect) is { } crop)
                { pic = ShotService.CaptureRect(crop.Left, crop.Top, crop.Right, crop.Bottom, main); smart = pic != null; }
                pic ??= ShotService.CaptureWindow(main)?.Pic;
                if (pic != null)
                {
                    _shots.Suppress(n);
                    if (_shots.Enabled) _shots.NoteTarget(n, it.Rect.Left, it.Rect.Top, it.Rect.Right, it.Rect.Bottom);
                    _shots.Write(n, "statusbar", pic, "window", keepSize: smart);
                    how = (smart ? "smart crop" : "whole window") + ", click mark on the item";
                }
            }
            Log.Info($"status bar click {n}: {click.Button} on an add-in's {it.Kind} \"{click.Label ?? "(no label)"}\" at index {it.Index}, item {it.Rect.Left},{it.Rect.Top} {it.Rect.Width}x{it.Rect.Height}; {how}");
        }
        catch (Exception ex) { Log.Error("status bar click", ex); }
    }

    bool _statusProbed, _modalSinceStatus;
    object? _lastStatusModel; long _lastStatusPressAt;

    void StatusNotRecorded(string why, long nowMs)
    {
        if (_statusGate.Allow(why, nowMs, out var skipped)) Log.Info($"status bar click not recorded: {why}" + (skipped > 0 ? $" (+{skipped} more not logged)" : ""));
    }

    /// <summary>A click or key press: records the values changed in a palette the user just left, and a button clicked in a palette.</summary>
    void PaletteInput(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        var w = _w;
        if (w == null) return;
        try
        {
            if (message == 0x0202) _upSinceTree = true;
            if (message == 0x0202 && !_pal.HasPending) { _pal.NoteInput(hwnd); return; }   // a button-up: no click of its own (but the one a toolbar item waits for)
            if (message == 0x0201 && _shots.HasQueuedPaletteShots) _shots.Repaint(_pal.CurrentPage);   // what the click before changed is painted first (its close-up shows the new label, not the old one)
            if (message is 0x0201 or 0x0202 or 0x0203) _shots.FlushDeferred();   // the click before this one has settled by now: its picture is taken before this click is handled
            if (message == 0x0201) _shots.FlushPaletteWindows(w.ElapsedMs, _pal.CurrentPage);       // and its window picture too: it must show that click's result, not this one's (a stalled UI thread took it late)
            PaletteWatch.ModalNow = ModalOpen;
            var (changed, at, button, index, picture) = _pal.OnInput(hwnd, message, wParam, lParam, w.ElapsedMs);
            _pal.NoteInput(hwnd);
            EmitPalette(changed, withPicture: button == null);   // values and the click are one step: the click carries the picture
            if (at == null || button == null) return;
            if (_pal.Double is { } dbl)
            {
                Emit("palette_click", CurDoc(), ("palette", at.Palette), ("set", at.Set), ("paneType", at.PaneType), ("button", button), ("kind", "dblclick"), ("tree", dbl.Tree), ("treeLabel", dbl.TreeLabel), ("path", dbl.Path));
                _lastPaletteT = w.ElapsedMs; _lastPaletteTick = _inputTick; _lastPaletteButton = button; _lastPaletteConsumed = false;
                return;
            }
            if (_pal.Intermediate is { } ic)
            {
                // a click on a tree item, a +/- button, an image, a list view item or a control with no name: one step of its own, after the values changed so far
                var fields = new List<(string, object?)> { ("palette", at.Palette), ("set", at.Set), ("button", button), ("paneType", at.PaneType) };
                fields.AddRange(ic.ToFields());
                if (ic.Kind == PaletteClickKinds.Tree) NoteTreeClick(ic.Path, w.ElapsedMs, _downMsgTime);
                int k = Emit("palette_click", CurDoc(), fields.ToArray());
                if (message is 0x0201 or 0x0202 or 0x0203) _shots.NoteClick(k, _downX, _downY);   // a double-click that opens a node: the point of its first button-down
                PaletteClickPicture(k, hwnd, lParam, at, picture, ic.Kind == PaletteClickKinds.Image, ic.Rect);
                _lastPaletteT = w.ElapsedMs; _lastPaletteTick = _inputTick; _lastPaletteButton = button; _lastPaletteConsumed = false;
                return;
            }
            var from = _pal.ButtonFrom;
            int? legacy = _pal.ButtonLegacyIndex > 0 ? _pal.ButtonLegacyIndex : null;
            int? noText = _pal.ButtonNoTextCount > 0 ? _pal.ButtonNoTextCount : null;
            int n = index > 1 ? Emit("palette_click", CurDoc(), ("palette", at.Palette), ("set", at.Set), ("paneType", at.PaneType), ("button", button), ("buttonFrom", from), ("index", index), ("legacyIndex", legacy), ("noTextCount", noText))
                              : Emit("palette_click", CurDoc(), ("palette", at.Palette), ("set", at.Set), ("paneType", at.PaneType), ("button", button), ("buttonFrom", from), ("legacyIndex", legacy), ("noTextCount", noText));
            if (message == 0x0201) _shots.NoteClick(n, _downX, _downY);
            PaletteClickPicture(n, hwnd, lParam, at, picture);
            _lastPaletteT = w.ElapsedMs; _lastPaletteTick = _inputTick; _lastPaletteButton = button; _lastPaletteConsumed = false;
        }
        catch (Exception ex) { Log.Error("palette input", ex); }
    }

    string? _lastTreePath;
    long _lastTreeT;
    uint _lastTreeMsgTime;
    bool _upSinceTree = true;   // a left button-up was seen since the last recorded tree click

    /// <summary>A tree click on the item that was clicked less than 1.5 s ago is recorded like any other (it can be a second click of a person), but leaves one line in retrace.log that tells a person's second click
    /// from a phantom one: how long after the first, and whether the button came up in between (a real second click has an up first).</summary>
    void NoteTreeClick(string path, long nowMs, uint msgTime)
    {
        if (_lastTreePath == path && nowMs - _lastTreeT < 1500)
            Log.Info($"tree click on \"{path}\" again {nowMs - _lastTreeT} ms after the last one was recorded; the two presses were {unchecked(msgTime - _lastTreeMsgTime)} ms apart by the system clock (a press made while the UI thread was busy is recorded when it gets to it); " +
                     $"left button released in between: {_upSinceTree}; both are recorded");
        _lastTreePath = path; _lastTreeT = nowMs; _lastTreeMsgTime = msgTime; _upSinceTree = false;
    }

    /// <summary>The palette's close-up for a click, taken once the click has settled (a list a tree click filled is in it); <paramref name="before"/>, the close-up kept while the person worked, is the fallback when the palette
    /// is gone by then. The clicked item's rectangle gives the frame and arrow of this picture and of the window picture.</summary>
    void PaletteClickPicture(int n, IntPtr hwnd, IntPtr lParam, PaletteWatch.Spot at, ShotService.Picture? before, bool pictureBox = false, ScreenRect? itemRect = null)
    {
        var w = _w;
        if (w == null) return;
        if (_shots.Enabled && (itemRect ?? ClickRects.Of(hwnd, lParam, pictureBox)) is { } r) _shots.NoteTarget(n, r.Left, r.Top, r.Right, r.Bottom);
        int modalAtClick = _modalOpen;   // a modal state that was already open at the click does not cover the palette; one that opened after it does
        // a click that opens a modal dialog: the palette is under it by then (taken at the EnterModal, or the one from before the click is used)
        bool smart = _shots.Smart;
        if (!smart && PaletteInsideMain(at.Page))
        {
            // classic: one picture of the whole window (the scheduler's, which has the frame and arrow noted above), never a second close-up; the close-up from the press is held and written only if that picture does not come
            _shots.ExpectWindowPicture(n, w.ElapsedMs + ShotRules.SettleMs, before);
            return;
        }
        // smart zoom: this one picture (the palette and its surroundings) is the click's picture; the window picture the scheduler would take is not needed when this one is certain (the one kept before the click, or the palette shows now).
        // Classic with a palette floating outside AutoCAD's window: the window picture does not show it, so the palette's own frame is the one picture
        if (before != null || SmartShots.PaletteArea(at.Page, smart) != null) _shots.Suppress(n);
        _shots.DeferRect(n, "palette-closeup", "palette", w.ElapsedMs + ShotRules.ClickSettleMs, () => _modalOpen <= modalAtClick ? SmartShots.PaletteArea(at.Page, smart) : null, before, null, at.Page);
    }

    /// <summary>Classic mode: the palette's window lies inside AutoCAD's window, so the whole-window picture shows it (<see cref="ClassicPalettePicture"/>); true also when either window cannot be read (the window picture is the rule).</summary>
    bool PaletteInsideMain(IntPtr page) =>
        TdocTargets.Of(page) is not { } p || TdocTargets.Of(MainWindowHandle()) is not { } m
        || Core.ClassicPalettePicture.InsideWindow(new Core.PxRect(p.Left, p.Top, p.Right, p.Bottom), new Core.PxRect(m.Left, m.Top, m.Right, m.Bottom));

    /// <summary>A context menu item was chosen (<see cref="MenuWatch"/>): in a tracked dialog it is written as a click of that dialog; in a palette the values changed so far go first, then the
    /// choice, which belongs to the palette step like a button click (a command it starts is linked to it).</summary>
    void EmitContextMenu(MenuChoice choice, MenuWatch.Armed armed)
    {
        var w = _w;
        if (w == null) return;
        if (armed.Spot == null) { _dlg.CommitMenu(choice, w.ElapsedMs); return; }
        EmitPalette(_pal.Flush(w.ElapsedMs, drop: false), withPicture: false);
        var n = Emit("context_menu", CurDoc(), new (string, object?)[] { ("palette", armed.Spot.Palette), ("set", armed.Spot.Set), ("paneType", armed.Spot.PaneType) }.Concat(choice.ToFields()).ToArray());
        _shots.Request(ShotRules.Palette(n, w.ElapsedMs));   // the window, as for a palette click, and the palette's close-up taken at the right-click
        if (armed.Picture != null)
        {
            if (!_shots.Smart && PaletteInsideMain(armed.Spot.Page)) _shots.ExpectWindowPicture(n, w.ElapsedMs + ShotRules.SettleMs, armed.Picture);   // classic: the window picture; the close-up only if that does not come
            else { _shots.Suppress(n); _shots.Write(n, "palette-closeup", armed.Picture, "palette"); }   // smart zoom, or classic with a palette outside AutoCAD's window: the close-up is the one picture
        }   // smart zoom: the crop is the one picture
        _lastPaletteT = w.ElapsedMs; _lastPaletteTick = _inputTick; _lastPaletteButton = choice.ButtonText; _lastPaletteConsumed = false;
    }

    /// <summary>A click in a native palette (AutoCAD Electrical's Project Manager): a tree item or a push button (<see cref="NativePalette"/>).</summary>
    void NativeInput(IntPtr hwnd, uint message, IntPtr lParam)
    {
        if (_w == null) return;
        try { EmitNative(NativePalette.OnClick(hwnd, message, lParam)); }
        catch (Exception ex) { Log.Error("native palette input", ex); }
    }

    void EmitNative(NativePalette.Input? a)
    {
        var w = _w;
        if (a == null || w == null) return;
        var n = Emit(a.Control == "combo" ? "native_select" : "native_click", CurDoc(), ("palette", a.Where.Palette), ("set", a.Where.Set), ("control", a.Control),
            ("action", a.Action), ("labelFrom", a.LabelFrom), ("path", a.Path), ("index", a.Index), ("id", a.Id), ("label", a.Label), ("value", a.Value), ("entry", a.Entry > 0 ? a.Entry : null),
            ("statics", DialogStatics.ToJson(NativeStatics(a.Where.Page))));
        NativePalette.Written(a, n, w.ElapsedMs);
        // a command the click starts (a toolbar button, the entry picked from a right-click menu) belongs to this step, as with .NET palettes
        _lastPaletteT = w.ElapsedMs; _lastPaletteTick = _inputTick; _lastPaletteButton = a.Path?.LastOrDefault() ?? a.Label ?? a.Value; _lastPaletteConsumed = false;
    }

    /// <summary>The static texts the native palette page shows now (the click that is being written has not been handled yet); none when it cannot be read.</summary>
    static List<DialogStatic> NativeStatics(IntPtr page)
    {
        try { return Native.Exists(page) ? DialogReader.ReadStatics(page) : new List<DialogStatic>(); }
        catch (Exception ex) { Log.Error("native palette statics", ex); return new List<DialogStatic>(); }
    }

    /// <summary>Timer tick, checkpoint and Stop: a drop-down entry picked with the keyboard, and the name of an entry picked from a list that holds no text.</summary>
    void NativeTick(bool force)
    {
        var w = _w;
        if (w == null) return;
        var (select, value) = NativePalette.Tick(_modalOpen > 0, w.ElapsedMs, force);
        EmitNative(select);
        if (value is { } v) Emit("native_value", CurDoc(), ("for", v.For), ("value", v.Value));
    }

    void EmitPalette(PaletteWatch.Values? v, bool withPicture = true)
    {
        if (v == null) return;
        var fields = FieldsJson(v.Changes);
        var n = Emit("palette_values", CurDoc(), ("palette", v.Where.Palette), ("set", v.Where.Set), ("source", v.Source), ("fields", fields), ("read", v.Read));
        if (n > 0 && v.Rects is { Count: > 0 } pr) _shots.NoteFields(n, pr.Select(b => (b.Key, new Core.PxRect(b.Rect.Left, b.Rect.Top, b.Rect.Right, b.Rect.Bottom))).ToList());
        if (withPicture && v.Picture != null)
        {
            if (!_shots.Smart && PaletteInsideMain(v.Where.Page)) _shots.ExpectWindowPicture(n, (_w?.ElapsedMs ?? 0) + ShotRules.SettleMs, v.Picture);   // classic: the window picture; the close-up only if that does not come
            else { _shots.Suppress(n); _shots.Write(n, "palette-closeup", v.Picture, "palette"); }   // smart zoom, or classic with a palette outside AutoCAD's window: the close-up is the one picture
        }
    }

    /// <summary>true if a click/key press within 500 ms led to this result and no earlier result claimed it. Sets <see cref="_claimedBy"/>.</summary>
    bool ClaimInput(bool dragSample = false)
    {
        var now = _w?.ElapsedMs ?? 0;
        _claimedBy = null;
        if (_inputTick == _claimedTick || now - _lastInputMs > 500) return false;
        if (dragSample && _endTick != _inputTick) return false;   // a key typed on the way: the sample it would claim is not the answer
        _claimedTick = _inputTick;
        _claimedBy = _lastInputMouse ? "mouse" : "keys";
        return true;
    }

    /// <summary>The newest click or key answers no prompt: a click on one of Retrace's own Quick Access buttons is not the person's answer to the command that waits (the checkpoint it takes makes AutoCAD raise the prompt again within the
    /// 500 ms of <see cref="ClaimInput"/>, which would write that routine result as a pick by mouse at the toolbar's place). Same idiom as the start of a command. Only the newest input is disowned: a later one has its own tick.
    /// Does nothing when not recording; never throws.</summary>
    public void DisownInput()
    {
        try { if (_w != null) _claimedTick = _inputTick; }
        catch (Exception ex) { Log.Error("disown input", ex); }
    }

    void Pre(string kind, PromptOptions? o)
    {
        if (_w == null) return;
        Log.Safe("Prompting " + kind, () =>
        {
            // Only the message: reading o.Keywords here made AutoCAD reject mouse picks and re-ask in a loop (seen in R25.1).
            _promptMsg[kind] = o?.Message;
            _lastPromptMsg = o?.Message;
            _promptKeywords[kind] = KeywordsOf(o?.Message);
            _promptSeq[kind] = ++_seq;
            if (_kinds.Count == 0) _dp.OutermostPromptStarted();
            _kinds.Add(kind);
        });
    }

    /// <summary>Keywords as shown in the prompt text: "Specify ... or [3P/2P/Ttr (tan tan radius)]:" gives 3P, 2P, Ttr.</summary>
    public static string[]? KeywordsOf(string? message)
    {
        if (message == null) return null;
        int open = message.LastIndexOf('['), close = message.LastIndexOf(']');
        if (open < 0 || close < open) return null;
        var kws = message[(open + 1)..close].Split('/')
            .Select(k => k.Split(' ', '(')[0].Trim()).Where(k => k.Length > 0).ToArray();
        return kws.Length > 0 ? kws : null;
    }

    void PreSel(PromptSelectionOptions? o)
    {
        if (_w == null) return;
        Log.Safe("Prompting selection", () =>
        {
            _selPrompts.Add((string.IsNullOrWhiteSpace(o?.MessageForAdding) ? null : o!.MessageForAdding, _inputTick, _w?.ElapsedMs ?? 0));
            _promptMsg["selection"] = o?.MessageForAdding;
            _lastPromptMsg = o?.MessageForAdding;
            _promptKeywords["selection"] = KeywordsOf(o?.MessageForAdding);
            _kinds.Add("selection");
        });
    }

    /// <summary>Closes one open prompt; true if another prompt is still open around it (the result is nested).</summary>
    bool ClosePrompt()
    {
        if (_kinds.Count > 0) _kinds.RemoveAt(_kinds.Count - 1);
        return _kinds.Count > 0;
    }

    void Post(string kind, PromptResult? r, Func<PromptResult, object?> value, Editor ed)
    {
        if (_w == null || r == null) return;
        if (!_inOwnCmd && r.Status == PromptStatus.OK && kind is "point" or "corner" && value(r) is double[] pt
            && !(kind == "point" && _kinds.Count >= 2 && _kinds[^2] == "corner"))   // GetCorner's inner point: the corner result that follows is the answer
        {
            // A point is typed (its line is already in the keys), or a click in the drawing window (a left button went down or up there since the last
            // click, and the newest input was the mouse), or neither, which spoils the selection's text (see TypedSelection.Point).
            var ppr = r as PromptPointResult;
            bool click = ppr != null && _lastInputMouse && _viewMouse != _viewMouseAtPoint;
            if (click) _viewMouseAtPoint = _viewMouse;
            // a click inside a selection prompt (an object pick, a corner of a window): no prompt event of its own, the selection event that follows is its answer (setting drawingClickArrows)
            if (click && _kinds.Contains("selection") && _pkOk && _pkTick == _inputTick && _shots.Enabled) _selPicks.Add((_pkX, _pkY, pt, _viewKey, _view, _pkWnd));
            if (_dp.NotePoint(kind, _kinds, pt, Core.InputEvidence.IsFresh(_inputTick, _claimedTick, _dpTick, _w?.ElapsedMs ?? 0, _lastInputMs), click)) _dpTick = _inputTick;   // GetDistance / GetAngle ran this point prompt inside its own
            _sel.Point(pt, ppr == null ? null : TypedSelection.PointLine(ppr.Value.X, ppr.Value.Y, ppr.Value.Z), click);
        }
        if (ClosePrompt()) { _dp.NestedEnded(kind); return; } // nested inside another open prompt
        var picks = _dp.Result(kind, r.Status == PromptStatus.OK);   // an OK distance / angle: the points that gave it, an empty list when none (a number was typed)
        if (_inOwnCmd) return; // e.g. RETRACEMARK's note: not part of the user's path
        Log.Safe("Prompted " + kind, () =>
        {
            object? v = null;
            if (r.Status == PromptStatus.OK) v = value(r);
            _promptMsg.TryGetValue(kind, out var msg);
            // The typed text belongs to the selection result that follows it. A point or corner that this prompt's text does not show to be
            // part of a selection ("Specify base point:") ends it, like every other kind of answer.
            // A top-level corner is selection input only at the "opposite corner" prompt of a selection; RECTANG's and a custom GetCorner's end the text.
            bool selectionInput = kind == "corner" ? (msg ?? "").Contains("opposite corner", StringComparison.OrdinalIgnoreCase)
                : kind == "point" && SelectionReplay.IsSelectionInput(new Answer(kind, "", null, null, msg));
            if (!selectionInput) _sel.OtherAnswer();
            _promptKeywords.TryGetValue(kind, out var kws);
            // a result of the same kind and message right after the one before is a candidate drag sample (see _endTick)
            bool ok = r.Status == PromptStatus.OK;
            var nowMs = _w?.ElapsedMs ?? 0;
            bool candidate = ok && _haveSample && _lastSampleKind == kind && _lastSampleMsg == msg && _lastSampleDoc == _cmdDoc;
            long prevMs = _lastSampleMs, activityAtPrev = _activityAtSample;
            _haveSample = ok; _lastSampleKind = kind; _lastSampleMsg = msg; _lastSampleDoc = _cmdDoc; _lastSampleMs = nowMs; _activityAtSample = _activity;
            var claimed = ClaimInput(candidate);
            bool burst = Core.DragRuns.IsDragSample(candidate, claimed, nowMs - prevMs, _activity != activityAtPrev, _ctxLispDepth > 0);
            var pn = Emit("prompt", _cmdDoc,
                ("kind", kind), ("seq", _promptSeq.TryGetValue(kind, out var q) ? q : null), ("input", claimed), ("by", _claimedBy), ("drag", candidate ? burst : null), ("message", msg?.Trim()), ("keywords", kws is { Length: > 0 } ? kws : null),
                ("status", r.Status.ToString()), ("value", v), ("picks", picks),
                ("keyword", r.Status == PromptStatus.Keyword ? r.StringResult : null));
            _afterSelectionActivity = SelectionNoise.IsSelectionActivity(kind, r.Status.ToString(), msg, false);
            if (kind == "entity" && ok && pn > 0 && r is PromptEntityResult er && !er.ObjectId.IsNull) _pendingEnts.Add((pn, new[] { er.ObjectId }));   // its extents are read from the timer
            NotePickView(pn, v);
            NoteDrawingPick(pn, kind, claimed, ok, v);
        });
    }

    /// <summary>A mouse click in the drawing answered this prompt: the pictures that show the drawing after it get an arrow on the picked spot (setting drawingClickArrows). Data only: the screen point of the mouse, the picked world point
    /// when the prompt has one, and the view the recorder knows; the picture decides when it is taken (`ShotService.PickSpotsFor`).</summary>
    void NoteDrawingPick(int n, string kind, bool claimed, bool ok, object? value)
    {
        if (n <= 0 || !ok || !_shots.Enabled) return;
        if (!Core.DrawingPicks.IsPick(kind, claimed, _claimedBy, _pkOk, _pkTick == _inputTick)) return;
        double[]? world = value as double[];
        if (value is Dictionary<string, object?> d && d.TryGetValue("pick", out var pk) && pk is double[] pd) world = pd;
        if (world is { Length: < 3 }) world = null;
        _shots.NotePick(new Core.DrawingPick(n, _pkX, _pkY, world, _viewKey, _view, _pkWnd));
    }

    readonly List<(int X, int Y, double[] World, string? Key, ViewSpec? View, IntPtr Window)> _selPicks = new();   // the mouse clicks made inside the selection prompt that is open (data only)
    ObjectId[]? _selIds;   // the ids of the selection result being written (data only)
    bool _claimedByLastEvent;   // the selection event just written claimed the newest input

    void PostSel(PromptSelectionResult? r, Editor ed)
    {
        if (_w == null || r == null) return;
        // A program read the selection (Editor.SelectImplied, (ssget "I"), AutoCAD itself at a document event ...): AutoCAD raises the same events as for a prompt, with no message and nothing in the result. An empty result
        // is a person's only when the Enter key claimed it or the prompt event before it was part of a selection (the rule of Core/SelectionNoise, which also reads old recordings); else nobody was asked and nobody
        // answered: no event, no claim of the last click or key (the prompt that follows owns it), the typed text stays.
        bool empty = r.Status is PromptStatus.None or PromptStatus.Error && (r.Value == null || r.Value.Count == 0);
        (string? Msg, long Tick, long Ms) prompt = _selPrompts.Count > 0 ? _selPrompts[^1] : (null, _inputTick - 1, long.MinValue);   // no "prompting" event seen: input is assumed, as before
        if (_selPrompts.Count > 0) _selPrompts.RemoveAt(_selPrompts.Count - 1);
        var facts = new SelectionNoise.Facts(empty, prompt.Msg != null, _inputTick != prompt.Tick, prompt.Ms == long.MinValue ? 0 : (_w?.ElapsedMs ?? 0) - prompt.Ms, _afterSelectionActivity);
        if (!SelectionNoise.IsPersons(facts))
        {
            ClosePrompt();
            _selQueries++;
            if (_selQueries <= 3 || _selQueries % 100 == 0) Log.Info($"selection result nobody asked for ({r.Status}) not recorded; {_selQueries} so far");
            return;
        }
        var (typed, clicks) = _sel.Take();   // starts the text over
        if (ClosePrompt()) return; // nested inside another open prompt
        Log.Safe("Prompted selection", () =>
        {
            var msg = prompt.Msg;   // this prompt's own message (the dictionary keeps the last one raised)
            _promptKeywords.TryGetValue("selection", out var kws);
            object? value = null;
            if (r.Status == PromptStatus.OK && r.Value != null)
            {
                var ids = r.Value.GetObjectIds();
                _selIds = ids;
                var handles = ids.Select(HandleOf).ToArray();
                string? method = null;
                try { method = r.Value.Count > 0 ? r.Value[0].SelectionMethod.ToString() : null; } catch { }
                value = new Dictionary<string, object?>
                {
                    ["count"] = ids.Length,
                    ["handles"] = handles.Take(200).ToArray(),
                    ["dxf"] = ids.Take(200).Select(DxfOf).ToArray(),
                    ["method"] = method,
                };
                // `typed`: only when the typed text alone makes the whole selection. `clicks`: the same text with the mouse clicks as point lines, when a click took part
                // and the text makes the whole selection (no Shift / Ctrl click, no half-typed line); the replay uses it only where handles cannot express the selection.
                if (typed != null) ((Dictionary<string, object?>)value)["typed"] = typed;
                if (clicks != null)
                {
                    ((Dictionary<string, object?>)value)["clicks"] = clicks;
                    if (_view != null) ((Dictionary<string, object?>)value)["view"] = _view.ToJson();   // the view the clicks were made in: the replay shows it before it types them
                }
            }
            var sn = Emit("prompt", _cmdDoc,
                ("kind", "selection"), ("input", (_claimedByLastEvent = ClaimInput())), ("by", _claimedBy), ("message", msg?.Trim()), ("keywords", kws is { Length: > 0 } ? kws : null),
                ("status", r.Status.ToString()), ("value", value));
            _afterSelectionActivity = SelectionNoise.IsSelectionActivity("selection", r.Status.ToString(), msg, empty);
            if (r.Status == PromptStatus.OK && sn > 0 && _selIds is { Length: > 0 } selected) _pendingEnts.Add((sn, selected));   // their extents are read from the timer
            _selIds = null;
            NotePickView(sn, value);
            if (_selPicks.Count > 0)
            {
                if (r.Status == PromptStatus.OK && sn > 0 && _shots.Enabled) foreach (var c in _selPicks) _shots.NotePick(new Core.DrawingPick(sn, c.X, c.Y, c.World, c.Key, c.View, c.Window));   // one arrow per click, in the order picked
            }
            else NoteDrawingPick(sn, "selection", _claimedByLastEvent, r.Status == PromptStatus.OK && r.Value != null, null);
            _selPicks.Clear();
        });
    }

    static double[] Pt(Point3d p) => new[] { p.X, p.Y, p.Z };

    /// <summary>PromptPointResult.Value is in the current UCS; the session stores WCS.</summary>
    double[] Wcs(Point3d p) => Pt(p.TransformBy(_ucs));

    static string HandleOf(ObjectId id) { try { return id.Handle.Value.ToString("X", CultureInfo.InvariantCulture); } catch { return "?"; } }
    static string DxfOf(ObjectId id) { try { return id.ObjectClass.DxfName; } catch { return "?"; } }

    /// <summary>An entity answer: the object, the pick point (as AutoCAD reports it) and the view it was picked in.</summary>
    object Entity(ObjectId id, Point3d picked)
    {
        var d = new Dictionary<string, object?>
        {
            ["handle"] = id.IsNull ? null : HandleOf(id),
            ["dxf"] = id.IsNull ? null : DxfOf(id),
            ["pick"] = Pt(picked),
        };
        if (_view != null) d["view"] = _view.ToJson();
        return d;
    }

    // ---- marks -------------------------------------------------------------------------------

    /// <summary>The behavior snapshot of the drawing (command / timer context only). Null when it could not be read at all. The opt-in behaviors
    /// are in it only when the settings ask for them (<see cref="RetraceSettings.BehaviorsToRecord"/>).</summary>
    public BehaviorSnapshot? Capture(Document doc, RetraceSettings settings) =>
        BehaviorCapture.Read(doc, settings, settings.BehaviorsToRecord());

    /// <summary>Snapshot files are a convenience for the Checkpoints window: a failure is logged and never stops the recording.</summary>
    static void WriteSnapshot(BehaviorSnapshot snap, string path)
    {
        if (!snap.Write(path, out var err)) Log.Info($"snapshot not written ({path}): {err}");
    }

    /// <summary>Writes a checkpoint. Its automatic name (see <see cref="Checkpoints.AutoName"/>) is stored as `autoName`, and as the `note`
    /// unless <paramref name="note"/> gives one. Returns the name used, or null when the event could not be written (nothing counted).</summary>
    /// <param name="at">what the checkpoint shortcut found at the cursor (<see cref="CursorContext"/>): names the checkpoint before the last action does</param>
    /// <param name="doc">the document the checkpoint is for; its behaviors are captured now (command / timer context) and compared with ITS previous
    /// snapshot (a drawing the recording has not seen before has none: its first checkpoint then has empty `checks`). Null = no checks.</param>
    public string? Mark(string? note, DrawingDigest? state, Checkpoints.CheckpointContext? at = null, Document? doc = null)
    {
        var settings = RetraceSettings.Load();
        var snapshot = doc == null ? null : Capture(doc, settings);
        // values set in a palette just before the checkpoint (the shortcut pressed while still in it) come first
        if (_w is { } w) Log.Safe("mark palette", () => { EmitPalette(_pal.Flush(w.ElapsedMs, drop: false)); NativeTick(true); });
        MarkPending = false;   // any checkpoint (the ribbon button too) answers a pending shortcut press
        var auto = Checkpoints.AutoName(_marks + 1, at ?? _lastCtx);
        var name = Checkpoints.Clean(note);
        if (name.Length == 0) name = auto;
        BehaviorChecks? checks = null;
        if (snapshot != null)
        {
            _snaps.TryGetValue(doc!, out var previous);
            checks = settings.AutoDetectBehavior ? BehaviorChecks.AutoPick(previous, snapshot, m => Log.Info(m)) : BehaviorChecks.ManualPick(settings.EffectiveCheckBehaviors(), snapshot);
        }
        var n = Emit("mark", CurDoc(), ("note", name), ("autoName", auto), ("state", state), ("checks", checks), ("near", at?.Description));
        if (n == 0) return null;
        _marks++;
        if (snapshot != null && _w is { } sw)
        {
            _snaps[doc!] = snapshot;
            _needSnap.Remove(doc!);
            WriteSnapshot(snapshot, BehaviorSnapshot.MarkPath(Path.GetDirectoryName(sw.Path)!, n));
        }
        return name;
    }
}
