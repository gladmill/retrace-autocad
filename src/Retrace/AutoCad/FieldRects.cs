namespace Retrace.AutoCad;

/// <summary>The screen rectangles of the fields a step changed (the `i` marks of a picture): read from the scan that found them, while the dialog or palette is alive. A field that is not visible or has no rectangle gets none (one log line).
/// UI thread only.</summary>
static class FieldRects
{
    /// <summary>The control's rectangle, or its parent's when the control is only a part of a bigger one (the edit of a NumericUpDown or a combo box: <see cref="Core.MarkPlacement.FieldOuter"/>).</summary>
    static ScreenRect? OuterField(IntPtr h)
    {
        if (ClickRects.Window(h) is not { } r) return null;
        var parent = ClickRects.ParentOf(h);
        if (parent == IntPtr.Zero || ClickRects.Window(parent) is not { } pr) return r;
        var o = Core.MarkPlacement.FieldOuter(new Core.PxRect(r.Left, r.Top, r.Right, r.Bottom), new Core.PxRect(pr.Left, pr.Top, pr.Right, pr.Bottom));
        return new ScreenRect(o.Left, o.Top, o.Right, o.Bottom);
    }

    /// <summary>A Win32 (or WinForms) read: the controls of each changed field (a radio group has one per button) are looked up by the field's key.</summary>
    public static List<(string Key, ScreenRect Rect)> Win32(DialogReader.Win32Scan scan, IEnumerable<FieldChange> changes)
    {
        var res = new List<(string, ScreenRect)>();
        try
        {
            foreach (var c in changes)
            {
                int at = scan.Fields.FindIndex(f => f.Key == c.Key && f.Tab == c.Tab);
                if (at < 0) at = scan.Fields.FindIndex(f => f.Key == c.Key);
                var rects = at >= 0 && at < scan.Handles.Count
                    ? scan.Handles[at].Where(h => Native.Exists(h) && Native.IsVisible(h)).Select(OuterField).Where(x => x != null).Select(x => x!.Value).ToList() : new List<ScreenRect>();
                if (rects.Count > 0) res.Add((c.Key, new ScreenRect(rects.Min(x => x.Left), rects.Min(x => x.Top), rects.Max(x => x.Right), rects.Max(x => x.Bottom))));
                else Log.Info($"no rectangle for the changed field {c.Key} (not visible or not found)");
            }
        }
        catch (Exception ex) { Log.Error("field rectangles", ex); }
        return res;
    }

    /// <summary>A WPF read: the element behind each changed field.</summary>
    public static List<(string Key, ScreenRect Rect)> Wpf(WpfPalette.Scan scan, IEnumerable<FieldChange> changes)
    {
        var res = new List<(string, ScreenRect)>();
        try
        {
            foreach (var c in changes)
            {
                int at = scan.Fields.FindIndex(f => f.Key == c.Key && f.Tab == c.Tab);
                if (at < 0) at = scan.Fields.FindIndex(f => f.Key == c.Key);
                if (at >= 0 && at < scan.Elements.Count && WpfDialogs.RectOf(scan.Elements[at]) is { } r) res.Add((c.Key, r));
                else Log.Info($"no rectangle for the changed field {c.Key} (not visible or not found)");
            }
        }
        catch (Exception ex) { Log.Error("field rectangles (wpf)", ex); }
        return res;
    }
}
