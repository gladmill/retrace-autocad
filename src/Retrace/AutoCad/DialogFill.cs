using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using static Retrace.AutoCad.DialogReader;

namespace Retrace.AutoCad;

/// <summary>
/// Writes recorded values into a live dialog from outside, the inverse of <see cref="DialogReader"/> (which shares its enumeration):
/// Win32 messages for child-window dialogs (UI thread, cheap), UI Automation patterns for the rest (POOL THREAD ONLY).
/// What to set where is decided by the pure <see cref="FillMatcher"/>. Nothing here throws.
/// </summary>
static class DialogFill
{
    const uint WM_SETTEXT = 0x000C, WM_COMMAND = 0x0111, WM_HSCROLL = 0x0114, WM_VSCROLL = 0x0115;
    const uint BM_GETCHECK = 0x00F0, BM_SETCHECK = 0x00F1, BM_CLICK = 0x00F5;
    const uint CB_SETCURSEL = 0x014E, CB_FINDSTRINGEXACT = 0x0158, LB_SETCURSEL = 0x0186, LB_FINDSTRINGEXACT = 0x01A2;
    const uint TBM_SETPOS = 0x0405, TBM_SETPOSNOTIFY = 0x0422, TBM_GETPOS = 0x0400;
    const int CBN_SELCHANGE = 1, CBN_EDITCHANGE = 5, CBN_SELENDOK = 9, LBN_SELCHANGE = 1, TB_THUMBPOSITION = 4;
    const uint SMTO_ABORTIFHUNG = 2, SetTimeoutMs = 500;
    const int GWL_STYLE = -16, IDOK = 1, IDCANCEL = 2;

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern IntPtr SendStr(IntPtr h, uint msg, IntPtr w, string l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    static extern IntPtr SendNum(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll", EntryPoint = "PostMessageW")]
    static extern bool Post(IntPtr h, uint msg, IntPtr w, IntPtr l);

    static long Send(IntPtr h, uint msg, long w = 0, long l = 0)
    {
        SendNum(h, msg, (IntPtr)w, (IntPtr)l, SMTO_ABORTIFHUNG, SetTimeoutMs, out var r);
        return r.ToInt64();
    }

    static bool SendText(IntPtr h, uint msg, long w, string text, out long result)
    {
        var ok = SendStr(h, msg, (IntPtr)w, text, SMTO_ABORTIFHUNG, SetTimeoutMs, out var r) != IntPtr.Zero;
        result = r.ToInt64();
        return ok;
    }

    static void SendNotifyLater(IntPtr ctl, int code)
    {
        var parent = GetParent(ctl);
        if (parent == IntPtr.Zero) return;
        var w = (IntPtr)((code << 16) | (GetDlgCtrlID(ctl) & 0xFFFF));
        Task.Run(() => { try { SendNum(parent, WM_COMMAND, w, ctl, SMTO_ABORTIFHUNG, 10000, out _); } catch (Exception ex) { Log.Error("dialog fill (notify)", ex); } });
    }

    /// <summary>WM_COMMAND(code, id) to the control's parent, as the control itself would send it.</summary>
    internal static void Notify(IntPtr ctl, int code)
    {
        var parent = GetParent(ctl);
        if (parent == IntPtr.Zero) return;
        var id = GetDlgCtrlID(ctl) & 0xFFFF;
        SendNum(parent, WM_COMMAND, (IntPtr)((code << 16) | id), ctl, SMTO_ABORTIFHUNG, SetTimeoutMs, out _);
    }

    // ---- Win32 -----------------------------------------------------------------------------------------------------------

    /// <summary>The live value to compare a recorded value with: the field's, or for a tick of a tree item the item's check state read from the tree now (the item may be one the scan did not list).
    /// The one place for a dialog (<see cref="DialogAutoFiller"/>) and a palette (<see cref="PaletteFill"/>).</summary>
    internal static string? LiveValue(Win32Scan scan, int index, FieldChange recorded) =>
        TreeChecks.Is(recorded.Kind) ? (scan.Handles[index].Count > 0 ? TreeControl.ReadCheck(scan.Handles[index][0], TreeChecks.PathOf(recorded)) : null)
        : recorded.Kind == ListSelection.Kind ? LiveListSelection(scan.Fields[index]).Key   // compared by items (FillMatcher.Satisfied)
        : scan.Fields[index].Value;

    /// <summary>A list view field of a scan as the key its selection is compared by and the text a message shows (the items).</summary>
    internal static (string Key, string Shown) LiveListSelection(DialogField f)
    {
        if (f.Items == null && ListSelection.IsNotRecorded(f.Value)) return (f.Value, f.Value);   // the live read failed: Verify says so in plain words
        var items = f.Items ?? ListSelection.Parse(f.Value);
        return (ListSelection.Key(items), ListSelection.Format(items));
    }

    /// <summary>The ticks of one set of recorded values (a segment of a dialog, a palette step), applied tree by tree so that a tree that ticks by itself ends as the recording left it
    /// (<see cref="TreeCheckApplier"/>: a recorded item is set again when a later tick changed it, an unrecorded one that changed is put back).</summary>
    internal sealed class TickSession
    {
        readonly IReadOnlyList<FieldChange> _values;
        readonly Dictionary<IntPtr, TreeCheckApplier> _appliers = new();
        public TickSession(IReadOnlyList<FieldChange> values) { _values = values; }

        public string? Apply(IntPtr tree, FieldChange c)
        {
            if (!_appliers.TryGetValue(tree, out var applier))
            {
                var key = TreeChecks.TreeOf(c).Key;
                var recorded = _values.Where(v => TreeChecks.Is(v.Kind) && TreeChecks.TreeOf(v).Key == key).Select(v => (TreeChecks.PathOf(v), v.After == "on")).ToList();
                _appliers[tree] = applier = new TreeCheckApplier(recorded, () => TreeControl.ReadChecks(tree, out _), (p, on) => TreeControl.SetChecked(tree, p, on));
            }
            var err = applier.Apply(TreeChecks.PathOf(c), c.After == "on");
            if (applier.Corrections.Count > 0) { Log.Info($"tree tick {TreeChecks.PathOf(c)}: the tree changed {string.Join(", ", applier.Corrections)} as well; put back as recorded"); applier.Corrections.Clear(); }
            return err;
        }
    }

    /// <summary>Puts the recorded `after` value into the live field. Null = done, else why not. UI thread. <paramref name="takeFocus"/>: the window is a modal dialog, so a list view may take the keyboard focus.</summary>
    internal static string? ApplyWin32(DialogField live, IReadOnlyList<IntPtr> hs, FieldChange c, TickSession? ticks = null, bool takeFocus = false)
    {
        try
        {
            if (hs.Count == 0) return "no control";
            var h = hs[0];
            ClickArrows.AtWindow(h);
            // a tick of a tree item: `live` is the tree it is in (the item may not exist yet); the owner is told as after a tick by a person
            if (TreeChecks.Is(c.Kind))
                return c.After is "on" or "off" ? (ticks ?? new TickSession(new[] { c })).Apply(h, c) : $"cannot set a tree check box to \"{c.After}\"";
            switch (live.Kind)
            {
                case "edit":
                    if (WinFormsControls.TrySetText(h, c.After)) return null;
                    if (!SendText(h, WM_SETTEXT, 0, c.After, out _)) return "the edit box did not answer";
                    // as when a person tabs on: EN_KILLFOCUS (a DCL edit_box runs its action_tile only on that; WM_SETTEXT has sent EN_CHANGE).
                    // Sent from a pool thread: DCL ignored it posted, and sent from this (the UI) thread a validator or an action that opens a
                    // message box would run inside the replay's tick. From another thread the UI thread takes it once the tick has returned.
                    SendNotifyLater(h, 0x0200);
                    return null;
                case "check":
                {
                    int want = c.After == "on" ? 1 : c.After == "off" ? 0 : -1;
                    if (want < 0) return $"cannot set a check box to \"{c.After}\"";
                    // WinForms draws most check boxes itself (BS_OWNERDRAW): BM_GETCHECK does not tell, so set Checked; others get a real click
                    if (((uint)GetWindowLong(h, GWL_STYLE) & 0xF) == 0xB && WinFormsControls.TrySetChecked(h, want == 1)) return null;
                    if (Send(h, BM_GETCHECK) == want) return null;
                    Send(h, BM_CLICK);
                    if (Send(h, BM_GETCHECK) != want) Send(h, BM_SETCHECK, want);   // a plain (non-auto) check box does not toggle by itself
                    return null;
                }
                case "radio":
                {
                    var want = FillMatcher.Expected(c);
                    foreach (var r in hs)
                    {
                        if (!FillMatcher.ValueMatches("radio", want, Text(r))) continue;
                        if (((uint)GetWindowLong(r, GWL_STYLE) & 0xF) == 0xB && WinFormsControls.TrySetChecked(r, true)) return null;
                        if (Send(r, BM_GETCHECK) != 1) Send(r, BM_CLICK);
                        return null;
                    }
                    return $"no radio button \"{want}\" in the group";
                }
                case "combo":
                {
                    var style = (long)(uint)GetWindowLong(h, GWL_STYLE) & 3;
                    SendText(h, CB_FINDSTRINGEXACT, -1, c.After, out var idx);
                    if ((int)idx >= 0)
                    {
                        Send(h, CB_SETCURSEL, (int)idx);
                        Notify(h, CBN_SELCHANGE);
                        Notify(h, CBN_SELENDOK);
                        return null;
                    }
                    if (style == 3) return $"no entry \"{c.After}\" in the list";
                    if (!SendText(h, WM_SETTEXT, 0, c.After, out _)) return "the combo box did not answer";
                    Notify(h, CBN_EDITCHANGE);
                    return null;
                }
                case "list":
                {
                    SendText(h, LB_FINDSTRINGEXACT, -1, c.After, out var idx);
                    if ((int)idx < 0) return $"no entry \"{c.After}\" in the list";
                    Send(h, LB_SETCURSEL, (int)idx);
                    Notify(h, LBN_SELCHANGE);
                    return null;
                }
                case "slider":
                {
                    if (!int.TryParse(c.After, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pos)) return $"\"{c.After}\" is not a slider position";
                    Send(h, TBM_SETPOSNOTIFY, 0, pos);   // comctl32 v6 notifies by itself
                    if (Send(h, TBM_GETPOS) != pos)
                    {
                        Send(h, TBM_SETPOS, 1, pos);
                        var parent = GetParent(h);
                        var vertical = ((uint)GetWindowLong(h, GWL_STYLE) & 0x2) != 0;
                        if (parent != IntPtr.Zero)
                            SendNum(parent, vertical ? WM_VSCROLL : WM_HSCROLL, (IntPtr)((pos << 16) | TB_THUMBPOSITION), h, SMTO_ABORTIFHUNG, SetTimeoutMs, out _);
                    }
                    return null;
                }
                case "tree":
                    // opens the parents on the way (a lazily filled tree fills), then TVM_SELECTITEM. Inside this call, like the CBN_SELCHANGE of a
                    // combo (Notify): a handler that fills other fields runs now, in the order the values are set.
                    return TreeControl.Select(h, c.After);
                case DateText.Kind: return CommonControls.SetDate(h, (uint)GetWindowLong(h, GWL_STYLE), c.After);
                case CalendarText.Kind: return CommonControls.SetCalendar(h, (uint)GetWindowLong(h, GWL_STYLE), c.After);
                case IpText.Kind: return CommonControls.SetIp(h, c.After);
                case HotkeyText.Kind: return CommonControls.SetHotkey(h, c.After);
                case "comboex": return CommonControls.SetComboEx(h, (uint)GetWindowLong(h, GWL_STYLE), c.After);
                case ListSelection.Kind:
                    if (ListSelection.IsNotRecorded(c.After)) return ListSelection.NotStoredText;
                    // the items are selected inside this call like a combo's choice: the owner's LVN_ITEMCHANGED handler runs now, in the order the values are set
                    return MenuListView.SelectItems(h, ListSelection.ItemsOf(c), takeFocus);
                default:
                    return $"cannot set a {live.Kind}";
            }
        }
        catch (Exception ex) { Log.Error("dialog fill (win32)", ex); return ex.Message; }
    }

    /// <summary>Runs <paramref name="act"/> from the dispatcher after the current tick: a native control handles a message inside the call and may run a modal loop there.</summary>
    internal static void Later(string what, Action act) =>
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal,
            () => { try { act(); } catch (Exception ex) { Log.Error("dialog fill " + what, ex); } });

    const uint WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202;
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }

    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);

    /// <summary>Is <paramref name="h"/> a WinForms control (its class is <c>WindowsForms10.*</c>)?</summary>
    internal static bool IsWinForms(IntPtr h) => ClassOf(h).StartsWith("WindowsForms10.", StringComparison.OrdinalIgnoreCase);

    /// <summary>Presses a push button of a dialog, posted. By default with BM_CLICK (<see cref="PostClick"/>: the button's own Click, as PerformClick). A button the recording says acts as the mouse
    /// goes down (<paramref name="mouse"/>: <c>onDown</c> of its <c>dialog_click</c>) gets the mouse messages instead (<see cref="PostMouseClick"/>), which BM_CLICK does not send, so a <c>MouseDown</c>
    /// handler runs; it never falls back to BM_CLICK, which would not do what the recording did: <paramref name="why"/> says what stopped it.</summary>
    internal static bool PostPress(IntPtr button, bool mouse, out string? why)
    {
        why = null;
        return mouse ? PostMouseClick(button, out why) : PostClick(button);
    }

    /// <summary>The mouse messages of a click at the middle of a button (move, button down, button up), posted. When another window covers that point the dialog is brought to the front first; when
    /// it is still covered nothing is posted (a click the person could not make) and <paramref name="why"/> says so.</summary>
    internal static bool PostMouseClick(IntPtr button, out string? why)
    {
        why = null;
        if (!Native.ClientSize(button, out var w, out var h)) { why = "the button has no size"; return false; }
        var mid = new POINT { X = w / 2, Y = h / 2 };
        var screen = mid; ClientToScreen(button, ref screen);
        if (WindowFromPoint(screen) != button)
        {
            var root = GetAncestor(button, 2 /* GA_ROOT */);
            if (root != IntPtr.Zero) { BringWindowToTop(root); SetForegroundWindow(root); }
            screen = mid; ClientToScreen(button, ref screen);
            if (WindowFromPoint(screen) != button) { why = "the button is covered by another window"; return false; }
        }
        var lp = (IntPtr)((mid.Y << 16) | (mid.X & 0xFFFF));
        return Post(button, WM_MOUSEMOVE, IntPtr.Zero, lp) & Post(button, WM_LBUTTONDOWN, (IntPtr)1, lp) & Post(button, WM_LBUTTONUP, IntPtr.Zero, lp);
    }

    /// <summary>Presses a push button the way a click does, but posted: the dialog runs its own validation and closes from its own loop.</summary>
    internal static bool PostClick(IntPtr button) { ClickArrows.AtWindow(button); return Post(button, BM_CLICK, IntPtr.Zero, IntPtr.Zero); }

    /// <summary>Presses OK or Cancel of a Win32 dialog. False when there is no such button and the dialog is not a stock #32770.</summary>
    internal static bool CloseWin32(IntPtr dialog, Win32Scan scan, bool ok, out string how)
    {
        int i = FillMatcher.PickButton(scan.Buttons.Select(b => (b.Id, b.Text)).ToList(), ok);
        if (i >= 0) { how = "button"; return PostClick(scan.Buttons[i].H); }
        if (Native.ClassOf(dialog) == "#32770") { how = "WM_COMMAND"; return Post(dialog, WM_COMMAND, (IntPtr)(ok ? IDOK : IDCANCEL), IntPtr.Zero); }
        how = "";
        return false;
    }

    // ---- UI Automation (POOL THREAD ONLY) --------------------------------------------------------------------------------

    internal sealed record UiaOutcome(List<FieldFillResult> Results, bool Clicked, string? Note)
    {
        /// <summary>Only with <c>hold</c>: the dialog is filled and verified but not closed. <see cref="Click"/> presses the button, <see cref="Shot"/> says
        /// where the filled controls and the button are.</summary>
        public DialogShot? Shot { get; init; }
        public Action? Click { get; init; }
    }

    /// <summary>Fills a dialog without child windows through UI Automation, verifies by reading it again and, when all went in, invokes OK
    /// (or Cancel when <paramref name="ok"/> is false and <paramref name="values"/> is empty). Bounded by about 2 s of setting plus one read.
    /// With <paramref name="hold"/> (a Tdoc run) it stops before the button: the outcome carries the press as <see cref="UiaOutcome.Click"/>.</summary>
    internal static UiaOutcome FillUia(IntPtr dialog, IReadOnlyList<FieldChange> values, bool ok, bool hold = false)
    {
        var results = values.Select(v => FieldFillResult.Missing(v.Shown)).ToList();
        try
        {
            var sw = Stopwatch.StartNew();
            var scan = ScanUia(dialog);
            var map = FillMatcher.Match(values, scan.Fields.Select(LiveField.Of).ToList());
            for (int i = 0; i < values.Count; i++)
            {
                if (map[i] < 0) continue;
                if (sw.ElapsedMilliseconds > 2000) { results[i] = FieldFillResult.Fail(values[i].Shown, "ran out of time (2 s)"); continue; }
                if (FillMatcher.IsNoOp(values[i])) { results[i] = FieldFillResult.Ok(values[i].Shown, "nothing to choose"); continue; }
                var err = ApplyUia(scan.Elements[map[i]], scan.Fields[map[i]], values[i]);
                results[i] = err == null ? FieldFillResult.Ok(values[i].Shown) : FieldFillResult.Fail(values[i].Shown, err);
            }
            if (values.Count > 0)
            {
                var after = ScanUia(dialog);
                var map2 = FillMatcher.Match(values, after.Fields.Select(LiveField.Of).ToList());
                for (int i = 0; i < values.Count; i++)
                    if (results[i].Status == FieldFillResult.Applied && !FillMatcher.IsNoOp(values[i]))
                        results[i] = Verify(values[i], map2[i] < 0 ? null : after.Fields[map2[i]].Value, results[i]);
            }
            if (results.Any(r => r.Status != FieldFillResult.Applied)) return new(results, false, null);
            var buttons = ScanUia(dialog).Buttons;
            int b = FillMatcher.PickButton(buttons.Select(x => (0, x.Name)).ToList(), ok);
            if (b < 0) return new(results, false, $"could not find the {(ok ? "OK" : "Cancel")} button");
            var el = buttons[b].El;
            void Press() { try { ((InvokePattern)el.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); } catch (Exception ex) { Log.Error("dialog fill (uia invoke)", ex); } }
            if (hold)
            {
                var filled = new List<DialogBox>();
                for (int i = 0; i < values.Count; i++)
                    if (map[i] >= 0 && !FillMatcher.IsNoOp(values[i]) && TdocTargets.Of(scan.Elements[map[i]]) is { } rect)
                        filled.Add(new DialogBox(IntPtr.Zero, rect, TdocPlan.FieldCallout(values[i])));
                var close = TdocTargets.Of(el) is { } cr ? new DialogBox(IntPtr.Zero, cr, TdocPlan.CloseCallout(ok, buttons[b].Name)) : null;
                return new(results, false, null) { Shot = new DialogShot(dialog, filled, close, TdocTargets.Of(dialog)), Click = Press };
            }
            // Invoke may not return until the dialog is gone: never wait for it
            _ = Task.Run(Press);
            return new(results, true, null);
        }
        catch (Exception ex) { Log.Error("dialog fill (uia)", ex); return new(results, false, ex.Message); }
    }

    /// <summary>What a list view shows now, as text for a message (the items, not the key it is compared by); null for any other field.</summary>
    internal static string? LiveShown(Win32Scan scan, int index, FieldChange recorded) =>
        recorded.Kind == ListSelection.Kind ? LiveListSelection(scan.Fields[index]).Shown : null;

    /// <summary>Marks the result failed when the live value is not the expected one.</summary>
    internal static FieldFillResult Verify(FieldChange c, string? current, FieldFillResult applied, string? shown = null)
    {
        if (current == null) return FieldFillResult.Fail(c.Shown, "the field is gone after setting it");
        if (c.Kind == ListSelection.Kind && ListSelection.IsNotRecorded(current)) return FieldFillResult.Fail(c.Shown, ListSelection.UnreadableNow);
        if (FillMatcher.Satisfied(c, current)) return applied;
        var failed = FieldFillResult.Fail(c.Shown, $"value is \"{shown ?? current}\" after setting");
        if (c.Words != null) failed.Now = shown ?? current;   // a box named by its place: the person is told what it shows
        return failed;
    }

    static string? ApplyUia(AutomationElement el, DialogField live, FieldChange c)
    {
        try
        {
            switch (live.Kind)
            {
                case "edit":
                    ((ValuePattern)el.GetCurrentPattern(ValuePattern.Pattern)).SetValue(c.After);
                    return null;
                case "check":
                {
                    var want = c.After == "on" ? ToggleState.On : c.After == "off" ? ToggleState.Off : (ToggleState?)null;
                    if (want == null) return $"cannot set a check box to \"{c.After}\"";
                    var tp = (TogglePattern)el.GetCurrentPattern(TogglePattern.Pattern);
                    for (int i = 0; i < 3 && tp.Current.ToggleState != want; i++) tp.Toggle();
                    return null;
                }
                case "radio":
                    ((SelectionItemPattern)el.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                    return null;
                case "slider":
                    if (!double.TryParse(c.After, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return $"\"{c.After}\" is not a number";
                    ((RangeValuePattern)el.GetCurrentPattern(RangeValuePattern.Pattern)).SetValue(v);
                    return null;
                case "combo":
                {
                    if (el.TryGetCurrentPattern(SelectionPattern.Pattern, out _))
                    {
                        el.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var ec);
                        try
                        {
                            (ec as ExpandCollapsePattern)?.Expand();
                            var items = el.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem));
                            foreach (AutomationElement it in items)
                                if (FillMatcher.ValueMatches("combo", c.After, it.Current.Name))
                                {
                                    ((SelectionItemPattern)it.GetCurrentPattern(SelectionItemPattern.Pattern)).Select();
                                    return null;
                                }
                        }
                        finally { try { (ec as ExpandCollapsePattern)?.Collapse(); } catch (Exception) { } }
                    }
                    if (el.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) && !((ValuePattern)vp).Current.IsReadOnly) { ((ValuePattern)vp).SetValue(c.After); return null; }
                    return $"no entry \"{c.After}\" in the list";
                }
                default:
                    return $"cannot set a {live.Kind}";
            }
        }
        catch (Exception ex) { return ex.Message; }
    }
}
