namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project). The decisions behind the Quick Access Toolbar button that shows and hides
// the Retrace tab: the wanted state of the tab (the person's choice and the hide while a recording runs), what to do for what the toolbar holds,
// when the next check is due, and the command-line words.

/// <summary>What the ribbon must do about the Retrace tab.</summary>
public enum TabChange { None, Hide, Show }

/// <summary>A change and whether the tab must become (Show) or is leaving (Hide) the active tab.</summary>
public readonly record struct TabMove(TabChange Change, bool Activate)
{
    public static readonly TabMove None = new(TabChange.None, false);
}

/// <summary>
/// The wanted state of the Retrace tab: hidden by the person (the Quick Access Toolbar button, RETRACETAB) or hidden by Retrace while a recording runs
/// (setting <c>hideTabWhileRecording</c>). A choice of the person always wins: after it the end of the recording does not undo anything.
/// The state lives for one AutoCAD session (every start shows the tab) and survives a rebuild of the ribbon: <see cref="WantHidden"/> is what a tab is built with.
/// </summary>
public sealed class RetraceTabState
{
    bool _userHidden, _autoHidden, _autoWasActive;

    /// <summary>The person hid the tab.</summary>
    public bool UserHidden => _userHidden;
    /// <summary>Retrace hid the tab because a recording runs.</summary>
    public bool AutoHidden => _autoHidden;
    /// <summary>The tab must be hidden now (a tab that is built is built with this).</summary>
    public bool WantHidden => _userHidden || _autoHidden;

    /// <summary>The person chose (button, RETRACETAB, RETRACERIBBON). It ends the automatic hide: the end of the recording leaves the tab as chosen.</summary>
    public TabMove UserSet(bool show)
    {
        _userHidden = !show;
        _autoHidden = false;
        _autoWasActive = false;
        return new TabMove(show ? TabChange.Show : TabChange.Hide, true);
    }

    /// <summary>The tab as the toggle asks for it, from what the ribbon shows now (the person may have used AutoCAD's Show Tabs menu): shown now = hide it, hidden now = show it.</summary>
    public TabMove UserToggle(bool showingNow) => UserSet(!showingNow);

    /// <summary>The ribbon's live tab against the wanted state, looked at on Idle. A disagreement is the person's choice (AutoCAD's own Show Tabs menu): a tab shown there is wanted shown (also while the recording had hidden it:
    /// the stop then leaves it), a tab hidden there is wanted hidden. True when the state changed.</summary>
    public bool SyncLive(bool showingNow)
    {
        if (showingNow && _autoHidden) { _autoHidden = false; _autoWasActive = false; return true; }
        if (showingNow && _userHidden) { _userHidden = false; return true; }
        if (!showingNow && !WantHidden) { _userHidden = true; return true; }
        return false;
    }

    /// <summary>A recording has started. Hides the tab only when the setting is on and the tab is showing now (not hidden by the person or the Show Tabs menu).
    /// <paramref name="wasActive"/>: the Retrace tab is the active tab now; the end of the recording then makes it the active tab again.</summary>
    public TabMove RecordingStarted(bool settingOn, bool tabShowing, bool wasActive)
    {
        _autoHidden = false;
        _autoWasActive = false;
        if (!settingOn || _userHidden || !tabShowing) return TabMove.None;
        _autoHidden = true;
        _autoWasActive = wasActive;
        return new TabMove(TabChange.Hide, wasActive);
    }

    /// <summary>The recording has ended (any way). Shows the tab only if the automatic hide hid it and nobody chose since; it becomes the active tab only when it was when the recording started.</summary>
    public TabMove RecordingStopped()
    {
        if (!_autoHidden) return TabMove.None;
        _autoHidden = false;
        var activate = _autoWasActive;
        _autoWasActive = false;
        return new TabMove(TabChange.Show, activate);
    }
}

/// <summary>Watches whether a recording runs, from the Idle tick, and keeps the start or the end until it has been dealt with: the ribbon or its tab may not exist yet at the first Idle (an autostart recording), and
/// a later change replaces an older one that was never dealt with (a start that is followed by an end before the ribbon was ready needs nothing). Any way a recording starts (the Record button, a typed command, a
/// script, autostart) or ends (RETRACESTOP, -RETRACESTOP, AutoCAD closing) is seen from <c>IsRecording</c>; a RETRACERECORD that replaces a running recording keeps <c>IsRecording</c> true, so the recorder's start
/// counter (<c>generation</c>) tells: that is an end and a start (<see cref="Edge.Restarted"/>).</summary>
public sealed class RecordingEdge
{
    bool _was;
    int _generation;

