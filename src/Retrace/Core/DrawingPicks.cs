namespace Retrace.Core;

// NO AutoCAD, WPF or System.Drawing references in this file (linked into the engine test project).

/// <summary>A mouse click in the drawing that answered a prompt (a point, a distance or angle given by a click, an object pick, a corner of a window selection), noted by the recorder as plain data.
/// <see cref="ScreenX"/> / <see cref="ScreenY"/> are the logical screen point of the mouse; <see cref="World"/> is the picked point in the WCS when the prompt gives one (a point, a corner, an entity pick), else null;
/// <see cref="ViewKey"/> and <see cref="View"/> are the view the recorder had read when the click came (the key is what <c>ViewControl.ViewKey</c> answers); <see cref="Window"/> is the window that took the click
/// (the drawing view), whose rectangle is read when the picture is made.</summary>
public sealed record DrawingPick(int N, int ScreenX, int ScreenY, double[]? World, string? ViewKey, ViewSpec? View, IntPtr Window);

/// <summary>The outcome for one pick in one picture: the point in screen (logical) coordinates where the arrow ends, or why there is none.</summary>
public sealed record PickVerdict(DrawingPick Pick, int? X, int? Y, string? Why);

/// <summary>Green arrows at the clicks in the drawing (setting <c>drawingClickArrows</c>): which picture shows which pick, and where the arrow ends. A mark that is not provably on the picked spot is left out
/// (the rule of <see cref="MarkGuard"/>): a missing arrow is better than one at a wrong place.</summary>
public static class DrawingPicks
{
    /// <summary>How far (px) the screen point of the click and the same click mapped from its world point through the view of that moment may differ for the mapping to count as proven.</summary>
    public const int Tolerance = 3;

    /// <summary>The picks the picture of event <paramref name="n"/> shows, in the order they were picked (the caller removes the ones it takes). The picture taken for a prompt event shows the picks of that event only (the
    /// two corners of a window, or one click): never a pick of another event, whose text the picture would be read with. The end picture of a command (<c>cmd-end</c>, <c>cmd-cancel</c>, <c>cmd-fail</c>) shows what is left of
    /// its command: the picks noted for events up to <paramref name="n"/> whose own picture was dropped (too soon after the one before), in order.</summary>
    public static List<DrawingPick> Shown(IReadOnlyList<DrawingPick> pending, int n, string kind) =>
        kind == "prompt" ? pending.Where(p => p.N == n).ToList()
        : kind is "cmd-end" or "cmd-cancel" or "cmd-fail" ? pending.Where(p => p.N <= n).OrderBy(p => p.N).ToList()
        : new List<DrawingPick>();

    /// <summary>A command started with event <paramref name="n"/>: the picks noted before it belong to the command before, whose pictures are over. Removed from <paramref name="pending"/>; how many went.</summary>
    public static int DropBefore(List<DrawingPick> pending, int n) => pending.RemoveAll(p => p.N < n);

    /// <summary>The arrows of a picture that is taken again (the end picture of a command, retaken for a palette that opened late): the spots the first picture showed, only while the view is still the one they were placed in
    /// (<paramref name="cachedKey"/> equals <paramref name="nowKey"/>, both known); else none.</summary>
    public static List<T>? RetakeSpots<T>(string? cachedKey, List<T>? cached, string? nowKey) =>
        cached != null && cachedKey != null && cachedKey == nowKey ? cached : null;

    /// <summary>Where a world point is on the screen for a view: the view's own axes (the DCS, turned by the twist, see <see cref="ViewMath.InView"/>) scaled to the screen rectangle that shows it
    /// (<paramref name="area"/>, logical pixels, the whole viewport). Null when the area or the view has no size or the point lies outside the area.</summary>
    public static (int X, int Y)? WorldToScreen(ViewSpec v, double[] world, PxRect area)
    {
        if (area.Width <= 0 || area.Height <= 0 || world.Length < 3 || !(v.Height > 0) || !(v.Width > 0)) return null;
        var (w, h) = v.Fit((double)area.Width / area.Height);
        var (x, y) = ViewMath.Project(world, v.Target, ViewMath.PlaneBasis(v.Direction));
        double c = Math.Cos(v.Twist), s = Math.Sin(v.Twist);
        double vx = x * c - y * s, vy = x * s + y * c;
        double sx = area.Left + (0.5 + (vx - v.Center[0]) / w) * area.Width;
        double sy = area.Top + (0.5 - (vy - v.Center[1]) / h) * area.Height;
        if (!double.IsFinite(sx) || !double.IsFinite(sy)) return null;
        int ix = (int)Math.Round(sx), iy = (int)Math.Round(sy);
        return area.Contains(ix, iy) ? (ix, iy) : null;
    }

