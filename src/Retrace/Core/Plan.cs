using System.Globalization;
using Retrace.Engine.Recordings;
using System.Text;
using System.Text.Json;

namespace Retrace.Core;

/// <param name="Input">recorder's flag: true = a click/key press led to it, false = mouse-move noise, null = not recorded</param>
/// <param name="T">time of the result (ms since the session started)</param>
public sealed record Answer(string Kind, string Status, JsonElement? Value, string? Keyword, string? Message, bool? Input = null, long? Seq = null, long T = 0, string? By = null, IReadOnlyList<Retrace.Engine.Emit.PickedPoint>? Picks = null);

public sealed class Step
{
    public string Kind = "";            // ribbon | command | lisp | dialog | palette | statusbar | mark | tab | open
    public string Title = "";           // human readable one-liner
    public string? ItemId, Macro, Tab, Panel, Path;
    /// <summary>ribbon: the title of the ribbon tab that was showing at the click (`activeTab`). <see cref="Tab"/> is the tab the button belongs to, which can be another one (a panel shown on several tabs). Null = not recorded, or Retrace's own tab.</summary>
    public string? ActiveTab;
    public string? Command;             // command started by this step (global name)
    public string? Lisp;
    public string? Drawing;             // open: the full path of the drawing to open; palette (native): the drawing its double-click opened
    /// <summary>statusbar: the item that was clicked (the `statusbar_click` event). The command it starts is <see cref="Command"/> (origin "statusbar"); a dialog it opens is the dialog step after it (<see cref="HadDialog"/>).</summary>
    public StatusBarClick? StatusBar;
    /// <summary>dialog: the command its OK started (`cmd_start` origin `dialog`); the replay does not type it, the dialog's own OK starts it.</summary>
    public string? StartsCommand;
    /// <summary>A click on an add-in's status bar item made while this command or LISP ran (inline, like a palette click: it keeps the step it is in). Retrace cannot replay it in place: <see cref="Plan.Problem"/> makes the step a person's. Wording per click.</summary>
    public List<string> InlineStatusClicks = new();
    /// <summary>Transparent commands (`'ZOOM`) a person typed at the prompt of this step's LISP; they and their answers are left out of the step's answers, so the replay does not feed them to the LISP (a view change does not change the drawing).</summary>
    public List<string> TransparentCommands = new();
    /// <summary>Transparent commands typed at the prompt of this step's LISP that do more than change the view (`'-LAYER`, `'SETVAR`, `'OSNAP`, `'COLOR`, `'CAL`): what the LISP draws or is given depends on them, and the replay cannot give them
    /// where they were typed. Their answers are not the LISP's either. <see cref="Plan.Problem"/> makes the step a person's.</summary>
    public List<string> TransparentOther = new();
    /// <summary>LISP step (ribbon click or typed): ribbon clicks that are not view-only (`Tab > Panel > Text`) the person made while the LISP waited, with an answer of the LISP after them. The plan puts those clicks after the whole LISP, so the replay does them after its answers: only a note
    /// (<see cref="LispRuns.ClickedBetweenNote"/>), the order is not changed.</summary>
    public List<string> ClickedBetween = new();
    public NativeAction? Native;        // palette: what was done in a native palette (tree item, toolbar button, drop-down); null = .NET palette
    public string? DialogTitle;         // dialog: its title; palette: the palette (its tab in the palette set; Panel = the set)
    public string? Button;              // palette: the button clicked, null when only values changed
    public int ButtonIndex = 1;         // palette: which of the palette's buttons with that text (1 = the first)
    public string? ButtonFrom;          // palette: where the button's name came from when it is not its own text (`buttonFrom`: tooltip, accessible, automation, name); null = the legacy name
    public int ButtonNoTextCount;       // palette: how many buttons without text of their own the palette had (`noTextCount`), 0 = not recorded
    public int ButtonLegacyIndex;       // palette: which of the buttons without text of their own it is (`legacyIndex`), 0 = not recorded
    /// <summary>palette: "click" or "dblclick" (a double-click on an item of a tree: <see cref="ClickTree"/> key, <see cref="ClickPath"/> item path, <see cref="ClickTreeLabel"/>; <see cref="Button"/> is the item's text).</summary>
    public string ClickKind = DialogClickKinds.Click;
    public string ClickTree = "";
    public string ClickPath = "";
    public string ClickTreeLabel = "";
    /// <summary>palette: what a click of kind listview / point holds beyond the tree fields (<see cref="PaletteHit"/>); null for the other kinds and older recordings.</summary>
    public PaletteHit? Hit;
    /// <summary>palette: the type name of the modeless form or window a pane step was recorded in (`paneType`, optional: older recordings and palette sets have none); the replay prefers the window of that type.</summary>
    public string? PaneType;
    /// <summary>palette: the context menu choice that ends the step (a `context_menu` event); <see cref="Button"/> then holds the menu path, so a command it starts is linked to the step.</summary>
    public MenuChoice? Menu;
    public string? Note;
    public DrawingDigest? State;        // mark: the drawing state recorded at the checkpoint (null in older sessions)
    /// <summary>mark: what the checkpoint verifies beyond <see cref="State"/> (schema 3); null = none (older sessions, or checks not recorded). Replay: <see cref="BehaviorChecks.Compare"/>.</summary>
    public BehaviorChecks? Checks;
    /// <summary>mark: the `n` of the mark event; names the snapshot file <see cref="BehaviorSnapshot.MarkPath"/>. 0 = unknown.</summary>
    public int EventN;
    public long T;
    /// <summary>dialog: when it closed (the time of its `dialog_values`), -1 = not known. A nested dialog of the same click opens within a window after it.</summary>
    public long ClosedT = -1;
    public bool HadDialog;
    /// <summary>dialog: the recording's `modal_enter` carries `main`, so the recorder told a modal state with no dialog window (`modal_nowindow`) from a dialog; false in older recordings, where a short modal state may have been a dialog.</summary>
    public bool WindowMarked;
    /// <summary>ribbon: the click starts a LISP that runs a SCRIPT file, and the commands the script runs are part of this step (<see cref="Plan.ScriptChain"/>): not typed, not steps of their own.
    /// The replay clicks the button; <see cref="Answers"/> then hold only the answers a person gave after the first dialog opened.</summary>
    public bool ChainClick;
    /// <summary>ribbon: a LISP run the click started (its `lisp_start` came within <see cref="LispClickMs"/> of the click, with nothing but noise between) is part of this step: <see cref="Lisp"/> holds its first line, the prompts answered inside it are
    /// <see cref="Answers"/> of the click. No separate `lisp` step. Without answers the replay clicks the button and types nothing (<see cref="ChainClick"/> is set too); with answers it types the macro (else the form) and the answers.</summary>
    public bool LispClick;
    /// <summary>ChainClick: when the chain's first event happened.</summary>
    public long ChainFromT = long.MaxValue;
    /// <summary>ChainClick: the command the script started last before the first dialog opened (the one that shows it and asks for the rest); null = none. Only the Tdoc names its prompts step after it.</summary>
    public string? ChainCommand;
    /// <summary>ChainClick: the answers a person gave inside the script (from the time of its first event); the step's own answers (SCRIPT's file name) are before it.</summary>
    public IEnumerable<Answer> ChainAnswers => Answers.Where(a => a.T >= ChainFromT);
    /// <summary>command: the recorder's `script` flag of its `cmd_start` (CMDACTIVE bit 4: a script was active), null = the recording has none.</summary>
    public bool? Script;
    /// <summary>command: the `origin` of its `cmd_start`; EndT: when it ended (its `cmd_end`), -1 = not known. <see cref="Plan.ContinuesChain"/> needs both.</summary>
    public string? Origin;
    public long EndT = -1;
    /// <summary>A copy of this step that has only <paramref name="answers"/> (the other fields are shared with it). Used to type the answers given at one point of a step.</summary>
    public Step WithAnswers(IEnumerable<Answer> answers)
    {
        var copy = (Step)MemberwiseClone();
        copy.Answers = answers.ToList();
        return copy;
    }
    /// <summary>dialog: the window class of the dialog as recorded (`modal_title` / `modal_enter` `windowClass`); null = not recorded.</summary>
    public string? DialogClass;
    /// <summary>dialog / palette: the fields the person changed while it was open; null = the session has no `dialog_values` event for it.</summary>
    public List<FieldChange>? Values;
    /// <summary>dialog: the fields that did not change, with their value when it was closed (`state` of its `dialog_values`); empty when none or the recording is from before.</summary>
    public List<FieldChange> FieldState = new();
    /// <summary>dialog: the recorder saw a box of the dialog made or destroyed while it was open (`rebuilt` of a `dialog_values` or `dialog_click` of the dialog): places decide for the fields keyed by count (<see cref="FillMatcher.Match"/>).</summary>
    public bool Rebuilt;
    /// <summary>dialog: how many fields the recorder could read.</summary>
    public int ValuesRead;
    /// <summary>dialog: "ok" / "cancel" as the recording closed it, "click" when its last click closed it (a Close button, the Yes of a message box); null = not recorded.</summary>
    public string? ClosedWith;
    /// <summary>dialog: "win32" or "uia" as the recorder read it; null = not recorded.</summary>
    public string? ValuesSource;
    /// <summary>dialog: the tab showing when it was closed (`closeTab` of its `dialog_values`, <see cref="TabPath"/>); null = it has no tabs, or the recording is from before tabs were read. The replay shows it before the closing press.</summary>
    public string? CloseTab;
    /// <summary>dialog: the tab controls, trees, grids and lists of a WPF dialog the recorder saw and does not follow (`unsupported` of its `dialog_values`); empty when none or the recording is from before.</summary>
    public List<WpfPresses.Unsupported> Unsupported = new();
    /// <summary>dialog: the texts it showed when it closed (`statics` of its `dialog_values`), one per line; null = none recorded.</summary>
    public string? Texts;
    /// <summary>dialog: the push buttons (not OK / Cancel) the person clicked while it was open, in order. <see cref="Values"/> then holds only the
    /// changes made after the last click. Empty for a dialog the recorder saw no click in, and for every recording from before `dialog_click`.</summary>
    public List<DialogClick> Clicks = new();
    public List<Answer> Answers = new();
    /// <summary>AutoCAD's own insert command: the blocks it placed. A test run (RETRACERUN, a suite) inserts them itself and shows none of the command's dialogs; null = not such a step, or the recording does not say enough
    /// (<see cref="FileSteps"/>).</summary>
    public List<InsertedBlock>? Inserts;
    /// <summary>AutoCAD's own save command that asked for a name: a test run saves under this name in a folder of its own, without the dialog.</summary>
    public SaveFile? Save;
    /// <summary>dialog: the folder a file dialog showed when it was closed (`folder` of its `dialog_values`); null = no file dialog, or an older recording.</summary>
    public string? Folder;
    /// <summary>The step only led to an insert or a save a test run does itself (a file dialog, the Blocks palette): why it is not done; null = an ordinary step.</summary>
    public string? CoveredBy;
    /// <summary>The block was chosen in AutoCAD's Blocks palette, which no replay can click: a training document run inserts it itself too.</summary>
    public bool FromBlocksPalette;
    /// <summary>The objects the step made, by kind, in the order they were made (their handles in the recording); null = the recording does not say. A later step that selects one of them means "the 2nd one this step made":
    /// its handle is another one in a replay (<see cref="MadeObjects"/>).</summary>
    public List<MadeGroup>? Made;
}

