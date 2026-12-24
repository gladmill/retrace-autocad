using System.Text.Json;
using System.Text.Json.Serialization;

namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project).

/// <summary>
/// `settings.json` in the root folder (see <see cref="Paths"/>). A stored folder of "" means "use the default"; the
/// Tests / Captures / Docs properties give the effective path.
/// </summary>
public sealed class RetraceSettings
{
    /// <summary>The code, CUIX and DCL files the docs are built from.</summary>
    [JsonPropertyName("sourceFolder")] public string SourceFolder { get; set; } = "";
    /// <summary>Where the docs are written. "" = `docs` under the root.</summary>
    [JsonPropertyName("docsFolder")] public string DocsFolder { get; set; } = "";
    /// <summary>Where the recorded tests are kept. "" = `tests` under the root.</summary>
    [JsonPropertyName("testsFolder")] public string TestsFolder { get; set; } = "";
    /// <summary>Where the dialog captures are kept. "" = `captures` under the root.</summary>
    [JsonPropertyName("capturesFolder")] public string CapturesFolder { get; set; } = "";
    /// <summary>"" = the default editor (VS Code if found, else notepad.exe); else the program "Open in editor" starts in the guide palette.</summary>
    [JsonPropertyName("editorPath")] public string EditorPath { get; set; } = "";

    /// <summary>Take screenshots while recording (into the test folder's `screenshots\`). On by default.</summary>
    [JsonPropertyName("screenshots")] public bool Screenshots { get; set; } = true;

    /// <summary>Record which field values the user changed in a dialog (`dialog_values` events). On by default.</summary>
    [JsonPropertyName("dialogValues")] public bool DialogValues { get; set; } = true;

    /// <summary>RETRACERUN fills a dialog with the recorded values and closes it itself when it can (else a person does it). On by default.</summary>
    [JsonPropertyName("autoFillDialogs")] public bool AutoFillDialogs { get; set; } = true;

    /// <summary>Also write `steps.docx` (Word) next to steps.md when a recording is stopped. Off by default.</summary>
    [JsonPropertyName("exportDocx")] public bool ExportDocx { get; set; }

    /// <summary>Also write `steps.xlsx` (Excel) next to steps.md when a recording is stopped. Off by default.</summary>
    [JsonPropertyName("exportXlsx")] public bool ExportXlsx { get; set; }

    /// <summary>After RETRACESTOP, open the window that shows the checkpoints with their pictures, to rename them. On by default.</summary>
    [JsonPropertyName("reviewCheckpoints")] public bool ReviewCheckpoints { get; set; } = true;

    /// <summary>During a replay, open a rolled-up or auto-hidden palette before driving it (the mouse is moved over it, as a person would, and
    /// put back after), so the run can be watched. Off: the palette is driven while it stays hidden. Recording never moves the mouse. On by default.</summary>
    [JsonPropertyName("showDrivenUi")] public bool ShowDrivenUi { get; set; } = true;

    /// <summary>Tdoc run: before every picture, bring the UI of the step to the front (AutoCAD's window, the dialog being filled, the palette), move a
    /// dialog that is off screen onto it and keep Retrace's own replay window out of the picture. On by default.</summary>
    [JsonPropertyName("tdocBringToFront")] public bool TdocBringToFront { get; set; } = true;

    /// <summary>Tdoc run: draw green numbered boxes on the pictures where the user gives input (ribbon button, command line, filled dialog fields,
    /// the button that closes the dialog). On by default.</summary>
    [JsonPropertyName("tdocAnnotate")] public bool TdocAnnotate { get; set; } = true;

    /// <summary>Tdoc run: pause in milliseconds before each picture and between steps, so the screen has repainted (tool tips gone, dialogs drawn).
    /// 1500 by default; a value outside 0..10000 is clamped to that range.</summary>
    [JsonPropertyName("tdocStepDelayMs")] public int TdocStepDelayMs { get => _tdocStepDelayMs; set => _tdocStepDelayMs = Math.Clamp(value, 0, MaxTdocStepDelayMs); }
    int _tdocStepDelayMs = 1500;
    public const int MaxTdocStepDelayMs = 10000;