    public enum Edge { None, Started, Ended, Restarted }

    /// <summary>The change not dealt with yet.</summary>
    public Edge Pending { get; private set; }

    public void Observe(bool recording, int generation)
    {
        if (recording != _was)
        {
            _was = recording;
            _generation = generation;
            Pending = recording ? Edge.Started : Edge.Ended;
            return;
        }
        if (!recording || generation == _generation) return;
        _generation = generation;
        // a recording that replaced the one before it: the end of the first and the start of the second (a start that was not dealt with yet stays one start)
        Pending = Pending == Edge.Started ? Edge.Started : Edge.Restarted;
    }

    /// <summary>The pending change has been dealt with.</summary>
    public void Done() => Pending = Edge.None;

    /// <summary>The person chose the tab's state (the button, RETRACETAB, RETRACERIBBON): a start that is still waiting must not hide the tab again, so it is finished without a hide.</summary>
    public void PersonChose()
    {
        if (Pending is Edge.Started or Edge.Restarted) Pending = Edge.None;
    }

    /// <summary>The change to deal with now, or None when it has to wait; it is then no longer pending. A start (or restart) waits for the ribbon and the tab, an end that has something to show waits for the ribbon, and for the ribbon to be quiet when
    /// the tab has to be built; nothing is done during a ribbon capture. An end with nothing hidden is finished at once (it has nothing to do).</summary>
    public Edge TakeIfReady(bool ribbonThere, bool tabThere, bool captureRunning, bool ribbonSettled, bool autoHidden)
    {
        var e = Pending;
        if (e == Edge.None || captureRunning) return Edge.None;
        switch (e)
        {
            case Edge.Started:
            case Edge.Restarted:
                if (!ribbonThere || !tabThere) return Edge.None;
                break;
            case Edge.Ended:
                if (autoHidden)
                {
                    if (!ribbonThere) return Edge.None;
                    if (!tabThere && !ribbonSettled) return Edge.None;
                }
                break;
        }
        Pending = Edge.None;
        return e;
    }
}

/// <summary>A button the Quick Access check looks after: its id and the name its log lines use ("Retrace" gives the lines of the first button, "Retrace checkpoint" those of the second).</summary>
public sealed class QatButtonDef
{
    public QatButtonDef(string id, string noun) { Id = id; Noun = noun; }

    public string Id { get; }
    public string Noun { get; }
    public string AddedAtStart => $"quick access: {Noun} button added (start)";
    public string AddedAgain => $"quick access: {Noun} button added again (was missing at the 30 s check)";
    public string AddedAfterRebuild => $"quick access: {Noun} button added again (the ribbon was rebuilt)";
    public string RemovedExtras(int removed) => $"quick access: removed {removed} extra {Noun} button{(removed == 1 ? "" : "s")} (one is enough)";
    public string PausedLine => $"quick access: the toolbar dropped the {Noun} button again and again; adding it is paused for a few checks";
}

/// <summary>What the check of the Quick Access Toolbar does for what it holds.</summary>
public enum QatAction { None, Add, RemoveExtras }

public static class QatRules
{
    public const string ButtonId = "RETRACE_TABTOGGLE";
    public const int IntervalMs = 30_000;

    /// <summary>Exactly one item with the button's id is right: none is added, more than one is cut back to one.</summary>
    public static QatAction Decide(int itemsWithId) => itemsWithId <= 0 ? QatAction.Add : itemsWithId > 1 ? QatAction.RemoveExtras : QatAction.None;

    public const string AddedAtStart = "quick access: Retrace button added (start)";
    public const string AddedAgain = "quick access: Retrace button added again (was missing at the 30 s check)";
    public const string AddedAfterRebuild = "quick access: Retrace button added again (the ribbon was rebuilt)";

