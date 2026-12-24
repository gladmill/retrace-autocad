using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using Retrace.AutoCad;

namespace Retrace.Ui;

/// <summary>
/// Code-only WPF settings dialog (no XAML). One row per path: text box showing the
/// effective value, Browse..., Open (Explorer) and a green/red "exists" mark. Save writes settings.json; defaults are stored as "".
/// Shown modally with Application.ShowModalWindow by the caller.
/// </summary>
sealed class SettingsWindow : Window
{
    sealed class Row
    {
        public string Label = "", Default = "";
        public TextBox Box = new();
        public TextBlock Mark = new();
        public bool Optional, IsEditor;
    }

    readonly List<Row> _rows = new();
    readonly TestDocumentGroup _testDoc;
    readonly CheckBox _shots = new() { Content = "Take screenshots while recording (saved in the test folder, used by steps.md)", Margin = new Thickness(0, 10, 0, 0) };
    readonly CheckBox _autoFill = new() { Content = "RETRACERUN fills dialogs with the recorded values and closes them (else you do it)", Margin = new Thickness(0, 6, 0, 0) };
    readonly CheckBox _dialogValues = new() { Content = "Record which values you change in dialogs and palettes (shown in the test script)", Margin = new Thickness(0, 6, 0, 0) };
    readonly CheckBox _captureRibbon = new() { Content = "Build Docs captures every ribbon tab first (pictures, not wireframes)", Margin = new Thickness(0, 6, 0, 0), ToolTip = "Shows each tab, hidden and contextual ones too, for a moment and saves what AutoCAD draws in the captures folder. Takes a few minutes; leave AutoCAD as it is meanwhile." };
    readonly CheckBox _allWorkspaces = new() { Content = "...and switch through the other workspaces for their own tabs (unsaved workspace changes are lost)", Margin = new Thickness(18, 4, 0, 0), ToolTip = "3D Modeling's Solid, Mesh... are only loaded in their workspace. Going back reloads your workspace as saved. Not done while WSAUTOSAVE is on." };
    readonly CheckBox _loadedCuix = new() { Content = "Docs also cover the customization files AutoCAD has loaded (.cuix, partials, enterprise)", Margin = new Thickness(0, 6, 0, 0), ToolTip = "Besides the .cuix / .cui files in the source folder: the main customization file, its partials and the enterprise file, as loaded when RETRACEDOCS runs." };
    readonly CheckBox _sdiDiscard = new() { Content = "Under SDI, throw away the unsaved changes of the open drawing when a test starts", Margin = new Thickness(0, 6, 0, 0), ToolTip = "Warning: unsaved work is lost, nothing is saved. With SDI = 1 a test replaces the open drawing. Off (default): the test refuses to start while that drawing has unsaved changes. On: when a test starts (Run test, a suite, a training run) and exactly one drawing is open, its unsaved changes are discarded, said on the command line and noted in the result, and the test starts. Not at a replay (RETRACEREPLAY, Step) and not when a suite puts your drawing back. No effect with SDI = 0. A test's own drawings are saved as before." };
    readonly CheckBox _uiPrompts = new() { Content = "Ask for names, files and folders in a window (Browse, recent places), not on the command line", Margin = new Thickness(0, 6, 0, 0), ToolTip = "The window stays on top of AutoCAD. Scripts, LISP and FILEDIA 0 still get the command line." };
    readonly CheckBox _showUi = new() { Content = "Run test opens rolled-up and auto-hidden palettes while it drives them", Margin = new Thickness(0, 6, 0, 0), ToolTip = "Moves the mouse over the palette (and back after) so you can watch the step. Off: the palette is filled while it stays hidden." };
    readonly CheckBox _review = new() { Content = "After Stop, show the checkpoints so you can rename them", Margin = new Thickness(0, 6, 0, 0), ToolTip = "Opens the checkpoints window when a recording with checkpoints stops. RETRACECHECKPOINTS opens it any time." };
    readonly CheckBox _statusBoard = new() { Content = "Write Retrace's state to the AutoCAD status board", Margin = new Thickness(0, 6, 0, 0), ToolTip = "retrace-<acad pid>.json in %ProgramData%\\Gladmill\\acad-status (or the folder ACAD_STATUS_DIR names): what Retrace is doing, refreshed every few seconds. Off: nothing is written." };
    readonly ComboBox _postZoom = new() { Margin = new Thickness(0, 4, 0, 0), ToolTip = "Applies when a replay (Run test, Step, a suite, Tdoc) has run its last step and model space is current: the view is set before the end-of-test pictures. Never while recording, never in a layout, and it never changes the verdict." };
    readonly ComboBox _postZoomCtx = new() { Margin = new Thickness(8, 4, 0, 0), MinWidth = 250, ToolTip = ContextTip };
    readonly ComboBox _recordZoomCtx = new() { Margin = new Thickness(8, 4, 0, 0), MinWidth = 250, ToolTip = ContextTip };
    const string ContextTip = "Only for \"zoom to the last created object\". \"Fill the view with the object\": the view shows the object and a margin. \"Object in context\": the view is centred on the object and is that share of the width and of the height of the drawing's extents (model space as it is now), so the object shows in the drawing; it grows when the object itself is larger, so the object is always whole. Model space only.";
    readonly ComboBox _recordZoom = new() { Margin = new Thickness(0, 4, 0, 0), ToolTip = "Applies while recording and while a replay runs (Run test, Step, a suite, Tdoc): after a command that created model-space objects has ended and the drawing is quiet, the view is set (never during a command, never in a layout), so the pictures show what was just made. It writes nothing to the recording and never changes a verdict. A drawing you zoom this way counts as modified." };
    static readonly (string Value, string Text)[] RecordZoomChoices =
    {
        (PostTestZoomModes.None, "While a test runs: leave the view as it is"),
        (PostTestZoomModes.Extents, "While a test runs: zoom to extents after each command that creates objects"),
        (PostTestZoomModes.LastEntity, "While a test runs: zoom to the last created object after each command"),
    };
    /// <summary>The second drop-down beside a zoom drop-down: plain last created object, or the object in context at a share of the drawing extents.</summary>
    static readonly string[] ContextChoices = new[] { "Fill the view with the object" }.Concat(PostTestZoomModes.AllowedPercents.Select(p => $"Object in context: {p} % of the drawing")).ToArray();
    static StackPanel ZoomRow(ComboBox main, ComboBox ctx, string value, (string Value, string Text)[] choices)
    {
        main.MinWidth = 400;   // a fixed width: the second drop-down must not jump when a shorter choice is picked
        foreach (var t in ContextChoices) ctx.Items.Add(t);
        var pct = PostTestZoomModes.PercentOf(value);
        ctx.SelectedIndex = pct is { } p ? 1 + Array.IndexOf(PostTestZoomModes.AllowedPercents, p) : 0;
        void Sync() => ctx.IsEnabled = main.SelectedIndex >= 0 && choices[main.SelectedIndex].Value == PostTestZoomModes.LastEntity;
        main.SelectionChanged += (_, _) => Sync();
        Sync();
        return new StackPanel { Orientation = Orientation.Horizontal, Children = { main, ctx } };
    }
    static string ZoomMode(string value) => PostTestZoomModes.PercentOf(value) != null ? PostTestZoomModes.LastEntity : value;
    static string ZoomValue(ComboBox main, ComboBox ctx, (string Value, string Text)[] choices)
    {
        if (main.SelectedIndex < 0) return PostTestZoomModes.None;
        var v = choices[main.SelectedIndex].Value;
        return v == PostTestZoomModes.LastEntity && ctx.SelectedIndex > 0 ? PostTestZoomModes.LastEntityInContext(PostTestZoomModes.AllowedPercents[ctx.SelectedIndex - 1]) : v;
    }
    static readonly (string Value, string Text)[] PostZoomChoices =
    {
        (PostTestZoomModes.None, "After a test: leave the view as it is"),
        (PostTestZoomModes.Extents, "After a test: zoom to extents"),
        (PostTestZoomModes.LastEntity, "After a test: zoom to the last created object"),
    };
    readonly ComboBox _shotMode = new() { Margin = new Thickness(0, 4, 0, 0), ToolTip = "Applies to the pictures of the test document (made while recording) and of the training document (Tdoc). Smart zoom (default): a ribbon click shows the clicked button, its panel and the tab row with its neighbouring tabs; a palette click shows the whole palette with some surroundings; every picture is a true-size crop (never scaled), so text and buttons look the same size throughout. Dialog pictures and pictures of the drawing stay as they are. Classic: one picture of the whole AutoCAD window per step (a palette click too, with the green frame and arrow on the clicked item), no close-ups." };
    static readonly (string Value, string Text)[] ShotModeChoices =
    {
        (ScreenshotModes.Classic, "Pictures: classic, the whole AutoCAD window in one picture"),
        (ScreenshotModes.Smart, "Pictures: smart zoom on what was clicked (default)"),
    };
    readonly CheckBox _docx = new() { Content = "Also write Word (.docx)", Margin = new Thickness(0, 6, 0, 0), ToolTip = "steps.docx next to steps.md, made when a recording is stopped." };
    readonly CheckBox _xlsx = new() { Content = "Also write Excel (.xlsx)", Margin = new Thickness(0, 6, 0, 0), ToolTip = "steps.xlsx next to steps.md: one row per step with a PASS / FAIL column." };
    readonly CheckBox _tdocFront = new() { Content = "Bring the step's windows to the front before each picture", Margin = new Thickness(0, 4, 0, 0), ToolTip = "AutoCAD, the dialog being filled and the palette are put on top (a dialog that is off screen is moved onto it), and Retrace's own replay window stays out of the picture." };
    readonly CheckBox _showClickArrows = new() { Content = "Draw a green arrow at each click while a test replays", Margin = new Thickness(0, 6, 0, 0), ToolTip = "A green arrow points at the control Retrace clicks or fills (buttons, fields, tabs, tree items). It also appears in step pictures and Tdoc pictures. Off: nothing is drawn." };
    readonly CheckBox _tdocAnnotate = new() { Content = "Draw green numbered boxes where the reader gives input", Margin = new Thickness(0, 4, 0, 0), ToolTip = "On the ribbon button, the command line, each dialog field that is filled and the button that closes the dialog. The legend under the picture says what each number is." };
    readonly TextBox _tdocDelay = new() { Width = 70, Padding = new Thickness(3), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Milliseconds to wait before each picture and between steps, so tool tips are gone and dialogs are drawn. 0 to 10000." };
    readonly TextBox _suiteTimeout = new() { Width = 70, Padding = new Thickness(3), Margin = new Thickness(8, 0, 0, 0), ToolTip = "RETRACESUITE: a test step that runs longer than this many seconds is cancelled and the test is recorded as ERROR. 5 to 3600." };
    readonly TextBlock _suiteTimeoutMsg = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock _tdocDelayMsg = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    static readonly (string Value, string Text)[] StartTabChoices =
    {
        (RecordStartTab.Home, "Go to the Home tab (default)"),
        (RecordStartTab.Last, "Go back to the tab that was active before the Retrace tab"),
        (RecordStartTab.Stay, "Stay on the Retrace tab"),
    };
    readonly ComboBox _startTab = new() { MinWidth = 360, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 0, 0, 0), ToolTip = "Applies when you click Record on the Retrace tab and give the test a name: as soon as the recording has started, the ribbon switches tab so the first steps are made where you work. The switch is not recorded and takes no picture. It switches only when the Retrace tab was the active tab when the recording was started (a start with another tab active, for example typed or from the Quick Access Toolbar, scripts and replays do not switch) and is still active when the recording has started. If the earlier tab is gone or hidden, Home is used. With \"Hide the Retrace tab while recording\" on (the default) the tab is hidden at every recording start, also from a script, and this choice says where the ribbon goes then: Stay cannot stay on a hidden tab, so it shows the last tab; turn that setting off to keep the behaviour above. Settings key: recordStartTab (home, last, stay)." };
    readonly CheckBox _hideTab = new() { Content = "Hide the Retrace tab while recording", Margin = new Thickness(0, 6, 0, 0), ToolTip = "While a recording runs the Retrace tab is hidden, so the ribbon looks as it does for the person who will run the test, and it is shown again when the recording stops. Show it any time with the Retrace button on the Quick Access Toolbar; stop with RETRACESTOP, -RETRACESTOP or the checkpoint shortcut. A tab you hid yourself stays hidden. Settings key: hideTabWhileRecording." };
    readonly ComboBox _tabPos = new() { MinWidth = 320, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(8, 0, 0, 0) };
    readonly List<string> _tabPosValues = new();
    readonly TextBox _key = new() { Width = 180, IsReadOnly = true, IsReadOnlyCaretVisible = false, Padding = new Thickness(3), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Click here, then press the keys. Backspace or Delete turns the shortcut off." };
    readonly TextBlock _keyMsg = new() { Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly CheckBox _autoDetect = new() { Content = "Auto-detect test behavior", ToolTip = "On: at each checkpoint Retrace works out what changed (layers, layouts, styles...) and verifies exactly that. Off: you pick the behaviors below." };
    readonly CheckBox _checkModelSpace = new() { Content = BehaviorSettingsModel.ModelSpaceLabel, Margin = new Thickness(0, 2, 0, 0), ToolTip = BehaviorSettingsModel.ModelSpaceDescription };
    readonly CheckBox _basicCheck = new() { Content = "Basic check at the end of the test", ToolTip = "When a test ends, count what the drawing holds and compare with the counts at the end of the recording. Independent of checkpoints. A difference fails the test." };
    readonly List<(string Id, CheckBox Box)> _basicItems = new();
    readonly TextBlock _basicMsg = new() { Foreground = Brushes.Firebrick, Margin = new Thickness(18, 2, 0, 0) };
    readonly TextBlock _behaviorNote = new() { Foreground = Brushes.DimGray, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 4) };
    readonly List<(string Id, CheckBox Box)> _behaviorBoxes = new();
    readonly List<(string Id, CheckBox Box)> _recordBoxes = new();
    readonly TextBlock _sysvarSummary = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Foreground = Brushes.DimGray };
    List<string> _sysAdd = new(), _sysRemove = new();   // edited in the dialog, written to Result on Save only
    string _keyValue = KeyChord.Default;   // "None" = off; always valid
    public RetraceSettings Result { get; private set; }
    public bool Saved { get; private set; }

