using System.Globalization;

namespace Retrace.Core;

// NO AutoCAD, WPF or System.Drawing references in this file (linked into the engine test project).
// The pure decisions behind the marks of a `shot` event (docs/guide-spec.md): where a world box lands in a picture, which marks survive, how many objects get a box of their own,
// and how the database events of a step are merged into new / changed / erased.

/// <summary>`view` of a `shot` event: a string that is equal for two pictures that show model space (or the paper space of one layout) at the same place and scale. Only the Model tab in a plan view with a parallel projection, or a layout's paper space, has one.</summary>
public static class ViewKeys
{
    /// <summary>The view as text, from a view read in the WCS (<see cref="ViewSpec"/>): null unless it is the Model tab (<c>Space</c> "model") or a layout's paper space ("paper") looking straight down the Z axis. The numbers are rounded to 7 significant digits, so
    /// two reads of the same view give the same text whatever the floating point noise of the system variables.</summary>
    public static string? Of(ViewSpec? v)
    {
        if (v == null || v.Space is not ("model" or "paper") || v.Direction.Length < 3 || v.Target.Length < 3 || v.Center.Length < 2) return null;
        double len = Math.Sqrt(v.Direction[0] * v.Direction[0] + v.Direction[1] * v.Direction[1] + v.Direction[2] * v.Direction[2]);
        if (!(len > 1e-9) || Math.Abs(v.Direction[0] / len) > 1e-6 || Math.Abs(v.Direction[1] / len) > 1e-6 || v.Direction[2] / len < 0.999999) return null;
        if (!(v.Height > 0) || !double.IsFinite(v.Height) || v.Target.Concat(v.Center).Any(x => !double.IsFinite(x)) || !double.IsFinite(v.Twist)) return null;
        string N(double x) => Sig(x).ToString("R", CultureInfo.InvariantCulture);
        // the paper space of a layout: the layout is part of the text (two layouts are two different places)
        return $"{(v.Space == "paper" ? "paper " + v.Layout.Replace(' ', '_') : "plan")} {N(v.Target[0])},{N(v.Target[1])} {N(v.Center[0])},{N(v.Center[1])} h{N(v.Height)} t{N(v.Twist)}";
    }

    /// <summary>Seven significant digits; -0 is 0.</summary>
    public static double Sig(double x)
    {
        if (x == 0 || !double.IsFinite(x)) return 0;
        double scale = Math.Pow(10, 6 - (int)Math.Floor(Math.Log10(Math.Abs(x))));
        var r = Math.Round(x * scale) / scale;
        return r == 0 ? 0 : r;
    }
}

/// <summary>Placing boxes: world box through a view to the screen, screen rectangle to picture pixels, the least that is worth a frame.</summary>
public static class MarkPlacement
{
    /// <summary>A box smaller than this (px, each side) is made as large around its centre: a point object has no extents, and a frame of 1 px cannot be seen.</summary>
    public const int MinSide = 10;

    /// <summary>How many objects of one kind get a box of their own; more get one box around all of them.</summary>
    public const int BoxesPerKind = 60;

