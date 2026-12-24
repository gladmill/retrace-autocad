using System.Windows;
using System.Windows.Media;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.Windows;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Retrace.AutoCad;

/// <summary>Creates the tab once the ribbon exists and again if AutoCAD rebuilds the ribbon (workspace switch). Checked on Idle, at most once a second.</summary>
public static class RibbonInstaller
{
    static bool _hooked;
    static long _lastCheck;
    static readonly RestoreFlag _maybeMissing = new();        // set by the event handlers (they do no work), taken by the next Idle
    static readonly RestoreGuard _guard = new();
    static readonly DistinctOnce _failureLog = new();
    static RibbonControl? _watched;                            // the ribbon whose tab collection we listen to
    static bool _busy;                                         // our own changes to the tab collection raise no flag
    static string? _lastFailure;
    static string? _pending;                                   // the reason of a check that is waiting (for the ribbon to settle, or for a capture to end)
    static long _lastChange;                                   // when the tab collection last changed (set by the handler)
    static long _activateUntil;                                // RETRACERIBBON asked for the tab to be active; honoured by the next repair until this tick
    static readonly LastTabTracker _lastTab = new();           // the tab that was active before the Retrace tab (setting recordStartTab = last)
    static bool _everBuilt;                                    // the tab has been built once in this session: a later build is a repair
    static readonly RetraceTabState _state = new();            // the wanted state of the tab: hidden by the person, or by Retrace while a recording runs (Core/TabToggle)
    static readonly RecordingEdge _edge = new();               // a recording started or ended, seen from the Idle tick, whichever way it did
    static readonly DistinctOnce _qatFailureLog = new();
    static System.Windows.Threading.DispatcherTimer? _qatTimer;   // the 30 s check of the Quick Access Toolbar (Idle does not fire while AutoCAD sits idle)
    static volatile bool _qatAsap = true;                      // check at the next Idle: the first moment, a rebuilt ribbon
    static readonly HashSet<string> _qatEver = new();          // the buttons (by id) that were added once in this session
    static readonly DistinctOnce _qatStateLog = new();
    static string? _qatTipApplied;                             // the tooltip the button was last made with (never read back from the toolbar)
    static volatile bool _qatTipDirty;                         // the wanted tooltip differs: the next Idle replaces the button
    static readonly QatGuards _qatGuards = new();              // per button: holds the re-add back when the toolbar drops that button every time (one button's trouble never pauses the other)
    static volatile bool _markClicked;                         // the checkpoint button was clicked: the next Idle takes the checkpoint (the click itself does nothing else)