    /// <summary>Suite run (RETRACESUITE): a test step that takes longer than this many seconds is cancelled (^C^C) and the test is recorded as ERROR
    /// "step N timed out". 120 by default; clamped to 5..3600.</summary>
    [JsonPropertyName("suiteStepTimeoutSeconds")] public int SuiteStepTimeoutSeconds { get => _suiteTimeout; set => _suiteTimeout = Math.Clamp(value, MinSuiteTimeoutSeconds, MaxSuiteTimeoutSeconds); }
    int _suiteTimeout = 120;
    public const int MinSuiteTimeoutSeconds = 5, MaxSuiteTimeoutSeconds = 3600;

    /// <summary>Write Retrace's state to the AutoCAD status board (`retrace-&lt;acad pid&gt;.json` in `%ProgramData%\Gladmill\acad-status`, or the folder
    /// `ACAD_STATUS_DIR` names), so a person or a tool outside AutoCAD can see what Retrace is doing. On by default. Off: nothing is written.</summary>
    [JsonPropertyName("statusBoard")] public bool StatusBoard { get; set; } = true;

    /// <summary>Draw a green diagonal arrow at the point Retrace clicks or fills while it replays a test (a dialog or palette button or field, a tree double-click, a tab, a native click),
    /// and into the step pictures of a recording and of Tdoc. Off by default; off draws nothing anywhere.</summary>
    [JsonPropertyName("showClickArrows")] public bool ShowClickArrows { get; set; } = false;

    /// <summary>Which markers the pictures of the test document show (the letters of <see cref="Markers.All"/>: c click, i input, p picked point, e selected object, r result). "cipre" (all, the default); "" = none.
    /// The pictures are saved clean while recording, so this is applied when a document is written and can be changed later: write the document again (Open test: Write documents again).
    /// A file without this key but with the old `testDocArrows` or `drawingClickArrows` set to false starts with c and i off, or p, e and r off. Only this key is written.</summary>
    [JsonPropertyName("markers")] public string PictureMarkers
    {
        get => _markers ?? FromOldKeys();
        set => _markers = value == null ? null : Retrace.Core.Markers.Clean(value);
    }
    string? _markers;

    string FromOldKeys()
    {
        var m = Retrace.Core.Markers.All;
        if (_oldTestDocArrows == false) m = m.Replace("c", "").Replace("i", "");
        if (_oldDrawingArrows == false) m = m.Replace("p", "").Replace("e", "").Replace("r", "");
        return m;
    }

    // The two keys the markers replace. Read from an old file (set only, so they are never written again).
    bool? _oldTestDocArrows, _oldDrawingArrows;
    [JsonPropertyName("testDocArrows")] public bool OldTestDocArrows { set => _oldTestDocArrows = value; }
    [JsonPropertyName("drawingClickArrows")] public bool OldDrawingClickArrows { set => _oldDrawingArrows = value; }

    /// <summary>Some of the recording's own pictures show a click (c or i markers on): the recorder still takes the control boxes it needs for them.</summary>
    [JsonIgnore] public bool TestDocArrows => PictureMarkers.IndexOfAny(new[] { 'c', 'i' }) >= 0;
    /// <summary>Some picks in the drawing are marked (p, e or r markers on).</summary>
    [JsonIgnore] public bool DrawingClickArrows => PictureMarkers.IndexOfAny(new[] { 'p', 'e', 'r' }) >= 0;

    /// <summary>The test document starts with an overview page (title, what you need, what you get, the legend, the stages). On by default.</summary>
    [JsonPropertyName("overviewPage")] public bool OverviewPage { get; set; } = true;

    /// <summary>Under each composed picture of a step, also show every picture of the step. Off by default.</summary>
    [JsonPropertyName("allPictures")] public bool AllPictures { get; set; }