/// <summary>The kinds of `dialog_click`.</summary>
public static class DialogClickKinds
{
    public const string Click = "click", DoubleClick = "dblclick", Toolbar = "toolbar";
    /// <summary>The kind a `kind` property names: "dblclick" and "toolbar" (a button of a toolbar, by command id) are the other ones; a missing or unknown kind is a button click (every recording from before double-clicks).</summary>
    public static string Of(string? kind) => kind == DoubleClick ? DoubleClick : kind == Toolbar ? Toolbar : Click;

    /// <summary>The words for a click in a pause message or a Tdoc sentence: "press Add", "double-click Parts › Fasteners in Tree".</summary>
    public static string Phrase(string kind, string button, string path, string treeLabel) =>
        kind == DoubleClick ? DoubleClickWords(path, treeLabel, p => p, t => t, capital: false) : "press " + button;

    static string DoubleClickRest(string path, string treeLabel, Func<string, string> pathText, Func<string, string> tree) =>
        " " + pathText(path) + (treeLabel.Length > 0 ? " in " + tree(treeLabel) : "");

    /// <summary>"Double-click `A › B` in **Items**" with the caller's markup (steps.md, Tdoc: plain).</summary>
    public static string DoubleClickWords(string path, string treeLabel, Func<string, string> pathText, Func<string, string> tree, bool capital = true) =>
        (capital ? "Double-click" : "double-click") + DoubleClickRest(path, treeLabel, pathText, tree);
}

/// <summary>A push button clicked in a dialog (a `dialog_click` event): the values changed since the dialog opened or since the click before,
/// and the dialogs the click opened (a nested dialog is attached to the click that opened it; it is not a step of its own).</summary>
public sealed class DialogClick
{
    public string Button = "";
    /// <summary>"click" (a push button) or "dblclick" (a double-click on a tree item: <see cref="Tree"/> and <see cref="Path"/> say which; <see cref="Button"/> is the item's own text).</summary>
    public string Kind = DialogClickKinds.Click;
    /// <summary>The button acts as the mouse goes down: the recorder wrote the click before the button came up (its sub form opened first). The replay then presses it with the mouse (`onDown` of the event).</summary>
    public bool OnDown;
    /// <summary>dblclick: the key of the tree field (its `tree`), and the item's path (`path`, <see cref="TreePath"/>).</summary>
    public string Tree = "", Path = "";
    /// <summary>dblclick: the label of the tree (`treeLabel`), for the wording.</summary>
    public string TreeLabel = "";
    /// <summary>The control id the recorder saw (WinForms ids change between runs); information only.</summary>
    public int Id;
    /// <summary>Which of the dialog's enabled buttons with that text it is (1 = the first).</summary>
    public int Index = 1;
    public long T;
    /// <summary>The tab the click was made on (`tab` of its `dialog_click`, <see cref="TabPath"/>): the page its button sits on, or the one showing for a button outside the tabs; "" = none or not recorded.
    /// The replay shows it before the button is pressed.</summary>
    public string Tab = "";
    public List<FieldChange> Values = new();
    public int Read;
    /// <summary>The fields that did not change, with their value when the button was pressed (`state` of the event, see <see cref="DialogState"/>); empty for a recording from before it.</summary>
    public List<FieldChange> FieldState = new();
    /// <summary>A context menu choice instead of a button (a `context_menu` event; <see cref="Button"/> is then the menu path): the replay right-clicks the target and picks the item.</summary>
    public MenuChoice? Menu;
    /// <summary>Nested dialogs this click opened, in the order they opened; each is a <see cref="Step"/> of kind "dialog" with its own values and clicks.</summary>
    public List<Step> Nested = new();
}

/// <summary>Reads a session file and groups its events into replayable steps. No AutoCAD dependency, so it is easy to test.</summary>
public static class Plan
{
    /// <summary>The Retrace ribbon tab: switching to it (to stop or mark) is not part of a test.</summary>
    public static bool IsOwnTab(string? tabId) => OwnCommands.IsOwnTab(tabId);

    /// <summary>A button of the Retrace tab (its ids are the plugin command names).</summary>
    public static bool IsOwnRibbon(string? id, string? tabId) => IsOwnTab(tabId) || OwnCommands.IsOwnCommand(id);

    static readonly System.Text.RegularExpressions.Regex TypeName = Rx.Create(@"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>A recorded macro, or null when there is none. Older recorders wrote the CommandParameter's ToString for buttons that run
    /// code (the Samples tab), i.e. a .NET type name like "Autodesk.Windows.RibbonButton": that is not a macro.</summary>
    public static string? CleanMacro(string? macro) => string.IsNullOrWhiteSpace(macro) || TypeName.IsMatch(macro.Trim()) ? null : macro;

    public static List<JsonElement> ReadEvents(string path)
    {
        var list = new List<JsonElement>();
        foreach (var line in File.ReadLines(path))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try { list.Add(JsonDocument.Parse(line).RootElement.Clone()); } catch (JsonException) { /* torn last line after a crash */ }
        }
        return list;
    }

    /// <summary>The additive `rebuilt` flag of a dialog event (a box of the dialog was made or destroyed while it was open).</summary>
    public static bool RebuiltOf(JsonElement e) => e.TryGetProperty("rebuilt", out var v) && v.ValueKind == JsonValueKind.True;

