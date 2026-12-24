using System.Runtime.InteropServices;

namespace Retrace.AutoCad;

/// <summary>The message boxes of AutoCAD's process, found by listing the windows: one behind AutoCAD's window, off the screen, of another thread, or one AutoCAD never announced (no <c>EnterModal</c>) is found like any other.</summary>
static class AlertWindow
{
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lp);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr lp);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr h);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    const uint WM_COMMAND = 0x0111;

    /// <summary>The handles of the message boxes that are open now, front first.</summary>
    static List<IntPtr> Open(IntPtr main, IntPtr replayWindow)
    {
        var found = new List<IntPtr>();
        var me = (uint)Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != me || !IsWindowVisible(h) || Native.ClassOf(h) != "#32770") return true;
            if (!Retrace.Core.ModalWindows.IsDialogWindow(Native.FactsOf(h), main.ToInt64(), replayWindow.ToInt64())) return true;
            if (Retrace.Core.SecurityPrompt.IsTitle(Native.TitleOf(h))) return true;   // a decision for a person, never pressed
            if (Native.OnlyTextAndButtons(h) && ButtonsOf(h).Count > 0) found.Add(h);   // without a button it is a progress window
            return true;
        }, IntPtr.Zero);
        return found;
    }

    /// <summary>The message box in front, zero when none is open. <paramref name="before"/>: boxes that were open already when the test began.</summary>
    public static IntPtr Front(IntPtr main, IntPtr replayWindow, IReadOnlyCollection<IntPtr>? before = null) =>
        Open(main, replayWindow).FirstOrDefault(h => before == null || !before.Contains(h));

    public static HashSet<IntPtr> All(IntPtr main, IntPtr replayWindow) => Open(main, replayWindow).ToHashSet();

    static List<(IntPtr H, string Text)> ButtonsOf(IntPtr box)
    {
        var list = new List<(IntPtr, string)>();
        EnumChildWindows(box, (h, _) =>
        {
            if (Native.ClassOf(h) == "Button" && IsWindowVisible(h) && Native.IsEnabled(h) && DialogStatics.StripMnemonics(DialogReader.Text(h)).Trim() is { Length: > 0 } t) list.Add((h, t));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>The whole texts (a rule must see the end of a long one), and as the recorder writes them (cut).</summary>
    public static AlertInfo Read(IntPtr box) =>
        new(Native.TitleOf(box), string.Join("\n", DialogReader.ReadStatics(box, maxText: 10000).Select(s => s.Text)), ButtonsOf(box).Select(b => b.Text).ToList())
        { AsRecorded = string.Join("\n", DialogReader.ReadStatics(box).Select(s => s.Text)) };

    /// <summary>Brings the box to the front and onto the screen, and presses the button with this caption. False when it has none.</summary>
    public static bool Press(IntPtr box, string caption, bool again = false)
    {
        var buttons = ButtonsOf(box);
        var i = AlertRules.IndexOfButton(buttons.Select(b => b.Text).ToList(), caption);
        if (i < 0) return false;
        Native.MoveOntoScreen(box);
        Native.Front(box);
        // a box that is not the active window can drop the click message: the second try sends what the button itself would send
        return again ? PostMessage(box, WM_COMMAND, (IntPtr)GetDlgCtrlID(buttons[i].H), buttons[i].H) : DialogFill.PostClick(buttons[i].H);
    }

    /// <summary>After a failed test: puts the box in front away without agreeing to anything (<see cref="AlertRules.SafeToClose"/>). False when no box is open or none of its buttons is safe to press.</summary>
    public static bool CloseSafely(IntPtr main, IntPtr replayWindow, IReadOnlyCollection<IntPtr>? before, bool again)
    {
        var box = Front(main, replayWindow, before);
        if (box == IntPtr.Zero) return false;
        var info = Read(box);
        var i = AlertRules.SafeToClose(info.Buttons);
        if (i < 0) return false;
        Log.Info($"regression test: closing the box {info} with {info.Buttons[i]}");
        return Press(box, info.Buttons[i], again);
    }
}