    public static void Install()
    {
        if (_hooked) return;
        _hooked = true;
        AcApp.Idle += OnIdle;
        try
        {
            AcApp.SystemVariableChanged += OnSysVar;
        }
        catch (System.Exception ex) { Log.Error("filedia hooks", ex); }
        try { ComponentManager.ItemInitialized += OnItemInitialized; }
        catch (System.Exception ex) { Log.Error("ribbon hooks", ex); }
        try
        {
            _qatTimer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(QatRules.IntervalMs) };
            _qatTimer.Tick += (_, _) => { QatCheck(QatRules.AddedAgain); if (_qatTipDirty) { _qatTipDirty = false; ReplaceQatButton(); } };   // runs on the UI thread, with no event of AutoCAD involved
            _qatTimer.Start();
        }
        catch (System.Exception ex) { Log.Error("quick access timer", ex); }
    }

    public static void Uninstall()
    {
        if (!_hooked) return;
        _hooked = false;
        AcApp.Idle -= OnIdle;
        try
        {
            AcApp.SystemVariableChanged -= OnSysVar;
        }
        catch (System.Exception) { }
        try { ComponentManager.ItemInitialized -= OnItemInitialized; } catch (System.Exception) { }
        Unwatch();
        try { _qatTimer?.Stop(); _qatTimer = null; } catch (System.Exception) { }
        QatRemove();
        try
        {
            var rc = ComponentManager.Ribbon;
            var tab = rc?.Tabs.FirstOrDefault(t => t.Id == RetraceTab.TabId);
            if (tab != null) rc!.Tabs.Remove(tab);
        }
        catch (System.Exception) { }
    }

    // Handlers only mark "the tab may be missing" and note when the ribbon last changed; the work is done by the next Idle tick (AGENTS.md: no work in AutoCAD event handlers).
    static void OnTabsChanged(object? s, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_busy) return;
        _lastChange = Environment.TickCount64;
        if (e.Action is System.Collections.Specialized.NotifyCollectionChangedAction.Remove or System.Collections.Specialized.NotifyCollectionChangedAction.Replace or System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            _maybeMissing.Set(RestoreReason.CollectionChanged);
    }

    // Only remembers an id (no work in AutoCAD event handlers): the tab that is active, unless it is the Retrace tab.
    static void OnRibbonProperty(object? s, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == "ActiveTab") NoteActive(s as RibbonControl); }

    static void NoteActive(RibbonControl? rc)
    {
        // not while the ribbon capture switches tabs itself or a replay clicks through them: those are not the person's tabs
        if (RibbonCapture.Running || Replayer.Current != null) return;
        try { _lastTab.Note((rc ?? _watched)?.ActiveTab?.Id, RetraceTab.TabId); } catch (System.Exception) { }
    }

    static void OnItemInitialized(object? s, EventArgs e) { if (!_busy) _maybeMissing.Set(RestoreReason.ItemInitialized); }   // fires for every ribbon item: only asks for a check

    static void Unwatch()
    {
        var old = _watched;
        _watched = null;
        if (old == null) return;
        try { (old.Tabs as System.Collections.Specialized.INotifyCollectionChanged)!.CollectionChanged -= OnTabsChanged; } catch (System.Exception) { }
        try { old.PropertyChanged -= OnRibbonProperty; } catch (System.Exception) { }
    }

    /// <summary>Listens to the tab collection of <paramref name="rc"/>, and stops listening to the one before. True when this is a different ribbon than the one watched before.</summary>
    static bool Watch(RibbonControl rc)
    {
        if (ReferenceEquals(_watched, rc)) return false;
        var hadOne = _watched != null;
        Unwatch();
        try { if (rc.Tabs is System.Collections.Specialized.INotifyCollectionChanged n) n.CollectionChanged += OnTabsChanged; _watched = rc; rc.PropertyChanged += OnRibbonProperty; NoteActive(rc); }
        catch (System.Exception ex) { Log.Error("ribbon watch", ex); }
        return hadOne;
    }

    static void OnIdle(object? s, EventArgs e)
    {
        try
        {
            var now = Environment.TickCount64;
            _edge.Observe(Recorder.Instance.IsRecording, Recorder.Instance.StartCount);
            if (_qatTipDirty) { _qatTipDirty = false; ReplaceQatButton(); }   // the tooltip changed (a click, a command): the button is replaced here, not inside the click
            if (_markClicked) TakeMarkClick();                                // the checkpoint button: its click only set the flag
            if (_edge.Pending != RecordingEdge.Edge.None) OnRecordingEdge();   // hide the tab when a recording starts, show it when it ends (kept until the ribbon is ready)
            if (_startPending is { } st && Recorder.Instance.IsRecording) { _startPending = null; DoRecordStart(st); }   // setting recordStartTab, asked for by RETRACERECORD
            else _startPending = null;
            if (_watched != null) NoteActive(_watched);                     // the active tab, read on every Idle (a property read): a quick tab visit is not missed
            if (_fileDiaDirty) { _fileDiaDirty = false; RefreshFileDia(); }   // a FILEDIA change: show it at once
            if (_activateUntil != 0 && now > _activateUntil) _activateUntil = 0;   // RETRACERIBBON's "make it active" request expires
            var taken = _maybeMissing.Take();                                // an event said the tab may be gone: look now, not at the next second
            if (taken != null) _pending ??= taken;
            var due = now - _lastCheck >= 1000;
            if (_pending == null && !due) return;
            if (due) _lastCheck = now;
            if (RibbonCapture.Running) return;                               // RETRACECAPTURERIBBON switches workspaces itself: repair after it, uncounted
            var rc = ComponentManager.Ribbon;
            if (rc == null) return;                                          // no ribbon yet: the pending request stays, the next second looks again
            if (Watch(rc)) { _pending ??= RestoreReason.RibbonReplaced; _qatAsap = true; }
            if (taken is RestoreReason.WorkspaceChanged or RestoreReason.RibbonReplaced) _qatAsap = true;
            if (_qatAsap && RestoreSettle.Ready(now, _lastChange)) { _qatAsap = false; QatCheck(QatRules.AddedAfterRebuild); }   // the first moment the toolbar exists, and after a rebuilt ribbon
            if (rc.Tabs.Any(t => t.Id == RetraceTab.TabId))
            {
                _pending = null;
                if (due) { SyncLiveTab(rc); RefreshFromSettings(false); RefreshFileDia(); }   // settings.json changed elsewhere: follow it; FILEDIA: a cheap read, catches any missed event
                return;
            }
            // The tab is not in the collection. Only that is repaired by itself (a hidden tab or a closed ribbon is the user's choice).
            if (RibbonRestoreRules.Auto(Look(rc)) == RibbonAction.None) { _pending = null; return; }
            if (_everBuilt && !RestoreSettle.Ready(now, _lastChange)) return;   // AutoCAD is still changing the ribbon: wait until it is quiet (one rebuild = one repair)
            var reason = _pending ?? RestoreReason.Periodic;
            _pending = null;
            if (_everBuilt)   // the first build at start-up is no repair and is not counted
                switch (_guard.Try(now, reason == RestoreReason.CollectionChanged))
                {
                    case RestoreGuard.Gate.Stopped: return;
                    case RestoreGuard.Gate.JustStopped:
                        Log.Info(RestoreLog.Stopped(_guard.Trips, _guard.PauseMs, _lastFailure));
                        return;
                }
            _lastCheck = now;
            if (TryBuild(rc, out _))
            {
                if (_everBuilt) Log.Info("ribbon: Retrace tab restored: " + reason);
                _everBuilt = true;
                if (_activateUntil != 0)   // RETRACERIBBON asked for the tab to be the active one and the ribbon dropped it again
                {
                    _activateUntil = 0;
                    var tab = rc.Tabs.FirstOrDefault(t => t.Id == RetraceTab.TabId);
                    if (tab != null && !_state.WantHidden) { _busy = true; try { tab.IsActive = true; } finally { _busy = false; } }
                }
                RefreshFromSettings(true);
                RefreshFileDia();
            }
        }
        catch (System.Exception ex) { Log.Error("ribbon create", ex); }
    }

    /// <summary>Builds the tab, adds it to <paramref name="rc"/>, shows the checkpoint key and places it. On a failure the text is kept for the stop line and RETRACERIBBON, and logged once per distinct text.</summary>
    static bool TryBuild(RibbonControl rc, out string? failure)
    {
        failure = null;
        _busy = true;
        try
        {
            var tab = RetraceTab.Build();
            rc.Tabs.Add(tab);
            ShowCheckpointKey(tab);
            Place(rc, tab, RibbonTabPosition.ReadSettingFromDisk());
            if (_state.WantHidden) tab.IsVisible = false;   // hidden by the person or while a recording runs: a rebuilt tab stays hidden
            _lastFailure = null;
            _failureLog.IsNew(null);
            return true;
        }
        catch (System.Exception ex)
        {
            failure = ex.GetType().Name + ": " + ex.Message;
            _lastFailure = failure;
            if (_failureLog.IsNew(failure)) Log.Error("ribbon create", ex);
            return false;
        }
        finally { _busy = false; }
    }

    // ---- The Retrace tab: shown or hidden (the Quick Access Toolbar button, RETRACETAB, the recording) -------------------------------------------------

    static RibbonTab? OwnTab(RibbonControl? rc) => rc?.Tabs.FirstOrDefault(t => t.Id == RetraceTab.TabId);

    /// <summary>RETRACETAB / -RETRACETAB / the button: <paramref name="how"/> is Show, Hide or Toggle. Toggle decides from the tab as the ribbon shows it now (AutoCAD's Show Tabs menu may have changed it).
    /// Returns the one line that says what the tab is now, or why nothing changed. Never throws.</summary>
    public static string SetTab(string how, string source)
    {
        try
        {
            var rc = ComponentManager.Ribbon;
            if (rc == null) return "The ribbon is not there. Type RIBBON, then RETRACETAB.";
            var tab = OwnTab(rc);
            var showingNow = tab?.IsVisible ?? !_state.WantHidden;
            var move = how switch { "Show" => _state.UserSet(true), "Hide" => _state.UserSet(false), _ => _state.UserToggle(showingNow) };
            _edge.PersonChose();   // a recording start that is still waiting must not hide the tab again
            var open = RibbonOpen(rc);
            if (!ApplyMove(rc, move, RecordStartTab.Last, source, out var why))
            {
                if (move.Change == TabChange.Hide) _state.UserSet(true);   // not hidden after all: the wanted state is what the ribbon shows
                return why ?? "The Retrace tab could not be changed (see retrace.log).";
            }
            var line = QatRules.StateLine(!_state.WantHidden);
            if (!_state.WantHidden && !open) line += " The ribbon is closed: type RIBBON to open it.";
            return line;
        }
        catch (System.Exception ex)
        {
            Log.Error("RETRACETAB", ex);
            return "RETRACETAB failed: " + ex.Message;
        }
    }

    /// <summary>The button's click: it only calls <see cref="SetTab"/>, which logs. A person sees the tab change; any line that is more than the plain state is printed.</summary>
    internal static void ToggleFromButton()
    {
        var line = SetTab("Toggle", "button");
        if (line != QatRules.StateLine(true) && line != QatRules.StateLine(false)) Commands.Print(line);
    }

    /// <summary>Does what <paramref name="move"/> says to the Retrace tab of <paramref name="rc"/>; false (with <paramref name="why"/>, a line for the command line) when it could not be done. A change that leaves the active tab is told to
    /// the recorder first, so it is no step, no tab event and no picture. The active Retrace tab is never hidden when no other tab can be made active: AutoCAD would pick one itself and the recorder would write a tab event for it.</summary>
    static bool ApplyMove(RibbonControl rc, TabMove move, string leaveMode, string source, out string? why)
    {
        why = null;
        if (move.Change == TabChange.None) return true;
        try
        {
            var tab = OwnTab(rc);
            if (move.Change == TabChange.Show)
            {
                if (tab == null)
                {
                    if (!TryBuild(rc, out var failure)) { why = RibbonRestoreRules.Message(RibbonFinding.TabMissing, false, failure ?? _lastFailure ?? "unknown"); return false; }
                    _everBuilt = true;
                    RefreshFromSettings(true);
                    RefreshFileDia();
                    tab = OwnTab(rc);
                }
                if (tab == null) { why = "The Retrace tab could not be built (see retrace.log)."; return false; }
                _busy = true;
                try { tab.IsVisible = true; if (move.Activate) tab.IsActive = true; }
                finally { _busy = false; }
                Log.Info($"tab: Retrace tab shown ({source})" + (move.Activate ? ", active" : ""));
            }
            else if (tab != null)
            {
                string? rule = null;
                if (ReferenceEquals(rc.ActiveTab, tab) || string.Equals(rc.ActiveTab?.Id, RetraceTab.TabId, StringComparison.OrdinalIgnoreCase))
                {
                    var facts = rc.Tabs.Select(t => new TabFact(t.Id ?? "", t.Title ?? "", t.IsVisible, t.IsContextualTab)).ToList();
                    var choice = RecordStartTab.Choose(leaveMode, facts, RetraceTab.TabId, _lastTab.Id, true);
                    var target = choice.TabId == null ? null : rc.Tabs.FirstOrDefault(t => string.Equals(t.Id, choice.TabId, StringComparison.OrdinalIgnoreCase));
                    if (target == null)
                    {
                        why = "The Retrace tab was left as it is: no other tab can be made the active one.";
                        Log.Info($"tab: Retrace tab not hidden ({source}): {choice.Rule}");
                        return false;
                    }
                    Recorder.Instance.NoteTabSwitch(target.Id);   // before the switch: the recorder reads the new active tab as already known
                    _busy = true;
                    try { rc.ActiveTab = target; if (!ReferenceEquals(rc.ActiveTab, target)) target.IsActive = true; }
                    catch (System.Exception ex) { Log.Error("tab leave", ex); }
                    finally { _busy = false; }
                    rule = choice.Rule;
                }
                _busy = true;
                try { tab.IsVisible = false; }
                finally { _busy = false; }
                try { Recorder.Instance.NoteTabSwitch(RecordStartTab.RecorderSyncId(rc.ActiveTab?.Id)); } catch (System.Exception) { }
                Log.Info($"tab: Retrace tab hidden ({source})" + (rule == null ? "" : ": " + rule) + $"; active tab is now {rc.ActiveTab?.Id ?? "none"}");
            }
            ShowQatState();
            return true;
        }
        catch (System.Exception ex)
        {
            Log.Error("tab change", ex);
            why = "The Retrace tab could not be changed: " + ex.Message;
            return false;
        }
    }

    /// <summary>Looked at on every due Idle: the live tab against the wanted state. A tab shown or hidden through AutoCAD's own Show Tabs menu is the person's choice and becomes the wanted state (so a rebuild builds it that way),
    /// and the button's tooltip follows the live tab. Never throws.</summary>
    static void SyncLiveTab(RibbonControl rc)
    {
        try
        {
            if (OwnTab(rc) is not { } tab) return;
            if (_state.SyncLive(tab.IsVisible)) Log.Info("tab: Retrace tab " + (tab.IsVisible ? "shown" : "hidden") + " in the ribbon's own Show Tabs menu: taken as the person's choice");
            ShowQatState();
        }
        catch (System.Exception ex) { Log.Error("tab sync", ex); }
    }

    /// <summary>A recording started, ended, or was replaced by a new one (seen on Idle: <see cref="RecordingEdge"/>). It is dealt with only when <see cref="RecordingEdge.TakeIfReady"/> says so: a start once the ribbon and the tab exist (an
    /// autostart recording starts before the tab is built), an end that must show the tab once the ribbon is there (and quiet, when the tab has to be built), never during a ribbon capture; until then it stays pending. A choice of the person
    /// while a start is pending finishes that start without a hide. Started and the setting <c>hideTabWhileRecording</c> on: the tab is hidden, also from a script and with <c>recordStartTab</c> = stay (the tab then goes to the last tab,
    /// else Home), and this is the one tab change of the record start (the record-start switch of <c>recordStartTab</c> is dropped for that start). Ended: the tab is shown again when this hid it. Restarted: both, in that order. Never throws.</summary>
    static void OnRecordingEdge()
    {
        try
        {
            var rc = ComponentManager.Ribbon;
            var edge = _edge.TakeIfReady(rc != null, OwnTab(rc) != null, RibbonCapture.Running, RestoreSettle.Ready(Environment.TickCount64, _lastChange), _state.AutoHidden);
            if (edge == RecordingEdge.Edge.None) return;
            if (edge is RecordingEdge.Edge.Ended or RecordingEdge.Edge.Restarted)
            {
                var move = _state.RecordingStopped();
                if (move.Change == TabChange.Show && rc != null) ApplyMove(rc, move, RecordStartTab.Last, "recording stopped", out _);   // a tab that cannot be built now is built shown by the next repair (the state says shown)
            }
            if (edge is RecordingEdge.Edge.Started or RecordingEdge.Edge.Restarted && rc != null && OwnTab(rc) is { } tab)
            {
                var on = RetraceSettings.Load().HideTabWhileRecording && Replayer.Current == null;
                var active = ReferenceEquals(rc.ActiveTab, tab) || string.Equals(rc.ActiveTab?.Id, RetraceTab.TabId, StringComparison.OrdinalIgnoreCase);
                var move = _state.RecordingStarted(on, tab.IsVisible, active);
                if (move.Change == TabChange.Hide)
                {
                    var mode = RecordStartTab.Normalize(RetraceSettings.Load().RecordStartTab);
                    if (ApplyMove(rc, move, mode == RecordStartTab.Stay ? RecordStartTab.Last : mode, "recording started", out _)) _startPending = null;
                    else _state.RecordingStopped();   // not hidden after all (no other tab to show): nothing to undo at the stop
                }
            }
        }
        catch (System.Exception ex) { Log.Error("recording edge", ex); }
    }

    // ---- The Quick Access Toolbar button -----------------------------------------------------------------------------------------------------------------

    static RibbonButton MakeQatButton(string id = QatRules.ButtonId)
    {
        if (id == QatRules.RecordButtonId) return MakePlainQatButton(id, "Retrace start", "record", QatRules.RecordTip, new RecordQatHandler(start: true));
        if (id == QatRules.StopButtonId) return MakePlainQatButton(id, "Retrace stop", "stop", QatRules.StopTip, new RecordQatHandler(start: false));
        if (id == QatRules.MarkButtonId) return MakePlainQatButton(id, "Retrace checkpoint", "check", QatRules.MarkTip, new MarkQatHandler());
        var b = new RibbonButton();
        b.Id = QatRules.ButtonId;
        b.Name = "Retrace tab";
        b.Text = "Retrace tab";
        b.ShowText = false;
        b.ShowImage = true;
        b.Size = RibbonItemSize.Standard;
        b.Image = RibbonIcons.Make("tabtoggle", 16);
        b.LargeImage = RibbonIcons.Make("tabtoggle", 32);
        var tip = QatRules.Tip(TabShowing());
        _qatTipApplied = tip;
        b.ToolTip = tip;
        b.Description = tip;
        b.CommandHandler = new TabToggleHandler();
        return b;
    }

    /// <summary>A button with an icon and a fixed tooltip. The checkpoint button's click only sets a flag (<see cref="MarkClicked"/>) and the checkpoint is taken at the next Idle, so no command is cancelled.</summary>
    static RibbonButton MakePlainQatButton(string id, string name, string icon, string tip, System.Windows.Input.ICommand handler)
    {
        var b = new RibbonButton();
        b.Id = id;
        b.Name = name;
        b.Text = name;
        b.ShowText = false;
        b.ShowImage = true;
        b.Size = RibbonItemSize.Standard;
        b.Image = RibbonIcons.Make(icon, 16);
        b.LargeImage = RibbonIcons.Make(icon, 32);
        b.ToolTip = tip;
        b.Description = tip;
        b.CommandHandler = handler;
        return b;
    }

    /// <summary>The tab as the ribbon shows it now; the wanted state while there is no tab.</summary>
    static bool TabShowing()
    {
        try { return OwnTab(ComponentManager.Ribbon)?.IsVisible ?? !_state.WantHidden; }
        catch (System.Exception) { return !_state.WantHidden; }
    }

    /// <summary>The check: exactly one of each of the Retrace buttons (<see cref="QatRules.Buttons"/>) on the Quick Access Toolbar. A missing one is added; extras of one are cut back to one. Runs from the 30 s timer and, once, from Idle at the first moment the toolbar exists and after a
    /// rebuilt ribbon. Not while a ribbon capture or a replay runs (the next check does it). One log line per add, one per distinct failure; a toolbar that drops the button every time is held off by <see cref="QatGuard"/>. Never throws.</summary>
    static void QatCheck(string addedLine)
    {
        try
        {
            if (!_hooked || RibbonCapture.Running) return;
            if (!RestoreSettle.Ready(Environment.TickCount64, _lastChange)) { _qatAsap = true; return; }   // AutoCAD is still changing the ribbon: look again when it is quiet
            if (Replayer.Current != null) { _qatAsap = true; return; }   // not in the middle of a run: the first check after it adds the button
            var qat = ComponentManager.QuickAccessToolBar;   // the toolbar object may be replaced by AutoCAD: it is read again every check
            if (qat?.Items is not { } items) { _qatAsap = true; return; }   // the toolbar is not there yet: look again at the next Idle
            foreach (var def in QatRules.Buttons)
            {
                try
                {
                var mine = items.Where(i => i != null && i.Id == def.Id).ToList();
                var guard = _qatGuards.For(def.Id);
                var ever = _qatEver.Contains(def.Id);
                switch (QatRules.Decide(mine.Count))
                {
                    case QatAction.Add:
                        switch (guard.TryAdd(ever && addedLine != QatRules.AddedAfterRebuild))   // an add after a rebuilt ribbon is no sign of a toolbar that drops the button: it does not count
                        {
                            case QatGuard.Gate.Allowed:
                                items.Insert(Math.Min(QatRules.InsertIndex(items.Select(i => i?.Id).ToList(), def.Id), items.Count), MakeQatButton(def.Id));   // next to the other Retrace button, in the same order every time
                                Log.Info(!ever ? def.AddedAtStart : addedLine == QatRules.AddedAfterRebuild ? def.AddedAfterRebuild : def.AddedAgain);
                                _qatEver.Add(def.Id);
                                break;
                            case QatGuard.Gate.JustPaused:
                                Log.Info(def.PausedLine);
                                break;
                        }
                        break;
                    case QatAction.RemoveExtras:
                        guard.Ok();
                        var keep = QatRules.PickToKeep(items.Select(i => i?.Id).ToList(), def.Id);   // the copy next to the other Retrace button stays
                        var keepItem = keep >= 0 ? items[keep] : mine[0];
                        foreach (var extra in mine.Where(m => !ReferenceEquals(m, keepItem)).ToList()) items.Remove(extra);
                        Log.Info(def.RemovedExtras(mine.Count - 1));
                        break;
                    default:
                        guard.Ok();
                        break;
                }
                _qatGuards.Failures(def.Id).IsNew(null);   // this button's iteration worked: a later failure is news again
                }
                catch (System.Exception ex)
                {
                    var key = ex.GetType().Name + ": " + ex.Message;
                    if (_qatGuards.Failures(def.Id).IsNew(key)) Log.Error("quick access (" + def.Noun + ")", ex);
                }
            }
        }
        catch (System.Exception ex)
        {
            var key = ex.GetType().Name + ": " + ex.Message;
            if (_qatFailureLog.IsNew(key)) Log.Error("quick access", ex);
        }
        ShowQatState();   // whatever happened above
    }

    /// <summary>The checkpoint button was clicked. Only a flag is set here (no work in a click); <see cref="OnIdle"/> takes the checkpoint. During a replay the click does nothing but a line in retrace.log (nothing on the command line,
    /// which a replay reads).</summary>
    internal static void MarkClicked()
    {
        if (Replayer.Current != null) { Log.Info(QatRules.ReplayLine); return; }
        _markClicked = true;
    }

    /// <summary>The next Idle after a click on the checkpoint button: the same checkpoint as the shortcut (<see cref="Commands.MarkFromKey"/>: taken at once, or when the running command ends, and it does not cancel anything). With no recording running
    /// the person gets the line the ribbon's Checkpoint button gives. No cursor context: the cursor was on the toolbar, so the checkpoint gets its automatic name. Never throws.</summary>
    static void TakeMarkClick()
    {
        try
        {
            _markClicked = false;
            // MarkPending (read, Commands.cs untouched): the shortcut was pressed in the running command, its checkpoint stands
            switch (MarkClick.Decide(Replayer.Current != null, Recorder.Instance.IsRecording, Recorder.Instance.MarkPending))
            {
                case MarkClickAction.PrintNotRecording: Commands.Print(QatRules.NotRecordingLine); break;
                case MarkClickAction.Take: Recorder.Instance.DisownInput(); Commands.Instance.MarkFromKey(null); break;   // the Idle may come after the click: the newest input answers no prompt
            }
        }
        catch (System.Exception ex) { Log.Error("checkpoint button", ex); }
    }

    /// <summary>The button's tooltip says what a click does now (from the live tab). The toolbar draws a copy of the item it was given, so a tooltip changed on the item never reaches the screen: when the wanted tooltip differs from the one
    /// the button was made with, the button is replaced at the next Idle (<see cref="ReplaceQatButton"/>), never inside its own click. Never throws.</summary>
    static void ShowQatState()
    {
        try { if (_qatTipApplied != null && QatRules.Tip(TabShowing()) != _qatTipApplied) _qatTipDirty = true; }
        catch (System.Exception ex) { if (_qatStateLog.IsNew(ex.GetType().Name + ": " + ex.Message)) Log.Error("quick access state", ex); }
    }

    /// <summary>Replaces the Retrace button, in the same place, by a new one with the wanted tooltip. Our own change: no flag for the repair. Never throws.</summary>
    static void ReplaceQatButton()
    {
        try
        {
            if (!_hooked || ComponentManager.QuickAccessToolBar?.Items is not { } items) return;
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] is not { } it || it.Id != QatRules.ButtonId) continue;
                _busy = true;
                try { items.RemoveAt(i); items.Insert(Math.Min(i, items.Count), MakeQatButton()); }
                finally { _busy = false; }
                Log.Info("quick access: Retrace button tooltip is now \"" + _qatTipApplied + "\"");
                break;
            }
            _qatStateLog.IsNew(null);
        }
        catch (System.Exception ex) { if (_qatStateLog.IsNew(ex.GetType().Name + ": " + ex.Message)) Log.Error("quick access state", ex); }
    }

    static void QatRemove()
    {
        try
        {
            if (ComponentManager.QuickAccessToolBar?.Items is not { } items) return;
            foreach (var it in items.Where(i => i != null && QatRules.Buttons.Any(d => d.Id == i.Id)).ToList()) items.Remove(it);
        }
        catch (System.Exception) { }
    }

    /// <summary>The ribbon's own state, not the AutoCAD window's: RIBBONSTATE (0 = closed, also when the window is minimized the ribbon is open).</summary>
    static bool RibbonOpen(RibbonControl rc)
    {
        try { return Convert.ToInt32(AcApp.GetSystemVariable("RIBBONSTATE")) != 0; }
        catch (System.Exception) { }
        try { return rc.IsVisible; } catch (System.Exception) { return true; }
    }

    static RibbonFinding Look(RibbonControl? rc)
    {
        if (rc == null) return RibbonFinding.NoRibbon;
        var mine = rc.Tabs.Where(t => t.Id == RetraceTab.TabId).ToList();
        return RibbonRestoreRules.Find(true, RibbonOpen(rc), mine.Count, mine.All(t => t.IsVisible));
    }

    /// <summary>
    /// RETRACERIBBON: looks at the ribbon, repairs what is wrong (opens a closed ribbon, removes stale or hidden Retrace tabs, builds a fresh one,
    /// places it, makes it active) and returns one or two plain lines for the command line. Safe to run again and again. Never throws.
    /// </summary>
    public static string RestoreFromCommand()
    {
        try
        {
            var earlierFailure = _lastFailure;
            _guard.Reset();
            _state.UserSet(true);
            _edge.PersonChose();   // RETRACERIBBON shows the tab: the wanted state is "shown" from now on (the button's tooltip follows)
            _maybeMissing.Take();
            _pending = null;
            var rc = ComponentManager.Ribbon;
            var finding = Look(rc);
            var action = RibbonRestoreRules.Manual(finding);
            var opened = false;
            if (action.HasFlag(RibbonAction.OpenRibbon))
            {
                try
                {
                    AcApp.DocumentManager.MdiActiveDocument?.Editor.Command("_.RIBBON");
                    opened = true;
                }
                catch (System.Exception ex) { Log.Error("RETRACERIBBON open", ex); }
                rc = ComponentManager.Ribbon;
            }
            if (rc == null) return "The ribbon is not there and AutoCAD did not open it; type RIBBON, then RETRACERIBBON.";
            Watch(rc);
            string? failure = null;
            _busy = true;
            try
            {
                if (action.HasFlag(RibbonAction.RemoveStale))
                    foreach (var t in rc.Tabs.Where(t => t.Id == RetraceTab.TabId).ToList()) rc.Tabs.Remove(t);
            }
            finally { _busy = false; }
            if (action.HasFlag(RibbonAction.Build) && !TryBuild(rc, out failure)) return RibbonRestoreRules.Message(finding, opened, failure);
            _everBuilt = true;
            var tab = rc.Tabs.FirstOrDefault(t => t.Id == RetraceTab.TabId);
            if (tab != null)
            {
                _busy = true;
                try { tab.IsVisible = true; tab.IsActive = true; }
                finally { _busy = false; }
                RefreshFromSettings(true);
                RefreshFileDia();
                ShowQatState();
            }
            // a ribbon that was just opened may load its workspace tabs later and drop the tab again: the automatic repair then makes it the active one
            _activateUntil = Environment.TickCount64 + 8000;
            Log.Info("ribbon: RETRACERIBBON: " + finding + (action == RibbonAction.None ? ", nothing to repair" : ", repaired"));
            var msg = RibbonRestoreRules.Message(finding, opened, null);
            if (earlierFailure != null) msg += "\nThe automatic repair had failed before: " + earlierFailure;
            return msg;
        }
        catch (System.Exception ex)
        {
            Log.Error("RETRACERIBBON", ex);
            return "RETRACERIBBON failed: " + ex.Message;
        }
    }

    /// <summary>Moves the Retrace tab to where settings.json says (key `ribbonTabPosition`). Called after Settings are saved. Never throws.</summary>
    public static void ApplyPosition(string? setting = null)
    {
        try
        {
            var rc = ComponentManager.Ribbon;
            var tab = rc?.Tabs.FirstOrDefault(t => t.Id == RetraceTab.TabId);
            if (rc != null && tab != null) Place(rc, tab, setting ?? RibbonTabPosition.ReadSettingFromDisk());
        }
        catch (System.Exception ex) { Log.Error("ribbon move", ex); }
    }

    /// <summary>
    /// Shows the checkpoint shortcut on the Checkpoint button: a second line under the label and a sentence in the tooltip. Done here after the
    /// tab is built, so RetraceTab.Build keeps the plain literal shape the code-ribbon scanner reads. Called when the tab is made and when
    /// Settings are saved. Never throws.
    /// </summary>
    public static void ShowCheckpointKey(RibbonTab? tab = null, RetraceSettings? settings = null)
    {
        try
        {
            tab ??= ComponentManager.Ribbon?.Tabs.FirstOrDefault(t => t.Id == RetraceTab.TabId);
            if (tab == null) return;
            var key = (settings ?? RetraceSettings.Load()).CheckpointChord(out _)?.Format();
            foreach (var panel in tab.Panels)
                foreach (var item in panel.Source.Items)
                {
                    if (item is not RibbonButton b || b.Id != "RETRACEMARK") continue;
                    const string marker = " Shortcut: ";
                    b.Text = key == null ? "Checkpoint" : "Checkpoint\n" + key;
                    var tip = (b.Description ?? "");
                    var at = tip.IndexOf(marker, StringComparison.Ordinal);
                    if (at >= 0) tip = tip.Substring(0, at);
                    if (key != null) tip += marker + key + " (change it in Settings).";
                    b.Description = tip;
                    b.ToolTip = tip;
                }
        }
        catch (System.Exception ex) { Log.Error("ribbon checkpoint key", ex); }
    }

    static volatile bool _fileDiaDirty;

    // Handlers do no work: they only mark the indicator stale; the next Idle shows the value (AGENTS.md: no work in AutoCAD event handlers).
    static void OnSysVar(object? s, Autodesk.AutoCAD.ApplicationServices.SystemVariableChangedEventArgs e)
    {
        try
        {
            if (string.Equals(e.Name, "FILEDIA", StringComparison.OrdinalIgnoreCase)) _fileDiaDirty = true;
            else if (string.Equals(e.Name, "WSCURRENT", StringComparison.OrdinalIgnoreCase)) { _lastChange = Environment.TickCount64; _maybeMissing.Set(RestoreReason.WorkspaceChanged); }
        }
        catch (System.Exception) { }
    }

    /// <summary>Makes the FILEDIA indicator show the variable's value now (also after a workspace change, which rebuilds the tab). Does nothing when the shown value is current. Never throws.</summary>
    public static void RefreshFileDia()
    {
        try
        {
            var cur = Ask.FileDia();
            var tab = ComponentManager.Ribbon?.Tabs.FirstOrDefault(t => t.Id == RetraceTab.TabId);
            if (tab == null) return;
            foreach (var panel in tab.Panels)
                foreach (var item in panel.Source.Items)
                {
                    if (item is not RibbonToggleButton b || b.Id != RetraceTab.FileDiaId) continue;
                    if (b.IsChecked == true) b.IsChecked = false;   // a toggle flips itself on a click; this is an indicator, never pressed
                    if (cur is not { } v || b.Text == RibbonFileDia.Text(v)) return;
                    b.Image = RibbonIcons.Make(RibbonFileDia.Icon(v), 16);
                    b.LargeImage = RibbonIcons.Make(RibbonFileDia.Icon(v), 32);
                    b.Text = RibbonFileDia.Text(v);
                    var tip = RibbonFileDia.Tip(v);
                    b.ToolTip = tip;
                    b.Description = tip;
                }
        }
        catch (System.Exception ex) { Log.Error("ribbon filedia", ex); }
    }

    static DateTime _settingsSeen = DateTime.MinValue;

    /// <summary>The promptStyle the Prompts toggle shows now (the default until settings.json has been read).</summary>
    public static string ShownPromptStyle { get; private set; } = PromptStyles.CommandLine;

    /// <summary>Makes the ribbon show what settings.json says: the Prompts toggle (pressed = window), the checkpoint shortcut on the Checkpoint button and the
    /// tab's place. With <paramref name="force"/> always, else only when the file was written since the last look (so it follows the Settings window,
    /// -RETRACESETTINGS and a hand edit). A file that cannot be read changes nothing and is not marked as seen, so the next look tries again. Never throws.</summary>
    public static void RefreshFromSettings(bool force)
    {
        try
        {
            var file = Paths.SettingsFile();
            var written = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : DateTime.MinValue;
            if (!force && written == _settingsSeen) return;
            if (!RetraceSettings.TryLoad(out var s)) return;
            ShowPromptStyle(s.PromptStyle);
            ShowCheckpointKey(null, s);
            ApplyPosition(s.RibbonTabPosition);
            _settingsSeen = written;
        }
        catch (System.Exception ex) { Log.Error("ribbon refresh", ex); }
    }

    /// <summary>Shows <paramref name="style"/> on the Prompts toggle: pressed = window, text and tooltip. Never throws.</summary>
    public static void ShowPromptStyle(string? style)
    {
        try
        {
            var tab = ComponentManager.Ribbon?.Tabs.FirstOrDefault(t => t.Id == RetraceTab.TabId);
            if (tab == null) return;
            ShownPromptStyle = RibbonPrompts.IsWindow(style) ? PromptStyles.Ui : PromptStyles.CommandLine;
            foreach (var panel in tab.Panels)
                foreach (var item in panel.Source.Items)
                {
                    if (item is not RibbonToggleButton b || b.Id != RetraceTab.PromptToggleId) continue;
                    b.IsChecked = RibbonPrompts.IsWindow(style);
                    b.Text = RibbonPrompts.ToggleText(style);
                    var tip = RibbonPrompts.ToggleTip(style);
                    b.ToolTip = tip;
                    b.Description = tip;
                }
        }
        catch (System.Exception ex) { Log.Error("ribbon prompt style", ex); }
    }

    /// <summary>What a recording start needs to know about the ribbon, read when the command begins (before the name prompt): was the Retrace tab the active one, and which tab was active before it.</summary>
    internal readonly record struct RecordStartState(bool OnOwnTab, string? LastTabId);

    internal static RecordStartState CaptureForRecordStart()
    {
        try
        {
            var rc = ComponentManager.Ribbon;
            if (rc == null) return new RecordStartState(false, null);
            NoteActive(rc);
            return new RecordStartState(string.Equals(rc.ActiveTab?.Id, RetraceTab.TabId, StringComparison.OrdinalIgnoreCase), _lastTab.Id);
        }
        catch (System.Exception ex) { Log.Error("record start tab capture", ex); return new RecordStartState(false, null); }
    }

    /// <summary>Setting recordStartTab: once a recording has really started (with the setting hideTabWhileRecording on, <see cref="OnRecordingEdge"/> hides the tab at every start and makes this one tab change itself, also for a script and for stay, which then goes to the last tab; this switch is what remains when that setting is off or the tab was not hidden), show the Home tab, the tab that was active before the Retrace tab, or stay. It switches only when the Retrace tab was the active tab when the
    /// command began (a typed RETRACERECORD with the Retrace tab active cannot be told from a click on Record, and does switch; a typed command or the Quick Access Toolbar with another tab active does not) and is still the active tab
    /// at the next Idle, and not from a script or LISP, not during a replay, not with the ribbon closed or minimized. The switch is told to the recorder first, so it is no step and takes no picture. Never throws.</summary>
    internal static void ApplyRecordStart(RecordStartState state)
    {
        try
        {
            var mode = RecordStartTab.Normalize(RetraceSettings.Load().RecordStartTab);
            if (mode == RecordStartTab.Stay) return;
            if (!state.OnOwnTab) { Log.Info("record start tab: the Retrace tab was not the active tab, nothing switched"); return; }
            if (Replayer.Current != null || Ask.ScriptKnown()) { Log.Info("record start tab: a replay or script runs, nothing switched"); return; }
            _startPending = state;   // the switch itself waits for the next Idle, when RETRACERECORD has ended and the ribbon is at rest
        }
        catch (System.Exception ex) { Log.Error("record start tab", ex); }
    }

    static RecordStartState? _startPending;

    static void DoRecordStart(RecordStartState state)
    {
        RibbonControl? rc = null;
        try
        {
            var mode = RecordStartTab.Normalize(RetraceSettings.Load().RecordStartTab);
            rc = ComponentManager.Ribbon;
            if (rc == null || !RibbonOpen(rc)) { Log.Info("record start tab: no ribbon or it is closed, nothing switched"); return; }
            if (RibbonMinimized(rc, out var minimizedMode)) { Log.Info($"record start tab: the ribbon is minimized ({minimizedMode}), nothing switched"); return; }
            var active = rc.ActiveTab?.Id;
            if (!RecordStartTab.StillOnOwnTab(active, RetraceTab.TabId)) { Log.Info($"record start tab: the active tab is {active ?? "none"}, no longer the Retrace tab: the person chose, nothing switched"); return; }
            var facts = rc.Tabs.Select(t => new TabFact(t.Id ?? "", t.Title ?? "", t.IsVisible, t.IsContextualTab)).ToList();
            var choice = RecordStartTab.Choose(mode, facts, RetraceTab.TabId, state.LastTabId, state.OnOwnTab);
            Log.Info($"record start tab ({mode}): {choice.Rule}" + (choice.TabId == null ? "" : " -> " + choice.TabId));
            if (choice.TabId == null) return;
            var target = rc.Tabs.FirstOrDefault(t => string.Equals(t.Id, choice.TabId, StringComparison.OrdinalIgnoreCase));
            if (target == null || ReferenceEquals(rc.ActiveTab, target)) return;
            Recorder.Instance.NoteTabSwitch(target.Id);   // before the switch: the recorder then reads the new active tab as already known, not as a step of the test
            _busy = true;
            try { rc.ActiveTab = target; }
            finally { _busy = false; }
            if (!ReferenceEquals(rc.ActiveTab, target)) { try { target.IsActive = true; } catch (System.Exception ex) { Log.Error("record start tab set", ex); } }
            Log.Info("record start tab: active tab is now " + (rc.ActiveTab?.Id ?? "none"));
        }
        catch (System.Exception ex) { Log.Error("record start tab", ex); }
        finally
        {
            // whatever happened, the recorder holds the tab that is really active: a switch that failed must not make it swallow the person's next click on the tab it was told about
            try { if (rc != null) Recorder.Instance.NoteTabSwitch(RecordStartTab.RecorderSyncId(rc.ActiveTab?.Id)); } catch (System.Exception) { }
        }
    }

    /// <summary>True when the ribbon is minimized: RibbonControl.CurrentAutoHideMode (Autodesk.Internal.Windows.RibbonAutoHideMode: None, HidePanelBar, HidePanel, CollapsePanels) is anything but None, i.e.
    /// minimized to tabs, to panel titles or to panel buttons. The property is read by name (it is not in the documented surface); a ribbon whose mode cannot be read counts as not minimized.</summary>
    static bool RibbonMinimized(RibbonControl rc, out string mode)
    {
        mode = "";
        try
        {
            var p = rc.GetType().GetProperty("CurrentAutoHideMode", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
            if (p == null || p.GetIndexParameters().Length != 0) { Log.Info("record start tab: RibbonControl.CurrentAutoHideMode not found"); return false; }
            mode = p.GetValue(rc)?.ToString() ?? "";
            return mode.Length > 0 && !mode.Equals("None", StringComparison.OrdinalIgnoreCase);
        }
        catch (System.Exception) { return false; }
    }

    /// <summary>The ribbon tabs the user can anchor to (visible, not contextual, not Retrace): (id, title). Empty if there is no ribbon.</summary>
    public static IReadOnlyList<(string Id, string Title)> AnchorTabs()
    {
        try
        {
            var rc = ComponentManager.Ribbon;
            if (rc == null) return Array.Empty<(string, string)>();
            return rc.Tabs.Where(t => t.Id != RetraceTab.TabId && t.IsVisible && !t.IsContextualTab && !string.IsNullOrWhiteSpace(t.Title))
                .Select(t => (t.Id ?? "", t.Title ?? "")).ToList();
        }
        catch (System.Exception) { return Array.Empty<(string, string)>(); }
    }

    static void Place(RibbonControl rc, RibbonTab tab, string? setting)
    {
        var others = rc.Tabs.Where(t => !ReferenceEquals(t, tab)).Select(t => (Id: t.Id ?? "", Title: t.Title ?? "")).ToList();
        var index = RibbonTabPosition.ChooseIndex(setting, others, RetraceTab.TabId);
        if (rc.Tabs.IndexOf(tab) == index) return;
        rc.Tabs.Remove(tab);
        rc.Tabs.Insert(Math.Min(index, rc.Tabs.Count), tab);
    }
}
