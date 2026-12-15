// Recordings ingest, part 1: read Retrace session files (JSONL) and rebuild steps from the events.
// Schema: docs/recording-format.md
using System.Globalization;
using System.Text.Json;
using Retrace.Engine.Util;

namespace Retrace.Engine.Recordings;

/// <summary>A screenshot the recorder took for an event (a `shot` event): File as recorded (relative to the session file, '/'),
/// Abs the path on this machine. Opened: the name of the palette the picture shows opening (the `opened.palette` of the `shot` event; an end picture only), null for every other picture and every old recording.</summary>
public sealed record RecordingShot(string File, string What, string Abs, string? Opened = null, string? OpenedState = null);

public sealed class RecordingEvent
{
    public long T { get; init; }
    /// <summary>The recorder's 1-based event number (`n`), null in sessions recorded before it existed.</summary>
    public long? N { get; init; }
    public string Type { get; init; } = "";
    public string? Doc { get; init; }
    public JsonElement Raw { get; init; }

    /// <summary>The `opened.palette` of a `shot` event: the palette its picture shows opening; null when the field is missing or has no name (old recordings, other events).</summary>
    public string? OpenedPalette =>
        Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("opened", out var o) && o.ValueKind == JsonValueKind.Object && o.TryGetProperty("palette", out var p) && p.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.GetString()) ? p.GetString()!.Trim() : null;

    /// <summary>The `opened.state` of a `shot` event: "rolled" or "anchored" when the palette it shows opening is in Auto-hide state, else null.</summary>
    public string? OpenedState =>
        Raw.ValueKind == JsonValueKind.Object && Raw.TryGetProperty("opened", out var o) && o.ValueKind == JsonValueKind.Object && o.TryGetProperty("state", out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is "rolled" or "anchored" ? p.GetString() : null;

    public string? Str(string key) => Raw.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}

