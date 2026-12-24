using System.Runtime.InteropServices;
using static Retrace.AutoCad.DialogReader;

namespace Retrace.AutoCad;

/// <summary>
/// RETRACERUN: does one recorded dialog (<see cref="DialogSegments"/>) in the open modal dialog and closes it the way the recording did. A small state
/// machine the replayer ticks (UI thread, every 200 ms) while it would otherwise wait for a person. A dialog is done in segments: fill and verify the
/// values recorded before a click, press the button (posted, so the dialog runs it from its own message loop), then wait until either a nested modal
/// dialog appears (a child filler does that one from its own recording, then this one waits for the dialog to be enabled again) or nothing opens for about
/// a second; the next segment follows, the last one fills what changed after the last click and presses OK or Cancel. A dialog that cannot be handled
/// (not found, a value that did not go in, a button that is missing, a nested dialog the recording does not have or that does not open, no OK button,
/// still open after the click) ends in <see cref="Phase.GaveUp"/> and the person gets the pause message, which names what is left to do.
/// Win32 dialogs are handled on the tick itself (SendMessage to our own process is cheap); dialogs without child windows go through UI
/// Automation on a pool thread, never on the UI thread (a dialog with recorded clicks needs Win32 controls: there is no UI Automation click here).
/// </summary>
sealed partial class DialogAutoFiller
{
    public enum Phase { Seek, Verify, UiaRunning, UiaHold, Clicked, GaveUp, Pressed, Nested, Back }

    /// <summary>The dialog window is looked for this long (it may need a moment to become the foreground window).</summary>
    public static readonly TimeSpan FindTimeout = TimeSpan.FromSeconds(3);
    /// <summary>Controls may not exist yet shortly after the dialog opened (Drawing Units): reading is retried this long.</summary>
    public static readonly TimeSpan ControlsTimeout = TimeSpan.FromMilliseconds(1500);
    /// <summary>After the close click the dialog must be gone within this time, else a validation message box is assumed.</summary>
    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(10);
    /// <summary>After a button press with no nested dialog in the recording, the dialog must stay quiet this long (no dialog opens) before the next segment.</summary>
    public static readonly TimeSpan QuietTime = TimeSpan.FromSeconds(1);
    /// <summary>A nested dialog the recording has must open within this time of the press.</summary>
    public static readonly TimeSpan NestedOpenTimeout = TimeSpan.FromSeconds(8);
    /// <summary>After a nested dialog closed, the dialog must be enabled again within this time.</summary>
    static readonly TimeSpan BackTimeout = TimeSpan.FromSeconds(10);
    /// <summary>A click that should open a nested dialog and did not within this time is pressed once more with the mouse messages.</summary>
    static readonly TimeSpan MouseRetryAfter = TimeSpan.FromSeconds(2);
    static readonly TimeSpan BackSettle = TimeSpan.FromMilliseconds(300);
    static readonly TimeSpan UiaTimeout = TimeSpan.FromSeconds(6);
    /// <summary>A Tdoc run holds the close click for its picture (<see cref="BeforeClose"/>); after this long the dialog is closed anyway.</summary>
    static readonly TimeSpan HoldTimeout = TimeSpan.FromSeconds(30);


    /// <summary>What happened in one segment.</summary>
    sealed class Run
    {
        public readonly List<FieldFillResult> Results;
        public List<DialogStatic>? Statics;
        public readonly List<NestedDialogResult> Nested = new();
        /// <summary>Values already read back and found right: a value on a tab is checked before the dialog leaves that tab, never again.</summary>
        public readonly HashSet<int> Checked = new();
        /// <summary>When each value was first tried on its own tab: its controls timeout runs from there, whatever tabs were shown meanwhile.</summary>
        public readonly DateTime[] Since;
        public bool Pressed;
        /// <summary>The notes of this segment about the recorded `state`: fields that differ and were left (<see cref="DialogState.DifferNote"/>), selections that could not be put back. <c>OthersLooked</c>: the fields were compared already.</summary>
        public readonly List<string> Notes = new(); public bool OthersLooked;
        /// <summary>The selections of `state` (index into <see cref="DialogSegment.Selections"/>) that are right or noted: not looked at again. <c>FinalSince</c>: when the look before the press began. <c>Said</c>: the put-back lines already printed (an entry and the moment), so a selection that does not stay is said once, not at every tick. <c>Order</c>: the first look before the recorded changes (<see cref="SelectionOrder"/>).</summary>
        public readonly HashSet<int> Settled = new(), Put = new(); public DateTime FinalSince;
        public readonly HashSet<(int, bool)> Said = new(); public SelectionOrder? Order;
        /// <summary>The tree ticks of this segment, applied through one applier per tree.</summary>
        public readonly DialogFill.TickSession Ticks;
        /// <summary>What the dialog did under the filler in this part (<see cref="FillSettle"/>: boxes made or destroyed, the visible windows changed), the number of boxes made or destroyed when each value went in, and the values put in again after such a change.</summary>
        public readonly FillSettle Settle = new(); public readonly int[] AppliedAt; public readonly HashSet<int> Reapplied = new();
        public Run(IReadOnlyList<FieldChange> values) { Results = values.Select(v => FieldFillResult.Missing(v.Shown)).ToList(); Since = new DateTime[values.Count]; AppliedAt = new int[values.Count]; Ticks = new DialogFill.TickSession(values); }
    }

    readonly AutoMode _mode;
    readonly string? _title, _source, _closedWith;
    readonly IntPtr _main, _ignore;
    readonly List<DialogSegment> _segments;
    readonly List<Run> _runs;
    int _seg, _nestedUsed;
    IntPtr _dlg, _lastNested;
    DateTime _started = DateTime.MinValue, _at = DateTime.MinValue, _segStart = DateTime.MinValue, _pressedAt, _backSince;
    Task<DialogFill.UiaOutcome>? _task;
    DialogFill.UiaOutcome? _hold;
    DialogAutoFiller? _child;
    bool _uia;
    readonly List<(IntPtr Button, string Label, ScreenRect? Box, ScreenRect? DialogAt)> _pressed = new();
    /// <summary>The check button a posted command was for (toolbar, command id, style, state before): it must end as a click leaves it (<see cref="ToolbarPress.CheckProblem"/>), else a person finishes.</summary>
    (IntPtr Toolbar, int Id, int Style, bool Before)? _toolbarCheck;
    string _pressState = "";   // the field values and static texts when the button was pressed: a retry needs them unchanged
    bool _mouseTried;   // the button was pressed with the mouse messages already (the recording says it acts on mouse-down, or the retry below)
    // tabs: a value, a button or the close that sits on a tab that is not showing makes the dialog show it first (the page's controls exist on the next tick)
    const int MaxSwitches = 40;
    int _switches;
    string? _pendingTab;
    readonly List<(IntPtr Tab, int Item, string Text)> _tabsShown = new();   // the tab switches of the current segment (a Tdoc picture boxes them)

    /// <summary>Where a line for the person goes (the command line); set by the replayer, and handed on to a filler of a nested dialog.</summary>
    public Action<string>? Report { get; init; }
    void Say(string line) { Log.Info(line); try { Report?.Invoke("  " + line + "\n"); } catch { /* a line that cannot be shown is in the log */ } }

