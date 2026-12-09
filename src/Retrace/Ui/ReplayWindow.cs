using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

using Retrace.AutoCad;

namespace Retrace.Ui;

/// <summary>Small modeless always-on-top panel that shows the current/next step. Built in code (no XAML) so the project stays one dll.
/// It opens in the lower right corner of the AutoCAD monitor's work area (<see cref="WindowPlacement.Progress"/>), never takes the keyboard focus, and moves to the other side when the UI
/// being driven (a palette, a dialog) would be under it (<see cref="Avoid"/>).</summary>
sealed class ReplayWindow : Window
{
    readonly TextBlock _head = new() { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _body = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
    readonly Button _next = new() { Content = "Next step", Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) };
    readonly Button _stop = new() { Content = "Stop", Padding = new Thickness(14, 4, 14, 4) };

    readonly TextBlock _listBody = new() { TextWrapping = TextWrapping.Wrap };
    readonly ScrollViewer _list = new() { MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 8) };

    public event Action? NextClicked;
    public event Action? StopClicked;

    public ReplayWindow()
    {
        Title = "Retrace replay";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        Topmost = true;
        ShowInTaskbar = false;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;   // AutoCAD keeps the focus: the steps type into it
        _list.Content = _listBody;
        WindowPlacement.Progress(this);   // lower right corner of AutoCAD's monitor work area, topmost, owned by AutoCAD, not activated
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(_head);
        panel.Children.Add(_body);
        // a long checklist (RETRACESTEP at a dialog, ShowChecklist only): one item per line, the window grows up to a maximum and then scrolls; every other text lays out as it always did
        panel.Children.Add(_list);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        _next.Click += (_, _) => NextClicked?.Invoke();
        _stop.Click += (_, _) => StopClicked?.Invoke();
        row.Children.Add(_next);
        row.Children.Add(_stop);
        panel.Children.Add(row);
        Content = panel;
        Closed += (_, _) => StopClicked?.Invoke();
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr m, ref MONITORINFO mi);

    /// <summary>If this window covers the screen rectangle (device pixels) of the UI being driven, move it to the other side of the screen.</summary>
    public void Avoid(int left, int top, int right, int bottom)
    {
        try
        {
            var h = new WindowInteropHelper(this).Handle;
            if (h == IntPtr.Zero || !GetWindowRect(h, out var me)) return;
            if (me.Right <= left || me.Left >= right || me.Bottom <= top || me.Top >= bottom) return;   // not in the way
            var target = new RECT { Left = left, Top = top, Right = right, Bottom = bottom };
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(MonitorFromRect(ref target, 2 /* nearest */), ref mi)) return;
            int w = me.Right - me.Left, work = mi.rcWork.Right - mi.rcWork.Left;
            // the side of the screen the driven UI is not on
            int x = (left + right) / 2 - mi.rcWork.Left < work / 2 ? mi.rcWork.Right - w - 24 : mi.rcWork.Left + 24;
            SetWindowPos(h, IntPtr.Zero, x, me.Top, 0, 0, 0x0001 | 0x0004 | 0x0010);   // SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE
            Log.Info($"replay window at {me.Left},{me.Top},{me.Right},{me.Bottom} covered {left},{top},{right},{bottom}: moved to x {x}");
        }
        catch (Exception ex) { Log.Error("replay window avoid", ex); }
    }

    /// <summary>This window's handle (zero before it is shown).</summary>
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>Put in front of every heading ("Tdoc test 2/5"); empty for none.</summary>
    public string Prefix { get; set; } = "";

    /// <summary>Hides the window for a picture and shows it again (without taking the focus). A window that was closed stays closed.</summary>
    public void SetVisible(bool visible)
    {
        try { Visibility = visible ? Visibility.Visible : Visibility.Hidden; }
        catch (Exception ex) { Log.Error("replay window visibility", ex); }
    }

    public void Show(string head, string body, bool nextEnabled)
    {
        _head.Text = Prefix.Length > 0 ? Prefix + ": " + head : head;
        _body.Text = body;
        _body.Visibility = Visibility.Visible;
        _list.Visibility = Visibility.Collapsed;
        _next.IsEnabled = nextEnabled;
    }

    /// <summary>RETRACESTEP at a dialog: the checklist, one item per line, in a scroll area of at most 360 px (a WinForms dialog open disables this window's scroll bar, so the view is put at <paramref name="currentLine"/>, the first line
    /// of the current part, once laid out). Next is off: the person does the dialog.</summary>
    public void ShowChecklist(string head, string text, int currentLine)
    {
        _head.Text = Prefix.Length > 0 ? Prefix + ": " + head : head;
        _listBody.Text = text;
        _body.Visibility = Visibility.Collapsed;
        _list.Visibility = Visibility.Visible;
        _next.IsEnabled = false;
        var total = Math.Max(1, text.Split('\n').Length);
        Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                _list.UpdateLayout();
                // the first line of the current part at the top (a line is about extent / lines high)
                _list.ScrollToVerticalOffset(_list.ExtentHeight * currentLine / total);
            }
            catch (Exception ex) { Log.Error("replay window scroll", ex); }
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