    /// <summary>The screen rectangle (logical pixels, Right and Bottom exclusive) that the box of corners <paramref name="min"/> / <paramref name="max"/> (WCS) covers in the viewport <paramref name="area"/> when it shows
    /// <paramref name="v"/>: the box of its eight corners through the view, rounded outward. Not clipped. Null when the view or the area has no size, or a number is not finite. Same arithmetic as <see cref="DrawingPicks.WorldToScreen"/>.</summary>
    public static PxRect? ScreenBox(ViewSpec v, PxRect area, double[] min, double[] max)
    {
        if (area.Width <= 0 || area.Height <= 0 || min.Length < 3 || max.Length < 3 || !(v.Height > 0) || !(v.Width > 0)) return null;
        var (w, h) = v.Fit((double)area.Width / area.Height);
        var basis = ViewMath.PlaneBasis(v.Direction);
        double c = Math.Cos(v.Twist), s = Math.Sin(v.Twist);
        double lx = double.MaxValue, hx = double.MinValue, ly = double.MaxValue, hy = double.MinValue;
        for (int i = 0; i < 8; i++)
        {
            var p = new[] { (i & 1) == 0 ? min[0] : max[0], (i & 2) == 0 ? min[1] : max[1], (i & 4) == 0 ? min[2] : max[2] };
            var (x, y) = ViewMath.Project(p, v.Target, basis);
            double vx = x * c - y * s, vy = x * s + y * c;
            double sx = area.Left + (0.5 + (vx - v.Center[0]) / w) * area.Width;
            double sy = area.Top + (0.5 - (vy - v.Center[1]) / h) * area.Height;
            if (!double.IsFinite(sx) || !double.IsFinite(sy)) return null;
            lx = Math.Min(lx, sx); hx = Math.Max(hx, sx); ly = Math.Min(ly, sy); hy = Math.Max(hy, sy);
        }
        if (Math.Abs(lx) > 1e7 || Math.Abs(hx) > 1e7 || Math.Abs(ly) > 1e7 || Math.Abs(hy) > 1e7) return null;
        return new PxRect((int)Math.Floor(lx), (int)Math.Floor(ly), (int)Math.Ceiling(hx), (int)Math.Ceiling(hy));
    }

    /// <summary>Every object box is this much larger on each side (px): a frame must not lie on the object's own lines.</summary>
    public const int Pad = 2;

    /// <summary>The rectangle <paramref name="r"/> grown by <paramref name="by"/> px on each side.</summary>
    public static PxRect Grow(PxRect r, int by) => new(r.Left - by, r.Top - by, r.Right + by, r.Bottom + by);

    /// <summary>How far (drawing units) a POINT object's symbol reaches from the point on each side, from PDMODE, PDSIZE and the height of the viewport in drawing units (<paramref name="viewHeight"/>, VIEWSIZE).
    /// PDSIZE above 0 is the size itself, 0 is 5 % of the viewport's height, below 0 that percentage of it (and a quarter more: the arms of the cross reach past it). PDMODE 0 (a dot) and 1 (nothing) with no circle or square add nothing: 0.</summary>
    public static double PointReach(int pdMode, double pdSize, double viewHeight)
    {
        int shape = pdMode & 7; bool ring = (pdMode & (32 | 64)) != 0;
        if (shape <= 1 && !ring) return 0;
        double size = pdSize > 0 ? pdSize : viewHeight * (pdSize == 0 ? 5 : -pdSize) / 100;
        return double.IsFinite(size) && size > 0 ? size * 1.25 : 0;   // the cross arms reach a little past the nominal size
    }

    /// <summary>The control that holds an input box as one field: a NumericUpDown or an editable combo box has the edit as a part of itself, and the field is the whole of it (with its arrows). The parent window is the field when it
    /// surrounds the edit and is hardly taller (<paramref name="slackH"/> px) or wider (<paramref name="slackW"/>) than it; the dialog's own page is not. Else the edit.</summary>
    public static PxRect FieldOuter(PxRect edit, PxRect? parent, int slackW = 60, int slackH = 8)
    {
        if (parent is not { } p || p.Width <= 0 || p.Height <= 0) return edit;
        bool around = p.Left <= edit.Left + 1 && p.Top <= edit.Top + 1 && p.Right >= edit.Right - 1 && p.Bottom >= edit.Bottom - 1;
        return around && p.Width <= edit.Width + slackW && p.Height <= edit.Height + slackH ? p : edit;
    }