    /// <summary>The recorded selection as the words of a message: a tree's path, the items of a list view, a list box's text.</summary>
    static string RecordedText(FieldChange c) => c.Kind == ListSelection.Kind ? ListSelection.Format(ListSelection.ItemsOf(c)) : c.After;

    void NoteState(string text) { Cur.Notes.Add(text); Say("note: " + text); }

    /// <summary>The recorded `state` entries the replay does not put back (<paramref name="others"/>): those that differ from the dialog as it is now are named once per segment (a note; nothing is changed, the verdict
    /// is not touched). <paramref name="match"/> finds the live fields, <paramref name="live"/> gives the live value of a matched one (null = not readable).</summary>
    void NoteOthers(IReadOnlyList<FieldChange> others, Func<IReadOnlyList<FieldChange>, int[]> match, Func<int, FieldChange, string?> live)
    {
        var run = Cur;
        if (run.OthersLooked) return;
        run.OthersLooked = true;
        var list = others.Where(o => !(o.Kind == ListSelection.Kind && ListSelection.IsNotRecorded(o.After))).ToList();
        if (list.Count == 0) return;
        var at = match(list);
        var names = new List<string>();
        for (int i = 0; i < list.Count; i++)
            if (at[i] >= 0 && live(at[i], list[i]) is { } cur && !FillMatcher.Satisfied(list[i], cur)) names.Add(list[i].Shown);
        if (DialogState.DifferNote(names, Seg.Button == null) is { } note) NoteState("fields " + note);
    }

    /// <summary>Compares the selections of the segment's `state` with the dialog and puts back the ones that differ (<see cref="DialogState"/>: trees, then list views, then list boxes). <paramref name="moment"/>
    /// BeforeChanges: a quiet first try (what cannot be done now is looked at again before the press). BeforePress: the last look: a selection that cannot be put back because its control or its item is not there,
    /// or because the control is disabled, is noted and the test goes on (an item or control that is not there yet is waited for until the controls timeout); one whose control and item are there and that
    /// still cannot be set stops the replay for a person, as a recorded change that cannot be set does. Never shows another tab page. Returns true when the press may go on, false to look again on the next tick
    /// (or when the replay gave up: <see cref="State"/> is then GaveUp).</summary>
    /// <param name="only">the entries to look at (the first look); null = all</param>
    /// <param name="setNow">gets the entries that had to be set (the first look reads them back at the next tick)</param>
    bool PutBackSelections(Win32Scan scan, DialogState.Moment moment, DateTime now, IReadOnlyList<int>? only = null, HashSet<int>? setNow = null)
    {
        var sel = Seg.Selections;
        if (sel.Count == 0) return true;
        var run = Cur;
        bool last = moment == DialogState.Moment.BeforePress;
        if (last && run.FinalSince == default) run.FinalSince = now;
        bool expired = last && now - run.FinalSince > ControlsTimeout, pending = false, touched = false;
        var live = scan;
        foreach (var i in only ?? Enumerable.Range(0, sel.Count).ToList())
        {
            if (run.Settled.Contains(i)) continue;
            var c = sel[i];
            // a selection on a page that is not showing is not looked for (no page is shown for `state`)
            var tab = FillMatcher.TabOfChange(c);
            bool showing = tab.Length == 0 || TabPlan.Next(tab, live.Tabs).Action == TabAction.Done;
            if (touched) { live = Scan(_dlg, readTicks: false); touched = false; }
            var at = showing ? MatchLive(sel, live)[i] : -1;
            bool found = at >= 0 && live.Handles[at].Count > 0;
            string? cur = found ? DialogFill.LiveValue(live, at, c) : null;
            string shown = found ? DialogFill.LiveShown(live, at, c) ?? cur ?? "" : "";
            bool same = found && cur != null && FillMatcher.Satisfied(c, cur);
            bool enabled = found && Native.IsEnabled(live.Handles[at][0]);
            var what = DialogState.Decide(found, enabled, same);
            if (what == DialogState.PutBackKind.Same) { if (last) run.Settled.Add(i); continue; }
            if (what != DialogState.PutBackKind.Set)
            {
                if (!last) continue;
                if (what == DialogState.PutBackKind.ControlMissing && showing && !expired) { pending = true; continue; }   // the control may not be there yet
                run.Settled.Add(i); NoteState(DialogState.NotPutBack(what, false, c.Kind, c.Shown, RecordedText(c), shown));
                continue;
            }
            if (last && expired && run.Put.Contains(i)) { GiveUp(DialogState.PutBackFailed(c.Shown, RecordedText(c), "the selection did not stay")); return false; }
            var err = DialogFill.ApplyWin32(live.Fields[at], live.Handles[at], c, run.Ticks, takeFocus: true);
            if (err == null)
            {
                touched = true;
                if (last) { run.Put.Add(i); pending = true; } else setNow?.Add(i);
                if (run.Said.Add((i, last))) Say(DialogState.PutBack(c.Shown, RecordedText(c), shown));
                continue;   // looked at again (read back) on the way to the press
            }
            // before the changes: the item may not be there YET (a list that fills a moment after the dialog shows): looked at again at the next ticks, as one that was set is (SelectionOrder.MaxReadBacks)
            if (!last) { setNow?.Add(i); continue; }
            // the item is not there: a list view says so from its plan (text, occurrence, blank row), a tree and a list box by the words of their own "no item" / "no entry"
            bool gone = c.Kind == ListSelection.Kind ? MenuListView.ItemsMissing(live.Handles[at][0], ListSelection.ItemsOf(c)) : DialogState.IsMissingItem(err);
            if (gone)
            {
                if (!expired) { pending = true; continue; }   // a list that refills: waited for
                run.Settled.Add(i); NoteState(DialogState.NotPutBack(what, true, c.Kind, c.Shown, RecordedText(c), shown));
                continue;
            }
            GiveUp(DialogState.PutBackFailed(c.Shown, RecordedText(c), err));
            return false;
        }
        return !pending;
    }

    /// <summary>The selections whose control is on the page that is showing now (never a page shown for `state`): where the first look may be made at this tick.</summary>
    List<int> LookableSelections(Win32Scan scan)
    {
        var sel = Seg.Selections;
        var map = MatchLive(sel, scan);
        var list = new List<int>();
        for (int i = 0; i < sel.Count; i++)
        {
            var tab = FillMatcher.TabOfChange(sel[i]);
            bool showing = tab.Length == 0 || TabPlan.Next(tab, scan.Tabs).Action == TabAction.Done;
            if (showing && map[i] >= 0 && scan.Handles[map[i]].Count > 0) list.Add(i);
        }
        return list;
    }

    /// <summary>Do places decide strictly? In a part whose recording saw boxes made or destroyed, and once the live dialog did the same under the filler: no box at a recorded place means no field. Otherwise a field keyed by
    /// count that has no box at its place is matched by count, as 0.6.24 did (a dialog that is not made again is not asked to hold its boxes to the unit).</summary>
    bool StrictPlaces => Seg.Rebuilt || Cur.Settle.Boxes > 0;

    readonly HashSet<string> _fellBack = new(), _noBoxLogged = new();