    /// <summary>How the documents are written, from the settings above.</summary>
    public Retrace.Engine.Guide.GuideOptions GuideOptions() => new() { PictureMarkers = PictureMarkers, Overview = OverviewPage, AllPictures = AllPictures };

    /// <summary>How the pictures of the test document (made while recording) and of the training document (Tdoc) are cropped: "smart" (the default: zoom on what was clicked: a ribbon click shows the
    /// button, its panel and the tab row, a palette click the whole palette with some surroundings, every picture a 1:1 crop; dialog pictures and pictures of the drawing stay as they are) or "classic" (one picture of the whole AutoCAD window per step, never a second close-up). See <see cref="SmartCrop"/>. A value in the file that is none of the spellings reads as "classic"; a file without the key gets the default. A recording whose header has no screenshotMode was made with classic (<see cref="SettingsHeader.ModeOf"/>).</summary>
    [JsonPropertyName("screenshotMode")] public string ScreenshotMode { get => _screenshotMode; set => _screenshotMode = ScreenshotModes.Normalize(value); }
    string _screenshotMode = ScreenshotModes.Smart;

    /// <summary>Smart zoom is on (<see cref="ScreenshotMode"/> is "smart").</summary>
    [JsonIgnore] public bool SmartShots => _screenshotMode == ScreenshotModes.Smart;

    /// <summary>Post test: what the model-space view does when a replayed test has run its last step, before the end-of-test pictures: "none" (the default: the view is left as the test left it),
    /// "extents" (zoom to the drawing extents) or "lastEntity" (zoom to the newest object the test created in model space). Not while recording, not in a layout. An unknown value reads as "none".</summary>
    [JsonPropertyName("postTestZoom")] public string PostTestZoom { get => _postTestZoom; set => _postTestZoom = PostTestZoomModes.Normalize(value); }
    string _postTestZoom = PostTestZoomModes.None;

    /// <summary>Test record execution: what the model-space view does after each command that created model-space objects, while recording and while replaying: "none" (the default: the view is
    /// left as it is), "extents" (zoom to the drawing extents) or "lastEntity" (zoom to the newest object that command created). Done when the command (or the whole script or LISP chain) has ended
    /// and the drawing is quiet, through the view, never a ZOOM command. An unknown value reads as "none".</summary>
    [JsonPropertyName("recordZoom")] public string RecordZoom { get => _recordZoom; set => _recordZoom = RecordZoomRules.Normalize(value); }
    string _recordZoom = PostTestZoomModes.None;

    /// <summary>Where the Retrace ribbon tab goes: "" / "afterHome" (right of Home), "first", "last" or "after:&lt;tab id or title&gt;".</summary>
    [JsonPropertyName("ribbonTabPosition")] public string RibbonTabPosition { get; set; } = "";

    /// <summary>What the ribbon does when a recording has started (after the test name was given), when it was started from the Retrace tab: "home" (default; the Home tab of the current workspace), "last" (the tab that was
    /// active before the Retrace tab) or "stay" (the Retrace tab stays active). An unknown value reads as "home". See <see cref="Retrace.Core.RecordStartTab"/>.</summary>
    [JsonPropertyName("recordStartTab")] public string RecordStartTab { get => _recordStartTab; set => _recordStartTab = Retrace.Core.RecordStartTab.Normalize(value); }
    string _recordStartTab = Retrace.Core.RecordStartTab.Home;

    /// <summary>While a recording runs the Retrace tab is hidden (the Quick Access Toolbar button shows it), and shown again when the recording stops. On by default; off = the tab stays as it is.</summary>
    [JsonPropertyName("hideTabWhileRecording")] public bool HideTabWhileRecording { get; set; } = true;