    /// <summary>Where a world point is on the screen for a view and the viewport's rectangle (logical pixels, not rounded, not clipped); null when the view or area has no size or the point is not finite.</summary>
    public static (double X, double Y)? ScreenPoint(ViewSpec v, PxRect area, double[] p)
    {
        if (area.Width <= 0 || area.Height <= 0 || p.Length < 3 || !(v.Height > 0) || !(v.Width > 0)) return null;
        var (w, h) = v.Fit((double)area.Width / area.Height);
        var (x, y) = ViewMath.Project(p, v.Target, ViewMath.PlaneBasis(v.Direction));
        double c = Math.Cos(v.Twist), s = Math.Sin(v.Twist);
        double vx = x * c - y * s, vy = x * s + y * c;
        double sx = area.Left + (0.5 + (vx - v.Center[0]) / w) * area.Width, sy = area.Top + (0.5 - (vy - v.Center[1]) / h) * area.Height;
        return double.IsFinite(sx) && double.IsFinite(sy) && Math.Abs(sx) < 1e9 && Math.Abs(sy) < 1e9 ? (sx, sy) : null;
    }

    /// <summary>The rectangle at least <paramref name="min"/> px on each side, grown around its centre.</summary>
    public static PxRect AtLeast(PxRect r, int min = MinSide)
    {
        int l = r.Left, t = r.Top, rr = r.Right, b = r.Bottom;
        if (rr - l < min) { int cx = (l + rr) / 2; l = cx - min / 2; rr = l + min; }
        if (b - t < min) { int cy = (t + b) / 2; t = cy - min / 2; b = t + min; }
        return new PxRect(l, t, rr, b);
    }

    /// <summary>A screen rectangle (logical pixels) in the picture that shows the screen rectangle <paramref name="src"/> at <paramref name="w"/> x <paramref name="h"/> pixels. Only the part inside <paramref name="src"/>; null when nothing is.</summary>
    public static PxRect? ToPicture(PxRect src, int w, int h, PxRect r)
    {
        if (src.Width <= 0 || src.Height <= 0 || w <= 0 || h <= 0 || r.Width <= 0 || r.Height <= 0) return null;
        long l = Math.Max(r.Left, src.Left), t = Math.Max(r.Top, src.Top), rr = Math.Min(r.Right, src.Right), b = Math.Min(r.Bottom, src.Bottom);
        if (rr <= l || b <= t) return null;
        double kx = (double)w / src.Width, ky = (double)h / src.Height;
        int pl = (int)Math.Round((l - src.Left) * kx), pt = (int)Math.Round((t - src.Top) * ky);
        int pr = (int)Math.Round((rr - src.Left) * kx), pb = (int)Math.Round((b - src.Top) * ky);
        return new PxRect(pl, pt, Math.Max(pl + 1, pr), Math.Max(pt + 1, pb));
    }

    /// <summary>A screen point in the picture; null when it is outside <paramref name="src"/>.</summary>
    public static (int X, int Y)? PointToPicture(PxRect src, int w, int h, int x, int y)
    {
        if (src.Width <= 0 || src.Height <= 0 || w <= 0 || h <= 0 || !src.Contains(x, y)) return null;
        int px = (int)Math.Round((x - src.Left) * (double)w / src.Width), py = (int)Math.Round((y - src.Top) * (double)h / src.Height);
        return (Math.Min(px, w - 1), Math.Min(py, h - 1));
    }

    /// <summary>The click mark of a picture: the rectangle that was clicked (the part of it in the picture), else the point. The rule of <see cref="MarkGuard"/> decides (a rectangle or point that is not provably in the picture and
    /// on the click leaves the whole mark out; <paramref name="why"/> then says so for the log). <paramref name="src"/> is the screen rectangle the picture shows, logical pixels.</summary>
    public static ShotMark? ClickMark(PxRect src, int w, int h, PxRect? rect, (int X, int Y)? click, out string? why, long? forN = null)
    {
        why = null;
        if (rect == null && click == null) return null;
        if (!MarkGuard.Accept(src, rect, click, reach: MarkGuard.RowReach))
        {
            why = rect != null ? $"the clicked rectangle {rect} is not inside the picture {src} (or not on the click point)" : $"the click point {click} is outside the picture {src}";
            return null;
        }
        if (rect is { } r)
        {
            if (ToPicture(src, w, h, r) is not { } box) { why = $"the rectangle {r} does not map into the picture {src}"; return null; }
            return new ShotMark(Markers.Click, Box: box, For: forN);
        }
        if (PointToPicture(src, w, h, click!.Value.X, click.Value.Y) is not { } at) { why = $"the click point {click} is outside the picture {src}"; return null; }
        return new ShotMark(Markers.Click, At: at, For: forN);
    }