    public static string? Str(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    public static bool? Bool(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    /// <summary>Where a step has results flagged as real input, the unflagged ones are mouse-move noise (see Recorder).
    /// Steps without flags (scripted input, older recordings) are left alone.</summary>
    /// <summary>Older recordings also logged prompts nested inside another one (GetCorner runs a point prompt inside the corner
    /// prompt). A nested prompt started later than its outer one but ended first, so its seq is higher than the next answer's.</summary>
    public static void DropNested(IEnumerable<List<Answer>> answerLists)
    {
        foreach (var l in answerLists)
            for (int i = l.Count - 2; i >= 0; i--)
                if (l[i].Seq is { } a && l[i + 1].Seq is { } b && a > b) l.RemoveAt(i);
    }

    public static void DropInputNoise(IEnumerable<List<Answer>> answerLists)
    {
        foreach (var l in answerLists)
            if (l.Any(a => a.Input == true)) l.RemoveAll(a => a.Input == false);
    }

    /// <summary>The drawing state recorded right after the header (the first `state` event), or null (older sessions).</summary>
    public static DrawingDigest? InitialState(IEnumerable<JsonElement> events)
    {
        foreach (var e in events)
            if (Str(e, "type") == "state" && e.TryGetProperty("state", out var st)) return DrawingDigest.FromJson(st);
        return null;
    }

    /// <summary>The event number `n` as a positive int; 0 when missing, not an integer or out of range. Never throws.</summary>
    static int EventNumber(JsonElement e) => e.TryGetProperty("n", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) && i > 0 ? i : 0;

    public static long Num(JsonElement e, string key) => e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : 0;


    /// <summary>Longest time (ms) between the end of one command of a script chain and the start of the next one the script runs. A person types a command seconds later.</summary>
    public const long ScriptGapMs = 250;

    /// <summary>A command or LISP that starts at <paramref name="startT"/> belongs to a script chain whose previous command (or LISP) ended at <paramref name="prevEndT"/>. With the recorder's
    /// <paramref name="script"/> flag (CMDACTIVE bit 4 when it started: "a script is active") the answer is exact. Without it (a recording made before the flag) it is a guess: the script types it (origin
    /// `typed/other`) at most <see cref="ScriptGapMs"/> after the previous one. The one rule of <see cref="ScriptChain"/>, the replay's safety net (<see cref="ReplayRules.LaterScriptCommands"/>), <see cref="StepTally"/> and the engine's planner.</summary>
    public static bool ContinuesChain(string? origin, bool? script, long startT, long prevEndT) => script.HasValue ? script.Value : origin == "typed/other" && startT - prevEndT <= ScriptGapMs;

    static readonly HashSet<string> ChainCore = new() { "prompt", "cmd_start", "cmd_end", "cmd_cancel", "cmd_fail", "lisp_start", "lisp_end", "lisp_cancel", "cmd_unknown" };

    /// <summary>Events that never break a script chain: the recorder's bookkeeping (pictures, view marks, the drawing digest, a checkpoint, a drawing switch) and everything it writes
    /// about a modal dialog, which belongs to the dialog by `for` (`modal_*`, `dialog_click`, `dialog_values`, and a `context_menu` with `for`: a right-click menu inside a dialog).
    /// Everything else is something a person did outside a dialog and ends the chain: `ribbon`, `tab`, `palette_values`, `palette_click`, a `context_menu` of a palette (`palette`, no `for`),
    /// `native_click`, `native_select`, `native_value`, `doc_created`, `doc_closing`, `session_end`.</summary>
    static bool IsNeutral(JsonElement e)
    {
        var ty = Str(e, "type");
        if (ty is "shot" or "view_stale" or "state" or "end_counts" or "mark" or "doc_active" or "modal_enter" or "modal_title" or "modal_leave" or "modal_alias" or "modal_nowindow" or "modal_flash" or "dialog_values" or "dialog_click" or "dialog_pick" or DragRuns.DroppedType) return true;
        return ty == "context_menu" && e.TryGetProperty("for", out var f) && f.ValueKind == JsonValueKind.Number;
    }

    static bool InChain(JsonElement e) => ChainCore.Contains(Str(e, "type") ?? "") || IsNeutral(e);

    /// <summary>The modal_enter at <paramref name="k"/> is AutoCAD's security prompt: its own title or one of its `modal_title` events (up to the next modal_enter / modal_leave) says so, as <see cref="Build"/> decides it.</summary>
    static bool IsSecurityModal(IReadOnlyList<JsonElement> list, int k)
    {
        if (SecurityPrompt.IsRecorded(Str(list[k], "title"), Str(list[k], "windowClass"))) return true;
        for (int j = k + 1; j < list.Count; j++)
        {
            var ty = Str(list[j], "type");
            if (ty is "modal_enter" or "modal_leave") break;
            if (ty == "modal_title" && SecurityPrompt.IsRecorded(Str(list[j], "title"), Str(list[j], "windowClass"))) return true;
        }
        return false;
    }

    /// <summary>The recording has an `input` flag on at least one prompt (made by a recorder that writes it).</summary>
    public static bool HasInputFlags(IEnumerable<JsonElement> events) => events.Any(x => Str(x, "type") is "prompt" or DragRuns.DroppedType && x.TryGetProperty("input", out _));

    /// <summary>A `prompt` event that is a person's answer: `input: true`; in a recording without any `input` flag every prompt may be one. The one predicate of <see cref="ScriptChain"/>, <see cref="Build"/> and the engine's planner.</summary>
    public static bool IsPersonPrompt(JsonElement e, bool hasInputFlags) => Str(e, "type") == "prompt" && (hasInputFlags ? Bool(e, "input") == true : true);

    static readonly string[] CmdEnds = { "cmd_end", "cmd_cancel", "cmd_fail" };
    static readonly string[] LispEnds = { "lisp_end", "lisp_cancel" };

    /// <summary>Finds what a step that runs a SCRIPT file starts without a person, and returns event index -> the event index of the event that owns it. Two kinds of owner: a ribbon click whose LISP
    /// runs SCRIPT (the click owns the LISP events) and a ribbon click whose macro is itself <c>SCRIPT</c>. (A typed SCRIPT, a palette button and a typed LISP plan as before: TODO.md.) The owner event itself is not in the result; what follows it is: the LISP events up to the end of the SCRIPT command, and then every command or LISP form that the script runs
    /// (the chain), with their prompts. Which command belongs to the script is decided by <see cref="ContinuesChain"/> alone: the recorder's <c>script</c> flag (CMDACTIVE bit 4, "a script is active"),
    /// and for a recording without it the timing guess (<c>typed/other</c>, started at most <see cref="ScriptGapMs"/> after the previous end). A <c>prompt</c> flagged <c>input: true</c> (a recording without
    /// any <c>input</c> flag: any prompt) is a person's answer: it ends the chain after its command, and one before the first dialog opened leaves the whole step split (the replay could not give it).</summary>
    public static Dictionary<int, int> ScriptChain(IReadOnlyList<JsonElement> list, ISet<long>? startup = null)
    {
        var owned = new Dictionary<int, int>();
        bool hasInputFlags = HasInputFlags(list);
        bool hasScriptFlags = list.Any(x => x.TryGetProperty("script", out _));
        var flashedEnters = MainWindowModal.FlashedEnters(list);   // a dialog that flashed by itself is not "the first dialog" of a chain
        bool Person(JsonElement x) => IsPersonPrompt(x, hasInputFlags);
        bool IsScript(JsonElement x) => Str(x, "type") == "cmd_start" && string.Equals(Str(x, "command"), "SCRIPT", StringComparison.OrdinalIgnoreCase);
        bool IsStartup(JsonElement x) => Bool(x, "startup") == true || (startup?.Contains(Num(x, "n")) ?? false);
        // the index of the event that closes the command / LISP opened at k (depth counted), -1 when the recording ends inside it; foreign: a person's event inside
        int EndOf(int k, string open, string[] closers, out bool foreign)
        {
            foreign = false;
            int depth = 0;
            bool scriptCmd = open == "cmd_start" && Bool(list[k], "script") == true;   // a command the script runs (OPEN, NEW): the drawings it opens and closes are the script's, not a person's
            for (int q = k; q < list.Count; q++)
            {
                var t2 = Str(list[q], "type");
                if (t2 == open) depth++;
                else if (closers.Contains(t2)) { if (--depth == 0) return q; }
                else if (scriptCmd && t2 is "doc_created" or "doc_active" or "doc_closing") { }
                else if (!InChain(list[q])) { foreign = true; return -1; }
            }
            return -1;
        }

        for (int r = 0; r < list.Count; r++)
        {
            var ty0 = Str(list[r], "type");
            int first = -1;          // first owned event of the core (the LISP of a ribbon click or of a typed LISP), -1 = the core is not owned
            int coreEnd = -1;        // the last event of the core
            int coreStart = -1;      // a macro that is SCRIPT: its cmd_start (the click's own prompts before it are not SCRIPT's)
            if (ty0 == "ribbon" && !IsOwnRibbon(Str(list[r], "id"), Str(list[r], "tabId")))
            {
                long rt = Num(list[r], "t");
                int j = r + 1;
                while (j < list.Count && (Str(list[j], "type") is "prompt" or "shot" or "view_stale" or DragRuns.DroppedType)) j++;
                if (j >= list.Count || Num(list[j], "t") - rt > 1000) continue;
                if (Str(list[j], "type") == "lisp_start" && !IsStartup(list[j]))
                {
                    first = j;
                    int lispDepthHere = 0; bool script = false, bail = false;
                    for (int k = j; k < list.Count; k++)
                    {
                        var ty = Str(list[k], "type");
                        if (ty == "lisp_start") lispDepthHere++;
                        else if (ty is "lisp_end" or "lisp_cancel") { if (--lispDepthHere == 0) { coreEnd = k; break; } }
                        else if (IsScript(list[k])) script = true;
                        else if (!InChain(list[k])) { bail = true; break; }
                    }
                    if (bail || !script || coreEnd < 0) continue;
                }
                else if (IsScript(list[j]) && Str(list[j], "origin") == "ribbon")
                {
                    // a macro that is SCRIPT itself (^C^C_SCRIPT file): the click's command is the core; the ribbon step keeps it
                    coreStart = j; coreEnd = EndOf(j, "cmd_start", CmdEnds, out var fo);
                    if (fo || coreEnd < 0) continue;
                }
                else continue;
            }
            else continue;

            int last = coreEnd;                       // the newest event of the chain
            long lastEndT = Num(list[coreEnd], "t");
            int k2 = coreEnd + 1;
            var members = new List<int>();            // events the owner takes
            if (first >= 0) for (int k = first; k <= coreEnd; k++) members.Add(k);
            while (k2 < list.Count)
            {
                var el = list[k2];
                var ty = Str(el, "type");
                if (IsNeutral(el)) { k2++; continue; }
                if (ty == "prompt" && !Person(el)) { members.Add(k2); k2++; continue; }   // noise between two commands
                // the end of the SCRIPT command or of the LISP that ran it can be recorded after the LISP's own end
                if (((ty is "cmd_end" or "cmd_cancel" or "cmd_fail") && string.Equals(Str(el, "command"), "SCRIPT", StringComparison.OrdinalIgnoreCase)) || ty is "lisp_end" or "lisp_cancel")
                {
                    // an end is never a person's action: in a recording with the flag it is a member whenever it comes (a script that waits can end long after); without it the timing guess decides
                    if (!hasScriptFlags && !ContinuesChain("typed/other", null, Num(el, "t"), lastEndT)) break;
                    members.Add(k2); last = k2; lastEndT = Num(el, "t"); k2++; continue;
                }
                // AutoCAD reports some commands as unknown a moment before it runs them (UNITS): the pair is one command of the script
                if (ty == "cmd_unknown")
                {
                    int u = k2 + 1;
                    while (u < list.Count && IsNeutral(list[u])) u++;
                    if (u < list.Count && Str(list[u], "type") == "cmd_start" && CommandName.Same(Str(list[k2], "command"), Str(list[u], "command"))
                        && ContinuesChain("typed/other", Bool(list[u], "script") ?? Bool(el, "script"), Num(el, "t"), lastEndT))
                    {
                        members.Add(k2); lastEndT = Num(el, "t"); k2++;   // the cmd_start that follows is judged against the report's time
                        continue;
                    }
                    break;
                }
                string open; string[] closers;
                if (ty == "cmd_start") { open = "cmd_start"; closers = CmdEnds; }
                else if (ty == "lisp_start" && !IsStartup(el)) { open = "lisp_start"; closers = LispEnds; }
                else break;
                if (!ContinuesChain(Str(el, "origin") ?? "typed/other", Bool(el, "script"), Num(el, "t"), lastEndT)) break;
                int end = EndOf(k2, open, closers, out var foreign);
                if (foreign) break;   // something a person did inside this command: the chain ends before it and the command stays its own step
                if (end < 0) end = list.Count - 1;   // the recording ended inside the command
                bool personInput = false;
                for (int k = k2; k <= end; k++) { members.Add(k); if (Person(list[k])) personInput = true; }
                last = end; lastEndT = Num(list[end], "t"); k2 = end + 1;
                if (personInput) break;   // a person answered inside this command: whatever starts after it is theirs, however soon
            }
            // an answer a person gave before any dialog opened cannot be replayed from a click
            bool bad = false;
            int firstModal = -1;
            // (a modal state with no dialog window counts: it is the command's hidden interaction, and the click still owns the chain with the answers a person gave in it)
            for (int k = r; k <= last; k++) if (Str(list[k], "type") == "modal_enter" && !IsSecurityModal(list, k) && !flashedEnters.Contains(Num(list[k], "n"))) { firstModal = k; break; }
            foreach (var m in members)
                if (Person(list[m]) && (firstModal < 0 || m < firstModal)) bad = true;
            // the core's own prompts too: a macro that is SCRIPT asks for the file name (FILEDIA 0), and a person who typed it gave an answer before any dialog
            if (first < 0) for (int k = coreStart; k <= coreEnd; k++) if (Person(list[k])) bad = true;
            if (bad) continue;
            foreach (var m in members)
                if (ChainCore.Contains(Str(list[m], "type") ?? "") || Str(list[m], "type") is "doc_created" or "doc_active" or "doc_closing") owned[m] = r;
            r = last;
        }
        return owned;
    }

    /// <summary>The answer a `prompt` event records. <paramref name="input"/> is the event's `input` flag.</summary>
    static Answer AnswerOf(JsonElement e, ISet<long> staleViews, bool? input) =>
        new(Str(e, "kind") ?? "?", Str(e, "status") ?? "?", e.TryGetProperty("value", out var v) ? (staleViews.Contains(Num(e, "n")) ? ViewSpec.WithoutView(v) : v.Clone()) : null, Str(e, "keyword"), Str(e, "message"), input,
            e.TryGetProperty("seq", out var sq) && sq.ValueKind == JsonValueKind.Number ? sq.GetInt64() : null, Num(e, "t"), Str(e, "by"), Retrace.Engine.Emit.PickWording.Read(e));

    /// <summary>Adds the answer of a `prompt` event to <paramref name="step"/> unless it only re-asks the previous one: free input at a prompt that also takes keywords (CIRCLE's "radius or [Diameter]" given 10)
    /// comes back as a Keyword result; AutoCAD then re-asks the same message as a different kind, and the typed text already answers it.</summary>
    static void AddAnswer(Step step, JsonElement e, ISet<long> staleViews)
    {
        var prev = step.Answers.Count > 0 ? step.Answers[^1] : null;
        if (prev is { Status: "Keyword" } && prev.Message == Str(e, "message") && prev.Kind != Str(e, "kind")) return;
        step.Answers.Add(AnswerOf(e, staleViews, Bool(e, "input")));
    }

    public static List<Step> Build(IEnumerable<JsonElement> events)
    {
        var steps = new List<Step>();
        Step? cur = null;
        int depth = 0;
        bool inLisp = false;
        int lispDepth = 0;   // LISP runs open that no script chain owns: what they do until their lisp_end (commands, prompts, dialogs) belongs to the step that started the outermost one
        string? lastModalTitle = null;
        Step? modalStep = null;
        Step? palette = null;   // the last palette step: a click right after its values joins it
        var nativeDialogs = new HashSet<Step>();   // dialog steps opened right after a native palette action (NativeAction.ModalMs)
        // per dialog: the command that was running at its modal_enter and that command's HadDialog before it (restored if the dialog is dropped: a security prompt, a window that closed by itself). Kept per
        // dialog, not per latest modal_enter: a nested dialog's modal_enter must not overwrite what the dialog it was opened from will restore.
        var modalInfo = new Dictionary<Step, (Step? Owner, bool HadBefore)>();
        var modalByN = new Dictionary<long, Step>();   // event n of modal_enter / modal_title -> its dialog step
        var nativeByN = new Dictionary<long, Step>();  // event n of native_select -> its step (a native_value names the entry later)
        var list = DragRuns.Collapse(events as IReadOnlyList<JsonElement> ?? events.ToList());   // a drag (jig) is one answer, not one per sample
        // `view_stale` events: the recorder found that the view of a pick or click had changed since it was read; the answer of that event keeps no `view` (handles)
        var staleViews = new HashSet<long>();
        foreach (var x in list)
            if (Str(x, "type") == "view_stale" && x.TryGetProperty("for", out var sf) && sf.ValueKind == JsonValueKind.Number && sf.TryGetInt64(out var sn)) staleViews.Add(sn);
        var startup = DrawingOpen.StartupEvents(list);   // LISP AutoCAD ran by itself while a drawing opened: not steps
        bool hasInputFlags = HasInputFlags(list);
        var windowless = MainWindowModal.Windowless(list);
        var chainDepth = new Dictionary<Step, int>();   // per script-chain click: how many commands of its script are open before its first dialog
        var chains = ScriptChain(list as IReadOnlyList<JsonElement> ?? list.ToList(), startup);   // event index -> the event index of the ribbon click that owns it
        Step? lispStep = null;   // the LISP step still running (its end time)
        var lispEnds = LispRuns.EndsBefore(list, startup);   // events before which a LISP run whose lisp_end never came is over (see LispRuns)
        bool transparentOpen = false;   // a transparent command the person typed at a LISP's prompt is open: it and its answers are not the LISP's
        var pendingClicks = new List<string>();   // ribbon clicks (not view-only) made while a LISP run waited; they go to the LISP step when one of its answers follows
        var ribbonAt = new Dictionary<int, Step>();   // event index of a step's first event (a click, a command, a LISP) -> the step; the owner of a script chain is found here
        int idx = -1;
        foreach (var e in list)
        {
            idx++;
            var type = Str(e, "type");
            var t = Num(e, "t");
            if (lispDepth > 0 && lispEnds.Contains(idx)) { lispDepth = 0; inLisp = false; pendingClicks.Clear(); if (transparentOpen) { transparentOpen = false; depth = 0; } if (lispStep != null) { lispStep.EndT = t; lispStep = null; } }
            if (startup.Contains(Num(e, "n"))) continue;
            if (windowless.Contains(idx)) continue;   // a modal state with no dialog window (AutoCAD's main window in front): not a dialog step, the prompts around it stay the command's
            if (chains.TryGetValue(idx, out var chainRibbon) && ribbonAt.TryGetValue(chainRibbon, out var ownerStep))
            {
                // an event of a click's script chain: the ribbon step owns it. Only an answer a person gave is kept; the script gives the rest again.
                if (!ownerStep.ChainClick) { ownerStep.ChainClick = true; ownerStep.ChainFromT = t; }
                if (type == "lisp_start" && ownerStep.Kind == "ribbon" && ownerStep.Lisp == null) ownerStep.Lisp = Str(e, "firstLine");   // the click's own LISP: typed when the click starts nothing and the button has no macro
                if (type is "lisp_end" or "lisp_cancel") inLisp = false;
                // the command the script started (depth 0 -> 1) that is still open when the first dialog opens: it shows the dialog and asks for the rest. A command it runs itself (depth > 1) never names the step,
                // and one that ended before the dialog opened is not it (a later one may be)
                if (!ownerStep.HadDialog)
                {
                    chainDepth.TryGetValue(ownerStep, out var cd);
                    if (type == "cmd_start") { if (cd == 0 && Str(e, "command") is { Length: > 0 } chainCmd && !string.Equals(chainCmd, "SCRIPT", StringComparison.OrdinalIgnoreCase)) ownerStep.ChainCommand = chainCmd; chainDepth[ownerStep] = cd + 1; }
                    else if (type is "cmd_end" or "cmd_cancel" or "cmd_fail") { chainDepth[ownerStep] = Math.Max(0, cd - 1); if (cd <= 1) ownerStep.ChainCommand = null; }
                }
                if (IsPersonPrompt(e, hasInputFlags)) AddAnswer(ownerStep, e, staleViews);
                cur = ownerStep;
                continue;
            }
            switch (type)
            {
                case "doc_created":
                {
                    // a drawing opened while no command ran: from a palette (AutoCAD Electrical's Project Manager), Explorer or a
                    // plugin. A replay opens the same file. Opened by a command (OPEN, NEW), the command step replays it.
                    if (depth > 0 || inLisp || DrawingOpen.PathOf(e) is not { } path) break;
                    // opened by double-clicking it in a native palette (the Project Manager): the palette step opens it
                    if (palette is { Native.Action: "dblclick", Drawing: null } && steps.Count > 0 && ReferenceEquals(steps[^1], palette) && t - palette.T <= DrawingOpen.StartupMs)
                    {
                        palette.Drawing = path;
                        palette.Title += $" (opens {Path.GetFileName(path.Replace('\\', '/'))})";
                        break;
                    }
                    cur = null;
                    steps.Add(new Step { Kind = "open", T = t, Drawing = path, Title = $"Open drawing {Path.GetFileName(path.Replace('\\', '/'))}" });
                    break;
                }
                case "tab":
                    if (IsOwnTab(Str(e, "id"))) break;
                    steps.Add(new Step { Kind = "tab", T = t, Tab = Str(e, "title"), Title = $"Activate ribbon tab \"{Str(e, "title") ?? Str(e, "id")}\"" });
                    break;
                case "ribbon":
                {
                    if (IsOwnRibbon(Str(e, "id"), Str(e, "tabId"))) break;   // older recordings: a click on Retrace' own Stop / Checkpoint
                    var text = Str(e, "text") ?? Str(e, "id") ?? "?";
                    cur = new Step
                    {
                        Kind = "ribbon", T = t, ItemId = Str(e, "id"), Macro = CleanMacro(Str(e, "macro")), Tab = Str(e, "tab"), Panel = Str(e, "panel"), Path = Str(e, "path"),
                        ActiveTab = Str(e, "activeTab") is { Length: > 0 } showing && showing != OwnCommands.TabTitle ? showing : null,
                        Title = "Click " + string.Join(" > ", new[] { Str(e, "tab"), Str(e, "panel"), text }.Where(s => !string.IsNullOrEmpty(s))),
                    };
                    steps.Add(cur);
                    ribbonAt[idx] = cur;
                    if (lispDepth > 0 && lispStep != null && !LispRuns.IsViewOnlyClick(cur.Macro)) pendingClicks.Add(LispRuns.ClickLabel(cur.Tab, cur.Panel, text));   // the replay does this click after the LISP's answers
                    break;
                }
                case "statusbar_click":
                {
                    if (StatusBarClick.From(e) is not { } sbClick) break;
                    // a click while a command or LISP runs belongs to that step (it does not take over its answers and end): kept as an inline note
                    if ((depth > 0 || inLisp) && cur != null) { cur.InlineStatusClicks.Add(StatusBarWording.Phrase(sbClick)); break; }
                    cur = new Step { Kind = "statusbar", T = t, StatusBar = sbClick, Title = StatusBarWording.Title(sbClick) };
                    steps.Add(cur);
                    break;
                }
                case "cmd_start":
                {
                    var cmd = Str(e, "command") ?? "?";
                    if (Retrace.Engine.Recordings.OwnCommands.IsOwnCommand(cmd)) { if (depth++ == 0) cur = null; break; }   // the tool's own command is never a step; its prompts belong to none (RecordingSession does the same)
                    // a transparent command the person typed at the prompt of a LISP that waits (the recorder says so: CMDACTIVE bit 2): it and its answers are not the LISP's, the replay leaves them out (a view change)
                    if (depth == 0 && lispDepth > 0 && LispRuns.IsTransparent(e) && cur != null && Str(e, "origin") is not ("ribbon" or "palette" or "statusbar" or "dialog")) { depth++; transparentOpen = true; (LispRuns.IsViewCommand(cmd) ? cur.TransparentCommands : cur.TransparentOther).Add(cmd); break; }
                    if (depth++ > 0 || lispDepth > 0) break; // nested / transparent, or run by a LISP: part of the running step (the LISP types it itself)
                    // a command the OK of a dialog a status bar click opened started (origin "dialog"): the dialog step replays it, so it is no step of its own (its answers go nowhere: the OK sent them)
                    if (Str(e, "origin") == "dialog" && steps.Count > 0 && steps[^1].Kind == "dialog") { steps[^1].StartsCommand = cmd; cur = new Step { Kind = "command", T = t, Command = cmd }; break; }
                    // a command a click on the status bar started (origin "statusbar"): it and its answers belong to that step, as a palette button's do
                    if (Str(e, "origin") == "statusbar" && cur is { Kind: "statusbar", Command: null } && steps.Count > 0 && ReferenceEquals(steps[^1], cur)) { cur.Command = cmd; break; }
                    // a palette button that runs a command (SendStringToExecute): the command and its answers belong to the palette step
                    if (Str(e, "origin") == "palette" && palette is { Command: null, Button: not null } && steps.Count > 0 && ReferenceEquals(steps[^1], palette))
                    {
                        palette.Command = cmd;
                        cur = palette;
                        break;
                    }
                    // older recorders tagged commands of macro-less (built-in) buttons "typed/other": a command within 1 s is the click's
                    if (cur is { Kind: "ribbon", Command: null, ChainClick: false } && ClickTakesCommand(cur.LispClick, Str(e, "origin"), cur.Macro == null, t - cur.T)) { cur.Command = cmd; break; }
                    cur = new Step { Kind = "command", T = t, Command = cmd, Origin = Str(e, "origin"), Script = Bool(e, "script"), Title = $"Type command {cmd}" };
                    steps.Add(cur);
                    break;
                }
                case "cmd_end" or "cmd_cancel" or "cmd_fail":
                    if (depth > 0 && --depth == 0)
                    {
                        if (transparentOpen) { transparentOpen = false; break; }
                        if (cur is { Kind: "command" or "ribbon" or "statusbar" }) cur.EndT = t;
                    }
                    break;
                case "lisp_end" or "lisp_cancel":
                    if (lispDepth > 0) lispDepth--;
                    inLisp = lispDepth > 0;
                    if (lispDepth == 0 && transparentOpen) { transparentOpen = false; depth = 0; }   // a transparent command whose end never came is over with the run
                    if (lispDepth == 0) pendingClicks.Clear();
                    if (lispDepth == 0 && lispStep != null) { lispStep.EndT = t; lispStep = null; }
                    break;
                case "lisp_start":
                    inLisp = true;
                    bool scripted = lispDepth == 0 && LispRunsScript(list, idx);
                    if (!scripted && lispDepth == 0 && cur is { Kind: "ribbon", LispClick: true } later && ClickTakesLaterLisp(true, steps.Count > 0 && ReferenceEquals(steps[^1], later), depth, lispDepth, t - later.T, later.Macro, Str(e, "firstLine")))
                    {
                        lispDepth = 1; lispStep = later;   // the macro's own call of the function it loaded
                        break;
                    }   // runs a SCRIPT: as before (the chain code owns it, or it stays split)
                    if (lispDepth > 0) { lispDepth++; break; }   // a LISP inside a LISP: part of it
                    // a LISP the click of a ribbon button started (nothing between the two but noise): part of the click, not a step of its own
                    if (!scripted && cur is { Kind: "ribbon" } clickOwner && ClickTakesLisp(true, steps.Count > 0 && ReferenceEquals(steps[^1], clickOwner), clickOwner.Command != null, clickOwner.LispClick, clickOwner.ChainClick, t - clickOwner.T, depth, clickOwner.Macro, Str(e, "firstLine")))
                    {
                        clickOwner.LispClick = true; clickOwner.Lisp = Str(e, "firstLine"); clickOwner.ChainFromT = t;
                        lispStep = clickOwner; lispDepth = 1;
                        break;
                    }
                    cur = lispStep = new Step { Kind = "lisp", T = t, Lisp = Str(e, "firstLine"), Origin = "typed/other", Script = Bool(e, "script"), Title = $"Run LISP {Str(e, "firstLine")}" };
                    steps.Add(cur);
                    if (depth == 0 && !scripted) lispDepth = 1;   // a LISP typed while a command waits is an expression of that command, not a run of its own
                    break;
                case "prompt":
                {
                    // Outside any command or LISP: a prompt of our own commands (older sessions recorded the checkpoint note).
                    if (cur == null || (depth == 0 && !inLisp)) break;
                    if (transparentOpen) break;   // the transparent command's own prompts
                    // Free input at a prompt that also takes keywords (CIRCLE's "radius or [Diameter]" given 10) comes back as a
                    // Keyword result; AutoCAD then re-asks the same message as a different kind. The typed text already answers it.
                    // what a LISP asks of the program itself (the prompts of the commands it runs with its own input) is not the person's: only the answers flagged as a person's belong to the step
                    if (lispDepth > 0 && hasInputFlags && Bool(e, "input") != true) break;
                    var answerStep = lispDepth > 0 && lispStep != null ? lispStep : cur;
                    int answersBefore = answerStep.Answers.Count;
                    AddAnswer(answerStep, e, staleViews);
                    if (lispDepth > 0 && lispStep != null && pendingClicks.Count > 0 && answerStep.Answers.Count > answersBefore) { foreach (var pc in pendingClicks) if (!answerStep.ClickedBetween.Contains(pc)) answerStep.ClickedBetween.Add(pc); pendingClicks.Clear(); }   // a click elsewhere while the LISP waits (a ribbon Zoom) makes its own step, but the person's answer is still the LISP's
                    break;
                }
                case "modal_enter":
                case "modal_title":
                    // a window a native palette action opened: dropped at its dialog_values if it closed by itself (NativeAction.ModalMs)
                    bool afterNative = type == "modal_enter" && palette is { Native: not null } && steps.Count > 0 && ReferenceEquals(steps[^1], palette) && t - palette.T <= NativeAction.ModalMs;
                    if (type == "modal_enter")
                    {
                        modalStep = new Step { Kind = "dialog", T = t, DialogTitle = Str(e, "title"), Title = "", WindowMarked = e.TryGetProperty("main", out _) };
                        steps.Add(modalStep);
                        modalInfo[modalStep] = (cur, cur?.HadDialog ?? false);
                        if (cur != null) cur.HadDialog = true;
                        if (afterNative) nativeDialogs.Add(modalStep);
                    }
                    else if (modalStep != null && !string.IsNullOrEmpty(Str(e, "title"))) modalStep.DialogTitle = Str(e, "title");
                    if (modalStep != null && !string.IsNullOrEmpty(Str(e, "windowClass")) && (type == "modal_title" || string.IsNullOrEmpty(modalStep.DialogClass))) modalStep.DialogClass = Str(e, "windowClass");
                    // AutoCAD's security prompt (loading an untrusted dll or LISP file) is a person's decision, not a step of the test: drop it.
                    // A replay that meets it stops with what to do (Replayer); a file that is trusted by now never shows it again.
                    if (modalStep != null && SecurityPrompt.IsRecorded(modalStep.DialogTitle, Str(e, "windowClass")))
                    {
                        steps.Remove(modalStep);
                        foreach (var k in modalByN.Where(kv => kv.Value == modalStep).Select(kv => kv.Key).ToList()) modalByN.Remove(k);
                        if (modalInfo.Remove(modalStep, out var dropped) && dropped.Owner != null) dropped.Owner.HadDialog = dropped.HadBefore;
                        modalStep = null; lastModalTitle = null;
                        break;
                    }
                    lastModalTitle = modalStep?.DialogTitle;
                    if (modalStep != null) modalStep.Title = $"Dialog opens: \"{lastModalTitle}\" - fill it in by hand";
                    if (modalStep != null && e.TryGetProperty("n", out var nv) && nv.ValueKind == JsonValueKind.Number && nv.TryGetInt64(out var nn)) modalByN[nn] = modalStep;
                    break;
                case "dialog_values":
                    if (e.TryGetProperty("for", out var fv) && fv.ValueKind == JsonValueKind.Number && fv.TryGetInt64(out var fn) && modalByN.TryGetValue(fn, out var ds))
                    {
                        // opened by a native palette action and closed by itself ("Updating..."): not a step
                        if (nativeDialogs.Contains(ds) && NativeAction.ClosedByItself(e))
                        {
                            steps.Remove(ds);
                            if (ReferenceEquals(ds, modalStep) && modalInfo.Remove(ds, out var closed) && closed.Owner != null) closed.Owner.HadDialog = closed.HadBefore;
                            break;
                        }
                        ds.ClosedWith = Str(e, "closedWith");
                        ds.ClosedT = t;
                        ds.ValuesSource = Str(e, "source");
                        ds.Folder = Str(e, "folder");
                        ds.CloseTab = Str(e, "closeTab") is { Length: > 0 } closeTab ? closeTab : null;
                        if (e.TryGetProperty("unsupported", out var unsup)) ds.Unsupported = WpfPresses.PartsFromJson(unsup);
                        if (e.TryGetProperty("statics", out var texts) && DialogStatics.FromJson(texts) is { Count: > 0 } shown) ds.Texts = string.Join("\n", shown.Select(x => x.Text));
                        ds.ValuesRead = e.TryGetProperty("read", out var rv) && rv.ValueKind == JsonValueKind.Number && rv.TryGetInt32(out var ri) ? ri : 0;
                        ds.FieldState = DialogState.OfEvent(e);
                        ds.Values = FieldWords.Prepare(DialogNesting.FieldsOfEvent(e), ds.FieldState);
                        ds.FieldState = FieldWords.ApplyToState(ds.FieldState, ds.Values);
                        ds.Rebuilt |= RebuiltOf(e);
                        // a dialog that opened inside another one (`parent`) belongs to the click that opened it: not a step of its own
                        if (Num(e, "parent") is > 0 and var parentN && modalByN.TryGetValue(parentN, out var outer) && !ReferenceEquals(outer, ds) && outer.Clicks.Count > 0
                            && DialogNesting.Attach(outer.Clicks[^1].Nested, outer.Clicks[^1].T, ds, x => x.T, x => x.ClosedT))
                        {
                            steps.Remove(ds);
                            if (ReferenceEquals(modalStep, ds)) modalStep = outer;
                        }
                    }
                    break;
                case "modal_alias":
                    // an EnterModal that came late for a dialog tracked already (found by its window): its step is that dialog's, not a second one
                    if (DialogNesting.Alias(modalByN, Num(e, "for"), Num(e, "of")) is { } duplicate)
                    {
                        steps.Remove(duplicate);
                        if (ReferenceEquals(modalStep, duplicate)) modalStep = modalByN[Num(e, "of")];
                    }
                    break;
                case "dialog_click":
                    if (modalByN.TryGetValue(Num(e, "for"), out var clicked))
                    {
                        var clickValues = FieldWords.Prepare(DialogNesting.FieldsOfEvent(e), DialogState.OfEvent(e));
                        clicked.Rebuilt |= RebuiltOf(e);
                        clicked.Clicks.Add(new DialogClick
                        {
                            Button = Str(e, "button") ?? "", Kind = DialogClickKinds.Of(Str(e, "kind")), OnDown = e.TryGetProperty("onDown", out var od) && od.ValueKind == JsonValueKind.True, Tree = Str(e, "tree") ?? "", Path = Str(e, "path") ?? "", TreeLabel = Str(e, "treeLabel") ?? "", Id = (int)Num(e, "id"), Index = Num(e, "index") is > 0 and var bi0 ? (int)bi0 : 1, T = t, Tab = Str(e, "tab") ?? "",
                            FieldState = FieldWords.ApplyToState(DialogState.OfEvent(e), clickValues), Values = clickValues, Read = (int)Num(e, "read"),
                        });
                    }
                    break;
                case "context_menu":
                {
                    if (MenuChoice.From(e) is not { } menu) break;
                    var fieldsOfMenu = DialogNesting.FieldsOfEvent(e);
                    if (Num(e, "for") > 0)
                    {
                        // in a dialog: a click like a button's, with the menu in place of the button
                        if (modalByN.TryGetValue(Num(e, "for"), out var menuDialog))
                            menuDialog.Clicks.Add(new DialogClick { Button = menu.ButtonText, Menu = menu, Id = menu.Id, T = t, Tab = Str(e, "tab") ?? "", Values = fieldsOfMenu, Read = (int)Num(e, "read") });
                        break;
                    }
                    string? menuPalette = Str(e, "palette"), menuSet = Str(e, "set");
                    bool joinMenu = palette != null && steps.Count > 0 && ReferenceEquals(steps[^1], palette) && palette.Native == null && palette.Button == null && palette.DialogTitle == menuPalette && palette.Panel == menuSet;
                    if (!joinMenu) { palette = new Step { Kind = "palette", T = t, DialogTitle = menuPalette, Panel = menuSet }; steps.Add(palette); }
                    palette!.Menu = menu; palette.Button = menu.ButtonText;
                    palette.ValuesSource ??= Str(e, "source");
                    if (fieldsOfMenu.Count > 0) { palette.Values ??= new List<FieldChange>(); palette.Values.AddRange(fieldsOfMenu); }
                    var menuChanges = palette.Values?.Count ?? 0;
                    palette.Title = $"Palette \"{menuPalette}\": " + (menuChanges > 0 ? $"{menuChanges} value(s), then " : "") + menu.Phrase(place: "the palette");
                    break;
                }
                case "native_click":
                case "native_select":
                {
                    if (NativeAction.From(e) is not { } na) break;
                    string? name = Str(e, "palette"), set = Str(e, "set");
                    var title = $"Palette \"{name}\": {na.Describe()}";
                    // a double-click arrives as a click, then the double-click, on the same item: one step
                    if (na.Action == "dblclick" && palette is { Native: { Control: "tree", Action: "click" } prev } && steps.Count > 0 && ReferenceEquals(steps[^1], palette)
                        && prev.Path.SequenceEqual(na.Path) && palette.DialogTitle == name && t - palette.T <= 2000)
                    {
                        palette.Native = na; palette.Title = title; palette.Button = na.Target;
                        break;
                    }
                    // Button: what a command the click starts is linked to (origin "palette", below)
                    palette = new Step { Kind = "palette", T = t, DialogTitle = name, Panel = set, Native = na, Button = na.Target, Title = title };
                    steps.Add(palette);
                    nativeByN[Num(e, "n")] = palette;
                    break;
                }
                case "native_value":
                    if (nativeByN.TryGetValue(Num(e, "for"), out var ns) && ns.Native != null && Str(e, "value") is { } nativeValue)
                    {
                        ns.Native = ns.Native with { Value = nativeValue };
                        ns.Button = ns.Native.Target;
                        ns.Title = $"Palette \"{ns.DialogTitle}\": {ns.Native.Describe()}";
                    }
                    break;
                case "palette_values":
                case "palette_click":
                {
                    string? name = Str(e, "palette"), set = Str(e, "set");
                    bool join = type == "palette_click" && palette != null && steps.Count > 0 && ReferenceEquals(steps[^1], palette)
                                && palette.Button == null && palette.DialogTitle == name && palette.Panel == set;
                    if (!join) { palette = new Step { Kind = "palette", T = t, DialogTitle = name, Panel = set, PaneType = Str(e, "paneType") }; steps.Add(palette); }
                    if (type == "palette_click")
                    {
                        palette!.Button = Str(e, "button");
                        palette.ClickKind = PaletteClickKinds.Of(Str(e, "kind")); palette.ClickTree = Str(e, "tree") ?? ""; palette.ClickPath = Str(e, "path") ?? ""; palette.ClickTreeLabel = Str(e, "treeLabel") ?? ""; palette.Hit = PaletteHit.FromJson(e);
                        palette.ButtonIndex = e.TryGetProperty("index", out var bi) && bi.ValueKind == JsonValueKind.Number && bi.TryGetInt32(out var bn) ? bn : 1;
                        palette.ButtonFrom = ButtonNames.IsFallback(Str(e, "buttonFrom")) ? Str(e, "buttonFrom") : null;
                        palette.ButtonNoTextCount = e.TryGetProperty("noTextCount", out var nt) && nt.ValueKind == JsonValueKind.Number && nt.TryGetInt32(out var ntn) ? ntn : 0;
                        palette.ButtonLegacyIndex = e.TryGetProperty("legacyIndex", out var li) && li.ValueKind == JsonValueKind.Number && li.TryGetInt32(out var ln) ? ln : 0;
                    }
                    else
                    {
                        palette!.ValuesSource = Str(e, "source");
                        palette.ValuesRead = e.TryGetProperty("read", out var prv) && prv.ValueKind == JsonValueKind.Number && prv.TryGetInt32(out var pri) ? pri : 0;
                        palette.Values ??= new List<FieldChange>();
                        if (e.TryGetProperty("fields", out var pfa) && pfa.ValueKind == JsonValueKind.Array)
                            foreach (var f in pfa.EnumerateArray())
                                palette.Values.Add(new FieldChange(Str(f, "key") ?? "", Str(f, "label") ?? "", Str(f, "kind") ?? "", Str(f, "before") ?? "", Str(f, "after") ?? "", Str(f, "tab") ?? "", ListSelection.ItemsFromJson(f), FieldPlace.FromJson(f), FieldPlace.OrderFromJson(f)));
                    }
                    if (palette.Values is { Count: > 0 }) palette.Values = FieldWords.Apply(palette.Values, null);   // a box with no label of its own is named for a person (the noun, or its place)
                    var changes = palette.Values?.Count ?? 0;
                    palette.Title = $"Palette \"{name}\": " + (changes > 0 ? $"{changes} value(s)" : "") + (changes > 0 && palette.Button != null ? ", then " : "")
                                    + (palette.Button != null ? PaletteClickKinds.Phrase(palette.ClickKind, palette.Button, palette.ClickPath, palette.ClickTreeLabel, palette.ButtonIndex, palette.ButtonLegacyIndex, palette.Hit, x => x, x => x, capital: false) : changes == 0 ? "no changes" : "");
                    break;
                }
                case "mark":
                {
                    var note = Str(e, "note") ?? "";
                    var state = e.TryGetProperty("state", out var st) ? DrawingDigest.FromJson(st) : null;
                    var checks = e.TryGetProperty("checks", out var ck) ? BehaviorChecks.FromJson(ck) : null;
                    steps.Add(new Step { Kind = "mark", T = t, Note = note, State = state, Checks = checks, EventN = EventNumber(e), Title = note.Length == 0 ? "Checkpoint" : "Check: " + note });
                    break;
                }
            }
        }
        DropInputNoise(steps.Select(s => s.Answers)); // first: in mouse recordings the inner prompt may hold the click flag
        DropNested(steps.Select(s => s.Answers));
        // a click whose LISP asked nothing of a person: the replay clicks the button and lets its LISP run (the chain click's way); with answers it types the macro and the answers (they come after the form)
        foreach (var lc in steps)
            if (lc is { LispClick: true, ChainClick: false } && lc.Answers.All(a => a.Input == false) && !lc.HadDialog && lc.Command == null) { lc.Answers.Clear(); lc.ChainClick = true; }   // answers flagged as nobody's: the LISP gave them itself
        foreach (var d in modalByN.Values.Distinct()) FileDialogFolder.Prepare(d);   // nested ones too
        FileSteps.Apply(steps, list);
        MadeObjects.Apply(steps, list);
        return steps;
    }

    // ---- turning recorded answers into command-line input ------------------------------------

    /// <summary>Longest time (ms) between a ribbon click and the `lisp_start` it is said to have started.</summary>
    public const long LispClickMs = 1000;

    /// <summary>Whether the LISP that starts at event <paramref name="at"/> starts a SCRIPT file (before its `lisp_end`). What a script runs comes later and is the business of <see cref="ScriptChain"/> (a click whose chain it
    /// owns) or, when that refuses it, of the steps as they are: such a LISP is not made part of the step that started it.</summary>
    public static bool LispRunsScript(IReadOnlyList<JsonElement> list, int at)
    {
        int depth = 0;
        for (int k = at; k < list.Count; k++)
        {
            var ty = Str(list[k], "type");
            if (ty == "lisp_start") depth++;
            else if (ty is "lisp_end" or "lisp_cancel") { if (--depth <= 0) return false; }
            else if (ty == "cmd_start" && string.Equals(Str(list[k], "command"), "SCRIPT", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>The one predicate of both builders (Plan.Build and RecordingSession): the LISP that starts now is part of the ribbon click <paramref name="isRibbon"/> that is the last step, when the click has no command and no
    /// LISP yet, nothing but this LISP follows it within <see cref="LispClickMs"/>, no command is running, and the button can have started it (<see cref="IsLispMacro"/>).</summary>
    public static bool ClickTakesLisp(bool isRibbon, bool isLastStep, bool hasCommand, bool hasLisp, bool chain, long sinceClickMs, int commandDepth, string? macro, string? firstLine) =>
        isRibbon && isLastStep && !hasCommand && !hasLisp && !chain && commandDepth == 0 && sinceClickMs <= LispClickMs && IsLispMacro(macro, firstLine);

    /// <summary>A command that starts after a click that already took a LISP is the click's own only when the recorder named the macro as its origin (`ribbon`); within a second of the click is no longer enough (a person typed it).</summary>
    public static bool ClickTakesCommand(bool lispClick, string? origin, bool macroLess, long sinceClickMs) => lispClick ? origin == "ribbon" : (origin == "ribbon" || (macroLess && sinceClickMs <= 1000));

    static readonly System.Text.RegularExpressions.Regex CCall = Rx.Create(@"^\(\s*[Cc]:([A-Za-z0-9_\-]+)\s*\)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>A CUI macro that loads a function and then calls it (`^C^C(if (not c:foo) (load "foo"));foo;`) runs two LISP expressions: the second, `(C:FOO)`, is the macro's own call of what it names. The click that already took
    /// the first one takes this one too when it follows within <see cref="LispClickMs"/> of the click, with no command running and no LISP open, and the macro names the command.</summary>
    public static bool ClickTakesLaterLisp(bool isLispClick, bool isLastStep, int commandDepth, int lispDepth, long sinceClickMs, string? macro, string? firstLine)
    {
        if (!isLispClick || !isLastStep || commandDepth != 0 || lispDepth != 0 || sinceClickMs > LispClickMs || string.IsNullOrWhiteSpace(macro) || firstLine == null) return false;
        var m = CCall.Match(firstLine.Trim());
        return m.Success && macro.Contains(m.Groups[1].Value, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>What a CUI macro runs, one entry per `;`-separated piece: its first word (control codes `^C` `^P`, the repeat star and a leading `_` or `.` taken off; what follows on the piece is the command's arguments) and whether a
    /// LISP expression (`(`) came in the pieces before it.</summary>
    public static IEnumerable<(string Word, bool AfterLisp)> MacroCommands(string? macro)
    {
        if (string.IsNullOrWhiteSpace(macro)) yield break;
        var m = macro.Replace("^C", " ", StringComparison.OrdinalIgnoreCase).Replace("^P", " ", StringComparison.OrdinalIgnoreCase).Replace("^M", ";", StringComparison.OrdinalIgnoreCase);
        bool lisp = false;
        foreach (var piece in m.Split(new[] { ';', '\r', '\n' }))
        {
            var first = piece.Split(new[] { ' ', '\t', '\\' }, StringSplitOptions.RemoveEmptyEntries).Select(w => w.TrimStart('*', '_', '.')).FirstOrDefault(w => w.Length > 0);
            if (!string.IsNullOrEmpty(first)) yield return (first, lisp);
            if (piece.Contains('(')) lisp = true;
        }
    }

    /// <summary>The macro starts the LISP function a `(C:NAME)` first line calls: the name is the macro's first command (`^C^CFOO`, `^C^C_foo`, `^C^C.FOO 5`, `^C^CFOO;BAR`), or a later command that follows a LISP expression
    /// (the load-then-call form `^C^C(load "foo");foo;`). A name among the arguments (`^C^C_-INSERT FOO \`) or after another command is not the macro's call.</summary>
    public static bool MacroNamesFunction(string? macro, string? firstLine)
    {
        if (string.IsNullOrWhiteSpace(macro) || string.IsNullOrWhiteSpace(firstLine)) return false;
        var m = CCall.Match(firstLine.Trim());
        if (!m.Success) return false;
        bool first = true;
        foreach (var (word, afterLisp) in MacroCommands(macro))
        {
            if (string.Equals(word, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase) && (first || afterLisp)) return true;
            first = false;
        }
        return false;
    }

    /// <summary>Whether a button with this macro can have started a LISP whose first line is <paramref name="firstLine"/>: a button with no macro (a LISP call a program makes), a macro that holds a LISP call (`(`), one that holds
    /// the expression itself, or one that names the command of the `c:` function the LISP calls (<see cref="MacroNamesFunction"/>). A macro with no parenthesis that names another command (`^C^C_LINE`) starts a command, and a LISP
    /// that runs after it is another matter. The one predicate of the plan, the document and the live count.</summary>
    public static bool IsLispMacro(string? macro, string? firstLine) => string.IsNullOrWhiteSpace(macro) || macro.Contains('(') || (!string.IsNullOrWhiteSpace(firstLine) && macro.Contains(firstLine.Trim())) || MacroNamesFunction(macro, firstLine);

    static string Inv(double d) => d.ToString("0.############", CultureInfo.InvariantCulture);

    /// <summary>One answer as the text to type, or null if it cannot be typed. Each returned line is followed by Enter.</summary>
    /// <param name="handleExists">optional check used only for the handle fallback: (handle, recorded dxf name) -> is it in the replay drawing</param>
    public static List<string>? TypedLines(Answer a, Func<string, string?, bool>? handleExists = null, PickReplay? pick = null, SelectionPlan? sel = null)
    {
        if (a.Status == "None") return new List<string> { "" };          // Enter
        if (a.Status == "Cancel") return new List<string> { "\u0003" };  // Esc/^C
        if (a.Status == "Keyword") return new List<string> { a.Keyword ?? "" };
        if (a.Status != "OK" || a.Value is not { } v) return null;
        switch (a.Kind)
        {
            case "point" or "corner":
                if (v.ValueKind != JsonValueKind.Array) return null;
                var c = v.EnumerateArray().Select(x => x.GetDouble()).ToArray();
                if (c.Length < 2) return null;
                return new List<string> { c.Length > 2 && Math.Abs(c[2]) > 1e-12 ? $"{Inv(c[0])},{Inv(c[1])},{Inv(c[2])}" : $"{Inv(c[0])},{Inv(c[1])}" };
            case "distance" or "double":
                return new List<string> { Inv(v.GetDouble()) };
            case "angle":
                return new List<string> { Inv(v.GetDouble() * 180.0 / Math.PI) }; // recorded in radians; typed in degrees (assumes AUNITS 0)
            case "integer":
                return new List<string> { v.GetInt64().ToString(CultureInfo.InvariantCulture) };
            case "string":
                return new List<string> { v.GetString() ?? "" };
            case "entity" or "nestedEntity":
                if (sel != null) return sel.EntityLines(a, v, pick);
                if (Str(v, "handle") is { } h && (handleExists == null || handleExists(h, Str(v, "dxf"))))
                {
                    // where the object was picked matters at a command line prompt (BREAK, TRIM, FILLET, nested picks): the recorded point, with the recorded view
                    // shown, when it still hits this object; else the handle (see PickReplay)
                    if (pick?.EntityPoint(a.Kind == "nestedEntity", h, Str(v, "dxf"), v, a.Message ?? "") is { } pt) return new List<string> { pt };
                    return new List<string> { $"(handent \"{h}\")" };
                }
                return null;
            case "selection":
                // as it was made: the text typed for it (window corners, keywords). A mouse selection replays from its handles (checked against the
                // drawing); its clicks only where handles cannot say what was selected (attributes of -ATTEDIT: the insert's handle repeated)
                if (SelectionReplay.TypedLines(v) is { } typedLines) { pick?.OtherSelection(); sel?.Expect(v); return typedLines; }
                if (SelectionReplay.UseClicks(v))
                {
                    pick?.ClicksNeedView(v);   // the clicks are typed as before; the view they were made in is shown first where it can be
                    pick?.OtherSelection();
                    sel?.Expect(v);
                    return SelectionReplay.ClickLines(v);
                }
                if (pick != null)
                {
                    // TRIM / EXTEND: the click picks the part. Every selection answer is counted by the pick replay (a single click in SingleClick, any other in OtherSelection)
                    bool counted = false;
                    var oneClick = SelectionReplay.ClickLines(v);
                    var clickLines = oneClick == null ? null : pick.SingleClick(v, oneClick, out counted);
                    if (!counted) pick.OtherSelection();
                    if (clickLines != null) { sel?.Expect(v); return clickLines; }
                }
                if (sel != null) return sel.Lines(v, pick);
                return SelectionReplay.HandleLines(v, handleExists);
        }
        return null;
    }

    static readonly System.Text.RegularExpressions.Regex SetvarValuePrompt = Rx.Create(@"^\s*Enter new value for\s+([A-Za-z0-9_$.]+)", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    static readonly System.Text.RegularExpressions.Regex SetvarNamePrompt = Rx.Create(@"variable name", System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    static bool IsSetvar(Step s) => string.Equals(s.Command, "SETVAR", StringComparison.OrdinalIgnoreCase) && s.Kind is "command" or "ribbon";

    /// <summary>The words of a step's start text: lines and spaces split (a space is Enter in a macro), Esc characters and a leading `_` `.` `'` taken off, empty words dropped.</summary>
    static List<string> StartWords(string start) =>
        start.Split('\n', ' ', ';').Select(w => w.Replace("\u0003", "").Trim().TrimStart('_', '.', '\'')).Where(w => w.Length > 0).ToList();

    /// <summary>The start text of a step (command or converted macro, each line followed by Enter), or null for a step that has none.</summary>
    static string? StartText(Step s)
    {
        if (s.Kind == "ribbon")
        {
            var m = MacroToInput(s.Macro);
            if (m == null && s.Command != null) m = "_" + s.Command;
            if (m == null && (s.ChainClick || s.LispClick) && !string.IsNullOrWhiteSpace(s.Lisp)) m = s.Lisp;   // a click whose LISP was absorbed: the form the old separate lisp step typed
            return m == null ? null : m + "\n";
        }
        if (s.Kind == "command") return "_" + s.Command + "\n";
        if (s.Kind == "lisp") return s.Lisp + "\n";
        return null;
    }

    /// <summary>true when the start of the step already types the variable (a macro `^C^Cctab;` or `^C^C_setvar ctab;`).</summary>
    static bool StartTypesName(Step s, string sysvar) =>
        s.Kind == "ribbon" && StartText(s) is { } st && StartWords(st).Any(w => string.Equals(w, sysvar, StringComparison.OrdinalIgnoreCase));

    /// <summary>The system variable a SETVAR step sets, when the recording holds only the value prompt (`Enter new value for CTAB &lt;"Model"&gt;:`).
    /// AutoCAD runs a system variable typed at the command line (`CTAB`) as SETVAR; its "Enter variable name" prompt raises no event, so the
    /// recording has the value prompt only, and that prompt's text names the variable. Only the English text is recognised; other languages
    /// are not guessed (<see cref="Problem"/> says so). Null: not a SETVAR step, or the first answer is not that prompt.</summary>
    public static string? SetvarName(Step s, IReadOnlyList<Answer> effective)
        => !IsSetvar(s) || effective.Count == 0 ? null : SetvarValuePromptName(effective[0].Message);

    /// <summary>The variable named by a SETVAR value prompt text, or null.</summary>
    public static string? SetvarValuePromptName(string? message)
    {
        var m = SetvarValuePrompt.Match(message ?? "");
        return m.Success ? m.Groups[1].Value : null;
    }

    /// <summary>The name that the replay types before a SETVAR value: <see cref="SetvarName"/> unless the step's start already types it.</summary>
    public static string? SetvarNameToType(Step s, IReadOnlyList<Answer> effective)
        => SetvarName(s, effective) is { } n && !StartTypesName(s, n) ? n : null;

    /// <summary>true when a string answer holds a space (a layout name): sent as typed text, the space would be taken as Enter.</summary>
    static bool HasSpacedString(IReadOnlyList<Answer> effective) =>
        effective.Any(a => a.Kind is "string" or "keyword" && a.Status is "OK" or "Keyword" && TypedLines(a) is { } l && l.Any(x => x.IndexOf(' ') >= 0));

    /// <summary>The words of the start text as arguments of a LISP `(command ...)` call, with the Esc characters in front of it; null when this
    /// step cannot be sent that way: only a step of a built-in command that runs in (command) the same way (not a LISP step, not a command that
    /// opens a dialog, nothing left to reorder). A macro line with a quote, a LISP expression or an Esc inside is not touched.</summary>
    static (string Esc, List<string> Words)? CommandCallStart(Step s)
    {
        if (s.HadDialog || s.Kind is not ("command" or "ribbon") || StartText(s) is not { } st) return null;
        int n = 0; while (n < st.Length && st[n] == '\u0003') n++;
        var rest = st[n..];
        if (rest.Contains('\u0003') || rest.Contains('"') || rest.Contains('(') || rest.Contains('\\')) return null;
        var words = new List<string>();
        foreach (var line in rest.TrimEnd('\n').Split('\n'))
            if (line.Length == 0) words.Add("");
            else foreach (var w in line.Split(' ', StringSplitOptions.RemoveEmptyEntries)) words.Add(w);
        return words.Count == 0 ? null : (new string('\u0003', n), words);
    }

    /// <summary>The note a replay and the plan carry on a LISP step whose answers a non-view ribbon click lay between (see <see cref="Step.ClickedBetween"/>); null when there is none.</summary>
    public static string? ClickedBetweenNote(Step s) => LispRuns.ClickedBetweenNote(s.ClickedBetween, c => "\"" + c + "\"");

    /// <summary>Why a step cannot be replayed as recorded, or null; the step is then not typed (typing it would put text where it does not belong).
    /// 1. A SETVAR with nothing that names the variable: the first answer is not a value prompt in English, and the step has no more than that one
    ///    answer (a recorded name prompt, in any language, comes first and then the value) and the macro does not type the name.
    /// 2. A string answer with a space in a step that cannot be sent as a `(command ...)` call (see <see cref="CommandCallStart"/>).</summary>
    public static string? Problem(Step s)
    {
        if (s.TransparentOther.Count > 0)
            return $"While the LISP waited, a transparent command was typed ({string.Join(", ", s.TransparentOther.Select(c => "'" + c.ToUpperInvariant()))}). It can change what the LISP draws or is given, and the replay cannot give it at the LISP's prompt. Do this step by hand.";
        if (s.InlineStatusClicks.Count > 0)
            return $"During this step a status bar item was clicked ({string.Join("; ", s.InlineStatusClicks)}), and the replay cannot click on the status bar in the middle of a running command. Do this step by hand.";
        var eff = SelectionReplay.Effective(s.Answers);
        if (IsSetvar(s) && eff.Count > 0 && SetvarName(s, eff) == null && !SetvarNamePrompt.IsMatch(eff[0].Message ?? "") && eff.Count < 2
            && !(s.Kind == "ribbon" && StartText(s) is { } st && StartWords(st).Count > 1))   // a macro `_setvar;ctab;` types the name
            return "SETVAR: the recording does not say which system variable was set, so its value is not typed (it would go where the variable name goes). Do this step by hand.";
        if (HasSpacedString(eff) && CommandCallStart(s) == null)
            return "A string answer has a space (a layout name?), and AutoCAD takes a space typed by the replay as Enter here (a LISP command, a macro or a command with a dialog cannot be sent another way). Do this step by hand.";
        return null;
    }

    /// <summary>One typed line as an argument of a LISP `(command ...)` call: an empty line (Enter) is "", a (handent ..) expression made for an entity
    /// or a selection goes in as it is, anything else, a string or a keyword, is a string literal, so what it holds stays text.</summary>
    static string LispArg((string Line, bool Expr) x)
    {
        if (x.Expr) return x.Line;
        return "\"" + x.Line.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }

    /// <summary>The command-line text that replays a step: command or converted macro, then the answers. Lines are joined with \n (= Enter).
    /// Null when <see cref="Problem"/> says the step cannot be replayed.
    /// AutoCAD takes a space sent through SendStringToExecute as Enter, also at a prompt that takes text (checked with SETVAR CTAB and LAYOUT Set), so a
    /// string answer such as the layout name `A-101 Plan` would arrive as `A-101` and then `Plan`; and a LISP expression typed at such a prompt is
    /// taken as text. A step with such an answer is sent as one LISP form, `(command "_LAYOUT" "Set" "A-101 Plan")`, whose strings keep their spaces.</summary>
    public static string? InputText(Step s, bool includeStart = true, Func<string, string?, bool>? handleExists = null, PickReplay? pick = null, SelectionPlan? sel = null)
    {
        if (Problem(s) != null) return null;
        if (pick != null) pick.Command = s.Command;
        var start = includeStart ? StartText(s) : "";
        if (start == null) return null;
        var answerLines = new List<(string Line, bool Expr)>();   // one Enter-terminated line each; Expr = a (handent ..) made for an entity or a selection
        bool cancel = false;
        var effective = SelectionReplay.Effective(s.Answers);
        // CTAB typed at the command line: SETVAR's value prompt is all that was recorded; the variable name goes first
        if (SetvarNameToType(s, effective) is { } sysvar) answerLines.Add((sysvar, false));
        foreach (var a in effective)
        {
            var typed = TypedLines(a, handleExists, pick, sel);
            if (typed == null) break; // stop at the first untypable answer; the rest is up to the tester
            // ^C cancels on its own; an Enter after it would repeat the command (seen replaying LINE ... Esc, R25.1)
            if (a.Status == "Cancel") { cancel = true; break; }
            foreach (var l in typed) answerLines.Add((l, a.Kind is "entity" or "nestedEntity" or "selection" && l.StartsWith("(handent ", StringComparison.Ordinal)));
        }
        var sb = new StringBuilder();
        // a string with a space: the whole step as one (command ...) call; the Esc characters of a ^C^C macro go in front of it
        if (includeStart && HasSpacedString(effective) && CommandCallStart(s) is { } call)
        {
            sb.Append(call.Esc).Append("(command ").Append(string.Join(" ", call.Words.Select(w => LispArg((w, false))).Concat(answerLines.Select(LispArg)))).Append(")\n");
        }
        else
        {
            sb.Append(start);
            foreach (var x in answerLines) sb.Append(x.Line).Append('\n');
        }
        if (cancel) sb.Append('\u0003');
        return sb.ToString();
    }

    /// <summary>Input for a step whose command opens a dialog (recorded at <paramref name="dialogT"/>): First = the start plus the answers
    /// given before the dialog opened, After = the answers given after it (null if none). After is typed only once the dialog was
    /// confirmed; sent up front it would wait in AutoCAD's input queue and run as a command if the dialog is cancelled.</summary>
    public static (string? First, string? After) InputAroundDialog(Step s, long dialogT, Func<string, string?, bool>? handleExists = null, PickReplay? pick = null, SelectionPlan? sel = null)
    {
        Step With(IEnumerable<Answer> answers) => s.WithAnswers(answers);
        var after = With(s.Answers.Where(a => a.T >= dialogT));
        // the answers before the dialog are built first, with the same pick replay; whatever the dialog did may have changed the drawing, so every pick after it uses handles
        var first = InputText(With(s.Answers.Where(a => a.T < dialogT)), handleExists: handleExists, pick: pick, sel: sel);
        pick?.AfterPossibleEdit(); sel?.AfterDialog();
        var rest = after.Answers.Count == 0 ? null : InputText(after, includeStart: false, handleExists: handleExists, pick: pick, sel: sel);
        return (first, string.IsNullOrEmpty(rest) ? null : rest);
    }

    /// <summary>Menu macro -> typed input: ^C -> Esc, ; -> Enter, \ (pause) dropped (the recorded answers fill it). Null for empty macros.</summary>
    public static string? MacroToInput(string? macro)
    {
        if (string.IsNullOrWhiteSpace(macro)) return null;
        var m = macro.Replace("^C", "\u0003", StringComparison.OrdinalIgnoreCase).Replace(";", "\n").Replace("\\", "").Replace("^M", "\n", StringComparison.OrdinalIgnoreCase);
        return m.TrimEnd('\n');
    }
}
