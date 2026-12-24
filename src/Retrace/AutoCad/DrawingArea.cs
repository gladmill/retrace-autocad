using System.Runtime.InteropServices;
using Autodesk.AutoCAD.ApplicationServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Retrace.AutoCad;

/// <summary>Where the active viewport is on the screen (logical pixels, the space every rectangle of Retrace is in): the client area of the drawing's view window. AutoCAD says how big the active viewport is (SCREENSIZE) but not where it
/// sits, so the window is the descendant of the drawing's document window that is visible and has exactly that client size. UI thread only. Null (never a guess) when none or several different ones match, the document window is
/// hidden, or the size does not match (a scaled screen where SCREENSIZE is in other pixels than the window's).</summary>
static class DrawingArea
{
    public static Core.PxRect? Active()
    {
        try
        {
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            var host = doc?.Window?.Handle ?? IntPtr.Zero;
            if (host == IntPtr.Zero || !IsWindowVisible(host) || IsIconic(host)) return null;
            if (!Size(out var sw, out var sh)) return null;
            var found = new List<Core.PxRect>();
            EnumChildWindows(host, (h, _) =>
            {
                if (!IsWindowVisible(h) || !GetClientRect(h, out var c) || Math.Abs(c.Right - sw) > 1 || Math.Abs(c.Bottom - sh) > 1) return true;
                var p = new POINT { X = 0, Y = 0 };
                if (!ClientToScreen(h, ref p)) return true;
                var r = new Core.PxRect(p.X, p.Y, p.X + c.Right, p.Y + c.Bottom);
                if (!found.Contains(r)) found.Add(r);
                return true;
            }, IntPtr.Zero);
            if (found.Count == 1) return found[0];
            if (found.Count > 1) Log.Info($"drawing area: {found.Count} windows have the active viewport's size {sw} x {sh} at different places; none is used");
            else if (_logged++ < 3) Log.Info($"drawing area: no visible window of the drawing has the active viewport's size {sw} x {sh}");
            return null;
        }
        catch (Exception ex) { Log.Error("drawing area", ex); return null; }
    }
    static int _logged, _probe;

    /// <summary>The floating command line (and the history lines it shows above itself) is a top-level WPF window over the bottom of the drawing: the area ends above it. The windows of this thread that are visible, wide (at least a third
    /// of the area), end near the area's bottom and begin in its lower half; the topmost of them counts.</summary>
    public static Core.PxRect CutCommandLine(Core.PxRect area)
    {
        int top = area.Bottom;
        try
        {
            EnumThreadWindows(GetCurrentThreadId(), (h, _) =>
            {
                if (!IsWindowVisible(h) || !GetWindowRect(h, out var r)) return true;
                var cls = new System.Text.StringBuilder(64); GetClassName(h, cls, 64);
                if (!cls.ToString().StartsWith("HwndWrapper[", StringComparison.Ordinal)) return true;
                if (r.Right - r.Left < area.Width / 3 || r.Left < area.Left - 2 || r.Right > area.Right + 2) return true;
                if (r.Bottom < area.Bottom - 12 || r.Bottom > area.Bottom + 40 || r.Top < area.Top + area.Height / 2 || r.Top >= area.Bottom) return true;
                top = Math.Min(top, r.Top);
                return true;
            }, IntPtr.Zero);
        }
        catch (Exception ex) { Log.Error("command line", ex); }
        return top < area.Bottom ? new Core.PxRect(area.Left, area.Top, area.Right, top) : area;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint tid, EnumProc f, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);

    static bool Size(out int w, out int h)
    {
        w = h = 0;
        var v = AcApp.GetSystemVariable("SCREENSIZE");
        var nums = System.Text.RegularExpressions.Regex.Matches(Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "", @"-?\d+(\.\d+)?");
        if (nums.Count < 2) return false;
        w = (int)Math.Round(double.Parse(nums[0].Value, System.Globalization.CultureInfo.InvariantCulture)); h = (int)Math.Round(double.Parse(nums[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        return w > 0 && h > 0;
    }

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
}