    /// <summary>Matches recorded values to the live fields (<see cref="FillMatcher.Match"/> with <see cref="StrictPlaces"/>); a value that fell back to the count rule is named once in the log.</summary>
    int[] MatchLive(IReadOnlyList<FieldChange> values, Win32Scan scan)
    {
        var fell = new List<int>();
        var map = FillMatcher.Match(values, scan.Fields.Select(LiveField.Of).ToList(), StrictPlaces, fell, LayoutOf(values));
        // a value with a place that found no box: the recorded place and the places of the live boxes with its label, once per key, for a developer
        for (int i = 0; i < values.Count; i++)
            if (map[i] < 0 && values[i].Place is { } rp && FieldWords.IsFallbackLabel(values[i].Label) && _noBoxLogged.Add(values[i].Key))
                Log.Info($"no live box at the place of {values[i].Shown} ({values[i].Key}): in the test it is at {rp.X},{rp.Y} {rp.W}x{rp.H} on a page of {rp.PW}x{rp.PH}; live: " +
                    string.Join(" ", scan.Fields.Where(f => f.Place != null && f.Label == values[i].Label).Select(f => $"{f.Kind}@{f.Place!.Value.X},{f.Place!.Value.Y} {f.Place!.Value.W}x{f.Place!.Value.H} on {f.Place!.Value.PW}x{f.Place!.Value.PH}")));
        foreach (var i in fell) if (_fellBack.Add(values[i].Key)) Log.Info($"{values[i].Shown} ({values[i].Key}): found by its count, as in the test no box of the dialog was made or destroyed and the live boxes are the same; its place would not have named this box");
        return map;
    }

    /// <summary>The recorded fields of the part, each once: the values, the selections and the other `state` entries (the values may be one of those lists).</summary>
    List<FieldChange> LayoutOf(IReadOnlyList<FieldChange> values)
    {
        var seen = new HashSet<FieldChange>(ReferenceEqualityComparer.Instance);
        return values.Concat(Seg.Selections).Concat(Seg.Others).Where(c => seen.Add(c)).ToList();
    }

    /// <summary>The sentence for a value with a place that was not found because the live page has another size than when the test was made (nothing scales it); null when the sizes agree or are not known.</summary>
    string? OtherSizeHint(FieldChange v, Win32Scan scan)
    {
        if (v.Place is not { } rp || rp.PW <= 0 || !FieldWords.IsFallbackLabel(v.Label)) return null;
        var tab = FillMatcher.TabOfChange(v);
        var lp = scan.Fields.Where(f => f.Place is { PW: > 0 } && TabPath.Same(f.Tab, tab) && f.Place.Value.HasAt == rp.HasAt).Select(f => f.Place!.Value).FirstOrDefault();
        if (lp.PW <= 0 || PlaceScale.SameSize(rp, lp)) return null;
        return FieldWords.OtherSize(rp.PW, rp.PH, lp.PW, lp.PH);
    }

    static IEnumerable<long> FieldHandles(Win32Scan scan) => scan.Handles.SelectMany(h => h).Select(h => h.ToInt64());

    /// <summary>The failed or missing values with the key beside the words, for the log (a person reads the words, a developer needs the key).</summary>
    public string FailureText() => string.Join("; ", _runs.SelectMany((r, si) => r.Results.Select((res, j) => (res, v: j < _segments[si].Values.Count ? _segments[si].Values[j] : null)))
        .Where(x => x.res.Status != FieldFillResult.Applied).Select(x => x.res.Label + (x.v?.Words != null ? $" [{x.v.Key}]" : "") + " " + x.res.Status + (x.res.Message != null ? " (" + x.res.Message + ")" : "")));

    public Phase State { get; private set; } = Phase.Seek;
    /// <summary>Parallel to the dialog's recorded values (in segment order; empty when only Cancel is pressed).</summary>
    public List<FieldFillResult> Results => _runs.SelectMany(r => r.Results).ToList();
    /// <summary>Why it gave up, if it knows.</summary>
    public string? Note { get; private set; }
    public AutoMode Mode => _mode;
    /// <summary>The recorded dialog as segments, and how far the replay got with each (for the pause message, <see cref="DialogSegments.FallbackMessage"/>).</summary>
    public IReadOnlyList<DialogSegment> Segments => _segments;
    public IReadOnlyList<SegmentProgress> Progress => _runs.Select(r => new SegmentProgress(r.Results, r.Pressed)).ToList();
    /// <summary>The dialog window once it was found.</summary>
    public IntPtr Window => _dlg;
    /// <summary>The dialog's title as it is now.</summary>
    public string ActualTitle => Native.Exists(_dlg) ? Native.TitleOf(_dlg) : _title ?? "";

    /// <summary>Set by the replay: the open dialog when it is not the window in front; zero when there is none.</summary>
    public Func<IntPtr>? FindHidden { get; init; }

    /// <summary>Set by a Tdoc run: asked each tick, with the dialog filled in, before OK / Cancel is pressed. The close click waits until it
    /// returns true (the run takes its picture meanwhile). Null = no wait. Only the dialog itself, never a nested one.</summary>
    public Func<DialogShot, bool>? BeforeClose { get; init; }

    /// <param name="mode">what <see cref="DialogSegments.ModeOf"/> decided</param>
    /// <param name="dialog">the recorded dialog (title, values, clicks, how it was closed)</param>
    /// <param name="main">AutoCAD's main window (never touched)</param>
    /// <param name="window">the dialog's window when it is known already (a nested dialog the parent saw open); else it is looked for</param>
    /// <param name="ignore">a window of Retrace's own that is never a dialog to fill (the replay panel)</param>
    public DialogAutoFiller(AutoMode mode, Step dialog, IntPtr main, IntPtr window = default, IntPtr ignore = default)
    {
        _mode = mode; _title = dialog.DialogTitle; _source = dialog.ValuesSource; _closedWith = dialog.ClosedWith; _main = main; _dlg = window; _ignore = ignore;
        _segments = DialogSegments.Of(dialog, closingValues: mode == AutoMode.Ok); _recordedParts = dialog.Unsupported;
        _runs = _segments.Select(s => new Run(s.Values)).ToList();
        foreach (var k in _segments.SelectMany(g => g.Conflicts).Distinct()) Log.Info($"state: the change of {k} in the test wins over its state entry");
    }

    public bool Finished => State is Phase.Clicked or Phase.GaveUp;
    /// <summary>The dialog was done and is gone: its close button was pressed, or its last click closed it (the replay stops ticking once the dialog has closed, so a press
    /// that closed the dialog is told by the window being gone).</summary>
    public bool Completed => State == Phase.Clicked || (State is Phase.Pressed or Phase.Back && !Native.Exists(_dlg) && IsClosingClick);
    /// <summary>The close button was pressed and the dialog is gone.</summary>
    public bool Closed => State == Phase.Clicked && !Native.Exists(_dlg);

    bool HasClicks => DialogSegments.HasClicks(_segments);
    DialogSegment Seg => _segments[_seg];
    Run Cur => _runs[_seg];

    MenuReplay? _menuRun;
    (MenuReplay Run, Retrace.Core.MenuChoice Menu)? _lastMenu;
    readonly HashSet<int> _unverified = new();   // the context menu choice of the current segment, and the last one done (its click runs queued: a problem shows up later)