    /// <summary>Under SDI = 1 a test replaces the open drawing: with this on, the unsaved changes of that drawing are discarded (its modified flag is cleared, nothing is saved) and the test starts; off (default): the test refuses
    /// to start over a drawing with unsaved changes. See <see cref="SdiGuard.Decide"/>.</summary>
    [JsonPropertyName("sdiDiscardChanges")] public bool SdiDiscardChanges { get; set; } = false;

    /// <summary>Keyboard shortcut that adds a checkpoint while recording, e.g. "Ctrl+Shift+K" or "F8". "" or "None" = off. An invalid value falls back to the default.</summary>
    [JsonPropertyName("checkpointKey")] public string CheckpointKey { get; set; } = KeyChord.Default;

    /// <summary>The docs also cover the customization files AutoCAD has loaded when they are built (the main .cuix, its partial and
    /// enterprise files, with the partials they name), besides the .cuix / .cui files in the source folder. On by default.</summary>
    [JsonPropertyName("loadedCustomization")] public bool LoadedCustomization { get; set; } = true;

    /// <summary>Build Docs first shows every ribbon tab (shown, hidden, contextual) and captures it, so the docs show the ribbon as AutoCAD
    /// draws it instead of wireframes. Off: the last captures in the captures folder are used, wireframes for the rest. On by default.</summary>
    [JsonPropertyName("captureRibbon")] public bool CaptureRibbon { get; set; } = true;

    /// <summary>With <see cref="CaptureRibbon"/>: also switch to each other workspace (WSCURRENT) for the tabs only it loads (3D Modeling's
    /// Solid, Mesh...), then back. Off by default: going back reloads the workspace as saved, so unsaved workspace changes (palettes,
    /// toolbars) are lost. Never with WSAUTOSAVE on.</summary>
    [JsonPropertyName("captureAllWorkspaces")] public bool CaptureAllWorkspaces { get; set; }

    /// <summary>How Retrace's own commands ask for names, files, folders and choices: "commandLine" (the default) on the command line, "ui" in
    /// a window on top of AutoCAD with a Browse button and recent places. Scripts, LISP and FILEDIA 0 always get the command line.</summary>
    [JsonPropertyName("promptStyle")] public string PromptStyle { get; set; } = PromptStyles.CommandLine;

    /// <summary>Behavior checks: true (default) = at each checkpoint Retrace works out what changed since the previous checkpoint and verifies exactly
    /// that; false = the behaviors in <see cref="CheckBehaviors"/> are verified whole. Model-space entities are verified either way unless <see cref="CheckModelSpace"/> is off.</summary>
    [JsonPropertyName("autoDetectBehavior")] public bool AutoDetectBehavior { get; set; } = true;

    /// <summary>Checkpoints verify the model-space entities (per-type counts, per-layer entity counts, total, geometry hash). On by default. Off: a checkpoint
    /// compares only the layer names, the layer state and the behavior checks (layer names and state are a real check: a checkpoint that matches them passes); `pass` is null ("not verified")
    /// only when the recorded checkpoint has no layer names, no layer state and no non-empty behavior checks.
    /// The result file says so (`checkModelSpace: false`).</summary>
    [JsonPropertyName("checkModelSpace")] public bool CheckModelSpace { get; set; } = true;

    /// <summary>Basic check: at the END of a test, count what the drawing holds (see <see cref="BasicCheckItems"/>) and compare with the same counts at the end
    /// of the recording. Independent of checkpoints. Off by default.</summary>
    [JsonPropertyName("basicCheck")] public bool BasicCheck { get; set; }

    /// <summary>What the basic check counts: `modelspace`, `layers`, `layouts`. Default all three; a settings file without it reads as all three.</summary>
    [JsonPropertyName("basicCheckItems")] public List<string> BasicCheckItems { get; set; } = new(BasicCheckRules.AllItems);

    /// <summary>The basic check items in <see cref="BasicCheckItems"/>: known ids only, no duplicates, matched without case, in the fixed order modelspace, layers, layouts.</summary>
    public List<string> EffectiveBasicCheckItems() => BasicCheckRules.Clean(BasicCheckItems);