    /// <summary>The `r` mark "opened": a palette that opened during the step, boxed on the picture ("look here", not a change of the drawing). Rule of <see cref="MarkGuard"/> (the visible part of the rectangle).
    /// <paramref name="src"/> is the screen rectangle the picture shows. Null when the palette is not in the picture.</summary>
    public static ShotMark? OpenedMark(PxRect src, int w, int h, PxRect palette)
    {
        if (MarkGuard.Visible(src, palette) is not { } vis || ToPicture(src, w, h, vis) is not { } box) return null;
        return new ShotMark(Markers.Result, Box: box, What: "opened");
    }

    /// <summary>A palette's box on the picture of a click that is not the end picture (the late palette): only when the palette lies inside the picture and is not (about) the whole of it: a close-up of the palette would be boxed whole.</summary>
    public static bool ExtraBoxFits(PxRect src, PxRect palette) =>
        MarkGuard.RectInside(src, palette) && (long)palette.Width * palette.Height * 10 < (long)src.Width * src.Height * 6;

    /// <summary>One object of an `e` or `r` mark as the picture shows it: its box in picture pixels (already clipped to the drawing area) and its handle.</summary>
    public sealed record Boxed(PxRect Box, string Handle, string? What = null, IReadOnlyList<(int X, int Y)>? Path = null, bool Ink = false);

    /// <summary>The marks of one kind for the objects in <paramref name="items"/>: each its own box up to <paramref name="cap"/> objects (<paramref name="total"/>, the number of objects the step has, which may be more than the ones that
    /// show in this picture), above that one box around all of them with no handle. <paramref name="forN"/> is the event the mark belongs to (`for`).</summary>
    public static List<ShotMark> Boxes(char kind, IReadOnlyList<Boxed> items, int total, long? forN, int cap = BoxesPerKind)
    {
        var res = new List<ShotMark>();
        if (items.Count == 0) return res;
        if (total > cap)
        {
            var u = Union(items.Select(i => i.Box));
            var what = kind == Markers.Result ? (items.All(i => i.What == "changed") ? "changed" : "new") : null;
            res.Add(new ShotMark(kind, Box: u, For: forN, What: what));
            return res;
        }
        foreach (var i in items) res.Add(new ShotMark(kind, Box: i.Box, For: forN, What: kind == Markers.Result ? i.What ?? "new" : kind == Markers.Entity && i.What == "erased" ? "erased" : null, Handle: i.Handle, Path: kind == Markers.Result ? i.Path : null, Ink: kind == Markers.Result && i.Ink));
        return res;
    }

    /// <summary>The smallest rectangle that holds all of them.</summary>
    public static PxRect Union(IEnumerable<PxRect> rects)
    {
        int l = int.MaxValue, t = int.MaxValue, r = int.MinValue, b = int.MinValue;
        foreach (var x in rects) { l = Math.Min(l, x.Left); t = Math.Min(t, x.Top); r = Math.Max(r, x.Right); b = Math.Max(b, x.Bottom); }
        return r <= l || b <= t ? new PxRect(0, 0, 0, 0) : new PxRect(l, t, r, b);
    }