    /// <summary>Where the arrow of <paramref name="pick"/> ends in a picture of the screen rectangle <paramref name="picture"/>.
    /// 1. The view is the one the click was made in (<paramref name="nowKey"/> equals the pick's key): the screen point of the mouse.
    /// 2. The view changed since (a zoom, a pan, a regen): only when the pick has a world point, the view of the click, the view now and the window's rectangle, and the mapping is proven on the click itself
    ///    (the world point through the view of the click lands within <see cref="Tolerance"/> px of the mouse): the world point through the view now.
    /// Anything else, or a spot outside the picture: no point and the reason (one line for the log).</summary>
    public static PickVerdict Decide(DrawingPick pick, PxRect picture, string? nowKey, Func<ViewSpec?> nowView, PxRect? area)
    {
        if (picture.Width <= 0 || picture.Height <= 0) return new(pick, null, null, "the picture has no size");
        if (pick.ViewKey != null && nowKey != null && pick.ViewKey == nowKey)
            return picture.Contains(pick.ScreenX, pick.ScreenY)
                ? new(pick, pick.ScreenX, pick.ScreenY, null)
                : new(pick, null, null, $"the click point {pick.ScreenX},{pick.ScreenY} is outside the picture {picture}");
        string changed = pick.ViewKey == null || nowKey == null ? "the view cannot be compared" : "the view changed after the click";
        if (pick.World == null) return new(pick, null, null, changed + " and the click gave no world point");
        if (pick.View == null) return new(pick, null, null, changed + " and the view of the click is not known (a perspective view, or none was read)");
        if (pick.View.Space is not ("model" or "paper")) return new(pick, null, null, changed + " and the click was made in a floating viewport of a layout: the drawing window is not that view's rectangle");
        if (area is not { } a) return new(pick, null, null, changed + " and the drawing window's rectangle is not known");
        if (WorldToScreen(pick.View, pick.World, a) is not { } was)
            return new(pick, null, null, changed + " and the click does not map into the drawing window through the view it was made in");
        if (Math.Abs(was.X - pick.ScreenX) > Tolerance || Math.Abs(was.Y - pick.ScreenY) > Tolerance)
            return new(pick, null, null, $"{changed} and the mapping is not proven (the click at {pick.ScreenX},{pick.ScreenY} maps to {was.X},{was.Y} through the view of that moment)");
        var now = nowView();
        if (now == null) return new(pick, null, null, changed + " and the view now cannot be read");
        if (now.Space is not ("model" or "paper")) return new(pick, null, null, "the view now is in a floating viewport of a layout");
        if (now.Space != pick.View.Space || now.Layout != pick.View.Layout) return new(pick, null, null, "the click was made in another space or layout than the view now");
        if (WorldToScreen(now, pick.World, a) is not { } to) return new(pick, null, null, "the picked spot is outside the drawing window in the view now");
        return picture.Contains(to.X, to.Y) ? new(pick, to.X, to.Y, null) : new(pick, null, null, $"the picked spot {to.X},{to.Y} is outside the picture {picture}");
    }

    /// <summary>The arrows of one picture for the accepted points (screen points of the picked spots, in the order picked): one arrow gets the quiet side of the picture, several are placed so that they keep off each other.
    /// <paramref name="bgra"/> is the picture as saved (<paramref name="imgW"/> x <paramref name="imgH"/>); <paramref name="src"/> the screen rectangle it shows.</summary>
    public static List<ArrowLine> Arrows(IReadOnlyList<(int X, int Y)> screen, PxRect src, int imgW, int imgH, byte[] bgra)
    {
        var res = new List<ArrowLine>();
        screen = screen.Distinct().ToList();   // one arrow per spot: two clicks on the same spot (a corner picked twice) are one
        if (screen.Count == 0) return res;
        if (screen.Count == 1)
        {
            if (ClickArrow.ForImageQuiet(screen[0].X, screen[0].Y, src, imgW, imgH, bgra) is { } one) res.Add(one);
            return res;
        }
        var targets = new List<ClickArrow.ArrowTarget>();
        foreach (var (x, y) in screen)
            if (ClickArrow.ForImage(x, y, src, imgW, imgH) is { } t) targets.Add(new ClickArrow.ArrowTarget(new PxRect(t.TipX, t.TipY, t.TipX + 1, t.TipY + 1)));
        if (targets.Count == 0) return res;
        return ClickArrow.Place(targets, Array.Empty<PxRect>(), imgW, imgH, ClickArrow.ImageLength(src, imgW, imgH));
    }

    /// <summary>Whether the recorder notes a click as a pick: it answered a prompt (<paramref name="claimed"/>) by the mouse, as a left button press in the drawing window that is the newest input
    /// (<paramref name="downIsNewestInput"/>), and the prompt is one a point on the screen answers.</summary>
    public static bool IsPick(string kind, bool claimed, string? by, bool downInDrawing, bool downIsNewestInput) =>
        claimed && by == "mouse" && downInDrawing && downIsNewestInput && kind is "point" or "corner" or "distance" or "angle" or "entity" or "nestedEntity" or "selection";
}
