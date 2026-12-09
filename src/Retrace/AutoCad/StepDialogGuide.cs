using System.Diagnostics;
using Retrace.Core;

namespace Retrace.AutoCad;

/// <summary>
/// RETRACESTEP at a dialog the recording has: the live checklist (<see cref="StepGuide"/>) fed from a second <see cref="DialogWatch"/> that only READS the open dialog. The watch is the recorder's own
/// reader: it sees presses before the dialog's handler runs (thread message hook), reads the fields (<see cref="DialogReader"/>) into a <see cref="FieldTracker"/>, and finds the dialogs a press opens by their
/// window. A second <see cref="MenuWatch"/> (reading too) sees the choice of a context menu in the dialog and hands it to the watch as a press. Nothing here sets a value, selects, presses or sends a message that changes the
/// dialog (the watch does not ask a toolbar button for its tool tip: <see cref="DialogWatch.ProbeTooltips"/>). The callbacks of the watches only hand data to the guide (pure text bookkeeping); the reading runs from the replay's tick.
/// The recorder's own watches are separate instances: a recording made while a Step replay runs is not touched. The two statics they would share are yielded: the WPF input tap (<see cref="DialogWatch.YieldWpfTap"/>) and the
/// WPF menu item slot (<see cref="MenuWatch.NoWpf"/>, so a WPF context menu is not followed).
/// </summary>
sealed class StepDialogGuide
{
    readonly DialogWatch _w = new();
    readonly MenuWatch _menu = new();
    readonly StepGuide _g;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly IntPtr _hwnd;
    int _n = 1;
    long _noFieldsSince = -1, _hiddenSince = -1;

    public bool Closed { get; private set; }
    public GuideEnd? End { get; private set; }

    StepDialogGuide(StepGuide g, IntPtr hwnd) { _g = g; _hwnd = hwnd; }

    /// <summary>Starts following the open dialog <paramref name="recorded"/> of the recording; null when the watch cannot track it (the plain "fill it in" text stays).</summary>
    public static StepDialogGuide? Start(Step recorded, IntPtr dialog, IntPtr main)
    {
        var me = new StepDialogGuide(new StepGuide(recorded), dialog);
        var w = me._w;
        w.Enabled = true;
        w.YieldWpfTap = true;
        w.ProbeTooltips = false;
        w.Clock = () => me._clock.ElapsedMilliseconds;
        w.Main = main;
        w.WantRects = false;
        w.Clicked = c => me._g.Pressed(new GuidePress(c.Kind, c.Button, c.Path, c.TreeLabel, c.Menu, c.Index, c.Tab, c.Tree, c.Id, c.OnTab), GuideLive.Fields(c.Changes, c.State));
        w.NestedOpened = e => { me._g.NestedOpened(e.Title); return ++me._n; };
        w.NestedClosed = r => me._g.NestedClosed(r.ClosedWith, r.ClosedBy, GuideLive.Fields(r.Changes, r.State));
        var m = me._menu;
        m.NoWpf = true;
        m.NoPalettes = true;
        m.Enabled = true;
        m.Clock = w.Clock;
        m.DialogTop = () => w.Top;
        m.Chosen = (choice, armed) => { if (armed.Spot == null) w.CommitMenu(choice, me._clock.ElapsedMilliseconds); };   // a choice in the dialog is a press of it
        try
        {
            var entry = w.Push(me._n);
            if (entry == null) { w.Clear(); return null; }
            w.Resolve(entry, dialog, me._n, Native.TitleOf(dialog), me._clock.ElapsedMilliseconds);
            m.Start();
        }
        catch (Exception ex) { Log.Error("step guide start", ex); me.Stop(); return null; }
        return me;
    }

    public string Head => _g.Head();
    public string Text => _g.Text();
    public int CurrentLine => _g.CurrentLine;
    public List<string> TakeNews() => _g.TakeNews();

    /// <summary>One look at the dialog (from the replay's tick, about every 200 ms; the watch reads at most every 150 ms): follows presses, nested dialogs and the close, and marks what the dialog has now.
    /// <paramref name="modalOpen"/>: AutoCAD is still in a modal state; a window that is gone is over at once; one that is only hidden is over when no modal state and no command is left for <see cref="DialogOver.HiddenMs"/> (a dialog hidden for a pick in the drawing comes back: its command waits at a prompt).</summary>
    public void Tick(bool modalOpen, bool commandActive)
    {
        if (Closed) return;
        var now = _clock.ElapsedMilliseconds;
        var exists = Native.Exists(_hwnd);
        var visible = exists && Native.IsVisible(_hwnd);
        _hiddenSince = DialogOver.HiddenSince(visible, modalOpen, commandActive, _hiddenSince, now);
        _g.Hidden = exists && !visible;
        if (DialogOver.Decide(exists, visible, modalOpen, commandActive, _hiddenSince, now)) { Finish(now); return; }
        _w.Tick(now);
        _menu.Tick(now);
        _w.RefreshWpfTap();
        List<DialogField>? fields = null;
        var top = _w.Innermost;
        if (top != null)
        {
            _g.MenusFollowed = top.Wpf != true;
            _g.PressesFollowed = top.Wpf != true || _w.WpfTapped;   // a WPF dialog's presses need the one input tap, which a recording that runs holds
            var read = top.Tracker.State(Array.Empty<FieldChange>());   // every field of the latest read, with the value it has
            if (read.Count > 0) fields = read;
            // a dialog with no field read for a while is one the readers do not know: the list is shown without marks
            if (top.Tracker.ReadCount == 0) { if (_noFieldsSince < 0) _noFieldsSince = now; _g.CannotRead = now - _noFieldsSince > 2500; }
            else { _noFieldsSince = -1; _g.CannotRead = false; }
        }
        _g.Live(fields);
    }

    void Finish(long now)
    {
        GuideEnd end;
        try
        {
            var r = _w.Close(now);
            end = _g.Closed(r?.ClosedWith, r?.ClosedBy, r == null ? null : GuideLive.Fields(r.Changes, r.State));
        }
        catch (Exception ex) { Log.Error("step guide close", ex); end = new GuideEnd(new[] { "the close of the dialog could not be read" }); }
        Stop();
        End = end;
        Closed = true;
    }

    /// <summary>Stops the watches (their message hooks go away). Safe to call twice.</summary>
    public void Stop()
    {
        try { _menu.Stop(); } catch (Exception ex) { Log.Error("step guide stop (menu)", ex); }
        try { _w.Clear(); } catch (Exception ex) { Log.Error("step guide stop", ex); }
    }
}