    /// <summary>The replay ends or the dialog is dropped: a context menu this filler (or a nested one) opened is closed.</summary>
    public void Abandon() { _menuRun?.CloseAll(); _lastMenu?.Run.CloseAll(); _child?.Abandon(); }

    void GiveUp(string? note) { State = Phase.GaveUp; Note ??= note; _menuRun?.CloseAll(); }

    public void Tick(DateTime now)
    {
        try { TickCore(now); }
        catch (Exception ex) { Log.Error("dialog autofill", ex); GiveUp("auto-fill failed: " + ex.Message); }
    }

    void TickCore(DateTime now)
    {
        if (State == Phase.GaveUp) return;
        if (_started == DateTime.MinValue) _started = now;
        if (_pressFailure is { } pressFailed) { _pressFailure = null; GiveUp(pressFailed); return; }   // a queued WPF press that could not be done (any phase, also after the close was pressed)
        if (State == Phase.Clicked)
        {
            if (Native.Exists(_dlg) && now - _at > CloseTimeout) { Note = "The dialog is still open after pressing " + (_mode == AutoMode.Cancel ? "Cancel" : "OK") + " (a message box?)."; State = Phase.GaveUp; }
            return;
        }
        if (_dlg == IntPtr.Zero)
        {
            var h = Native.ForegroundOfThisProcess();
            if (h == IntPtr.Zero || h == _main || h == _ignore || !FillMatcher.TitleMatches(_title, Native.TitleOf(h)))
            {
                // not in front: behind AutoCAD's window, or another program has the foreground. The replay lists the windows; the dialog is brought to the front, as a person would
                h = FindHidden?.Invoke() ?? IntPtr.Zero;
                if (h != IntPtr.Zero && h != _main && FillMatcher.TitleMatches(_title, Native.TitleOf(h))) { Log.Info($"dialog autofill: \"{Native.TitleOf(h)}\" was not in front"); Native.MoveOntoScreen(h); Native.Front(h); }
                else h = IntPtr.Zero;
            }
            if (h != IntPtr.Zero) { _dlg = h; }
            else { if (now - _started > FindTimeout) GiveUp("could not find the dialog window"); return; }
        }
        if (!Native.Exists(_dlg))
        {
            // the button that was pressed closed the dialog (Yes / No of a message box, a Done button): that is how the recording ended too
            if (State is Phase.Pressed or Phase.Back && IsClosingClick) { State = Phase.Clicked; _at = now; return; }
            GiveUp("the dialog is gone");
            return;
        }

        if (UsesWpf && TickWpf(now)) return;   // a WPF dialog: in process (DialogAutoFill.Wpf.cs)

        switch (State)
        {
            case Phase.UiaRunning: TickUia(now); return;
            case Phase.UiaHold: TickHold(now); return;
            case Phase.Verify: VerifyAndFinish(now); return;
            case Phase.Pressed: TickPressed(now); return;
            case Phase.Nested: TickNested(now); return;
            case Phase.Back: TickBack(now); return;
        }
        Seek(now);
    }

    /// <summary>The recording says the last click closed the dialog (<c>closedWith: "click"</c>): pressing it here ends the dialog too, and nothing is pressed after it.</summary>
    bool IsClosingClick => Seg.Button != null && _seg == _segments.Count - 2 && DialogSegments.LastClickCloses(_closedWith, _segments.Count - 1);

    /// <summary>Seek: read the dialog until the controls are there, set this segment's values.</summary>
    void Seek(DateTime now)
    {
        if (_segStart == DateTime.MinValue) _segStart = now;
        bool expired = now - _segStart > ControlsTimeout;
        var values = Seg.Values;
        // the recorded `source` is not trusted: a recorder read too early fell back to UI Automation on a plain Win32 dialog (Drawing Units)
        var scan = Scan(_dlg, readTicks: false);
        foreach (var u in scan.Unsupported) _liveParts[u.Key] = u;   // parts no Win32 message reads (MFC Feature Pack): named in the segments' note
        if (_mode == AutoMode.MessageOk)
        {
            // a message box: texts and buttons only. Anything else (fields, a tree (also a field now), a list view or grid the scan does not
            // count as fields, no Win32 buttons: WPF, a task dialog) goes to a person
            if (scan.Fields.Count > 0 || (scan.Buttons.Count > 0 && !Native.OnlyTextAndButtons(_dlg))) { GiveUp("the dialog has controls the recording could not read"); return; }
            if (scan.Buttons.Count == 0) { if (expired) GiveUp("no buttons to read in the dialog"); return; }
            Close(scan, now);
            return;
        }
        // the selections of the recording's `state` are put back before the recorded changes are applied (the changes may depend on them), at every tick for the ones whose control is on the page showing and
        // that were not looked at yet (a page that shows later gets its look before its values are applied; a page is never shown for `state`). When something was set the changes wait a tick: the next tick reads it back.
        if (Seg.Selections.Count > 0 && scan.Fields.Count > 0)
        {
            var order = Cur.Order ??= new SelectionOrder(Seg.Selections, Seg.Values);
            var now0 = order.LookNow(LookableSelections(scan));
            if (now0.Count > 0)
            {
                var setNow = new HashSet<int>();
                PutBackSelections(scan, DialogState.Moment.BeforeChanges, now, now0, setNow);
                if (!order.Looked(now0, setNow)) return;
            }
        }
        if (values.Count == 0)
        {
            // something to press: a push button, or a toolbar (whose buttons a toolbar click finds by command id)
            bool nothingToPress = scan.Buttons.Count == 0 && scan.Toolbars.Count == 0;
            if (nothingToPress && !expired) return;
            if (nothingToPress && scan.Fields.Count == 0)
            {
                if (HasClicks) GiveUp("the dialog has no controls the replay can press a button in"); else StartUia(now);
                return;
            }
            Finish(scan, now);
            return;
        }
        // a dialog with Win32 tabs holds its fields on pages that may not show yet: no field on the page showing is no sign of a WPF dialog while a value carries a tab
        bool tabbed = scan.Tabs.Count > 0 && (values.Any(v => FillMatcher.TabOfChange(v).Length > 0) || Seg.Tab.Length > 0);
        if (scan.Fields.Count == 0 && !tabbed)
        {
            // no child windows to read: a WPF dialog (its buttons cannot be pressed from here)
            if (expired) { if (HasClicks) GiveUp("the dialog has no controls the replay can fill and press buttons in"); else StartUia(now); }
            return;
        }
        var seenNow = Cur.Settle.Look(scan.SetKey, FieldHandles(scan), h => Native.Exists((IntPtr)h));   // the dialog changed its controls between two ticks?
        if (seenNow.BoxesChanged) Say("a box of the dialog was made or destroyed: matching again");
        else if (seenNow.SetChanged) Log.Info("the dialog showed or hid controls between two ticks");
        var map = MatchLive(values, scan);
        var results = Cur.Results;
        // each value's controls timeout runs from when it was first tried on its own tab; showing another tab does not restart it
        var items = new List<FillItem>();
        for (int i = 0; i < values.Count; i++)
        {
            var tab = map[i] < 0 && FillMatcher.IsNoOp(values[i]) ? "" : FillMatcher.TabOfChange(values[i]);
            bool pending = results[i].Status == FieldFillResult.NotFound;
            bool showing = tab.Length == 0 || TabPlan.Next(tab, scan.Tabs).Action == TabAction.Done;
            if (pending && showing && Cur.Since[i] == default) Cur.Since[i] = now;
            items.Add(new FillItem(tab, map[i] >= 0, pending, pending && map[i] >= 0 && results[i].Message != null, pending && showing && now - Cur.Since[i] > ControlsTimeout));
        }
        var plan = TabFill.Next(items, scan.Tabs, expired);
        bool failedNow = false, rebuilt = false;
        foreach (var i in TreeChecks.OrderForApply(values, plan.Set))
        {
            if (FillMatcher.IsNoOp(values[i])) { results[i] = FieldFillResult.Ok(values[i].Shown, "nothing to choose"); continue; }
            var err = DialogFill.ApplyWin32(scan.Fields[map[i]], scan.Handles[map[i]], values[i], Cur.Ticks, takeFocus: true);
            Cur.Settle.Applied();   // the quiet after the filler's own tab switch ends with the first value applied on that page
            // a value that did not go in is tried again (on its own tab) until its controls timeout: the program may still be filling the dialog (a DCL
            // popup_list gets its items right after the dialog shows; "no entry" was a race, not a missing item)
            results[i] = err == null ? FieldFillResult.Ok(values[i].Shown)
                : items[i].Expired ? FieldFillResult.Fail(values[i].Shown, err) : FieldFillResult.Missing(values[i].Shown, err);
            if (err != null) failedNow = true;
            if (err != null && values[i].Words != null)
            {
                // a box named by its place: the person is told what it shows now (read after the value was tried)
                var again = Scan(_dlg, readTicks: false);
                var at2 = MatchLive(values, again)[i];   // matched with all the values of the part, as the fill does
                if (at2 >= 0 && again.Fields[at2].Value is { Length: > 0 } shownNow) results[i].Now = shownNow;
            }
            // the dialog changed its visible controls while it handled this value (a combo that makes the boxes under it again): the scan this tick is working from is stale, so nothing more is set from it. The next tick
            // scans again and matches again; a value whose box is not there yet waits for it (its controls timeout). Only a box made or destroyed is said on the command line.
            if (ControlSetKey(_dlg) is var now2 && DialogSettle.Changed(scan.SetKey, now2))
            {
                var after = Scan(_dlg, readTicks: false);
                var seen = Cur.Settle.Look(after.SetKey, FieldHandles(after), h => Native.Exists((IntPtr)h));
                rebuilt = true;
                if (seen.BoxesChanged) Say($"the dialog made or destroyed a box after {values[i].Shown} was set: scanning again");
                else Log.Info($"the dialog's visible controls changed after {values[i].Shown} was set: scanning again");
                if (err == null) Cur.AppliedAt[i] = Cur.Settle.Boxes;
                break;
            }
            if (err == null) Cur.AppliedAt[i] = Cur.Settle.Boxes;
        }
        foreach (var i in plan.Fail)
            results[i] = FieldFillResult.Fail(values[i].Shown, plan.Problem ?? results[i].Message ?? "no matching control in the dialog");
        foreach (var i in plan.Fail) if (OtherSizeHint(values[i], scan) is { } hint) results[i].Hint = hint;
        if (rebuilt && !failedNow && results.Any(r => r.Status == FieldFillResult.NotFound)) return;   // values are left: the next tick scans again
        if (plan.Switch != null && !failedNow) { _pendingTab = plan.SwitchPath; State = Phase.Verify; return; }   // verified on the next tick, then the tab is shown
        if (plan.Fail.Count > 0 || results.Any(r => r.Status == FieldFillResult.Failed) || results.All(r => r.Status != FieldFillResult.NotFound)) State = Phase.Verify;   // verify on the next tick, after the dialog handled its messages
    }