    public SettingsWindow(RetraceSettings current)
    {
        Result = current.Clone();
        Title = "Retrace settings";
        Width = 820; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize; // the content scrolls when the screen is short
        Retrace.AutoCad.WindowPlacement.MainInterface(this);
        ShowInTaskbar = false;

        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(new TextBlock { Text = "Everything lives under " + current.RootDir + " unless you change a folder here.", Margin = new Thickness(0, 0, 0, 10), TextWrapping = TextWrapping.Wrap });
        if (current.UnreadableNotice() is { } unreadable)
            root.Children.Add(new TextBlock { Text = unreadable + " Save writes those defaults into the file.", Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.Children.Add(grid);

        AddRow(grid, "Source folder", current.Source, "", folder: true, optional: true);
        AddRow(grid, "Docs folder", current.Docs, current.DefaultDocs, folder: true);
        AddRow(grid, "Tests folder", current.Tests, current.DefaultTests, folder: true);
        AddRow(grid, "Captures folder", current.Captures, current.DefaultCaptures, folder: true);
        AddRow(grid, "Editor", current.Editor, RetraceSettings.DefaultEditor(), folder: false, editor: true);

        var hint = new TextBlock
        {
            Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray,
            Text = "Editor: the program \"Open in editor\" in the guide palette starts (default: VS Code if found, else Notepad). " +
                   "\"Source folder\" has no default: the folder with your code, CUIX and DCL files. Captures are the pictures of DCL dialogs.",
        };
        root.Children.Add(hint);
        _shots.IsChecked = current.Screenshots;
        root.Children.Add(_shots);
        _dialogValues.IsChecked = current.DialogValues;
        root.Children.Add(_dialogValues);
        _autoFill.IsChecked = current.AutoFillDialogs;
        root.Children.Add(_autoFill);
        _review.IsChecked = current.ReviewCheckpoints;
        root.Children.Add(_review);
        _showUi.IsChecked = current.ShowDrivenUi;
        root.Children.Add(_showUi);
        _sdiDiscard.IsChecked = current.SdiDiscardChanges;
        root.Children.Add(_sdiDiscard);
        _uiPrompts.IsChecked = current.UiPrompts;
        root.Children.Add(_uiPrompts);
        _loadedCuix.IsChecked = current.LoadedCustomization;
        root.Children.Add(_loadedCuix);
        _captureRibbon.IsChecked = current.CaptureRibbon;
        root.Children.Add(_captureRibbon);
        _allWorkspaces.IsChecked = current.CaptureAllWorkspaces;
        root.Children.Add(_allWorkspaces);
        _statusBoard.IsChecked = current.StatusBoard;
        root.Children.Add(_statusBoard);
        _showClickArrows.IsChecked = current.ShowClickArrows;
        root.Children.Add(_showClickArrows);
        _docx.IsChecked = current.ExportDocx;
        _xlsx.IsChecked = current.ExportXlsx;
        _testDoc = new TestDocumentGroup(current.PictureMarkers, current.OverviewPage, current.AllPictures, _docx, _xlsx);
        root.Children.Add(_testDoc.Box);

        var tdoc = new StackPanel { Margin = new Thickness(6) };
        _tdocFront.IsChecked = current.TdocBringToFront;
        tdoc.Children.Add(_tdocFront);
        _tdocAnnotate.IsChecked = current.TdocAnnotate;
        tdoc.Children.Add(_tdocAnnotate);
        var delayRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        delayRow.Children.Add(new TextBlock { Text = "Pause before each picture (ms)", VerticalAlignment = VerticalAlignment.Center });
        _tdocDelay.Text = current.TdocStepDelayMs.ToString();
        delayRow.Children.Add(_tdocDelay);
        delayRow.Children.Add(_tdocDelayMsg);
        tdoc.Children.Add(delayRow);
        root.Children.Add(new GroupBox { Header = "Training documents (Tdoc)", Margin = new Thickness(0, 12, 0, 0), Content = tdoc });

        var suite = new StackPanel { Margin = new Thickness(6), Orientation = Orientation.Horizontal };
        suite.Children.Add(new TextBlock { Text = "Step timeout (seconds)", VerticalAlignment = VerticalAlignment.Center });
        _suiteTimeout.Text = current.SuiteStepTimeoutSeconds.ToString();
        suite.Children.Add(_suiteTimeout);
        suite.Children.Add(_suiteTimeoutMsg);
        root.Children.Add(new GroupBox { Header = "Test suites (RETRACESUITE)", Margin = new Thickness(0, 12, 0, 0), Content = suite });

        foreach (var (_, text) in PostZoomChoices) _postZoom.Items.Add(text);
        _postZoom.SelectedIndex = Math.Max(0, Array.FindIndex(PostZoomChoices, c => c.Value == ZoomMode(current.PostTestZoom)));
        foreach (var (_, text) in ShotModeChoices) _shotMode.Items.Add(text);
        _shotMode.SelectedIndex = Math.Max(0, Array.FindIndex(ShotModeChoices, c => c.Value == current.ScreenshotMode));
        root.Children.Add(new GroupBox { Header = "Screenshot configuration", Margin = new Thickness(0, 12, 0, 0), Content = new StackPanel { Margin = new Thickness(6), Children = { _shotMode } } });
        root.Children.Add(new GroupBox { Header = "Post test", Margin = new Thickness(0, 12, 0, 0), Content = new StackPanel { Margin = new Thickness(6), Children = { ZoomRow(_postZoom, _postZoomCtx, current.PostTestZoom, PostZoomChoices) } } });
        foreach (var (_, text) in RecordZoomChoices) _recordZoom.Items.Add(text);
        _recordZoom.SelectedIndex = Math.Max(0, Array.FindIndex(RecordZoomChoices, c => c.Value == ZoomMode(current.RecordZoom)));
        root.Children.Add(new GroupBox { Header = "Test record execution", Margin = new Thickness(0, 12, 0, 0), Content = new StackPanel { Margin = new Thickness(6), Children = { ZoomRow(_recordZoom, _recordZoomCtx, current.RecordZoom, RecordZoomChoices) } } });

        root.Children.Add(BuildBehaviorGroup(current));
        root.Children.Add(BuildBasicCheckGroup(current));

        var posRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        posRow.Children.Add(new TextBlock { Text = "Ribbon tab position", VerticalAlignment = VerticalAlignment.Center });
        FillTabPositions(current.RibbonTabPosition);
        posRow.Children.Add(_tabPos);
        root.Children.Add(posRow);

        var startRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        startRow.Children.Add(new TextBlock { Text = "When a recording starts", VerticalAlignment = VerticalAlignment.Center });
        foreach (var (_, text) in StartTabChoices) _startTab.Items.Add(text);
        _startTab.SelectedIndex = Math.Max(0, Array.FindIndex(StartTabChoices, c => c.Value == RecordStartTab.Normalize(current.RecordStartTab)));
        startRow.Children.Add(_startTab);
        root.Children.Add(startRow);
        _hideTab.IsChecked = current.HideTabWhileRecording;
        root.Children.Add(_hideTab);

        var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        keyRow.Children.Add(new TextBlock { Text = "Checkpoint shortcut", VerticalAlignment = VerticalAlignment.Center });
        SetKey(KeyChord.IsOff(current.CheckpointKey) ? "None" : current.CheckpointKey);
        _key.PreviewKeyDown += OnKeyCapture;
        keyRow.Children.Add(_key);
        var keyDefault = Btn("Default"); keyDefault.Click += (_, _) => SetKey(KeyChord.Default);
        keyRow.Children.Add(keyDefault);
        keyRow.Children.Add(_keyMsg);
        root.Children.Add(keyRow);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var reset = Btn("Reset to defaults"); reset.Click += (_, _) => ResetAll();
        var save = Btn("Save"); save.IsDefault = true; save.Click += (_, _) => Save();
        var cancel = Btn("Cancel"); cancel.Click += (_, _) => { Saved = false; _discard = true; Close(); };   // a deliberate Cancel discards without asking; Esc and the X ask when something changed
        buttons.Children.Add(reset); buttons.Children.Add(save); buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _baseline = RawState();   // what the controls hold as it opens: a change is measured against this (not against validated settings, so a window that opens with an invalid combination still asks), and a value changed and changed back is no change
        KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Escape && !e.Handled) { e.Handled = true; Close(); } };   // Esc (not used by a drop-down or the shortcut box) closes like the X: it asks when something changed
    }