public sealed class RecordingAnswer
{
    public string Kind { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Message { get; init; }
    public string? Keyword { get; init; }
    /// <summary>The prompt's options as the recorder wrote them (`keywords`), else empty: then they are parsed from the message.</summary>
    public List<string> Options { get; init; } = new();

    static readonly System.Text.RegularExpressions.Regex Bracket = Rx.Create(@"\[([^\]]*)\]", System.Text.RegularExpressions.RegexOptions.Compiled, TimeSpan.FromSeconds(2));

    /// <summary>The prompt's keyword options: the recorded list, else the bracketed part of the message ("[3P/2P/Ttr (tan tan radius)]" -> 3P, 2P, Ttr).</summary>
    public IEnumerable<string> KeywordOptions()
    {
        if (Options.Count > 0) return Options;
        var list = new List<string>();
        if (Message == null) return list;
        foreach (System.Text.RegularExpressions.Match m in Bracket.Matches(Message))
            foreach (var part in m.Groups[1].Value.Split('/'))
            {
                var w = part.Trim().Split(' ', '(')[0];
                if (w.Length > 0) list.Add(w);
            }
        return list;
    }

    /// <summary>True for a Keyword result whose keyword is not one of the prompt's options (case-insensitive, or a unique prefix as AutoCAD
    /// accepts): then the tester typed a value at a prompt that also takes keywords (CIRCLE radius given "20").</summary>
    public bool IsTypedInput
    {
        get
        {
            if (Status != "Keyword" || string.IsNullOrEmpty(Keyword)) return false;
            if (Kind == "string") return true; // a text prompt has no options: whatever came back was typed (seen with spaces in R25.1)
            var opts = KeywordOptions().ToList();
            if (opts.Count == 0) return false; // options unknown: keep the recorder's word
            if (opts.Any(o => string.Equals(o, Keyword, StringComparison.OrdinalIgnoreCase))) return false;
            return !opts.Any(o => o.StartsWith(Keyword, StringComparison.OrdinalIgnoreCase));
        }
    }
    public JsonElement? Value { get; init; }
    /// <summary>Recorder's flag: true = a click/key press led to it, false = mouse-move noise, null = not recorded.</summary>
    public bool? Input { get; init; }
    /// <summary>"mouse" (a pick) or "keys" (typed, then Enter) for an `input: true` result; null in older sessions.</summary>
    public string? By { get; init; }
    /// <summary>The points that gave a distance or angle (`picks`, additive), in order, each by mouse or keys. Null = the field is absent (0.6.26 and older); empty = the recorder saw no point, a number was typed.</summary>
    public IReadOnlyList<Retrace.Engine.Emit.PickedPoint>? Picks { get; init; }
    /// <summary>Time of the result (ms since the session started).</summary>
    public long T { get; init; }
    /// <summary>Recorder's number of the Prompting event this result belongs to (nesting detection), null if not recorded.</summary>
    public long? Seq { get; init; }
    /// <summary>Screenshots taken for this prompt event.</summary>
    public List<RecordingShot> Shots { get; } = new();

    /// <summary>Short human text for the value: "(10, 20)", "3 objects (LINE, CIRCLE) by Window", "Enter", "[Close]".</summary>
    public string Describe()
    {
        switch (Status)
        {
            case "None": return "Enter";
            case "Cancel": return "Esc (cancelled)";
            case "Keyword": return IsTypedInput ? $"typed \"{Keyword}\"" : $"keyword [{Keyword}]";
            case "OK": break;
            default: return Status;
        }
        if (Value is not { } v) return "(no value)";
        if (Kind is "distance" or "angle" && v.ValueKind == JsonValueKind.Number && Retrace.Engine.Emit.PickWording.Action(Kind, v.GetDouble(), By, Picks) is { } given) return given;   // the same rule as every writer
        switch (Kind)
        {
            case "point" or "corner":
                if (v.ValueKind != JsonValueKind.Array) break;
                return "(" + string.Join(", ", v.EnumerateArray().Select(x => Num(x.GetDouble()))) + ")";
            case "distance" or "double": return Num(v.GetDouble());
            case "angle": return Num(v.GetDouble() * 180.0 / Math.PI) + " deg";
            case "integer": return v.GetInt64().ToString(CultureInfo.InvariantCulture);
            case "string": return $"\"{v.GetString()}\"";
            case "entity" or "nestedEntity":
                return $"{S(v, "dxf") ?? "entity"} (handle {S(v, "handle")})";
            case "selection":
            {
                var n = v.TryGetProperty("count", out var c) ? c.GetInt32() : 0;
                var kinds = v.TryGetProperty("dxf", out var d) && d.ValueKind == JsonValueKind.Array
                    ? d.EnumerateArray().Select(x => x.GetString() ?? "?").GroupBy(x => x).OrderByDescending(g => g.Count()).Take(4).Select(g => g.Key).ToList()
                    : new List<string>();
                var method = S(v, "method");
                return $"{n} object{(n == 1 ? "" : "s")}" + (kinds.Count > 0 ? $" ({string.Join(", ", kinds)})" : "") + (method != null ? $" by {method}" : "");
            }
        }
        return v.ToString();
    }

    static string? S(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static string Num(double d) => Math.Round(d, 4).ToString("0.####", CultureInfo.InvariantCulture);
}

/// <summary>Drawing digest recorded by RETRACERECORD (`state` event) and RETRACEMARK (`mark.state`): see the schema doc.</summary>
public sealed class RecordingState
{
    public int Count { get; init; }
    public SortedDictionary<string, int> ByType { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, int> ByLayer { get; } = new(StringComparer.Ordinal);
    public List<string> Layers { get; } = new();
    public string Hash { get; init; } = "";
    /// <summary>Digest key rules ("v"; missing = 1).</summary>
    public int Version { get; init; } = 1;

    public static RecordingState? From(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        var s = new RecordingState { Count = e.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : 0, Hash = Str(e, "hash") ?? "",
            Version = e.TryGetProperty("v", out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 1 };
        Fill(e, "byType", s.ByType);
        Fill(e, "byLayer", s.ByLayer);
        if (e.TryGetProperty("layers", out var l) && l.ValueKind == JsonValueKind.Array)
            s.Layers.AddRange(l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!));
        return s;
    }

    static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static void Fill(JsonElement e, string key, SortedDictionary<string, int> into)
    {
        if (!e.TryGetProperty(key, out var o) || o.ValueKind != JsonValueKind.Object) return;
        foreach (var p in o.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.Number) into[p.Name] = p.Value.GetInt32();
    }

    /// <summary>"drawing: 2 LINE, 1 CIRCLE; layers: 0, DIM" ("drawing: empty; layers: 0").</summary>
    public string Summary()
    {
        var types = ByType.Count == 0 ? "empty" : string.Join(", ", ByType.OrderByDescending(t => t.Value).ThenBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Value} {t.Key}"));
        return $"drawing: {types}; layers: {(Layers.Count == 0 ? "-" : string.Join(", ", Layers))}";
    }
}

/// <summary>A dialog field that changed while the dialog was open. Kind: edit | check | radio | combo | list | slider | tree. Tab: the tab it is on ("Lines", "Fit › Text placement"), "" for none.</summary>
public sealed record RecordingDialogValue(string Label, string Kind, string Before, string After, string Tab = "", IReadOnlyList<Retrace.Core.ListItem>? Items = null, string? Words = null);

/// <summary>A push button (not OK / Cancel) clicked in a dialog (a `dialog_click` event): the fields changed since the dialog opened or since the click before,
/// and the dialogs the click opened. A nested dialog is part of the click that opened it, not a step of its own.</summary>
public sealed class RecordingDialogClick
{
    public string Button { get; init; } = "";
    /// <summary>"click" or "dblclick" (a double-click on a tree item: <see cref="Path"/> in the tree <see cref="TreeLabel"/>).</summary>
    public string Kind { get; init; } = Retrace.Core.DialogClickKinds.Click;
    public string Path { get; init; } = "";
    public string TreeLabel { get; init; } = "";
    public long T { get; init; }
    /// <summary>The tab the click was made on, "" for none or not recorded.</summary>
    public string Tab { get; init; } = "";
    /// <summary>A context menu choice instead of a button (`context_menu` with `for`): <see cref="Button"/> is then the menu path.</summary>
    public Retrace.Core.MenuChoice? Menu { get; init; }
    public List<RecordingDialogValue> Values { get; } = new();
    /// <summary>The fields that did not change, with their value when the button was pressed (`state` of the event); empty for a recording from before it. Only its selections are worded (<see cref="Retrace.Core.DialogState.Selected"/>).</summary>
    public List<Retrace.Core.FieldChange> FieldState { get; } = new();
    /// <summary>The pictures of this click (what "dialog-click"): the dialog as it was when the button was pressed, or once it had settled after it.</summary>
    public List<RecordingShot> Shots { get; } = new();
    /// <summary>The dialogs this click opened, in order (steps of kind "dialog" that are not in <see cref="RecordingSession.Steps"/>).</summary>
    public List<RecordingStep> Nested { get; } = new();
}

/// <summary>A click on a tree item, a list item or a list box item in a dialog (a `dialog_pick` event): not a step of the replay (the value it set is in the `fields` of the next click or of the
/// dialog's close); it only carries the picture of the dialog as it looked once the click had settled. <see cref="Kind"/>: tree | listview | list.</summary>
public sealed class RecordingDialogPick
{
    public string Kind { get; init; } = "";
    public string Label { get; init; } = "";
    /// <summary>The item's text; for a tree its path (`Root › Child`).</summary>
    public string Item { get; init; } = "";
    /// <summary>The 1-based row of a list view / list box item (0 = not recorded); names the item when its text could not be read.</summary>
    public int Row { get; init; }
    public long T { get; init; }
    public List<RecordingShot> Shots { get; } = new();
}

/// <summary>One thing the tester did: a ribbon click, a typed command, a dialog, a checkpoint note...</summary>
public sealed class RecordingStep
{
    /// <summary>ribbon | command | lisp | dialog | palette | statusbar | mark | doc. A palette step: <see cref="DialogTitle"/> is the palette (its tab in the
    /// palette set), <see cref="Panel"/> the palette set, <see cref="Text"/> the button clicked (null: values only), <see cref="Values"/> what changed.</summary>
    public string Kind { get; init; } = "";
    public long T { get; init; }
    // ribbon
    public string? ItemId { get; set; }
    public string? Text { get; set; }
    /// <summary>statusbar: the item that was clicked (event `statusbar_click`); <see cref="Text"/> is its label. The command it started is <see cref="Command"/>; a dialog it opened is the dialog step after it.</summary>
    public Retrace.Core.StatusBarClick? StatusBar { get; set; }
    /// <summary>dialog: the command its OK started (origin `dialog`), shown under the dialog's step.</summary>
    public string? StartsCommand { get; set; }
    /// <summary>ribbon: a LISP run the click started is part of this step (<see cref="Lisp"/> is its first line); it has no step of its own.</summary>
    public bool LispClick { get; set; }
    /// <summary>A click on an add-in's status bar item made while this command or LISP ran (time, wording): shown inline among its answers.</summary>
    public List<(long T, string Text)> InlineStatusClicks { get; } = new();
    /// <summary>Transparent commands (`'ZOOM`) a person typed at the prompt of this step's LISP: not the LISP's answers, left out of the replay (a view change does not change the drawing).</summary>
    public List<string> TransparentCommands { get; } = new();
    /// <summary>Transparent commands typed at the LISP's prompt that do more than change the view (`'-LAYER`, `'SETVAR`): the replay stops for a person at this step; the person does them at that prompt.</summary>
    public List<string> TransparentOther { get; } = new();
    /// <summary>LISP step: ribbon clicks that are not view-only the person made while the LISP waited, with an answer of the LISP after them (`Tab > Panel > Text`). The replay does them after the whole LISP: only a note, the order is not changed (<see cref="Retrace.Core.LispRuns.ClickedBetweenNote"/>).</summary>
    public List<string> ClickedBetween { get; } = new();
    /// <summary>palette: "click" or "dblclick" (a double-click on a tree item: <see cref="ClickPath"/> in <see cref="ClickTreeLabel"/>; <see cref="Text"/> is the item's text).</summary>
    public string ClickKind { get; set; } = Retrace.Core.DialogClickKinds.Click;
    public string ClickPath { get; set; } = "";
    public string ClickTreeLabel { get; set; } = "";
    /// <summary>palette: `index` and `legacyIndex` of the click (an image's place), and what a list view / point click holds.</summary>
    public int ClickIndex { get; set; } = 1;
    public int ClickLegacyIndex { get; set; }
    public Retrace.Core.PaletteHit? Hit { get; set; }
    public string? Tab { get; set; }
    /// <summary>The recorder's tab id ("ACAD.ID_TabHome"): tells apart tabs with the same title.</summary>
    public string? TabId { get; set; }
    public string? Panel { get; set; }
    public string? Macro { get; set; }
    public string? ItemType { get; set; }
    /// <summary>Ribbon click: `bar` of the event, "qat" when the button was in the Quick Access Toolbar; null for the ribbon and for every old recording.</summary>
    public string? Bar { get; set; }
    // command / lisp
    public string? Command { get; set; }
    public string? Lisp { get; set; }
    public string Outcome { get; set; } = "";       // "", cancelled, failed, unknown
    public List<string> Commands { get; } = new();  // every command this step started (ribbon macros can start several)
    public List<RecordingAnswer> Answers { get; } = new();
    // dialog
    public string? DialogTitle { get; set; }
    public string? WindowClass { get; set; }
    public bool OpenedByPrevious { get; set; }
    /// <summary>dialog: the command step that was running when it opened (DRAWGRID's options dialog). Pages show the dialog inside that step,
    /// between the answers given before and after it opened; it stays a step of its own here for replay and ingest.</summary>
    public RecordingStep? OpenedIn { get; set; }
    /// <summary>dialog: the fields the person changed (from the `dialog_values` event). Empty with <see cref="ValuesRead"/> null = not recorded.</summary>
    public List<RecordingDialogValue> Values { get; } = new();
    /// <summary>dialog: how many fields the recorder could read, null if the session has no `dialog_values` event for this dialog.</summary>
    public int? ValuesRead { get; set; }
    /// <summary>dialog: "ok" / "cancel" as the person closed it, "click" when its last click closed it (the `dialog_values` event's `closedWith`); null = not recorded.</summary>
    public string? ClosedWith { get; set; }
    /// <summary>dialog: when it closed (the time of its `dialog_values`), -1 = not known. A nested dialog of the same click opens within a window after it.</summary>
    public long ClosedT { get; set; } = -1;
    /// <summary>dialog: the push buttons clicked in it, in order; <see cref="Values"/> then holds the changes made after the last click. Empty when the
    /// recording has no `dialog_click` event for this dialog.</summary>
    public List<RecordingDialogClick> Clicks { get; } = new();
    /// <summary>dialog: the tree / list items clicked in it that have a picture (`dialog_pick`), in order. Empty for a recording from before they were recorded.</summary>
    public List<RecordingDialogPick> Picks { get; } = new();
    /// <summary>command / ribbon / lisp: dialogs opened while it ran (see <see cref="OpenedIn"/>).</summary>
    public List<RecordingStep> InnerDialogs { get; } = new();
    /// <summary>palette: what was done in a native palette (AutoCAD's own, such as the Project Manager); null for .NET palettes.</summary>
    public NativeAction? Native { get; set; }
    /// <summary>palette: the context menu choice that ended the step (`context_menu`); <see cref="Text"/> is then the menu path.</summary>
    public Retrace.Core.MenuChoice? Menu { get; set; }
    /// <summary>palette (native): the drawing its double-click opened (full path), or null.</summary>
    public string? OpensDrawing { get; set; }
    // mark / doc
    public string? Note { get; set; }
    /// <summary>mark: what the checkpoint shortcut found at the cursor (`near`), or null.</summary>
    public string? Description { get; set; }
    /// <summary>mark: the event's `n` (what a rename refers to); null in recordings without event numbers.</summary>
    public long? N { get; init; }
    /// <summary>mark: the drawing state at the checkpoint (null in sessions recorded before checkpoints carried state).</summary>
    public RecordingState? State { get; set; }
    /// <summary>mark: the behaviors the checkpoint verifies (`checks`, schema 3), or null (older recording).</summary>
    public Retrace.Core.BehaviorChecks? Checks { get; set; }
    // set by the joiner
    public JoinResult? Join { get; set; }
    public FormMatch? Form { get; set; }
    /// <summary>Screenshots for the ribbon click, command start, dialog or checkpoint.</summary>
    public List<RecordingShot> Shots { get; } = new();
    /// <summary>Screenshots for the end (or cancel) of the command.</summary>
    public List<RecordingShot> EndShots { get; } = new();
}

public sealed class RecordingSession
{
    public string Name { get; init; } = "";
    public string File { get; init; } = "";
    public Dictionary<string, JsonElement> Header { get; } = new();
    public List<RecordingEvent> Events { get; } = new();
    public List<RecordingStep> Steps { get; } = new();
    public long DurationMs => Events.Count == 0 ? 0 : Events[^1].T;
    public int BadLines { get; set; }
    /// <summary>Drawing state right after RETRACERECORD (the first `state` event), if recorded.</summary>
    public RecordingState? InitialState { get; set; }
    public string Slug { get; set; } = "";

    public string? HeaderStr(string k) => Header.TryGetValue(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;
}

public static class RecordingReader
{
    /// <summary>The folder that holds the recording's test folder (the tests folder), "" when the recording's path says nothing.</summary>
    static string TestsFolderOf(string? recordingFile)
    {
        try { return string.IsNullOrEmpty(recordingFile) ? "" : Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(recordingFile))) ?? ""; }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return ""; }
    }

    static bool IsOwnRibbon(string? id, string? tabId) =>
        OwnCommands.IsOwnTab(tabId) || OwnCommands.IsOwnCommand(id);

    static readonly System.Text.RegularExpressions.Regex TypeName = Rx.Create(@"^[A-Za-z_]\w*(\.[A-Za-z_]\w*)+$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Null for no macro, including a .NET type name that older recorders wrote for buttons that run code (Samples tab).</summary>
    static string? CleanMacro(string? macro) => string.IsNullOrWhiteSpace(macro) || TypeName.IsMatch(macro.Trim()) ? null : macro;

    /// <summary>The recordings for the given paths: each is a recording.jsonl, a test folder, or a tests folder (searched one level down for `*\recording.jsonl`).</summary>
    public static List<string> Expand(IEnumerable<string> inputs)
    {
        var files = new List<string>();
        foreach (var i in inputs)
        {
            if (Directory.Exists(i)) files.AddRange(TestFolders.FindAll(i));
            else if (File.Exists(i))
            {
                if (!TestFolders.IsRecording(i)) throw new FileNotFoundException($"not a recording (expected {TestFolders.RecordingFile} in a test folder): {i}");
                files.Add(i);
            }
            else throw new FileNotFoundException($"not a recording or folder: {i}");
        }
        return files.Distinct().ToList();
    }

    public static RecordingSession Load(string path)
    {
        // a recording is named after its test folder ("2026-10-10_0243_dtest")
        var name = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(path)) ?? "").Name;
        var s = new RecordingSession { Name = name, File = path };
        // a recording being written is open for writing (FileShare.Read in SessionWriter): open with ReadWrite so reading it does not fail
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var sr = new StreamReader(fs);
        string? line;
        while ((line = sr.ReadLine()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var root = JsonDocument.Parse(line).RootElement.Clone();
                if (root.ValueKind != JsonValueKind.Object) { s.BadLines++; continue; }
                var type = root.TryGetProperty("type", out var tv) && tv.ValueKind == JsonValueKind.String ? tv.GetString() ?? "" : "";
                if (type == "header")
                {
                    foreach (var p in root.EnumerateObject()) s.Header[p.Name] = p.Value.Clone();
                    continue;
                }
                s.Events.Add(new RecordingEvent
                {
                    T = root.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetInt64() : 0,
                    N = root.TryGetProperty("n", out var nv) && nv.ValueKind == JsonValueKind.Number && nv.TryGetInt64(out var nl) ? nl : null,
                    Type = type,
                    Doc = root.TryGetProperty("doc", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null,
                    Raw = root,
                });
            }
            catch (JsonException) { s.BadLines++; } // a crash can leave a torn last line
        }
        BuildSteps(s);
        return s;
    }

    /// <summary>Window within which a command that starts after a ribbon click is attributed to that click.</summary>
    public const long RibbonAttributionMs = 2000;

    /// <summary>AutoCAD's security prompt ("Security - Unsigned Executable File" and the like, or "File Loading - Security Concern"): a person's
    /// decision to load an untrusted dll or LISP file, not a step of the test. Same rule as the plugin's SecurityPrompt.IsTitle.</summary>
    public static bool IsSecurityPrompt(string? title)
    {
        if (string.IsNullOrWhiteSpace(title)) return false;
        var t = title.Trim();
        return t.StartsWith("Security - ", StringComparison.OrdinalIgnoreCase) || t.Equals("File Loading - Security Concern", StringComparison.OrdinalIgnoreCase)
            || t.EndsWith("Not in Trusted Folder", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Removes the current dialog step if it is a security prompt (from the steps and from the command that opened it); true if it did.</summary>
    static bool DropSecurityPrompt(RecordingSession s, ref RecordingStep? modal, Dictionary<long, RecordingStep> modalByN)
    {
        // a standard task dialog only (#32770; no class recorded: the title decides), so a plugin dialog titled "Security - Settings" stays a step
        if (modal == null || !IsSecurityPrompt(modal.DialogTitle) || !(string.IsNullOrEmpty(modal.WindowClass) || modal.WindowClass == "#32770")) return false;
        s.Steps.Remove(modal);
        var dropped = modal;
        foreach (var k in modalByN.Where(kv => kv.Value == dropped).Select(kv => kv.Key).ToList()) modalByN.Remove(k);
        modal.OpenedIn?.InnerDialogs.Remove(modal);
        modal = null;
        return true;
    }

    /// <summary>The changed fields of a `fields` array (`dialog_values`, `dialog_click`) added to <paramref name="into"/>; anything but an array of objects adds none.</summary>
    static void AddValues(List<RecordingDialogValue> into, JsonElement fields, JsonElement? ev = null) =>
        // a field with no label of its own that the recording tells the place of is named by where it is (the event's `state` and `fields` tell the page), in the order the person changed them (Core/FieldWords). The
        // label stays what the recording says (a pick is paired with the value it explains by it), and a recording without places is worded as it always was: the words are only a separate display text.
        into.AddRange(Retrace.Core.FieldWords.Prepare(Retrace.Core.DialogNesting.FieldsOf(fields), ev is { } e ? Retrace.Core.DialogState.OfEvent(e) : null)
            .Select(f => new RecordingDialogValue(f.Label, f.Kind, f.Before, f.After, Retrace.Core.FillMatcher.TabOfChange(f), f.Items, f.Place != null ? f.Words : null)));

    public static void BuildSteps(RecordingSession s)
    {
        RecordingStep? cur = null;
        RecordingStep? lastRibbon = null;
        bool ribbonConsumed = true;
        int depth = 0;
        bool inLisp = false;
        int lispDepth = 0;   // the same rule as Core/Plan.Build: what a LISP does until its lisp_end belongs to the step that started it
        bool transparentOpen = false;   // a transparent command typed at a LISP's prompt is open (Core/Plan.Build): it and its answers are not the LISP's
        var pendingClicks = new List<string>();   // ribbon clicks (not view-only) made while a LISP run waited: they go to the run's step when one of its answers follows (Core/Plan.Build)
        RecordingStep? lispOwner = null;   // the step that started the open LISP run: the person's answers inside it are its answers, whatever click came between (Core/Plan.Build's lispStep)
        RecordingStep? modal = null;
        RecordingStep? palette = null;   // the last palette step: a click right after its values joins it
        var modalByN = new Dictionary<long, RecordingStep>();   // event n of modal_enter / modal_title -> its dialog step
        var nativeByN = new Dictionary<long, RecordingStep>();  // event n of native_select -> its step (a native_value names the entry later)
        var nativeDialogs = new HashSet<RecordingStep>();   // dialog steps opened right after a native palette action
        string? firstDoc = null, lastDoc = null;
        var targets = new Dictionary<long, List<RecordingShot>>();
        List<RecordingShot>? clickShots = null;   // the pictures list of the dialog click / pick the current event wrote
        var startup = DrawingOpen.StartupEvents(s.Events.Select(x => x.Raw));   // LISP AutoCAD ran by itself while a drawing opened: not steps
        // the same rule as the replay's plan (Core/Plan.ScriptChain): a ribbon click whose LISP runs a SCRIPT file owns the commands the script types, so steps.md and the replay number the steps alike
        bool hasInputFlags = Retrace.Core.Plan.HasInputFlags(s.Events.Select(x => x.Raw));
        var collapsed = Retrace.Core.DragRuns.Collapse(s.Events.Select(x => x.Raw).ToList());   // a drag (jig) is one answer, not one per sample: the plan's rule
        var windowless = Retrace.Core.MainWindowModal.Windowless(collapsed);   // modal states with no dialog window (the main window in front): not dialog steps
        var chains = Retrace.Core.Plan.ScriptChain(collapsed, startup);
        var ribbonAt = new Dictionary<int, RecordingStep>();
        var lispEnds = Retrace.Core.LispRuns.EndsBefore(collapsed, startup);   // events before which a LISP run whose lisp_end never came is over (the plan's rule)
        int idx = -1;
        bool ownedEvent = false;
        foreach (var e in s.Events)
        {
            idx++;
            ownedEvent = false;
            clickShots = null;
            if (lispDepth > 0 && lispEnds.Contains(idx)) { lispDepth = 0; inLisp = false; pendingClicks.Clear(); if (transparentOpen) { transparentOpen = false; depth = 0; } }
            if (e.N is { } en && startup.Contains(en)) continue;
            if (collapsed[idx].TryGetProperty("type", out var collapsedType) && collapsedType.GetString() == Retrace.Core.DragRuns.DroppedType) continue;   // a drag sample that is not the answer
            if (windowless.Contains(idx)) continue;   // a modal state with no dialog window: not a dialog step
            if (chains.TryGetValue(idx, out var chainOwner) && ribbonAt.TryGetValue(chainOwner, out var chainStep))
            {
                // an event of the click's chain: the ribbon step owns it; only an answer a person gave is kept (the script gives the rest again)
                cur = chainStep; ownedEvent = true;
                if (chainStep.Kind == "ribbon") { lastRibbon = chainStep; ribbonConsumed = true; }
                if (e.Type == "lisp_start" && chainStep.Kind == "ribbon") chainStep.Lisp ??= e.Str("firstLine");
                // an answer a person gave is kept (the "prompt" case below); the script's own prompts are not
                if (e.Type == "prompt" && !Retrace.Core.Plan.IsPersonPrompt(collapsed[idx], hasInputFlags)) continue;
                if (e.Type is "doc_created" or "doc_active" or "doc_closing") continue;   // a drawing the script opened or closed: not a step
                // the rest flows on with the usual bookkeeping (depth, inLisp, a cancelled or failed command, a dialog opened inside it), but makes no step of its own
            }
            RecordingAnswer? added = null;
            switch (e.Type)
            {
                case "ribbon":
                    if (IsOwnRibbon(e.Str("id"), e.Str("tabId"))) break;   // a click on Retrace' own Stop / Checkpoint is not a step
                    cur = lastRibbon = new RecordingStep
                    {
                        Kind = "ribbon", T = e.T, ItemId = e.Str("id"), Text = e.Str("text") ?? e.Str("name"), Tab = e.Str("tab"), TabId = e.Str("tabId"), Panel = e.Str("panel"),
                        Macro = CleanMacro(e.Str("macro")), ItemType = e.Str("itemType"), Bar = e.Str("bar"),
                    };
                    ribbonConsumed = false;
                    ribbonAt[idx] = cur;
                    s.Steps.Add(cur);
                    if (lispDepth > 0 && lispOwner != null && !ownedEvent && !Retrace.Core.LispRuns.IsViewOnlyClick(cur.Macro)) pendingClicks.Add(Retrace.Core.LispRuns.ClickLabel(cur.Tab, cur.Panel, e.Str("text") ?? e.Str("id") ?? "?"));
                    break;
                case "statusbar_click":
                {
                    if (Retrace.Core.StatusBarClick.From(e.Raw) is not { } sbc) break;
                    if ((depth > 0 || inLisp) && cur != null) { cur.InlineStatusClicks.Add((e.T, Retrace.Core.StatusBarWording.Phrase(sbc, x => $"**{Retrace.Engine.Util.Md.Cell(x)}**"))); break; }   // inside a running command: part of that step
                    cur = new RecordingStep { Kind = "statusbar", T = e.T, N = e.N, StatusBar = sbc, Text = sbc.Label };
                    s.Steps.Add(cur);
                    break;
                }
                case "cmd_start":
                {
                    var cmd = e.Str("command") ?? "?";
                    if (ownedEvent) { depth++; break; }   // a command of the click's script chain: the ribbon step owns it
                    if (OwnCommands.IsOwnCommand(cmd)) { if (depth++ == 0) cur = null; break; }   // the tool's own commands are never a step (documents do not name them), and their prompts belong to no step (Plan.Build does the same)
                    if (depth == 0 && lispDepth > 0 && Retrace.Core.LispRuns.IsTransparent(collapsed[idx]) && cur != null && e.Str("origin") is not ("ribbon" or "palette" or "statusbar" or "dialog")) { depth++; transparentOpen = true; (Retrace.Core.LispRuns.IsViewCommand(cmd) ? cur.TransparentCommands : cur.TransparentOther).Add(cmd); break; }   // typed by the person at the LISP's prompt: not the LISP's (the plan's rule)
                    if (depth++ > 0 || lispDepth > 0) { (lispDepth > 0 && lispOwner != null ? lispOwner : cur)?.Commands.Add(cmd); break; } // nested / transparent command, or one a LISP runs: belongs to the running step
                    // AutoCAD reports some commands (UNITS) as unknown a moment before it runs them: drop that step (same command: CommandName.Same, the replay's rule)
                    if (s.Steps.Count > 0 && s.Steps[^1] is { Kind: "command", Outcome: "unknown" } unk && e.T - unk.T <= 1000
                        && CommandName.Same(unk.Command, cmd)) s.Steps.RemoveAt(s.Steps.Count - 1);
                    // origin: trust the recorder if it wrote one, else derive it (ribbon click <= 2 s before and macro mentions the command)
                    var origin = e.Str("origin") ?? (!ribbonConsumed && lastRibbon != null && e.T - lastRibbon.T <= RibbonAttributionMs && MacroMentions(lastRibbon.Macro, cmd) ? "ribbon" : "typed/other");
                    // built-in buttons carry no macro and older recorders then wrote "typed/other": a command within 1 s is the click's
                    if (origin != "ribbon" && !ribbonConsumed && lastRibbon is { Macro: null } && e.T - lastRibbon.T <= 1000) origin = "ribbon";
                    // a palette button that runs a command (SendStringToExecute): the command and its answers are part of the palette step
                    if (origin == "palette" && palette is { Command: null, Text: not null } && s.Steps.Count > 0 && ReferenceEquals(s.Steps[^1], palette))
                    {
                        palette.Command = cmd;
                        palette.Commands.Add(cmd);
                        cur = palette;
                    }
                    else if (origin == "dialog" && s.Steps.Count > 0 && s.Steps[^1] is { Kind: "dialog" } dlgStep)
                    {
                        dlgStep.StartsCommand = cmd;   // started by the OK of a dialog a status bar click opened: no step of its own
                        cur = new RecordingStep { Kind = "command", T = e.T, Command = cmd };
                    }
                    else if (origin == "statusbar" && s.Steps.Count > 0 && s.Steps[^1] is { Kind: "statusbar", Command: null } sbStep)
                    {
                        sbStep.Command = cmd;
                        sbStep.Commands.Add(cmd);
                        cur = sbStep;
                    }
                    else if (origin == "ribbon" && lastRibbon != null)
                    {
                        ribbonConsumed = true;
                        lastRibbon.Command ??= cmd;
                        lastRibbon.Commands.Add(cmd);
                        cur = lastRibbon;
                    }
                    else
                    {
                        cur = new RecordingStep { Kind = "command", T = e.T, Command = cmd };
                        cur.Commands.Add(cmd);
                        s.Steps.Add(cur);
                    }
                    break;
                }
                case "cmd_end": if (depth > 0 && --depth == 0) transparentOpen = false; break;
                case "cmd_cancel": if (depth > 0 && --depth == 0 && transparentOpen) { transparentOpen = false; break; } if (cur != null) cur.Outcome = "cancelled"; break;
                case "cmd_fail": if (depth > 0 && --depth == 0 && transparentOpen) { transparentOpen = false; break; } if (cur != null) cur.Outcome = "failed"; break;
                case "cmd_unknown" when ownedEvent || OwnCommands.IsOwnCommand(e.Str("command")): break;
                case "cmd_unknown":
                    cur = new RecordingStep { Kind = "command", T = e.T, Command = e.Str("command"), Outcome = "unknown" };
                    s.Steps.Add(cur);
                    break;
                case "lisp_end" or "lisp_cancel":
                    if (!ownedEvent && lispDepth > 0) lispDepth--;
                    inLisp = lispDepth > 0;
                    if (lispDepth == 0) pendingClicks.Clear();
                    if (lispDepth == 0 && transparentOpen) { transparentOpen = false; depth = 0; }   // a transparent command whose end never came is over with the run
                    break;
                case "lisp_start" when ownedEvent: inLisp = true; break;
                case "lisp_start" when lispDepth > 0: lispDepth++; break;   // a LISP inside a LISP: part of it
                case "lisp_start" when lastRibbon is { LispClick: true } later && !ownedEvent && Retrace.Core.Plan.ClickTakesLaterLisp(true, s.Steps.Count > 0 && ReferenceEquals(s.Steps[^1], later), depth, lispDepth, e.T - later.T, later.Macro, e.Str("firstLine")):
                    inLisp = true; lispDepth = 1; cur = later; lispOwner = later; break;   // the macro's own call of the function it loaded
                case "lisp_start" when !ribbonConsumed && lastRibbon is { } clickOwner && !Retrace.Core.Plan.LispRunsScript(collapsed, idx) && Retrace.Core.Plan.ClickTakesLisp(true, s.Steps.Count > 0 && ReferenceEquals(s.Steps[^1], clickOwner), clickOwner.Command != null, clickOwner.LispClick, false, e.T - clickOwner.T, depth, clickOwner.Macro, e.Str("firstLine")):
                    // a LISP the click started, nothing between but noise: part of the click (the same rule as Core/Plan)
                    inLisp = true; lispDepth = 1; ribbonConsumed = true; cur = clickOwner; lispOwner = clickOwner;
                    clickOwner.LispClick = true; clickOwner.Lisp = e.Str("firstLine");
                    break;
                case "lisp_start":
                    inLisp = true;
                    cur = new RecordingStep { Kind = "lisp", T = e.T, Lisp = e.Str("firstLine") };
                    s.Steps.Add(cur);
                    if (depth == 0 && !Retrace.Core.Plan.LispRunsScript(collapsed, idx)) { lispDepth = 1; lispOwner = cur; }
                    break;
                case "prompt":
                {
                    // Outside any command or LISP: a prompt of the recorder's own commands (older sessions recorded the checkpoint note).
                    if (cur == null || (depth == 0 && !inLisp && !ownedEvent)) break;
                    if (transparentOpen) break;   // the transparent command's own prompts
                    // Free input at a prompt that also takes keywords (CIRCLE's "radius or [Diameter]" given 10) comes back as a
                    // Keyword result; AutoCAD then re-asks the same message as a different kind. One typed answer covers both.
                    if (lispDepth > 0 && hasInputFlags && !(collapsed[idx].TryGetProperty("input", out var lispInput) && lispInput.ValueKind == JsonValueKind.True)) break;   // the LISP's own input to the commands it runs is not the person's
                    var owner = lispDepth > 0 && lispOwner != null ? lispOwner : cur;
                    var prev = owner.Answers.Count > 0 ? owner.Answers[^1] : null;
                    if (prev is { Status: "Keyword" } && prev.Message == e.Str("message") && prev.Kind != e.Str("kind")) break;
                    owner.Answers.Add(added = new RecordingAnswer
                    {
                        Kind = e.Str("kind") ?? "?", Status = e.Str("status") ?? "?", Message = e.Str("message"), Keyword = e.Str("keyword"),
                        Options = e.Raw.TryGetProperty("keywords", out var kws) && kws.ValueKind == JsonValueKind.Array
                            ? kws.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : new(),
                        Value = e.Raw.TryGetProperty("value", out var v) ? v : null,
                        Input = collapsed[idx].TryGetProperty("input", out var inp) && inp.ValueKind is JsonValueKind.True or JsonValueKind.False ? inp.GetBoolean() : null,
                        Seq = e.Raw.TryGetProperty("seq", out var sq) && sq.ValueKind == JsonValueKind.Number ? sq.GetInt64() : null,
                        By = e.Str("by"),
                        Picks = Retrace.Engine.Emit.PickWording.Read(e.Raw),
                        T = e.T,
                    });
                    if (lispDepth > 0 && lispOwner != null && ReferenceEquals(owner, lispOwner) && pendingClicks.Count > 0) { foreach (var pc in pendingClicks) if (!owner.ClickedBetween.Contains(pc)) owner.ClickedBetween.Add(pc); pendingClicks.Clear(); }
                    break;
                }
                case "modal_enter":
                    // a window a native palette action opened: dropped at its dialog_values if it closed by itself (NativeAction.ModalMs)
                    bool afterNative = palette is { Native: not null } && s.Steps.Count > 0 && ReferenceEquals(s.Steps[^1], palette) && e.T - palette.T <= NativeAction.ModalMs;
                    modal = new RecordingStep { Kind = "dialog", T = e.T, DialogTitle = e.Str("title"), WindowClass = e.Str("windowClass"), OpenedByPrevious = cur != null };
                    s.Steps.Add(modal);
                    if (e.N is { } enterN) modalByN[enterN] = modal;
                    if (afterNative) nativeDialogs.Add(modal);
                    if (cur != null && (depth > 0 || inLisp)) { modal.OpenedIn = cur; cur.InnerDialogs.Add(modal); }
                    DropSecurityPrompt(s, ref modal, modalByN);
                    break;
                case "modal_title":
                    if (modal != null && !string.IsNullOrWhiteSpace(e.Str("title"))) { modal.DialogTitle = e.Str("title"); modal.WindowClass = e.Str("windowClass") ?? modal.WindowClass; }
                    if (modal != null && e.N is { } titleN) modalByN[titleN] = modal;
                    DropSecurityPrompt(s, ref modal, modalByN);
                    break;
                case "dialog_values":
                    if (e.Raw.TryGetProperty("for", out var forV) && forV.ValueKind == JsonValueKind.Number && forV.TryGetInt64(out var forN) && modalByN.TryGetValue(forN, out var vd))
                    {
                        if (nativeDialogs.Contains(vd) && NativeAction.ClosedByItself(e.Raw))   // "Updating...": not a step
                        {
                            s.Steps.Remove(vd);
                            vd.OpenedIn?.InnerDialogs.Remove(vd);
                            if (ReferenceEquals(modal, vd)) modal = null;
                            break;
                        }
                        vd.ClosedWith = e.Str("closedWith");
                        vd.ClosedT = e.T;
                        vd.ValuesRead = e.Raw.TryGetProperty("read", out var rd) && rd.ValueKind == JsonValueKind.Number && rd.TryGetInt32(out var rn) ? rn : 0;
                        vd.Values.Clear();
                        if (e.Raw.TryGetProperty("fields", out var fs)) AddValues(vd.Values, fs, e.Raw);
                        // a dialog that opened inside another one (`parent`) belongs to the click that opened it: not a step of its own
                        if (e.Raw.TryGetProperty("parent", out var parV) && parV.ValueKind == JsonValueKind.Number && parV.TryGetInt64(out var parN) && modalByN.TryGetValue(parN, out var outer)
                            && !ReferenceEquals(outer, vd) && outer.Clicks.Count > 0
                            && Retrace.Core.DialogNesting.Attach(outer.Clicks[^1].Nested, outer.Clicks[^1].T, vd, x => x.T, x => x.ClosedT))
                        {
                            s.Steps.Remove(vd);
                            vd.OpenedIn?.InnerDialogs.Remove(vd);
                            if (ReferenceEquals(modal, vd)) modal = outer;
                        }
                    }
                    break;
                case "modal_alias":
                    // an EnterModal that came late for a dialog tracked already (found by its window): its step is that dialog's, not a second one
                    if (e.Raw.TryGetProperty("for", out var aliasFor) && aliasFor.ValueKind == JsonValueKind.Number && aliasFor.TryGetInt64(out var dupN)
                        && e.Raw.TryGetProperty("of", out var aliasOf) && aliasOf.ValueKind == JsonValueKind.Number && aliasOf.TryGetInt64(out var ofN)
                        && Retrace.Core.DialogNesting.Alias(modalByN, dupN, ofN) is { } duplicate)
                    {
                        s.Steps.Remove(duplicate);
                        duplicate.OpenedIn?.InnerDialogs.Remove(duplicate);
                        if (ReferenceEquals(modal, duplicate)) modal = modalByN[ofN];
                    }
                    break;
                case "dialog_click":
                    if (e.Raw.TryGetProperty("for", out var clickFor) && clickFor.ValueKind == JsonValueKind.Number && clickFor.TryGetInt64(out var clickN) && modalByN.TryGetValue(clickN, out var clicked))
                    {
                        var click = new RecordingDialogClick { Button = e.Str("button") ?? "", Kind = Retrace.Core.DialogClickKinds.Of(e.Str("kind")), Path = e.Str("path") ?? "", TreeLabel = e.Str("treeLabel") ?? "", T = e.T, Tab = e.Str("tab") ?? "" };
                        if (e.Raw.TryGetProperty("fields", out var cfs)) AddValues(click.Values, cfs, e.Raw);
                        click.FieldState.AddRange(Retrace.Core.DialogState.OfEvent(e.Raw));
                        clicked.Clicks.Add(click);
                        clickShots = click.Shots;
                    }
                    break;
                case "dialog_pick":
                    if (e.Raw.TryGetProperty("for", out var pickFor) && pickFor.ValueKind == JsonValueKind.Number && pickFor.TryGetInt64(out var pickN) && modalByN.TryGetValue(pickN, out var picked))
                    {
                        var pick = new RecordingDialogPick { Kind = e.Str("kind") ?? "", Label = e.Str("label") ?? "", Item = e.Str("item") ?? "", Row = e.Raw.TryGetProperty("row", out var rowEl) && rowEl.ValueKind == JsonValueKind.Number && rowEl.TryGetInt32(out var rowN) ? rowN : 0, T = e.T };
                        picked.Picks.Add(pick);
                        clickShots = pick.Shots;
                    }
                    break;
                case "context_menu":
                {
                    if (Retrace.Core.MenuChoice.From(e.Raw) is not { } menu) break;
                    if (e.Raw.TryGetProperty("for", out var menuFor) && menuFor.ValueKind == JsonValueKind.Number && menuFor.TryGetInt64(out var menuN))
                    {
                        if (modalByN.TryGetValue(menuN, out var menuDialog))
                        {
                            var menuClick = new RecordingDialogClick { Button = menu.ButtonText, Menu = menu, T = e.T, Tab = e.Str("tab") ?? "" };
                            if (e.Raw.TryGetProperty("fields", out var mfs)) AddValues(menuClick.Values, mfs, e.Raw);
                            menuDialog.Clicks.Add(menuClick);
                        }
                        break;
                    }
                    var menuPalette = e.Str("palette"); var menuSet = e.Str("set");
                    bool joinMenu = palette != null && s.Steps.Count > 0 && ReferenceEquals(s.Steps[^1], palette) && palette.Native == null && palette.Text == null && palette.DialogTitle == menuPalette && palette.Panel == menuSet;
                    if (!joinMenu) { palette = new RecordingStep { Kind = "palette", T = e.T, N = e.N, DialogTitle = menuPalette, Panel = menuSet }; s.Steps.Add(palette); }
                    palette!.Menu = menu; palette.Text = menu.ButtonText;
                    if (e.Raw.TryGetProperty("fields", out var pmf)) AddValues(palette.Values, pmf, e.Raw);
                    break;
                }
                case "native_click":
                case "native_select":
                {
                    if (NativeAction.From(e.Raw) is not { } na) break;
                    var name = e.Str("palette");
                    // a double-click arrives as a click, then the double-click, on the same item: one step
                    if (na.Action == "dblclick" && palette is { Native: { Control: "tree", Action: "click" } prev } && s.Steps.Count > 0 && ReferenceEquals(s.Steps[^1], palette)
                        && prev.Path.SequenceEqual(na.Path) && palette.DialogTitle == name && e.T - palette.T <= 2000)
                    {
                        palette.Native = na; palette.Text = na.Target;
                        break;
                    }
                    palette = new RecordingStep { Kind = "palette", T = e.T, N = e.N, DialogTitle = name, Panel = e.Str("set"), Native = na, Text = na.Target };
                    s.Steps.Add(palette);
                    if (e.N is { } nn) nativeByN[nn] = palette;
                    break;
                }
                case "native_value":
                    if (e.Raw.TryGetProperty("for", out var nf) && nf.ValueKind == JsonValueKind.Number && nativeByN.TryGetValue(nf.GetInt64(), out var nsv) && nsv.Native != null && e.Str("value") is { } nval)
                    {
                        nsv.Native = nsv.Native with { Value = nval };
                        nsv.Text = nsv.Native.Target;
                    }
                    break;
                case "palette_values":
                case "palette_click":
                {
                    var name = e.Str("palette"); var set = e.Str("set");
                    // values and the click that applies them are one step: "make these changes, then click Draw box"
                    bool join = e.Type == "palette_click" && palette != null && s.Steps.Count > 0 && ReferenceEquals(s.Steps[^1], palette)
                                && palette.Text == null && palette.DialogTitle == name && palette.Panel == set;
                    if (!join) { palette = new RecordingStep { Kind = "palette", T = e.T, N = e.N, DialogTitle = name, Panel = set }; s.Steps.Add(palette); }
                    if (e.Type == "palette_click") { palette!.Text = e.Str("button"); palette.ClickKind = Retrace.Core.PaletteClickKinds.Of(e.Str("kind")); palette.Hit = Retrace.Core.PaletteHit.FromJson(e.Raw); palette.ClickIndex = e.Raw.TryGetProperty("index", out var cix) && cix.ValueKind == JsonValueKind.Number && cix.TryGetInt32(out var cin) ? cin : 1; palette.ClickLegacyIndex = e.Raw.TryGetProperty("legacyIndex", out var clx) && clx.ValueKind == JsonValueKind.Number && clx.TryGetInt32(out var cln) ? cln : 0; palette.ClickPath = e.Str("path") ?? ""; palette.ClickTreeLabel = e.Str("treeLabel") ?? ""; break; }
                    palette!.ValuesRead = e.Raw.TryGetProperty("read", out var prd) && prd.ValueKind == JsonValueKind.Number && prd.TryGetInt32(out var prn) ? prn : 0;
                    if (e.Raw.TryGetProperty("fields", out var pfs) && pfs.ValueKind == JsonValueKind.Array)
                        foreach (var f in pfs.EnumerateArray())
                        {
                            string S(string k) => f.ValueKind == JsonValueKind.Object && f.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                            palette.Values.Add(new RecordingDialogValue(S("label"), S("kind"), S("before"), S("after"), S("tab"), Retrace.Core.ListSelection.ItemsFromJson(f)));
                        }
                    break;
                }
                case "mark":
                    s.Steps.Add(new RecordingStep { Kind = "mark", T = e.T, N = e.N, Note = e.Str("note"), Description = e.Str("near"), State = e.Raw.TryGetProperty("state", out var ms) ? RecordingState.From(ms) : null,
                        Checks = e.Raw.TryGetProperty("checks", out var mc) ? Retrace.Core.BehaviorChecks.FromJson(mc) : null });
                    break;
                case "state": // the drawing as it was when recording started; not a step
                    if (s.InitialState == null && e.Raw.TryGetProperty("state", out var st0)) s.InitialState = RecordingState.From(st0);
                    break;
                case "doc_created":
                    // opened while no command ran (a palette such as AutoCAD Electrical's Project Manager, Explorer): replay opens this file
                    var opened = depth == 0 && !inLisp ? DrawingOpen.PathOf(e.Raw) : null;
                    // opened by double-clicking it in a native palette (the Project Manager): that step says so
                    if (opened != null && palette is { Native.Action: "dblclick", OpensDrawing: null } && s.Steps.Count > 0 && ReferenceEquals(s.Steps[^1], palette) && e.T - palette.T <= DrawingOpen.StartupMs)
                    {
                        palette.OpensDrawing = opened;
                        lastDoc = e.Doc;
                        break;
                    }
                    s.Steps.Add(new RecordingStep { Kind = "doc", T = e.T, Note = opened != null ? $"Open drawing {DocText.UnderTests(opened, TestsFolderOf(s.File))}" : $"New/opened drawing {e.Doc}", Text = opened != null ? e.Doc : null });
                    lastDoc = e.Doc;
                    break;
                case "doc_active":
                    firstDoc ??= e.Doc;
                    if (lastDoc != null && e.Doc != lastDoc && s.Steps.Count > 0) s.Steps.Add(new RecordingStep { Kind = "doc", T = e.T, Note = $"Switch to drawing {e.Doc}" });
                    lastDoc = e.Doc;
                    break;
            }
            // which list a later `shot` event for this event number goes to
            var tgt = e.Type switch
            {
                "dialog_click" or "dialog_pick" => clickShots,
                "ribbon" when IsOwnRibbon(e.Str("id"), e.Str("tabId")) => null,   // its picture is not a step's: it ends up in unused
                "statusbar_click" => cur?.Shots,
                "ribbon" or "cmd_start" or "cmd_unknown" or "lisp_start" => cur?.Shots,
                "cmd_end" or "cmd_cancel" or "cmd_fail" or "lisp_end" or "lisp_cancel" => cur?.EndShots,
                "prompt" => added?.Shots,
                "modal_enter" or "modal_title" => modal?.Shots,
                "palette_values" or "palette_click" or "context_menu" => palette?.Shots,
                "mark" => s.Steps.Count > 0 ? s.Steps[^1].Shots : null,
                _ => null,
            };
            if (e.N is { } num && tgt != null) targets[num] = tgt;
        }
        var dir = Path.GetDirectoryName(s.File) ?? "";
        foreach (var e in s.Events.Where(x => x.Type == "shot"))
        {
            var file = e.Str("file");
            if (string.IsNullOrWhiteSpace(file)) continue;
            if (!e.Raw.TryGetProperty("for", out var fv) || fv.ValueKind != JsonValueKind.Number || !fv.TryGetInt64(out var target)) continue;
            if (!targets.TryGetValue(target, out var list)) continue;
            var norm = file.Replace('\\', '/');
            list.Add(new RecordingShot(norm, e.Str("what") ?? "window", Path.Combine(dir, norm.Replace('/', Path.DirectorySeparatorChar)), e.OpenedPalette, e.OpenedState));
        }
        // a palette click's pictures are listed click first, then the palette close-up, whichever was written first (a message box the click opens delays the window picture until it is closed)
        foreach (var st in s.Steps.Where(x => x.Kind == "palette" && x.Shots.Count > 1))
        {
            var ordered = st.Shots.OrderBy(x => x.What == "palette" ? 1 : 0).ToList();   // OrderBy is stable
            st.Shots.Clear(); st.Shots.AddRange(ordered);
        }
        // In AutoCAD Electrical something requests a point on every mouse move while a command waits; the recorder flags
        // results that a click or key press led to. Where a step has such flags, the unflagged results are that noise.
        foreach (var st in s.Steps)
            if (st.Answers.Any(a => a.Input == true)) st.Answers.RemoveAll(a => a.Input == false);
        // A prompt nested inside the next one (GetCorner's inner point prompt) started later but ended first: higher seq. Drop it.
        foreach (var st in s.Steps)
            for (int i = st.Answers.Count - 2; i >= 0; i--)
                if (st.Answers[i].Seq is { } a && st.Answers[i + 1].Seq is { } b && a > b) st.Answers.RemoveAt(i);
    }

    /// <summary>True if the menu macro ("^C^C_line", "^C^C_-layer;m;") contains the command.</summary>
    public static bool MacroMentions(string? macro, string command)
    {
        if (string.IsNullOrEmpty(macro) || string.IsNullOrEmpty(command)) return false;
        return MacroCommands(macro).Contains(CommandName.Strip(command), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Command names in a macro: tokens split on ^C, ;, space, pause, parens.</summary>
    public static List<string> MacroCommands(string? macro)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(macro)) return list;
        var m = macro.Replace("^C", " ", StringComparison.OrdinalIgnoreCase).Replace(";", " ");
        foreach (var tok in m.Split(new[] { ' ', '\t', '\r', '\n', '(', ')', '"', '\\' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var t = CommandName.Strip(tok);
            if (t.Length > 0) list.Add(t);
        }
        return list;
    }

    /// <summary>The command a macro starts: its first token ("^C^C_line" -> LINE), or null.</summary>
    public static string? MacroCommand(string? macro) => MacroCommands(macro).FirstOrDefault()?.ToUpperInvariant();
}