    /// <summary>A world box through the view into the picture: the box of the object, kept to the part inside the drawing area (<see cref="MarkGuard.Visible"/>: an object that sticks out keeps the visible part, one that is almost
    /// entirely outside has none), grown to <see cref="MinSide"/>, in picture pixels. Null with the reason when there is no box.</summary>
    public static PxRect? ObjectBox(ViewSpec v, PxRect area, PxRect src, int w, int h, double[] min, double[] max, out string? why, PxRect? clip = null)
    {
        why = null;
        if (ScreenBox(v, area, min, max) is not { } sb) { why = "its extents cannot be placed in the view"; return null; }
        sb = AtLeast(Grow(sb, Pad));
        if (MarkGuard.Visible(clip ?? area, sb) is not { } vis) { why = "it is outside the drawing area"; return null; }
        if (ToPicture(src, w, h, vis) is not { } pb) { why = "it is outside the picture"; return null; }
        return pb;
    }
}

/// <summary>What the database events of one step add up to. Fed by the handlers of the recorder (a handle each, nothing else); read once, after the step ended.</summary>
public sealed class ChangeSet
{
    /// <summary>More distinct objects than this are not followed any more (the step is a bulk edit): <see cref="Overflow"/>.</summary>
    public const int MaxTracked = 50000;
    /// <summary>More result objects than this get a count only: no boxes (the cost of reading their extents).</summary>
    public const int MaxBoxed = 5000;

    sealed class State { public bool Appended, Modified, Erased, ErasedEver; }
    readonly Dictionary<long, State> _by = new();
    readonly List<long> _order = new();

    /// <summary>The step touched more objects than <see cref="MaxTracked"/>: the result is not complete and is not written.</summary>
    public bool Overflow { get; private set; }
    public int Tracked => _order.Count;
    public void Clear() { _by.Clear(); _order.Clear(); Overflow = false; }

    /// <summary>Was the object changed, erased or brought back since the step began (so extents read before are not the picture's)?</summary>
    public bool Touched(long handle) => _by.TryGetValue(handle, out var s) && (s.Modified || s.Erased || s.ErasedEver);

    /// <summary><see cref="StateOf"/> of every object the step touched, kept after the set is cleared (pictures of the step are taken after it ended).</summary>
    public Dictionary<long, int> States() => _order.ToDictionary(h => h, h => StateOf(h));

    /// <summary>0 = not touched since the step began, 1 = changed (modified, or erased and brought back), 2 = erased and not modified before. A changed object's extents read at the answer may not be where it is now; an erased one is where it was.</summary>
    public int StateOf(long handle) => !_by.TryGetValue(handle, out var s) ? 0 : s.Modified || (s.ErasedEver && !s.Erased) ? 1 : s.Erased ? 2 : 0;

    State? Of(long handle)
    {
        if (_by.TryGetValue(handle, out var s)) return s;
        if (_order.Count >= MaxTracked) { Overflow = true; return null; }
        _by[handle] = s = new State(); _order.Add(handle);
        return s;
    }

    public void Appended(long handle) { if (Of(handle) is { } s) s.Appended = true; }
    public void Modified(long handle) { if (Of(handle) is { } s) s.Modified = true; }
    /// <summary>An erase (<paramref name="erased"/>) or an unerase (undo, OOPS).</summary>
    public void Erased(long handle, bool erased) { if (Of(handle) is { } s) { s.Erased = erased; if (erased) s.ErasedEver = true; } }

    /// <summary>The objects the step made, changed or erased, in the order they were first seen. Made and erased within the step: not listed. Made and then changed: new. Erased and brought back unchanged: not listed.</summary>
    public List<(long Handle, string What)> Resolve()
    {
        var res = new List<(long, string)>();
        foreach (var h in _order)
        {
            var s = _by[h];
            if (s.Appended) { if (!s.Erased) res.Add((h, "new")); }
            else if (s.Erased) res.Add((h, "erased"));
            else if (s.Modified) res.Add((h, "changed"));
        }
        return res;
    }

