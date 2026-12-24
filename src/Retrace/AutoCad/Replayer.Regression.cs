using Autodesk.Windows;
using Retrace.Testing;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Retrace.AutoCad;

// What the replay does differently for a regression test (Retrace.Testing.RegressionTest, SuiteHook.Test): its code is called, message boxes are matched to its rules, ribbon buttons are really run.
sealed partial class Replayer
{
    RegressionRun? _test => _suite?.Test;

    void BeginTest()
    {
        if (_test is not { } t) return;
        t.BoxesBefore = AlertWindow.All(AcApp.MainWindow.Handle, _win.Handle);
        t.Begin(() => _docGone && AcApp.DocumentManager.MdiActiveDocument is { } now ? now : _doc);
    }

    /// <summary>The test ends as failed at step <paramref name="step"/> (0-based).</summary>
    void FailStep(int step, string why)
    {
        var row = _result.Steps.LastOrDefault(x => x.Index == step + 1);
        if (row != null) { row.Status = "failed"; row.Message = why; }
        else _result.Steps.Add(new StepResult { Index = step + 1, Kind = _steps[step].Kind, Title = _steps[step].Title, Status = "failed", Message = why });
        Finish(false, false, $"stopped at step {step + 1}");
    }

    /// <summary>AutoCAD is quiet: the test's code hears of the steps that have run. False when it ended the test.</summary>
    bool TellTest()
    {
        if (_test is not { } t) return true;
        if (SuiteRun.Stopping) { _suite!.StopRequested = true; Finish(false, false, "stopped"); return false; }   // RegressionRunner.Stop while this test was being opened
        if (!t.Arranged) t.Arrange();
        if (t.StepsTold < _i)
        {
            t.CommandLine = CommandLineText.Since(ReadCommandLine(), "[replay ");   // the line the replay writes before a step (a dialog has none: then the step that opened it). With SDI the text of the tests before is still there
            // AutoCAD raises LispCancelled for Esc only; an error is just a line of text
            var error = CommandLineText.LispError(t.CommandLine);
            if (t.Test.FailOnLispError && (error != null || t.LispCancelled)) t.Fail($"step {_i}", error != null ? $"AutoLISP: {error}" : "a LISP routine was cancelled");
            t.LispCancelled = false;
        }
        for (; t.StepsTold < _i && t.StepsTold < _steps.Count; t.StepsTold++)
        {
            var info = new StepInfo(t.StepsTold + 1, _steps[t.StepsTold].Kind, _steps[t.StepsTold].Title);
            t.Call($"OnStep at step {info.Index}", c => t.Test.OnStep(c, info));
            if (!_running) return false;   // it called RegressionRunner.Stop
        }
        if (t.StopReason is not { } stop) return true;
        Finish(false, false, stop);
        return false;
    }

    void OnLispCancelled(object? s, EventArgs e) { if (_test != null) _test.LispCancelled = true; }

    static string ReadCommandLine()
    {
        try { return string.Join("\n", Enumerable.Reverse(Autodesk.AutoCAD.Internal.Utils.GetLastCommandLines(200, true))); }   // AutoCAD gives the newest line first
        catch (Exception ex) { Log.Info("regression test: the command line could not be read: " + ex.Message); return ""; }
    }

    // ---- message boxes ------------------------------------------------------------------------------------------------------------------

    static readonly TimeSpan BoxSettle = TimeSpan.FromMilliseconds(300), PressAgainAfter = TimeSpan.FromMilliseconds(1500), PressGiveUp = TimeSpan.FromSeconds(5), UnannouncedAfter = TimeSpan.FromSeconds(3);