    /// <summary>Behavior ids (see <see cref="BehaviorCatalog"/>) verified when <see cref="AutoDetectBehavior"/> is off.</summary>
    [JsonPropertyName("checkBehaviors")] public List<string> CheckBehaviors { get; set; } = new(BehaviorCatalog.DefaultManual);

    /// <summary>Opt-in behaviors (<see cref="BehaviorCatalog.OptIn"/>: `appearance`, `paperspace`) to record at every checkpoint, in either mode.
    /// Default empty; a settings file without it reads as empty. Separate from <see cref="CheckBehaviors"/>, which is what manual mode verifies.
    /// In manual mode an opt-in behavior in `checkBehaviors` is recorded as well, since it could not be verified otherwise.</summary>
    [JsonPropertyName("recordBehaviors")] public List<string> RecordBehaviors { get; set; } = new();

    /// <summary>System variable names added to <see cref="SysVarDefaults.Default"/> for the `sysvars` behavior.</summary>
    [JsonPropertyName("sysvarsAdd")] public List<string> SysvarsAdd { get; set; } = new();

    /// <summary>System variable names taken out of <see cref="SysVarDefaults.Default"/>.</summary>
    [JsonPropertyName("sysvarsRemove")] public List<string> SysvarsRemove { get; set; } = new();

    /// <summary>The system variables to read: default + add - remove, without case. Names AutoCAD does not know are skipped at capture.</summary>
    public List<string> EffectiveSysvars() => SysVarDefaults.Effective(SysvarsAdd, SysvarsRemove);

    /// <summary>The manual-mode behavior ids: <see cref="CheckBehaviors"/> without unknown ids and duplicates, in the order given. Ids match without case and come back as the catalog id.</summary>
    public List<string> EffectiveCheckBehaviors() =>
        (CheckBehaviors ?? new()).Select(id => BehaviorCatalog.Find((id ?? "").Trim(), true)?.Id).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The opt-in behavior ids in <see cref="RecordBehaviors"/>: known opt-in ids only, no duplicates, matched without case.</summary>
    public List<string> EffectiveRecordBehaviors() =>
        (RecordBehaviors ?? new()).Select(id => BehaviorCatalog.Find((id ?? "").Trim(), true)?.Id).OfType<string>()
            .Where(BehaviorCatalog.IsOptIn).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The behaviors to capture at a checkpoint while recording (see <see cref="BehaviorCatalog.ForRecording"/>).</summary>
    public List<string> BehaviorsToRecord() =>
        BehaviorCatalog.ForRecording(EffectiveRecordBehaviors(), AutoDetectBehavior ? Array.Empty<string>() : EffectiveCheckBehaviors());

    /// <summary>The prompt style asked for: true for "ui" (any case), false for anything else.</summary>
    [JsonIgnore] public bool UiPrompts => IsUiStyle(PromptStyle);

    /// <summary>True when a promptStyle value means the window form: "ui" in any case, around spaces or quotes.</summary>
    public static bool IsUiStyle(string? promptStyle) => string.Equals(Clean(promptStyle), PromptStyles.Ui, StringComparison.OrdinalIgnoreCase);

    /// <summary>The root folder this instance was loaded from (not stored). Tests point it at a temp folder.</summary>
    [JsonIgnore] public string RootDir { get; set; } = Paths.Root;

    [JsonIgnore] public string FilePath => Paths.SettingsFile(RootDir);
    [JsonIgnore] public string DefaultTests => Paths.Tests(RootDir);
    [JsonIgnore] public string DefaultCaptures => Paths.Captures(RootDir);
    [JsonIgnore] public string DefaultDocs => Paths.Docs(RootDir);