    /// <summary>Counts by what, type and layer; new first, then changed, then erased; the larger count first.</summary>
    public static List<ObjectChange> Summarize(IEnumerable<(string What, string Type, string Layer)> objects)
    {
        static int Rank(string w) => w == "new" ? 0 : w == "changed" ? 1 : 2;
        return objects.GroupBy(o => (o.What, o.Type, o.Layer)).Select(g => new ObjectChange(g.Key.What, g.Key.Type, g.Key.Layer, g.Count()))
            .OrderBy(c => Rank(c.What)).ThenByDescending(c => c.Count).ThenBy(c => c.Type, StringComparer.Ordinal).ThenBy(c => c.Layer, StringComparer.Ordinal).ToList();
    }
}


/// <summary>The shape of a curve as a chain of picture pixels (`path` of an `r` mark): a world chain sampled when the step ended is projected through the view of the picture, clamped, thinned and counted against the limits.
/// Pure arithmetic; the AutoCAD side only samples.</summary>
public static class CurvePath
{
    /// <summary>At most this many points per object and per picture; beyond the picture's budget an object keeps its box only.</summary>
    public const int PerObject = 200, PerPicture = 4000;

    /// <summary>How far outside the picture a point may lie, in picture widths.</summary>
    public const int Reach = 10;

    /// <summary>The tolerance (px) of the thinning: the chain stays within this distance of the full sample.</summary>
    public const double Tolerance = 0.3;

    /// <summary>The chain as picture pixels, or null when it is no path (fewer than two different points, all of it far outside, or <paramref name="budget"/> is used up: it goes down by the points used).
    /// <paramref name="points"/> are in picture pixels (not rounded); <paramref name="width"/> x <paramref name="height"/> the picture.</summary>
    public static List<(int X, int Y)>? ToPath(IReadOnlyList<(double X, double Y)> points, int width, int height, ref int budget)
    {
        if (points.Count < 2 || width <= 0 || height <= 0) return null;
        var chain = Clamp(points.Where(p => double.IsFinite(p.X) && double.IsFinite(p.Y)).ToList(), width, height);
        if (chain == null || chain.Count < 2) return null;
        double tol = Tolerance;
        var thin = Simplify(chain, tol);
        while (thin.Count > PerObject && tol < 1e6) { tol *= 1.6; thin = Simplify(chain, tol); }
        var res = new List<(int, int)>();
        foreach (var p in thin)
        {
            var q = ((int)Math.Round(p.X), (int)Math.Round(p.Y));
            if (res.Count == 0 || res[^1] != q) res.Add(q);
        }
        if (res.Count < 2 || res.Count > budget) return null;
        budget -= res.Count;
        return res;
    }

    /// <summary>The part of the chain inside the box of <see cref="Reach"/> picture widths around the picture: every segment is cut at the box (its direction stays), the longest piece that hangs together is kept. Null when no segment
    /// touches the box.</summary>
    public static List<(double X, double Y)>? Clamp(IReadOnlyList<(double X, double Y)> pts, int width, int height)
    {
        double l = -Reach * (double)width, r = (Reach + 1) * (double)width, t = -Reach * (double)width, b = height + Reach * (double)width;
        var chains = new List<List<(double X, double Y)>>();
        List<(double X, double Y)>? cur = null;
        for (int i = 0; i + 1 < pts.Count; i++)
        {
            if (!Cut(pts[i], pts[i + 1], l, t, r, b, out var a, out var c)) { cur = null; continue; }
            bool joins = cur != null && cur[^1] == a;
            if (!joins) { cur = new List<(double X, double Y)> { a }; chains.Add(cur); }
            cur!.Add(c);
        }
        return chains.Count == 0 ? null : chains.OrderByDescending(x => x.Count).First();
    }