    void VerifyAndFinish(DateTime now)
    {
        // a context menu choice is made (its command is posted): the dialog is the program's now (a Mark changed the list item the segment had set), so nothing is read back: wait for the menu to be gone
        if (_menuRun is { Committed: true }) { PressMenu(Scan(_dlg), now); return; }
        var values = Seg.Values;
        var results = Cur.Results;
        var scan = Scan(_dlg, readTicks: false);
        // the dialog is still making or destroying controls (a page that makes its boxes again): nothing is read back from a dialog that is not settled; the next tick looks again
        var seenV = Cur.Settle.Look(scan.SetKey, FieldHandles(scan), h => Native.Exists((IntPtr)h));
        if (Cur.Settle.WaitForQuiet(seenV.SetChanged)) return;   // a dialog that never stops changing is read as it is after a few ticks
        var map = MatchLive(values, scan);
        bool again = false;
        for (int i = 0; i < values.Count; i++)
            // every value set so far that shows on the tab now is read back again (a later handler that put an earlier value back is caught); one on a tab left behind was read back once
            // when it was set, and the earlier tabs are not shown again just for this
            if (results[i].Status == FieldFillResult.Applied && !FillMatcher.IsNoOp(values[i]) && (map[i] >= 0 || !Cur.Checked.Contains(i)))
            {
                results[i] = DialogFill.Verify(values[i], map[i] < 0 ? null : DialogFill.LiveValue(scan, map[i], values[i]), results[i], map[i] < 0 ? null : DialogFill.LiveShown(scan, map[i], values[i]));
                if (results[i].Status == FieldFillResult.Applied) Cur.Checked.Add(i);
                else if (Cur.Settle.SetAgain(Cur.AppliedAt[i], Cur.Reapplied.Contains(i)) && Cur.Reapplied.Add(i))
                {
                    // a value set before the dialog changed its controls does not hold (a change put it back to a default, or its box was made again): it is set once more now that the dialog has settled
                    Say($"{values[i].Shown} did not hold after a box of the dialog was made or destroyed: setting it again");
                    results[i] = FieldFillResult.Missing(values[i].Shown); Cur.Since[i] = default; Cur.Checked.Remove(i); again = true;
                }
            }
        if (again) { State = Phase.Seek; return; }
        if (_pendingTab != null && results.All(r => r.Status != FieldFillResult.Failed))
        {
            // the values on this tab are in and right: the tab the next value sits on is shown, and the values go on from there
            var tab = _pendingTab; _pendingTab = null;
            EnsureTab(scan, tab, now);
            if (State != Phase.GaveUp) State = Phase.Seek;
            return;
        }
        if (results.Any(r => r.Status != FieldFillResult.Applied)) { GiveUp(null); return; }
        Finish(scan, now);
    }

    /// <summary>The field values and the static texts of a scan, as one text: what "nothing changed since the press" compares.</summary>
    string PressState(Win32Scan scan) => string.Join("\u001f", scan.Fields.Select(f => f.Key + "=" + f.Value)) + "\u001e" + string.Join("\u001f", ReadStatics(_dlg).Select(t => t.Text));