    /// <summary>The checkpoint button: one click adds a checkpoint the way the checkpoint shortcut does (taken at the end of a running command, which is not cancelled).</summary>
    public const string MarkButtonId = "RETRACE_QATMARK";
    public const string MarkTip = "Add a checkpoint (Retrace). Does not cancel the command you are in: the checkpoint is taken when it ends.";
    public const string NotRecordingLine = "Not recording. Use RETRACERECORD.";
    public const string ReplayLine = "quick access: the checkpoint button was clicked during a replay; nothing was done";

    /// <summary>The recording buttons: they run RETRACERECORD and RETRACESTOP as the tab's buttons do, after <see cref="RecordClick"/>.</summary>
    public const string RecordButtonId = "RETRACE_QATRECORD", StopButtonId = "RETRACE_QATSTOP";
    public const string RecordTip = "Start recording a manual test (Retrace). Asks for a name.";
    public const string StopTip = "Stop recording (Retrace) and write the steps.";
    public const string AlreadyRecordingLine = "Already recording. Stop this recording first.";
    public const string RecordReplayLine = "quick access: a recording button was clicked while tests run; nothing was done";

    /// <summary>The buttons the check looks after, in toolbar order: show/hide the tab, start, stop, checkpoint, directly next to each other.</summary>
    public static readonly IReadOnlyList<QatButtonDef> Buttons = new[]
    {
        new QatButtonDef(ButtonId, "Retrace"),
        new QatButtonDef(RecordButtonId, "Retrace start"),
        new QatButtonDef(StopButtonId, "Retrace stop"),
        new QatButtonDef(MarkButtonId, "Retrace checkpoint"),
    };

    /// <summary>Where a missing button goes, given the ids of the toolbar's items in order: directly after the button before it in <see cref="Buttons"/> when that one is there, else directly before the button after it, else at the end.
    /// So the buttons end up next to each other in the same order after every re-add, also when only some of them were missing. Buttons the person moved apart are not touched.</summary>
    public static int InsertIndex(IReadOnlyList<string?> ids, string buttonId)
    {
        var at = -1;
        for (var i = 0; i < Buttons.Count; i++) if (Buttons[i].Id == buttonId) at = i;
        if (at < 0) return ids.Count;
        for (var b = at - 1; b >= 0; b--)
            for (var i = ids.Count - 1; i >= 0; i--) if (ids[i] == Buttons[b].Id) return i + 1;
        for (var b = at + 1; b < Buttons.Count; b++)
            for (var i = 0; i < ids.Count; i++) if (ids[i] == Buttons[b].Id) return i;
        return ids.Count;
    }

    /// <summary>Which of several items with the same id stays: the one in the longest row of different Retrace buttons (so they stay together), of equal ones the first. Returns an index of <paramref name="ids"/>, -1 when none has the id.</summary>
    public static int PickToKeep(IReadOnlyList<string?> ids, string buttonId)
    {
        int best = -1, bestRow = 0;
        for (var i = 0; i < ids.Count; i++)
        {
            if (ids[i] != buttonId) continue;
            var row = new HashSet<string?> { buttonId };
            for (var k = i - 1; k >= 0 && IsButton(ids[k]) && row.Add(ids[k]); k--) { }
            for (var k = i + 1; k < ids.Count && IsButton(ids[k]) && row.Add(ids[k]); k++) { }
            if (row.Count > bestRow) { best = i; bestRow = row.Count; }
        }
        return best;
    }

    static bool IsButton(string? id) => Buttons.Any(b => b.Id == id);

    public static string RemovedExtras(int removed) => $"quick access: removed {removed} extra Retrace button{(removed == 1 ? "" : "s")} (one is enough)";

    /// <summary>The tooltip: what a click does now.</summary>
    public static string Tip(bool tabShowing) => tabShowing ? "Hide the Retrace tab" : "Show the Retrace tab";

    /// <summary>The line RETRACETAB and -RETRACETAB print: what the tab is now.</summary>
    public static string StateLine(bool tabShowing) =>
        tabShowing ? "The Retrace tab is shown." : "The Retrace tab is hidden. Click the Retrace button on the Quick Access Toolbar, or type RETRACETAB, to show it.";

    /// <summary>The answer to the -RETRACETAB question: Show, Hide or Toggle (first letters and any case are enough); empty = Toggle; null = not understood.</summary>
    public static string? Keyword(string? answer)
    {
        var t = (answer ?? "").Trim();
        if (t.Length == 0) return "Toggle";
        foreach (var k in new[] { "Show", "Hide", "Toggle" })
            if (k.StartsWith(t, StringComparison.OrdinalIgnoreCase)) return k;
        return null;
    }
}