    /// <summary>Liang-Barsky: the part of the segment inside the box; the new ends lie on the segment.</summary>
    static bool Cut((double X, double Y) p, (double X, double Y) q, double l, double t, double r, double b, out (double X, double Y) a, out (double X, double Y) c)
    {
        a = p; c = q;
        double dx = q.X - p.X, dy = q.Y - p.Y, t0 = 0, t1 = 1;
        bool Edge(double pp, double qq)
        {
            if (pp == 0) return qq >= 0;
            double k = qq / pp;
            if (pp < 0) { if (k > t1) return false; if (k > t0) t0 = k; }
            else { if (k < t0) return false; if (k < t1) t1 = k; }
            return true;
        }
        if (!(Edge(-dx, p.X - l) && Edge(dx, r - p.X) && Edge(-dy, p.Y - t) && Edge(dy, b - p.Y))) return false;
        a = t0 == 0 ? p : (p.X + t0 * dx, p.Y + t0 * dy);
        c = t1 == 1 ? q : (p.X + t1 * dx, p.Y + t1 * dy);
        return true;
    }

    /// <summary>Douglas-Peucker: the fewest points of the chain that keep it within <paramref name="tol"/> of the whole. The ends stay; a closed chain (first = last) keeps its farthest point.</summary>
    public static List<(double X, double Y)> Simplify(IReadOnlyList<(double X, double Y)> pts, double tol)
    {
        int n = pts.Count;
        if (n <= 2) return pts.ToList();
        var keep = new bool[n]; keep[0] = keep[n - 1] = true;
        var stack = new Stack<(int, int)>(); stack.Push((0, n - 1));
        while (stack.Count > 0)
        {
            var (lo, hi) = stack.Pop();
            double best = -1; int at = -1;
            for (int i = lo + 1; i < hi; i++)
            {
                double d = Distance(pts[i], pts[lo], pts[hi]);
                if (d > best) { best = d; at = i; }
            }
            if (at >= 0 && best > tol) { keep[at] = true; stack.Push((lo, at)); stack.Push((at, hi)); }
        }
        return Enumerable.Range(0, n).Where(i => keep[i]).Select(i => pts[i]).ToList();
    }

    static double Distance((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, len2 = dx * dx + dy * dy;
        if (len2 < 1e-12) return Math.Sqrt((p.X - a.X) * (p.X - a.X) + (p.Y - a.Y) * (p.Y - a.Y));
        double u = Math.Max(0, Math.Min(1, ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2));
        double ex = a.X + u * dx - p.X, ey = a.Y + u * dy - p.Y;
        return Math.Sqrt(ex * ex + ey * ey);
    }
}


/// <summary>How many points an arc gets: its share of a full circle's points, from the angle it sweeps (never from the difference of its end angles, which is negative across 0 degrees).</summary>
public static class ArcSamples
{
    /// <summary>Points of a full circle.</summary>
    public const int Full = 256;

    /// <summary>The angle from <paramref name="start"/> counter-clockwise to <paramref name="end"/>, in (0, 2 pi]: an arc from 350 to 10 degrees sweeps 20, one whose ends are equal is a full circle.</summary>
    public static double Sweep(double start, double end)
    {
        double s = (end - start) % (2 * Math.PI);
        if (s <= 1e-12) s += 2 * Math.PI;
        return s;
    }

    /// <summary>The sweep of a polyline segment with this bulge (the tangent of a quarter of the included angle).</summary>
    public static double BulgeSweep(double bulge) => 4 * Math.Atan(Math.Abs(bulge));

    /// <summary>Points for an arc of <paramref name="sweep"/> radians, at least <paramref name="min"/>, at most <see cref="Full"/> + 1.</summary>
    public static int Count(double sweep, int min = 8, int full = Full)
    {
        if (!double.IsFinite(sweep) || sweep <= 0) return Math.Min(min, full);
        return Math.Min(full, Math.Max(min, (int)Math.Ceiling(full * Math.Min(sweep, 2 * Math.PI) / (2 * Math.PI))));
    }
}