    /// <summary>Makes the dialog show <paramref name="tab"/> (a path of tab texts, <see cref="TabPath"/>) before a value is set or a button pressed. True when it shows it already.
    /// False when a tab control was switched (the page's controls exist on the next tick: the caller looks again then), when the tab is not there yet (looked for until the controls time
    /// out), or when the replay gave up (a page refused to be left, no such tab, the tabs keep changing: <see cref="State"/> is then GaveUp).</summary>
    bool EnsureTab(Win32Scan scan, string? tab, DateTime now)
    {
        if (string.IsNullOrEmpty(tab)) return true;
        var step = TabPlan.Next(tab, scan.Tabs);
        switch (step.Action)
        {
            case TabAction.Done:
                return true;
            case TabAction.Missing:
                // the tab control of a nested level exists only once the page above it is shown, and pages are made when they are first shown: wait a while
                if (now - _segStart > ControlsTimeout) GiveUp(step.Problem);
                return false;
            default:
                if (++_switches > MaxSwitches) { GiveUp("the tabs keep changing"); return false; }
                var tabControl = scan.TabHandles[step.Tab];
                if (TabControl32.Select(tabControl, step.Item) is { } why) { GiveUp($"could not open the {step.Text} tab: {why}"); return false; }
                _tabsShown.Add((tabControl, step.Item, step.Text));
                Cur.Settle.TabShown();   // the filler's own tab switch is no change of the dialog
                _segStart = now;   // the page's controls get their time from here
                return false;
        }
    }

    /// <summary>The segment's values are in: press its button, or close the dialog if it is the last one.</summary>
    void Finish(Win32Scan scan, DateTime now)
    {
        if (Seg.Button == null) Close(scan, now);
        else PressButton(scan, now);
    }

    /// <summary>Posts a click on the segment's button (the <see cref="DialogSegment.ButtonIndex"/>-th enabled one with that text). A button that is not there or not
    /// enabled yet is looked for again on the next tick, until the controls time out (it may be enabled by the values just set).</summary>
    void PressButton(Win32Scan scan, DateTime now)
    {
        var seg = Seg;
        // the click was made on a tab: its button is on that page (or it was pressed with that tab showing)
        if (!EnsureTab(scan, seg.Tab, now)) { if (State != Phase.GaveUp) State = Phase.Verify; return; }   // looked at again on the next tick
        if (seg.Menu != null) { PressMenu(scan, now); return; }
        if (!PutBackSelections(scan, DialogState.Moment.BeforePress, now)) { if (State != Phase.GaveUp) State = Phase.Verify; return; }   // the last look at the recorded selections; the next tick presses
        NoteOthers(Seg.Others, o => MatchLive(o, scan), (m, o) => DialogFill.LiveValue(scan, m, o));   // compared once the press's page shows and the selections are in place (a selection can change a field beside it)
        int want = Math.Max(1, seg.ButtonIndex);
        var target = IntPtr.Zero;
        ToolbarButton toolbar = default;
        ScreenRect? toolbarBox = null;   // a toolbar button's own rectangle, for a Tdoc picture
        if (seg.IsDoubleClick)
        {
            // a double-click on a tree item: the tree is the live field of the recorded tree
            var at = MatchLive(new[] { new FieldChange(seg.Tree, seg.TreeLabel, "tree", "", "", seg.Tab) }, scan)[0];
            if (at >= 0 && scan.Handles[at].Count > 0) target = scan.Handles[at][0];
        }
        else if (seg.IsToolbar)
        {
            // a toolbar button: by its command id in any toolbar of the window (an MFC id is the same in every run), and by nothing else: its name is for steps.md and messages. Not found yet: looked for again on the next tick.
            var all = scan.Toolbars.SelectMany(tb => ToolbarControl.Buttons(tb).Select(b => (Tb: tb, B: b))).ToList();
            var at = ToolbarLabel.FindById(all.Select(x => x.B.Id).ToList(), seg.ButtonId);
            if (at >= 0) { target = all[at].Tb; toolbar = all[at].B; toolbarBox = ToolbarControl.ItemScreenRect(target, toolbar.Index) is { } r ? new ScreenRect(r.L, r.T, r.R, r.B) : null; }
        }
        else
            if (DialogReader.FindButton(scan, seg.Button!, want) is var found and >= 0) target = scan.Buttons[found].H;
        if (target == IntPtr.Zero)
        {
            if (now - _segStart > ControlsTimeout) GiveUp(seg.IsDoubleClick ? $"no tree \"{seg.TreeLabel}\" in the dialog" : seg.IsToolbar ? $"toolbar button '{seg.Button}' (command {seg.ButtonId}) not found" : $"no enabled button \"{seg.Button}\" in the dialog");
            else State = Phase.Verify;   // tried again on the next tick
            return;
        }
        // the last click of a dialog that no OK or Cancel closes: it is the dialog's close, so a Tdoc run takes its picture first (see Close)
        if (BeforeClose != null && IsClosingClick && !BeforeClose(ShotOf(scan, true, (target, seg.Button!, toolbarBox)))) { State = Phase.Verify; return; }   // tried again on the next tick
        Cur.Statics = ReadStatics(_dlg);   // the static texts just before the press, read on request (the polls of Seek and Verify do not read them)
        if (seg.IsDoubleClick)
        {
            // the item is selected and the mouse messages are sent from the dispatcher after this tick (what its handler opens runs with the ticks going on)
            if (TreeControl.DoubleClick(target, seg.Path, a => DialogFill.Later("tree double-click", a)) is { } why) { GiveUp($"could not double-click {seg.Path}: {why}"); return; }
        }
        else if (seg.IsToolbar)
        {
            // WM_COMMAND to the toolbar's owner, posted: the owner runs the command from its own message loop
            if (ToolbarPress.StopFor(toolbar.Style, ToolbarControl.ExtendedStyle(target)) is { } toolbarStop) { GiveUp($"{seg.Button}: {toolbarStop}"); return; }
            // a check button: the state a click leaves it in is set first, as the toolbar does for a click; the command is posted after, and the state is looked at again later (TickPressed)
            if (ToolbarPress.ExpectedChecked(toolbar.Style, toolbar.Checked) is { } wantChecked && toolbar.Enabled) ToolbarControl.SetChecked(target, toolbar.Id, wantChecked);
            if (ToolbarControl.Press(target, toolbar.Id, out var toolbarDisabled) is { } toolbarWhy)
            {
                // a disabled button may be enabled by the values just set (the program's update of its state): tried again on the next tick until the controls time out, like a push button
                if (toolbarDisabled && now - _segStart <= ControlsTimeout) { State = Phase.Verify; return; }
                GiveUp($"could not press the toolbar button {seg.Button}: {toolbarWhy}"); return;
            }
        }
        else if (!DialogFill.PostPress(target, seg.OnDown, out var pressWhy)) { GiveUp($"could not press {seg.Button}" + (pressWhy != null ? $": {pressWhy}" : "")); return; }
        Cur.Pressed = true;
        _toolbarCheck = seg.IsToolbar && ToolbarPress.IsCheck(toolbar.Style) ? (target, toolbar.Id, toolbar.Style, toolbar.Checked) : null;   // a check button: its state is looked at once the command has run
        _pressed.Add((target, seg.Button!, toolbarBox, TdocTargets.Of(_dlg)));
        _pressedAt = now; _nestedUsed = 0; _lastNested = IntPtr.Zero; _mouseTried = seg.OnDown || seg.IsDoubleClick || seg.IsToolbar || !DialogFill.IsWinForms(target); _pressState = PressState(scan);
        State = Phase.Pressed;
    }