    [JsonIgnore] public string Results => Paths.Results(RootDir);
    [JsonIgnore] public string Tests => Pick(TestsFolder, DefaultTests);
    [JsonIgnore] public string Captures => Pick(CapturesFolder, DefaultCaptures);
    [JsonIgnore] public string Docs => Pick(DocsFolder, DefaultDocs);
    [JsonIgnore] public string Source => Resolve(Clean(SourceFolder));
    [JsonIgnore] public string GuideIndex => Path.Combine(Docs, "guide", "index.md");

    /// <summary>The checkpoint shortcut as parsed: null = off. An invalid setting gives the default and a <paramref name="warning"/>.</summary>
    public KeyChord? CheckpointChord(out string warning) => KeyChord.Resolve(CheckpointKey, out warning);

    /// <summary>The editor the owner configured, else <see cref="DefaultEditor()"/>.</summary>
    [JsonIgnore] public string Editor { get { var v = Clean(EditorPath); return v.Length == 0 ? DefaultEditor() : Environment.ExpandEnvironmentVariables(v); } }

    /// <summary>VS Code (`code` on PATH, or %LOCALAPPDATA%\Programs\Microsoft VS Code\Code.exe), else notepad.exe.</summary>
    public static string DefaultEditor() => DefaultEditor(File.Exists, Environment.GetEnvironmentVariable("PATH"), Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    public static string DefaultEditor(Func<string, bool> fileExists, string? pathVariable, string localAppData)
    {
        foreach (var dir in (pathVariable ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            foreach (var name in new[] { "code.cmd", "code.exe" })
            {
                try { var f = Path.Combine(dir.Trim().Trim('"'), name); if (fileExists(f)) return f; } catch (Exception) { }
            }
        var local = Path.Combine(localAppData, "Programs", "Microsoft VS Code", "Code.exe");
        return fileExists(local) ? local : "notepad.exe";
    }

    static string Clean(string? s) => (s ?? "").Trim().Trim('"');
    string Pick(string? value, string dflt) { var v = Clean(value); return v.Length == 0 ? dflt : Resolve(Environment.ExpandEnvironmentVariables(v)); }

    /// <summary>A relative folder setting means "under the root folder", not under AutoCAD's current directory (which changes with every file dialog).</summary>
    string Resolve(string path) => path.Length == 0 || Path.IsPathRooted(path) ? path : Path.Combine(RootDir, path);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    static readonly JsonSerializerOptions ReadOptions = new() { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Never throws: a missing or broken file gives the defaults.</summary>
    public static RetraceSettings Load(string root = Paths.Root)
    {
        TryLoad(out var s, root);
        return s;
    }

    /// <summary>Like <see cref="Load"/>, and says whether the file was understood: false when it exists but cannot be read or parsed (<paramref name="settings"/> then holds the
    /// defaults). A missing file is true: its settings are the defaults. A caller that must not act on defaults it did not read (the status board, which a broken file must not
    /// turn back on) keeps its previous value on false.</summary>
    public static bool TryLoad(out RetraceSettings settings, string root = Paths.Root)
    {
        string text = "";
        try
        {
            var file = Paths.SettingsFile(root);
            if (File.Exists(file))
            {
                text = File.ReadAllText(file);
                var s = JsonSerializer.Deserialize<RetraceSettings>(text, ReadOptions);
                if (s == null) { settings = new() { RootDir = root }; return false; }
                s.RootDir = root;
                settings = s;
                return true;
            }
            settings = new() { RootDir = root };
            return true;
        }
        catch (Exception)
        {
            // one value of the wrong type (a string where a boolean belongs) must not drop the readable ones: read the file key by key
            var partial = TryLoadKeys(text, root);
            if (partial != null) { settings = partial; return partial.UnreadableKeys.Count == 0 || !partial.UnreadableKeys.Contains("statusBoard"); }
            settings = new() { RootDir = root };
            return false;
        }
    }

    /// <summary>The names of the keys the settings file holds that could not be read (wrong type); they keep their defaults. Empty for a file that was read whole. Not stored.</summary>
    [JsonIgnore] public List<string> UnreadableKeys { get; private set; } = new();

    /// <summary>The message every writer of settings.json shows when the file it loaded had values it could not read: which keys, and what saving writes for them (their defaults), so a
    /// rewrite never drops a value silently. Null when there were none.</summary>
    public string? UnreadableNotice() => UnreadableNotice(UnreadableKeys);

    public static string? UnreadableNotice(IReadOnlyCollection<string>? keys)
    {
        if (keys == null || keys.Count == 0) return null;
        var defaults = JsonSerializer.SerializeToElement(new RetraceSettings());
        var parts = keys.Select(k => defaults.TryGetProperty(k, out var v) ? $"{k} (saved as {v.GetRawText()})" : k);
        return "settings.json: could not read " + string.Join(", ", parts) + " (wrong type); saving writes the default for " + (keys.Count == 1 ? "it" : "them") + ".";
    }

    /// <summary>Reads a settings file whose whole read failed, one key at a time: the readable keys are kept, the others are named in <see cref="UnreadableKeys"/>. Null when the text is not a JSON object at all.</summary>
    static RetraceSettings? TryLoadKeys(string text, string root)
    {
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return null;
            var result = new RetraceSettings { RootDir = root };
            var props = typeof(RetraceSettings).GetProperties()
                .Where(p => p.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false).Length > 0 && p.CanWrite)
                .ToDictionary(p => ((JsonPropertyNameAttribute)p.GetCustomAttributes(typeof(JsonPropertyNameAttribute), false)[0]).Name, StringComparer.Ordinal);
            foreach (var member in doc.RootElement.EnumerateObject())
            {
                if (!props.TryGetValue(member.Name, out var prop)) continue;
                try
                {
                    var value = JsonSerializer.Deserialize(member.Value.GetRawText(), prop.PropertyType, ReadOptions);
                    if (value == null && prop.PropertyType.IsValueType) throw new JsonException();
                    prop.SetValue(result, value);
                }
                catch (Exception) { result.UnreadableKeys.Add(member.Name); }
            }
            return result;
        }
        catch (Exception) { return null; }
    }

    public bool Save(out string error)
    {
        try
        {
            Directory.CreateDirectory(RootDir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Json), new System.Text.UTF8Encoding(false));
            error = "";
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    /// <summary>Creates the root folder, the default sub folders and (first time) settings.json, so the owner can find them. Never throws.</summary>
    public static void EnsureHome(string root = Paths.Root)
    {
        try
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(Paths.Tests(root));
            Directory.CreateDirectory(Paths.Captures(root));
            Directory.CreateDirectory(Paths.Docs(root));
            if (!File.Exists(Paths.SettingsFile(root))) new RetraceSettings { RootDir = root }.Save(out _);
        }
        catch (Exception) { }
    }

    /// <summary>The effective tests / captures / docs folders exist after this (a configured custom folder is created too).</summary>
    public void EnsureFolders()
    {
        EnsureHome(RootDir);
        foreach (var d in new[] { Tests, Captures, Docs })
            try { Directory.CreateDirectory(d); } catch (Exception) { }
    }

    public RetraceSettings Clone()
    {
        var c = (RetraceSettings)MemberwiseClone();
        c.CheckBehaviors = new List<string>(CheckBehaviors ?? new());
        c.RecordBehaviors = new List<string>(RecordBehaviors ?? new());
        c.BasicCheckItems = new List<string>(BasicCheckItems ?? new());
        c.SysvarsAdd = new List<string>(SysvarsAdd ?? new());
        c.SysvarsRemove = new List<string>(SysvarsRemove ?? new());
        return c;
    }

    /// <summary>Store "" when the text equals the default (or is "default" or "."), so a default stays a default.</summary>
    public static string Normalize(string text, string dflt)
    {
        var t = Clean(text);
        return t.Length == 0 || t.Equals("default", StringComparison.OrdinalIgnoreCase) || t == "." || string.Equals(t, dflt, StringComparison.OrdinalIgnoreCase) ? "" : t;
    }
}