    /// <summary>Looks for an open message box, wherever it is, and answers it. True when this tick is used up. A box the recording has, with the same text, is left to the recorded dialog step.</summary>
    bool TickAlert()
    {
        var t = _test!;
        var now = DateTime.Now;
        if (t.Pressed != IntPtr.Zero)
        {
            if (!Native.Exists(t.Pressed)) { t.Pressed = t.Box = IntPtr.Zero; _notBefore = now.AddMilliseconds(400); return true; }
            if (now - t.PressedAt < PressAgainAfter) return true;
            if (!t.PressedTwice) { t.PressedTwice = true; AlertWindow.Press(t.Pressed, t.PressedButton, again: true); return true; }
            if (now - t.PressedAt < PressGiveUp) return true;
            var stuck = AlertWindow.Read(t.Pressed);
            FailAtBox(t.Pressed, $"message box {stuck}", $"stayed open after {t.PressedButton} was pressed");
            return true;
        }
        var box = AlertWindow.Front(AcApp.MainWindow.Handle, _win.Handle, t.BoxesBefore);
        if (box == IntPtr.Zero) { t.Box = IntPtr.Zero; return false; }
        if (box != t.Box) { t.Box = box; t.BoxAt = now; return true; }   // its texts may not be there yet
        if (now - t.BoxAt < BoxSettle) return true;
        // the dialog step that is done already is not this box: the program showed the box once more
        var next = _dialog.Phase == DialogWaitPhase.Done && _i < _steps.Count && _steps[_i].Kind == "dialog" ? _i + 1 : _i;
        if (box == t.Recorded && next == t.RecordedAt)
        {
            // AutoCAD does not announce a box that has no owner window, and the recorder then has no step for it: this one only looks like the recorded one, and the dialog step would wait for nothing
            if (_modalDepth > 0 || now - t.BoxAt < UnannouncedAfter) return false;
            FailAtBox(box, $"message box {AlertWindow.Read(box)}", "AutoCAD did not announce it, so the dialog step of the test cannot answer it");
            return true;
        }

        var info = AlertWindow.Read(box);
        var rule = t.Test.Alerts.Find(info);
        if (rule?.Kind == AlertRuleKind.Fail) { FailAtBox(box, $"message box {info}", $"the test must fail on \"{rule.Pattern}\""); return true; }
        var recorded = RegressionPlan.DialogsAround(_steps, next).Where(d => FillMatcher.TitleMatches(d.DialogTitle, info.Title)).ToList();
        if (recorded.Any(d => t.Test.Alerts.IsRecorded(d, info, rule)))
        {
            if (rule != null) t.Met(rule);
            t.Recorded = box; t.RecordedAt = next;
            if (Native.ForegroundOfThisProcess() != box) Native.Front(box);
            return false;
        }
        if (++t.Alerts > RegressionRun.MaxAlerts) { FailAtBox(box, $"message box {info}", $"more than {RegressionRun.MaxAlerts} message boxes in one test"); return true; }
        var button = rule?.Button;
        if (rule != null) t.Met(rule);
        else t.Call("OnUnexpectedAlert", c => button = t.Test.OnUnexpectedAlert(c, info)?.Button);
        if (button == null)
        {
            var had = recorded.FirstOrDefault()?.Texts;
            FailAtBox(box, $"message box {info}", had != null ? $"the recording has \"{AlertRules.OneLine(had)}\" there" : "neither the recording nor the test knows it");
            return true;
        }
        if (!AlertWindow.Press(box, button)) { FailAtBox(box, $"message box {info}", $"has no button \"{button}\" (it has {string.Join(", ", info.Buttons)})"); return true; }
        t.Pressed = box; t.PressedAt = now; t.PressedButton = button; t.PressedTwice = false;
        var line = $"message box {info}: pressed {button}";
        _warnings.Add(line); Log.Info("regression test: " + line); Say($"\n  {line}\n");
        return true;
    }

    void FailAtBox(IntPtr box, string name, string message)
    {
        var t = _test!;
        var check = t.Fail(name, message);
        Native.MoveOntoScreen(box);
        Native.Front(box);
        if (ShotService.CaptureWindow(box) is { } shot)
            Log.Safe("regression test picture", () =>
            {
                var file = UniquePath.Find(i => UniquePath.Numbered(ReplayResult.ResultsDir(_sessionPath), Retrace.Engine.Recordings.TestFolders.Stamp(DateTime.Now) + "_box", ".png", i));
                EvidenceShot.WritePng(file, shot.Pic.Pixels, shot.Pic.Width, shot.Pic.Height);
                check.Picture = Path.GetFileName(file);
            });
        var at = Math.Clamp(_i - 1, 0, Math.Max(0, _steps.Count - 1));
        Finish(false, false, $"stopped at step {at + 1}: {name}");
        AlertWindow.CloseSafely(AcApp.MainWindow.Handle, IntPtr.Zero, t.BoxesBefore, again: false);   // the suite closes what is still open before the next test (SuiteRun.Gate)
    }

    // ---- ribbon buttons -----------------------------------------------------------------------------------------------------------------