/// <summary>What a click on the checkpoint button does, from what is true at the next Idle.</summary>
public enum MarkClickAction { Nothing, PrintNotRecording, Take }

public static class MarkClick
{
    /// <summary>During a replay: nothing. No recording: the "Not recording" line. A checkpoint is already pending for the running command (the shortcut was pressed in it): it stands, the click adds nothing (taking one would wipe
    /// the cursor context the shortcut stored). Otherwise the checkpoint is taken the way the shortcut takes it.</summary>
    public static MarkClickAction Decide(bool replayRunning, bool recording, bool checkpointPending) =>
        replayRunning ? MarkClickAction.Nothing
        : !recording ? MarkClickAction.PrintNotRecording
        : checkpointPending ? MarkClickAction.Nothing
        : MarkClickAction.Take;
}

/// <summary>What a click on the start or the stop button does.</summary>
public enum RecordClickAction { Nothing, PrintAlreadyRecording, PrintNotRecording, Run }

public static class RecordClick
{
    /// <summary>Stop while a recording runs always stops it, also during a replay (a replay can be recorded): the person must not think it stopped when it did not. Any other click while tests run
    /// (<paramref name="testsRunning"/>: a replay, or a suite or training run between two tests) does nothing: it would cancel the replayed command or the next test. Start while a recording runs: a line, because RETRACERECORD
    /// would end that recording and begin another one, and a toolbar button is easily hit by mistake. Stop with no recording: the "Not recording" line.</summary>
    public static RecordClickAction Decide(bool start, bool testsRunning, bool recording) =>
        !start && recording ? RecordClickAction.Run
        : testsRunning ? RecordClickAction.Nothing
        : start ? recording ? RecordClickAction.PrintAlreadyRecording : RecordClickAction.Run
        : RecordClickAction.PrintNotRecording;
}

/// <summary>One <see cref="QatGuard"/> and one <see cref="DistinctOnce"/> (the failure log) per button id: the toolbar dropping one button again and again never pauses the other, and two buttons that fail with the same message
/// each log once (a single memory shared by both would alternate and log on every check).</summary>
public sealed class QatGuards
{
    readonly Dictionary<string, QatGuard> _byId = new();
    readonly Dictionary<string, DistinctOnce> _failures = new();

    public DistinctOnce Failures(string buttonId)
    {
        if (!_failures.TryGetValue(buttonId, out var d)) _failures[buttonId] = d = new DistinctOnce();
        return d;
    }

    public QatGuard For(string buttonId)
    {
        if (!_byId.TryGetValue(buttonId, out var g)) _byId[buttonId] = g = new QatGuard();
        return g;
    }
}

/// <summary>The back-off of the re-add: a toolbar that drops the button every time must cost a bounded number of log lines and adds. After <see cref="Streak"/> checks in a row that each had to add the button again,
/// the next re-add is not made: one pause, <c>2, 4, 8 ... up to 64</c> checks long (the 30 s check itself keeps running and counts the pause down). A check that finds exactly one button ends the streak and the doubling.</summary>
public sealed class QatGuard
{
    public const int Streak = 5, MaxPause = 64;
    int _streak, _skip, _trips;

    public enum Gate { Allowed, JustPaused, Paused }

    /// <summary>Asked when a check found no button. <paramref name="again"/>: the button was added before in this session (the very first add is never held back).</summary>
    public Gate TryAdd(bool again)
    {
        if (!again) return Gate.Allowed;
        if (_skip > 0) { _skip--; return Gate.Paused; }
        if (_streak >= Streak)
        {
            _trips++;
            _skip = Math.Min(1 << Math.Min(_trips, 6), MaxPause) - 1;
            _streak = 0;
            return Gate.JustPaused;
        }
        _streak++;
        return Gate.Allowed;
    }

    /// <summary>A check found exactly one button.</summary>
    public void Ok() { _streak = 0; _trips = 0; _skip = 0; }

    public const string PausedLine = "quick access: the toolbar dropped the Retrace button again and again; adding it is paused for a few checks";
}