    /// <summary>The segment's click is a context menu choice: right-click the control (selecting the tree or list item first), pick the item by its text, check the menu closed (<see cref="MenuReplay"/>).
    /// Pending: looked at again on the next tick. Done: the same as after a pressed button (a nested dialog the item opens is handled by <see cref="TickPressed"/>).</summary>
    void PressMenu(Win32Scan scan, DateTime now)
    {
        var seg = Seg;
        _menuRun ??= new MenuReplay(seg.Menu!, _dlg);
        switch (_menuRun.Step(now, scan))
        {
            case MenuReplay.Status.Pending:
                State = Phase.Verify;   // tried again on the next tick
                return;
            case MenuReplay.Status.Failed:
                GiveUp($"{seg.Menu!.Phrase()}: {_menuRun.Message}");
                return;
        }
        _lastMenu = (_menuRun, seg.Menu!); if (_menuRun.Unverified) _unverified.Add(_seg); _menuRun = null;
        Cur.Statics = ReadStatics(_dlg);
        Cur.Pressed = true;
        _pressedAt = now; _nestedUsed = 0; _lastNested = IntPtr.Zero;
        State = Phase.Pressed;
    }

    /// <summary>After a press: a nested dialog opens (done by a child filler), or nothing does for <see cref="QuietTime"/> and the next segment follows.</summary>
    void TickPressed(DateTime now)
    {
        var seg = Seg;
        if (_toolbarCheck is { } tc && now - _pressedAt >= TimeSpan.FromMilliseconds(600))
        {
            _toolbarCheck = null;
            if (Native.Exists(tc.Toolbar) && ToolbarPress.CheckProblem(tc.Style, tc.Before, ToolbarControl.IsChecked(tc.Toolbar, tc.Id)) is { } checkProblem) { GiveUp($"{seg.Button}: {checkProblem}"); return; }
        }
        if (_lastMenu is { } lm && lm.Run.LateProblem is { } late) { GiveUp($"{lm.Menu.Phrase()}: {late}"); return; }
        var nested = FindNested();
        if (nested != IntPtr.Zero)
        {
            if (_nestedUsed >= seg.Nested.Count) { GiveUp($"pressing {seg.Button} opened the dialog \"{Native.TitleOf(nested)}\", which the recording does not have"); return; }
            var rec = seg.Nested[_nestedUsed];
            var mode = DialogSegments.ModeOf(rec);
            if (mode == AutoMode.None) { GiveUp($"the recording has no values for the dialog \"{rec.DialogTitle}\" that {seg.Button} opens"); return; }
            if (!FillMatcher.TitleMatches(rec.DialogTitle, Native.TitleOf(nested)))
            {
                GiveUp($"pressing {seg.Button} opened the dialog \"{Native.TitleOf(nested)}\", the recording has \"{rec.DialogTitle}\"");
                return;
            }
            _child = new DialogAutoFiller(mode, rec, _main, nested, _ignore) { Report = Report };
            _nestedUsed++; _lastNested = nested;
            State = Phase.Nested;
            return;
        }
        bool more = _nestedUsed < seg.Nested.Count;
        // the Click of the button did not open what the recording has within 2 s (a recording from before `onDown`, whose button acts on the mouse going down): the mouse messages are sent once, but
        // only when nothing happened since the press (the dialog is enabled, no window opened, no field or static text changed): never a second press of a button whose first one did something
        if (!_mouseTried && more && _nestedUsed == 0 && now - _pressedAt > MouseRetryAfter && _pressed.Count > 0 && Native.Exists(_pressed[^1].Button))
        {
            _mouseTried = true;
            var scanNow = Scan(_dlg, readTicks: false);
            if (DialogClickRules.MayRetryPress(Native.IsEnabled(_dlg), nested != IntPtr.Zero, PressState(scanNow) != _pressState) && DialogFill.PostMouseClick(_pressed[^1].Button, out _))
            {
                Log.Info($"pressing {seg.Button} did nothing; pressing it again with the mouse messages");
                return;
            }
        }
        // (TickCore ends the dialog the moment its window is gone: for a click the recording says closed it, that is the end)
        switch (DialogClickRules.AfterPressRule(IsClosingClick, more, now - _pressedAt, QuietTime, NestedOpenTimeout, CloseTimeout))
        {
            case DialogClickRules.AfterPress.Wait: return;
            case DialogClickRules.AfterPress.GiveUpStillOpen: GiveUp($"the dialog is still open after pressing {seg.Button}, which closed it in the recording"); return;
            case DialogClickRules.AfterPress.GiveUpNestedMissing: GiveUp($"pressing {seg.Button} did not open the dialog \"{seg.Nested[_nestedUsed].DialogTitle}\""); return;
        }
        _lastMenu = null;   // a menu belongs to its own segment
        _seg++; _segStart = now; _nestedUsed = 0; _tabsShown.Clear(); _switches = 0;   // the limit is per segment
        State = Phase.Seek;
    }

    void TickNested(DateTime now)
    {
        var c = _child!;
        c.Tick(now);
        if (c.State == Phase.GaveUp)
        {
            Cur.Nested.Add(new NestedDialogResult { Title = c.ActualTitle, Segments = c.SegmentResults() });
            Note ??= $"in the nested dialog \"{c.ActualTitle}\": {c.Note ?? "it could not be done"}";
            GiveUp(null);
            return;
        }
        if (!c.Closed) return;
        Cur.Nested.Add(new NestedDialogResult { Title = c.ActualTitle, Segments = c.SegmentResults() });
        _child = null;
        State = Phase.Back; _backSince = now;
    }

    /// <summary>The nested dialog is gone: wait until this one takes input again (it is disabled while another dialog is open), then see whether the button opens another.</summary>
    void TickBack(DateTime now)
    {
        var other = FindNested();
        if (other != IntPtr.Zero && other != _lastNested) { State = Phase.Pressed; return; }   // a second dialog: handled like the first
        if (other == IntPtr.Zero && Native.IsEnabled(_dlg) && now - _backSince >= BackSettle) { _pressedAt = now; State = Phase.Pressed; return; }
        if (now - _backSince > BackTimeout) GiveUp("the dialog did not take input again after the nested dialog closed");
    }

    /// <summary>The modal dialog that opened on top of this one, or zero (see <see cref="ModalAbove"/>; also the only candidate, the dialog being disabled).</summary>
    IntPtr FindNested() => ModalAbove.Find(_dlg, _main, _ignore, onlyCandidate: true);

    void Close(Win32Scan scan, DateTime now)
    {
        bool ok = _mode != AutoMode.Cancel;
        // closed with OK from the tab the person closed it from (the page that checks its input is the one showing)
        if (!EnsureTab(scan, Seg.Tab, now)) { if (State != Phase.GaveUp) State = Phase.Verify; return; }
        if (!PutBackSelections(scan, DialogState.Moment.BeforePress, now)) { if (State != Phase.GaveUp) State = Phase.Verify; return; }
        NoteOthers(Seg.Others, o => MatchLive(o, scan), (m, o) => DialogFill.LiveValue(scan, m, o));   // compared once the press's page shows and the selections are in place (a selection can change a field beside it)
        if (BeforeClose != null && !BeforeClose(ShotOf(scan, ok))) return;   // tried again on the next tick
        Cur.Statics = ReadStatics(_dlg);
        if (DialogFill.CloseWin32(_dlg, scan, ok, out _)) { State = Phase.Clicked; _at = DateTime.Now; }
        else GiveUp($"could not find the {(ok ? "OK" : "Cancel")} button");
    }