    /// <summary>Runs the recorded button itself. The input a person gave is typed when the command asks for it (<see cref="ChainDelivery"/>). False when the run ended; <paramref name="done"/> false = the caller types the macro as for any replay
    /// (<see cref="RibbonClicks.Run"/> only: input that needs it).</summary>
    bool RunButton(Step s, out bool done)
    {
        done = true;
        var t = _test!;
        if (FindButton(s, out var button) is { } why) { FailStep(_i, why); return false; }
        var given = s.Answers.Where(a => a.Input != false).ToList();
        if (ChainDelivery.Unsafe(given) is { } cannot)
        {
            if (t.Test.RibbonClicks != RibbonClicks.Run) { FailStep(_i, $"the input of this step cannot be given to the button's command: {cannot}. RibbonClicks.Run types the macro instead"); return false; }
            var note = $"step {_i + 1}: the button's macro is typed, the button is not clicked: {cannot}";
            _warnings.Add(note); Log.Info("regression test: " + note);
            done = false;
            return true;
        }
        _clickDelivery = null; _clickDeliveryStep = null; _clickUnsafe = null; _chainStep = null;   // what the caller prepared for typing the macro
        if (ShowTab(s) is { } noTab) { FailStep(_i, noTab); return false; }
        var before = given.Where(a => a.T < ReplayRules.NextDialogT(_steps, _i)).ToList();
        _chainStep = given.Count > before.Count ? s : null;   // the rest is typed after the dialogs (TickDialog)
        if (before.Count > 0) { _clickDeliveryStep = s; _clickDelivery = new ChainDelivery(before, DateTime.Now); }
        _clickBits = Ask.ScriptOrLispBits(); _clicked = s; _clickedIndex = _i + 1; _pendingStart = true; _sentAt = DateTime.Now; _deferred = null;
        _lastActedIndex = _i;
        NoteSent(s.Command);
        if (t.Test.RibbonClicks == RibbonClicks.Mouse) ClickWithMouse(s, button!);
        else
            // not inside this tick: a handler that shows a dialog itself does not return before the dialog closes, and only a later tick can close it
            DialogFill.Later("ribbon button", () =>
            {
                if (!_running) return;
                try { button!.CommandHandler.Execute(button); }
                catch (Exception ex) { Log.Error("ribbon button " + s.ItemId, ex); if (_running) t.Fail($"ribbon button {s.ItemId} threw {ex.GetType().Name}", ex.Message); }
                _sentAt = DateTime.Now;   // the command gets its time to start from here: the handler may have worked for a while
            });
        return true;
    }

    /// <summary>Null when the button is there and can be run, else why not.</summary>
    static string? FindButton(Step s, out RibbonCommandItem? button)
    {
        button = null;
        if (string.IsNullOrEmpty(s.ItemId)) return "the recording has no id for the ribbon button";
        if (ComponentManager.Ribbon?.FindItem(s.ItemId, false, true) is not { } item) return $"the ribbon button {s.ItemId} is not in the ribbon";
        if (item is not RibbonCommandItem ci) return $"the ribbon item {s.ItemId} is a {item.GetType().Name}, not a button";
        if (!ci.IsEnabled) return $"the ribbon button {s.ItemId} is disabled";
        if (ci.CommandHandler == null) return $"the ribbon button {s.ItemId} has no command";
        if (!ci.CommandHandler.CanExecute(ci)) return $"the command of the ribbon button {s.ItemId} cannot run now";
        button = ci;
        return null;
    }

    /// <summary>Shows the tab that was showing when the button was clicked. Null when it shows (or none is recorded), else why not.</summary>
    static string? ShowTab(Step s)
    {
        var title = s.ActiveTab ?? s.Tab;
        if (string.IsNullOrEmpty(title)) return null;
        var tab = ComponentManager.Ribbon?.Tabs.FirstOrDefault(x => (x.Title == title || x.Name == title) && x.IsVisible);
        if (tab == null) return $"the ribbon tab \"{title}\" is not showing in the ribbon";
        ActivateTab(title);
        return null;
    }

    void ClickWithMouse(Step s, RibbonCommandItem button) =>
        RealMouse.EnqueueLate("ribbon button " + s.ItemId, (out string why) =>
        {
            why = "the button is not visible on the ribbon";
            if (TdocTargets.RibbonItemRect(s.ItemId!) is not { Panel: false } at) return null;
            if (ComponentManager.Ribbon is not { } ribbon || System.Windows.PresentationSource.FromVisual(ribbon) is not System.Windows.Interop.HwndSource source) return null;
            var r = at.Rect;
            int x = r.Left + (r.Right - r.Left) / 2, y = r.Top + (r.Bottom - r.Top) / 2;
            return (source.Handle, x, y, () =>
            {
                if (!button.IsEnabled) return "the button is disabled now";
                for (var hit = ribbon.InputHitTest(ribbon.PointFromScreen(new System.Windows.Point(x, y))) as System.Windows.DependencyObject; hit != null;
                     hit = hit is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D ? System.Windows.Media.VisualTreeHelper.GetParent(hit) : System.Windows.LogicalTreeHelper.GetParent(hit))
                    if (hit is System.Windows.FrameworkElement fe && ReferenceEquals(fe.DataContext, button)) { _sentAt = DateTime.Now; return null; }
                return "something else is at the button's place";
            });
        }, person: true);
}