    readonly string _baseline;
    bool _discard;   // the Cancel button: closes without asking

    /// <summary>The window is closed (X, Esc, Alt+F4) with something changed and not saved: ask. Save / Don't save / Cancel (Cancel keeps the window open). The Cancel button and a save do not ask.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || _discard || Saved) return;
        var changed = SettingsClose.Changed(_baseline, RawState());
        CloseAnswer? answer = changed ? ConfirmWindow.Ask(this) : null;
        switch (SettingsClose.Decide(changed, answer))
        {
            case CloseAction.StayOpen: e.Cancel = true; break;
            case CloseAction.SaveThenClose:
                if (!Collect(Result, true)) { e.Cancel = true; break; }   // a value that is not valid: say so and stay
                Saved = true;
                break;
        }
    }

    GroupBox BuildBasicCheckGroup(RetraceSettings current)
    {
        var panel = new StackPanel { Margin = new Thickness(6) };
        _basicCheck.IsChecked = current.BasicCheck;
        panel.Children.Add(_basicCheck);
        var chosen = new HashSet<string>(current.EffectiveBasicCheckItems());
        foreach (var (id, label, tip) in new[] {
            (BasicCheckRules.ModelSpace, "Model-space entities", "The number of objects in model space."),
            (BasicCheckRules.Layers, "Layers", "The number of layers (external-reference layers are not counted)."),
            (BasicCheckRules.Layouts, "Paper-space tabs", "The number of layout tabs (not Model)."),
        })
        {
            var box = new CheckBox { Content = label, IsChecked = chosen.Contains(id), Margin = new Thickness(18, 2, 0, 0), ToolTip = tip };
            _basicItems.Add((id, box));
            panel.Children.Add(box);
        }
        panel.Children.Add(_basicMsg);
        void Refresh() { foreach (var (_, b) in _basicItems) b.IsEnabled = _basicCheck.IsChecked == true; _basicMsg.Text = ""; }
        _basicCheck.Checked += (_, _) => Refresh();
        _basicCheck.Unchecked += (_, _) => Refresh();
        Refresh();
        return new GroupBox { Header = "Basic check (end of test)", Margin = new Thickness(0, 12, 0, 0), Content = panel };
    }

    GroupBox BuildBehaviorGroup(RetraceSettings current)
    {
        var panel = new StackPanel { Margin = new Thickness(6) };
        _autoDetect.IsChecked = current.AutoDetectBehavior;
        panel.Children.Add(_autoDetect);
        panel.Children.Add(_behaviorNote);

        _checkModelSpace.IsChecked = current.CheckModelSpace;
        panel.Children.Add(_checkModelSpace);
        foreach (var r in BehaviorSettingsModel.Rows(current.AutoDetectBehavior, current.CheckBehaviors, current.RecordBehaviors))
        {
            var box = new CheckBox { Margin = new Thickness(0, 2, 0, 0), IsChecked = r.Ticked, ToolTip = r.Description };
            var text = new StackPanel { Orientation = Orientation.Horizontal };
            text.Children.Add(new TextBlock { Text = r.Label });
            text.Children.Add(new TextBlock { Text = "  " + r.Description, Foreground = Brushes.DimGray });
            box.Content = text;
            _behaviorBoxes.Add((r.Id, box));
            if (r.Recordable)
            {
                // a separate tick: recording these costs one item per entity in every checkpoint, so it is chosen apart from what is verified
                var rec = new CheckBox { Content = "Record", Margin = new Thickness(18, 0, 0, 0), IsChecked = r.Recorded, VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Store this behavior in every checkpoint while recording, in either mode. Tick it before recording to be able to check it." };
                _recordBoxes.Add((r.Id, rec));
                var line = new StackPanel { Orientation = Orientation.Horizontal };
                line.Children.Add(box); line.Children.Add(rec);
                panel.Children.Add(line);
            }
            else panel.Children.Add(box);
        }

        _sysAdd = new List<string>(current.SysvarsAdd ?? new());
        _sysRemove = new List<string>(current.SysvarsRemove ?? new());
        var sysRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var edit = Btn("Edit system variables..."); edit.Margin = new Thickness(0);
        edit.ToolTip = "The system variables the System variables behavior reads.";
        edit.Click += (_, _) => { var d = new SysvarWindow(_sysAdd, _sysRemove) { Owner = this }; if (d.ShowDialog() == true) { _sysAdd = d.Add; _sysRemove = d.Remove; ShowSysvarSummary(); } };
        sysRow.Children.Add(edit);
        sysRow.Children.Add(_sysvarSummary);
        panel.Children.Add(sysRow);

        _autoDetect.Checked += (_, _) => RefreshBehaviors();
        _autoDetect.Unchecked += (_, _) => RefreshBehaviors();
        RefreshBehaviors();
        ShowSysvarSummary();
        return new GroupBox { Header = "Behavior checks", Margin = new Thickness(0, 12, 0, 0), Content = panel };
    }

    /// <summary>Auto-detect on: the list is shown disabled with the one-line explanation; off: the ticks are editable.</summary>
    void RefreshBehaviors()
    {
        var auto = _autoDetect.IsChecked == true;
        _behaviorNote.Text = BehaviorSettingsModel.Explanation(auto);
        foreach (var (_, box) in _behaviorBoxes) box.IsEnabled = BehaviorSettingsModel.CheckEnabled(auto);
    }

    void ShowSysvarSummary() => _sysvarSummary.Text = SysvarListEdit.Summary(_sysAdd, _sysRemove);

    /// <summary>Entries: Right of Home (default), First, Last, one "Right of title" per visible ribbon tab; the stored value is kept as an extra entry if none matches.</summary>
    void FillTabPositions(string stored)
    {
        void Add(string label, string value) { _tabPos.Items.Add(label); _tabPosValues.Add(value); }
        Add("Right of Home (default)", RibbonTabPosition.AfterHome);
        Add("First", RibbonTabPosition.First);
        Add("Last", RibbonTabPosition.Last);
        foreach (var (id, title) in RibbonInstaller.AnchorTabs())
            Add("Right of " + title, RibbonTabPosition.AfterPrefix + (id.Length > 0 ? id : title));
        var cur = RibbonTabPosition.Normalize(stored);
        var i = _tabPosValues.FindIndex(v => string.Equals(v, cur, StringComparison.OrdinalIgnoreCase));
        if (i < 0) { Add("Right of " + cur.Substring(RibbonTabPosition.AfterPrefix.Length) + " (not in this workspace)", cur); i = _tabPosValues.Count - 1; }
        _tabPos.SelectedIndex = i;
    }

    /// <summary>Shows a valid setting value ("None" or a chord) and clears the message.</summary>
    void SetKey(string value)
    {
        value = KeyChord.IsOff(value) ? "None" : KeyChord.TryParse(value, out var c, out _) ? c.Format() : KeyChord.Default;
        _keyValue = value;
        _key.Text = value;
        _keyMsg.Text = value == "None" ? "off" : "";
        _keyMsg.Foreground = Brushes.DimGray;
    }

    /// <summary>The box takes the next key chord: modifiers held plus the key. A lone modifier waits; Backspace / Delete turns it off.</summary>
    void OnKeyCapture(object sender, System.Windows.Input.KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key;
        if (key is System.Windows.Input.Key.LeftCtrl or System.Windows.Input.Key.RightCtrl or System.Windows.Input.Key.LeftShift or System.Windows.Input.Key.RightShift
            or System.Windows.Input.Key.LeftAlt or System.Windows.Input.Key.RightAlt or System.Windows.Input.Key.LWin or System.Windows.Input.Key.RWin
            or System.Windows.Input.Key.ImeProcessed or System.Windows.Input.Key.None) return;
        var mods = System.Windows.Input.Keyboard.Modifiers;
        if (mods == System.Windows.Input.ModifierKeys.None && key is System.Windows.Input.Key.Back or System.Windows.Input.Key.Delete) { SetKey("None"); return; }
        if (key == System.Windows.Input.Key.Tab && mods == System.Windows.Input.ModifierKeys.None) { e.Handled = false; return; }   // let Tab leave the box
        var name = key is >= System.Windows.Input.Key.D0 and <= System.Windows.Input.Key.D9 ? ((int)key - (int)System.Windows.Input.Key.D0).ToString() : key.ToString();   // A-Z and F1-F24 print as they are
        var text = (mods.HasFlag(System.Windows.Input.ModifierKeys.Control) ? "Ctrl+" : "") + (mods.HasFlag(System.Windows.Input.ModifierKeys.Shift) ? "Shift+" : "")
                 + (mods.HasFlag(System.Windows.Input.ModifierKeys.Alt) ? "Alt+" : "") + name;
        if (KeyChord.TryParse(text, out var chord, out var error)) SetKey(chord.Format());
        else { _keyMsg.Text = error; _keyMsg.Foreground = Brushes.Firebrick; }
    }

    static Button Btn(string text) => new() { Content = text, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(4, 0, 0, 0), MinWidth = 64 };

    void AddRow(Grid grid, string label, string value, string dflt, bool folder, bool optional = false, bool editor = false)
    {
        var row = new Row { Label = label, Default = dflt, IsEditor = editor, Optional = optional };
        int r = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var lbl = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 8, 4) };
        Grid.SetRow(lbl, r); Grid.SetColumn(lbl, 0); grid.Children.Add(lbl);

        row.Box.Text = value; row.Box.Margin = new Thickness(0, 4, 4, 4); row.Box.Padding = new Thickness(3);
        row.Box.TextChanged += (_, _) => Refresh(row);
        Grid.SetRow(row.Box, r); Grid.SetColumn(row.Box, 1); grid.Children.Add(row.Box);

        var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
        var browse = Btn("Browse...");
        browse.Click += (_, _) => Browse(row, folder);
        panel.Children.Add(browse);
        if (editor)
        {
            var useDefault = Btn("Use default"); useDefault.Click += (_, _) => row.Box.Text = RetraceSettings.DefaultEditor(); panel.Children.Add(useDefault);
        }
        var open = Btn("Open"); open.Click += (_, _) => OpenInExplorer(row); panel.Children.Add(open);
        row.Mark.Width = 70; row.Mark.VerticalAlignment = VerticalAlignment.Center; row.Mark.Margin = new Thickness(8, 0, 0, 0);
        panel.Children.Add(row.Mark);
        Grid.SetRow(panel, r); Grid.SetColumn(panel, 2); grid.Children.Add(panel);

        _rows.Add(row);
        Refresh(row);
    }

    void Refresh(Row row)
    {
        var t = Environment.ExpandEnvironmentVariables(row.Box.Text.Trim().Trim('"'));
        bool exists = t.Length > 0 && (Directory.Exists(t) || File.Exists(t) || (row.IsEditor && !t.Contains('\\') && !t.Contains('/')));
        if (t.Length == 0 && row.Optional) { row.Mark.Text = "not set"; row.Mark.Foreground = Brushes.DimGray; return; }
        row.Mark.Text = exists ? "exists" : (row.IsEditor ? "missing" : "created on use");
        row.Mark.Foreground = exists ? Brushes.ForestGreen : (row.IsEditor ? Brushes.Firebrick : Brushes.DimGray);
    }

    void Browse(Row row, bool folder)
    {
        try
        {
            if (folder)
            {
                var d = new Microsoft.Win32.OpenFolderDialog { Title = row.Label, Multiselect = false };
                var cur = Environment.ExpandEnvironmentVariables(row.Box.Text.Trim().Trim('"'));
                if (Directory.Exists(cur)) d.InitialDirectory = cur;
                if (d.ShowDialog(this) == true) row.Box.Text = d.FolderName;
            }
            else
            {
                var d = new Microsoft.Win32.OpenFileDialog { Title = row.Label, Filter = "Programs (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat|All files|*.*" };
                if (d.ShowDialog(this) == true) row.Box.Text = d.FileName;
            }
        }
        catch (Exception ex) { Log.Error("settings browse", ex); }
    }

    static void OpenInExplorer(Row row)
    {
        try
        {
            var t = Environment.ExpandEnvironmentVariables(row.Box.Text.Trim().Trim('"'));
            if (t.Length == 0) return;
            if (File.Exists(t)) { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{t}\"") { UseShellExecute = true }); return; }
            Directory.CreateDirectory(t);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{t}\"") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Error("settings open", ex); }
    }

    void ResetAll()
    {
        // the source folder (row 0) has no default: it keeps what is typed
        for (int i = 1; i < _rows.Count; i++) _rows[i].Box.Text = _rows[i].Default;
        _shots.IsChecked = true;
        _dialogValues.IsChecked = true;
        _autoFill.IsChecked = true;
        _review.IsChecked = true;
        _showUi.IsChecked = true;
        _uiPrompts.IsChecked = false;
        _sdiDiscard.IsChecked = false;
        _loadedCuix.IsChecked = true;
        _captureRibbon.IsChecked = true;
        _allWorkspaces.IsChecked = false;
        _statusBoard.IsChecked = true;
        _showClickArrows.IsChecked = false;
        var d = new RetraceSettings();
        _testDoc.Set(d.PictureMarkers, d.OverviewPage, d.AllPictures);
        _docx.IsChecked = false;
        _xlsx.IsChecked = false;
        _postZoom.SelectedIndex = 0;
        _recordZoom.SelectedIndex = 0;
        _postZoomCtx.SelectedIndex = 0;
        _recordZoomCtx.SelectedIndex = 0;
        _shotMode.SelectedIndex = Math.Max(0, Array.FindIndex(ShotModeChoices, c => c.Value == new RetraceSettings().ScreenshotMode));
        _tabPos.SelectedIndex = 0;
        _startTab.SelectedIndex = 0;
        _hideTab.IsChecked = new RetraceSettings().HideTabWhileRecording;
        var dflt = new RetraceSettings();
        _autoDetect.IsChecked = dflt.AutoDetectBehavior;
        _checkModelSpace.IsChecked = dflt.CheckModelSpace;
        _basicCheck.IsChecked = dflt.BasicCheck;
        foreach (var (id, box) in _basicItems) box.IsChecked = dflt.BasicCheckItems.Contains(id);
        var defaults = new HashSet<string>(dflt.CheckBehaviors);
        foreach (var (id, box) in _behaviorBoxes) box.IsChecked = defaults.Contains(id);
        foreach (var (id, box) in _recordBoxes) box.IsChecked = dflt.RecordBehaviors.Contains(id);
        SysvarListEdit.Reset(_sysAdd, _sysRemove);
        ShowSysvarSummary();
        RefreshBehaviors();
        _tdocFront.IsChecked = true;
        _tdocAnnotate.IsChecked = true;
        _tdocDelay.Text = new RetraceSettings().TdocStepDelayMs.ToString();
        _tdocDelayMsg.Text = "";
        _suiteTimeout.Text = new RetraceSettings().SuiteStepTimeoutSeconds.ToString();
        _suiteTimeoutMsg.Text = "";
        SetKey(KeyChord.Default);
    }

    /// <summary>Save: collect, and close with Saved set. A value that is not valid keeps the window open with its message.</summary>
    void Save()
    {
        if (!Collect(Result, true)) return;
        Saved = true;
        Close();
    }

    /// <summary>Every control's value as one text, for the unsaved-changes check. It reads the controls as they are, with no validation.</summary>
    string RawState() => SettingsClose.State(new object?[]
    {
        _rows.Select(r => r.Box.Text), _shots.IsChecked, _dialogValues.IsChecked, _autoFill.IsChecked, _review.IsChecked, _showUi.IsChecked, _sdiDiscard.IsChecked, _uiPrompts.IsChecked, _loadedCuix.IsChecked,
        _captureRibbon.IsChecked, _allWorkspaces.IsChecked, _statusBoard.IsChecked, _showClickArrows.IsChecked, _testDoc.State(),
        _tdocFront.IsChecked, _tdocAnnotate.IsChecked, _tdocDelay.Text, _suiteTimeout.Text, _postZoom.SelectedIndex, _recordZoom.SelectedIndex, _postZoomCtx.SelectedIndex, _recordZoomCtx.SelectedIndex, _shotMode.SelectedIndex, _tabPos.SelectedIndex, _startTab.SelectedIndex, _hideTab.IsChecked,
        _keyValue, _autoDetect.IsChecked, _checkModelSpace.IsChecked, _basicCheck.IsChecked, _basicItems.Select(b => b.Box.IsChecked), _behaviorBoxes.Select(b => b.Box.IsChecked),
        _recordBoxes.Select(b => b.Box.IsChecked), _sysAdd, _sysRemove,
    });

    /// <summary>Writes what the window holds into <paramref name="s"/>. False when a number is not valid (with <paramref name="show"/>: the message is shown and the box focused).</summary>
    bool Collect(RetraceSettings s, bool show)
    {
        if (!int.TryParse(_tdocDelay.Text.Trim(), out var delay) || delay < 0 || delay > RetraceSettings.MaxTdocStepDelayMs)
        {
            if (show)
            {
                _tdocDelayMsg.Text = $"a whole number from 0 to {RetraceSettings.MaxTdocStepDelayMs}";
                _tdocDelayMsg.Foreground = Brushes.Firebrick;
                _tdocDelay.Focus();
            }
            return false;
        }
        if (!int.TryParse(_suiteTimeout.Text.Trim(), out var suiteSecs) || suiteSecs < RetraceSettings.MinSuiteTimeoutSeconds || suiteSecs > RetraceSettings.MaxSuiteTimeoutSeconds)
        {
            if (show)
            {
                _suiteTimeoutMsg.Text = $"a whole number from {RetraceSettings.MinSuiteTimeoutSeconds} to {RetraceSettings.MaxSuiteTimeoutSeconds}";
                _suiteTimeoutMsg.Foreground = Brushes.Firebrick;
                _suiteTimeout.Focus();
            }
            return false;
        }
        if (_basicCheck.IsChecked == true && !_basicItems.Any(b => b.Box.IsChecked == true))
        {
            if (show) _basicMsg.Text = "tick at least one thing to count, or turn the basic check off";
            return false;
        }
        s.SourceFolder = _rows[0].Box.Text.Trim().Trim('"');
        s.DocsFolder = RetraceSettings.Normalize(_rows[1].Box.Text, s.DefaultDocs);
        s.TestsFolder = RetraceSettings.Normalize(_rows[2].Box.Text, s.DefaultTests);
        s.CapturesFolder = RetraceSettings.Normalize(_rows[3].Box.Text, s.DefaultCaptures);
        s.EditorPath = RetraceSettings.Normalize(_rows[4].Box.Text, RetraceSettings.DefaultEditor());
        s.Screenshots = _shots.IsChecked == true;
        s.DialogValues = _dialogValues.IsChecked == true;
        s.AutoFillDialogs = _autoFill.IsChecked == true;
        s.ReviewCheckpoints = _review.IsChecked == true;
        s.ShowDrivenUi = _showUi.IsChecked == true;
        s.SdiDiscardChanges = _sdiDiscard.IsChecked == true;
        s.PromptStyle = _uiPrompts.IsChecked == true ? PromptStyles.Ui : PromptStyles.CommandLine;
        s.LoadedCustomization = _loadedCuix.IsChecked == true;
        s.CaptureRibbon = _captureRibbon.IsChecked == true;
        s.CaptureAllWorkspaces = _allWorkspaces.IsChecked == true;
        s.StatusBoard = _statusBoard.IsChecked == true;
        s.ShowClickArrows = _showClickArrows.IsChecked == true;
        s.PictureMarkers = _testDoc.Markers;
        s.OverviewPage = _testDoc.Overview;
        s.AllPictures = _testDoc.AllPictures;
        s.ExportDocx = _docx.IsChecked == true;
        s.RecordZoom = ZoomValue(_recordZoom, _recordZoomCtx, RecordZoomChoices);
        s.PostTestZoom = ZoomValue(_postZoom, _postZoomCtx, PostZoomChoices);
        s.ExportXlsx = _xlsx.IsChecked == true;
        s.ScreenshotMode = _shotMode.SelectedIndex >= 0 ? ShotModeChoices[_shotMode.SelectedIndex].Value : new RetraceSettings().ScreenshotMode;
        var pos = _tabPos.SelectedIndex >= 0 ? _tabPosValues[_tabPos.SelectedIndex] : RibbonTabPosition.AfterHome;
        s.RibbonTabPosition = pos == RibbonTabPosition.AfterHome ? "" : pos;
        s.RecordStartTab = _startTab.SelectedIndex >= 0 ? StartTabChoices[_startTab.SelectedIndex].Value : RecordStartTab.Home;
        s.HideTabWhileRecording = _hideTab.IsChecked == true;
        s.CheckpointKey = _keyValue;
        s.AutoDetectBehavior = _autoDetect.IsChecked == true;
        s.CheckModelSpace = _checkModelSpace.IsChecked == true;
        s.BasicCheck = _basicCheck.IsChecked == true;
        s.BasicCheckItems = BasicCheckRules.Clean(_basicItems.Where(b => b.Box.IsChecked == true).Select(b => b.Id));
        s.CheckBehaviors = BehaviorSettingsModel.FromTicks(_behaviorBoxes.Where(b => b.Box.IsChecked == true).Select(b => b.Id), s.CheckBehaviors);
        s.RecordBehaviors = BehaviorSettingsModel.FromTicks(_recordBoxes.Where(b => b.Box.IsChecked == true).Select(b => b.Id), s.RecordBehaviors);
        s.SysvarsAdd = new List<string>(_sysAdd);
        s.SysvarsRemove = new List<string>(_sysRemove);
        s.TdocBringToFront = _tdocFront.IsChecked == true;
        s.TdocAnnotate = _tdocAnnotate.IsChecked == true;
        s.TdocStepDelayMs = delay;
        s.SuiteStepTimeoutSeconds = suiteSecs;
        return true;
    }
}