    /// <summary>The filled controls and the close button of a Win32 dialog, for a Tdoc picture. Only the last segment's values are shown (the earlier ones were
    /// replaced or consumed); the buttons pressed on the way get a box of their own.</summary>
    DialogShot ShotOf(Win32Scan scan, bool ok, (IntPtr Button, string Label, ScreenRect? Box)? closingClick = null)
    {
        var values = Seg.Values;
        var results = Cur.Results;
        var filled = new List<DialogBox>();
        var map = MatchLive(values, scan);
        var treesBoxed = new HashSet<IntPtr>();
        for (int i = 0; i < values.Count; i++)
            if (map[i] >= 0 && results[i].Status == FieldFillResult.Applied && !FillMatcher.IsNoOp(values[i]) && scan.Handles[map[i]].Count > 0
                && (!TreeChecks.Is(values[i].Kind) || treesBoxed.Add(scan.Handles[map[i]][0])))   // the ticks of one tree get one box
                filled.Add(ItemBox(values[i], scan.Handles[map[i]][0]));   // a tree or list selection: the box and the arrow are on the item
        // the tabs clicked on the way: a box on the tab (a field on a tab that is not showing now has no box; the instruction sentences name its tab)
        var tabBoxes = new List<DialogBox>();
        foreach (var (tab, item, text) in _tabsShown)
            if (scan.TabHandles.Contains(tab) && TabControl32.ItemScreenRect(tab, item) is { } tr)
                tabBoxes.Add(new DialogBox(IntPtr.Zero, new ScreenRect(tr.L, tr.T, tr.R, tr.B), "Click the " + text + " tab"));
        filled.InsertRange(0, tabBoxes);
        var seenLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (h, label, box, dlgAt) in _pressed)
            if (Native.Exists(h) && seenLabels.Add(label)) filled.Add(box is { } bx ? new DialogBox(IntPtr.Zero, bx, "Click " + label, dlgAt) : new DialogBox(h, default, "Click " + label));   // a toolbar button: its own rectangle, not the whole toolbar
        var at = TdocTargets.Of(_dlg);
        if (closingClick is { } cc) return new DialogShot(_dlg, filled, cc.Box is { } cb ? new DialogBox(IntPtr.Zero, cb, TdocPlan.CloseCallout(ok, cc.Label)) : new DialogBox(cc.Button, default, TdocPlan.CloseCallout(ok, cc.Label)), at);
        int b = FillMatcher.PickButton(scan.Buttons.Select(x => (x.Id, x.Text)).ToList(), ok);
        return new DialogShot(_dlg, filled, b < 0 ? null : new DialogBox(scan.Buttons[b].H, default, TdocPlan.CloseCallout(ok, scan.Buttons[b].Text)), at);
    }

    readonly Dictionary<(IntPtr, string, string), DialogBox> _itemBoxes = new();

    /// <summary>The box of a filled field (<see cref="TdocTargets.FieldBox"/>), looked up once per field: the Tdoc gate asks again every tick until its picture is taken, and a list's rows are read one by one.</summary>
    DialogBox ItemBox(FieldChange v, IntPtr control)
    {
        var key = (control, v.Kind, v.After);
        if (!_itemBoxes.TryGetValue(key, out var box)) _itemBoxes[key] = box = TdocTargets.FieldBox(v, control, TdocTargets.Of(_dlg));
        return box;
    }

    /// <summary>What the replay did, segment by segment, for the replay's result file. <paramref name="personFinished"/>: the replay gave up and a person finished the step by hand,
    /// so the segment it gave up in and the ones after it are the person's ("person"), not failed or not run.</summary>
    public List<SegmentResult> SegmentResults(bool personFinished = false)
    {
        var list = new List<SegmentResult>();
        var done = Completed;
        for (int i = 0; i < _segments.Count; i++)
        {
            var run = _runs[i];
            var status = DialogSegments.StatusOf(i, _seg, done, State == Phase.GaveUp, personFinished);
            var failed = status is SegmentResult.Failed || (status == SegmentResult.Person && i == _seg && State == Phase.GaveUp);
            list.Add(new SegmentResult
            {
                Button = _segments[i].Button, Status = status,
                Message = failed ? Note ?? string.Join("; ", run.Results.Where(r => r.Status != FieldFillResult.Applied).Select(r => r.Label + " " + r.Status + (r.Message != null ? " (" + r.Message + ")" : ""))) : _unverified.Contains(i) ? "unverified: the menu command changed no field, text or window the replay could see" : null,
                Note = string.Join("; ", new[] { PartsNote() }.Concat(run.Notes).Where(x => x != null)) is { Length: > 0 } segNote ? segNote : null,
                Fields = run.Results.Count > 0 && status is not (SegmentResult.NotRun or SegmentResult.Person) ? run.Results : null,
                Statics = run.Statics is { Count: > 0 } ? run.Statics : null,
                Nested = run.Nested.Count > 0 ? run.Nested : null,
            });
            if (failed && list[^1].Message is { Length: 0 }) list[^1].Message = null;
        }
        return list;
    }

    /// <summary>True when the dialog was handled through UI Automation (no segments, no static texts).</summary>
    public bool UsedUia => _uia;

    void StartUia(DateTime now)
    {
        var dlg = _dlg; var values = Seg.Values.Select(v => v with { Tab = "", Key = TabPath.Unqualified(v.Key) }).ToList(); bool ok = _mode != AutoMode.Cancel; bool hold = BeforeClose != null;     // UI Automation sees no tabs
        _uia = true;
        _task = Task.Run(() => DialogFill.FillUia(dlg, values, ok, hold));
        _at = now; State = Phase.UiaRunning;
    }

    void TickUia(DateTime now)
    {
        if (_task == null) { GiveUp("auto-fill failed"); return; }
        if (!_task.IsCompleted)
        {
            if (now - _at > UiaTimeout) GiveUp("UI Automation took too long");
            return;
        }
        if (_task.IsFaulted) { GiveUp("UI Automation failed: " + _task.Exception?.GetBaseException().Message); return; }
        var o = _task.Result;
        var results = Cur.Results;
        for (int i = 0; i < o.Results.Count && i < results.Count; i++) results[i] = o.Results[i];
        if (o.Clicked) { State = Phase.Clicked; _at = now; }
        else if (o.Click != null && o.Shot != null) { _hold = o; State = Phase.UiaHold; _at = now; }
        else GiveUp(o.Note);
    }

    /// <summary>UI Automation filled the dialog but has not pressed the button: the Tdoc run takes its picture, then the press is made.</summary>
    void TickHold(DateTime now)
    {
        var o = _hold!;
        if (!BeforeClose!(o.Shot!) && now - _at < HoldTimeout) return;
        _ = Task.Run(o.Click!);   // Invoke may not return until the dialog is gone: never wait for it
        State = Phase.Clicked; _at = now;
    }
}
