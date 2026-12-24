namespace Retrace.Core;

/// <summary>The values of <see cref="RetraceSettings.PostTestZoom"/> (setting <c>postTestZoom</c>): what the view of model space does when a replayed test has run its last step.</summary>
public static class PostTestZoomModes
{
    /// <summary>Leave the view as it is (the default).</summary>
    public const string None = "none";
    /// <summary>Zoom the model-space viewport to the drawing extents.</summary>
    public const string Extents = "extents";
    /// <summary>Zoom to the most recently created model-space object (the newest handle created during the test).</summary>
    public const string LastEntity = "lastEntity";

    public static readonly string[] All = { None, Extents, LastEntity };

    /// <summary>The percentages the form "lastEntity:40" allows.</summary>
    public static readonly int[] AllowedPercents = { 10, 20, 30, 40, 50, 75, 80, 90, 100 };

    /// <summary>Text for a list of the allowed percentages, e.g. "10, 20, 30, 40, 50, 75, 80, 90 or 100".</summary>
    public static string AllowedPercentsText => string.Join(", ", AllowedPercents.Take(AllowedPercents.Length - 1)) + " or " + AllowedPercents[^1];

    /// <summary>The prefix of the canonical form with a percentage.</summary>
    public const string LastEntityPrefix = LastEntity + ":";

    /// <summary>The canonical value "lastEntity:40" for an allowed percentage (any other number goes to the nearest allowed one, see <see cref="NearestPercent"/>).</summary>
    public static string LastEntityInContext(double percent) => LastEntityPrefix + NearestPercent(percent).ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The allowed percentage nearest to <paramref name="percent"/>; halfway between two goes to the larger (more of the drawing around the object). Never none: 0 gives 10, 500 gives 100.</summary>
    public static int NearestPercent(double percent)
    {
        if (double.IsNaN(percent)) return AllowedPercents[0];
        var best = AllowedPercents[0];
        foreach (var p in AllowedPercents) if (Math.Abs(p - percent) <= Math.Abs(best - percent)) best = p;
        return best;
    }

    /// <summary>The percentage of a canonical value ("lastEntity:40" gives 40); null for every other value, plain "lastEntity" included.</summary>
    public static int? PercentOf(string? canonical)
    {
        if (canonical == null || !canonical.StartsWith(LastEntityPrefix, StringComparison.Ordinal)) return null;
        return int.TryParse(canonical.AsSpan(LastEntityPrefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var p) && Array.IndexOf(AllowedPercents, p) >= 0 ? p : null;
    }

    /// <summary>True for plain "lastEntity" and for "lastEntity:NN".</summary>
    public static bool IsLastEntity(string? canonical) => canonical == LastEntity || PercentOf(canonical) != null;

    /// <summary>The canonical value of a text from a settings file or the command line: matched without case, around spaces and quotes; "1" / "2" and a few spellings
    /// ("last", "lastobject", "zoomextents") also work. "lastEntity:40" is the form with a percentage of the drawing extents; "last 40", "lastEntity 40%" and "lastentity:40" read the same.
    /// Any other text, or null, is <see cref="None"/>; a percentage that is not allowed goes to the nearest allowed one, never to none.</summary>
    public static string Normalize(string? text) => Normalize(text, out _);

    /// <summary>True when the text is one of the spellings (an unlisted percentage is not).</summary>
    public static bool IsKnown(string? text) { Normalize(text, out var k); return k; }

    static readonly string[] LastNames = { "lastentity", "lastobject", "lastcreated", "last" };   // longest first

    /// <summary>As <see cref="Normalize(string?)"/>; <paramref name="known"/> is false when the text is none of the spellings (it then reads as none), or a percentage that is not allowed (it then reads as the nearest allowed one).</summary>
    public static string Normalize(string? text, out bool known)
    {
        var t = (text ?? "").Trim().Trim('"').Trim().Replace("-", "").Replace("_", "").Replace(" ", "").ToLowerInvariant();
        known = true;
        switch (t)
        {
            case "extents": case "extent": case "zoomextents": case "e": case "1": return Extents;
            case "lastentity": case "last": case "lastobject": case "lastcreated": case "l": case "2": return LastEntity;
            case "": case "none": case "n": case "no": case "off": case "0": return None;
        }
        foreach (var name in LastNames)
        {
            if (!t.StartsWith(name, StringComparison.Ordinal)) continue;
            var rest = t.Substring(name.Length).TrimStart(':').TrimEnd('%');
            if (rest.Length > 0 && rest.All(c => (c >= '0' && c <= '9') || c == '.')
                && double.TryParse(rest, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var pct) && !double.IsInfinity(pct))
            {
                var p = NearestPercent(pct);
                known = Math.Abs(pct - p) < 1e-9;
                return LastEntityPrefix + p.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        known = false;
        return None;
    }
}

/// <summary>The view window for the post-test zoom, in the view's own (DCS) coordinates.</summary>
public readonly record struct ZoomWindow(double CenterX, double CenterY, double Width, double Height)
{
    /// <summary>The window that shows the box (<paramref name="minX"/>..<paramref name="maxY"/>, in view coordinates) with <paramref name="margin"/> (a fraction of the box's
    /// larger side, added on every side) around it, at least <paramref name="minSize"/> wide and high, and with the viewport's shape (<paramref name="aspect"/> = width / height).
    /// Null when the box is not usable: a coordinate that is not a finite number, a reversed box (the extents of an empty drawing), or a non-positive aspect.</summary>
    public static ZoomWindow? Fit(double minX, double minY, double maxX, double maxY, double aspect, double margin, double minSize)
    {
        if (!Ok(minX) || !Ok(minY) || !Ok(maxX) || !Ok(maxY) || !Ok(aspect) || !(aspect > 0)) return null;
        if (maxX < minX || maxY < minY) return null;
        if (!Ok(margin) || margin < 0) margin = 0;
        if (!Ok(minSize) || minSize <= 0) minSize = 1e-6;
        double w = maxX - minX, h = maxY - minY;
        var pad = Math.Max(w, h) * margin;
        w += 2 * pad; h += 2 * pad;
        if (w < minSize) w = minSize;
        if (h < minSize) h = minSize;
        // the viewport's shape: grow the short side so the whole box stays visible
        if (w / h < aspect) w = h * aspect; else h = w / aspect;
        return new ZoomWindow((minX + maxX) / 2, (minY + maxY) / 2, w, h);
    }

    /// <summary>The smallest side of the extents (both in view coordinates) that makes "in context" usable: a drawing whose extents are one point (or a flat line the size of a point) says nothing about context.</summary>
    public const double MinContextSide = 1e-6;

    /// <summary>The window for "the object in context" (<c>lastEntity:NN</c>): centred on the middle of the object's box, <paramref name="percent"/> of the width and of the height of the extents box
    /// (all boxes in view coordinates, DCS), then grown to the viewport's shape (<paramref name="aspect"/> = width / height; the short side grows, nothing is cut). When the object with its
    /// <paramref name="margin"/> (as <see cref="Fit"/> adds it) does not fit in that window, the window grows (keeping the shape and the centre) until it does, so the object is always whole.
    /// 100 % is a window as large as the extents. The result depends only on the three boxes, the percentage and the shape, so zooming again gives the same window.
    /// Null when the object's box or the extents are not usable (not finite, reversed, extents of no size in both directions, a bad aspect, a percentage that is not positive): the caller then uses
    /// the plain zoom to the object.</summary>
    public static ZoomWindow? InContext(double ox0, double oy0, double ox1, double oy1, double ex0, double ey0, double ex1, double ey1, double percent, double aspect, double margin)
    {
        if (!Ok(ex0) || !Ok(ey0) || !Ok(ex1) || !Ok(ey1) || !Ok(percent) || !(percent > 0) || !Ok(aspect) || !(aspect > 0)) return null;
        if (ex1 < ex0 || ey1 < ey0) return null;
        double ew = ex1 - ex0, eh = ey1 - ey0;
        if (ew < MinContextSide && eh < MinContextSide) return null;
        if (Fit(ox0, oy0, ox1, oy1, aspect, margin, MinContextSide) is not { } own) return null;   // also checks the object's box
        double w = ew * percent / 100, h = eh * percent / 100;
        if (w / Math.Max(h, double.Epsilon) < aspect) w = h * aspect; else h = w / aspect;   // the viewport's shape: the short side grows
        if (h <= 0 || !Ok(w) || !Ok(h)) return null;
        if (own.Width > w) { w = own.Width; h = own.Height; }   // the object does not fit: the smallest window that shows it (same shape, so one side tells)
        return new ZoomWindow(own.CenterX, own.CenterY, w, h);
    }

    static bool Ok(double d) => !double.IsNaN(d) && !double.IsInfinity(d) && Math.Abs(d) < 1e99;

    /// <summary>Like <see cref="Fit"/> for the zoom to an object, with a minimum size that does not make the view shrink on every zoom to the same point-like object. The minimum is
    /// <paramref name="pointFraction"/> of the current view's height (the ordinary rule), except when <paramref name="memory"/> says the current view is the one the rule made last (same height) and the
    /// target is effectively a point at that scale: the same box as the remembered one (the same object zoomed again), or one whose larger side plus padding is at most 1 % of the remembered minimum.
    /// Then the remembered minimum (not the view height, which differs from it in a view that is not wider than high) is used again, so the window is the same. When the minimum decided the size,
    /// (minimum, resulting height, box) is remembered. <paramref name="log"/> gets a line when the target would have qualified but the view's height is not the remembered one.</summary>
    public static ZoomWindow? FitStable(double minX, double minY, double maxX, double maxY, double curWidth, double curHeight, double margin, double pointFraction, PointZoomMemory memory, Action<string>? log = null)
    {
        if (!Ok(curWidth) || !Ok(curHeight) || !(curWidth > 0) || !(curHeight > 0)) return null;
        var mg = Ok(margin) && margin > 0 ? margin : 0;
        var pad = Math.Max(maxX - minX, maxY - minY) * mg;
        var minSize = curHeight * pointFraction;
        if (memory.Qualifies(minX, minY, maxX, maxY, Math.Max(maxX - minX, maxY - minY) + 2 * pad))
        {
            if (memory.ViewMatches(curHeight)) minSize = memory.Minimum;
            else log?.Invoke($"point zoom memory: view height {curHeight:0.########}, remembered {memory.Height:0.########}: not the remembered view");
        }
        if (Fit(minX, minY, maxX, maxY, curWidth / curHeight, margin, minSize) is not { } w) return null;
        if (maxX - minX + 2 * pad < minSize && maxY - minY + 2 * pad < minSize) memory.Remember(minSize, w.Height, minX, minY, maxX, maxY);   // the minimum size gave the window
        return w;
    }
}

/// <summary>What the minimum-size rule (a point-like target) made last: the minimum that was used, the view height that came out (what tells "this view is the one the rule made"; it differs from the
/// minimum in a view that is not wider than high) and the target's box. See <see cref="ZoomWindow.FitStable"/>. Per process; lost on a restart (then the first zoom is 5 % of the view it finds, once).</summary>
public sealed class PointZoomMemory
{
    double _min, _height, _x0, _y0, _x1, _y1;
    public const double Tolerance = 1e-6;        // relative: the view's height after a round trip through the view table
    public const double SmallFraction = 0.01;    // "a point at that scale": padded larger side at most 1 % of the remembered minimum
    public const double SameBoxFraction = 1e-4;  // the same object: every coordinate within this fraction of the remembered minimum

    public double Minimum => _min;
    public double Height => _height;
    public bool IsSet => _min > 0;

    public bool ViewMatches(double curHeight) => _min > 0 && Math.Abs(curHeight - _height) <= Tolerance * _height;

    bool SameBox(double x0, double y0, double x1, double y1)
    {
        var t = SameBoxFraction * _min;
        return Math.Abs(x0 - _x0) <= t && Math.Abs(y0 - _y0) <= t && Math.Abs(x1 - _x1) <= t && Math.Abs(y1 - _y1) <= t;
    }

    /// <summary>True when something is remembered and the target is the remembered object's box or a point at the remembered minimum's scale.</summary>
    public bool Qualifies(double x0, double y0, double x1, double y1, double paddedLargerSide) =>
        _min > 0 && (SameBox(x0, y0, x1, y1) || paddedLargerSide <= SmallFraction * _min);

    public void Remember(double minimum, double height, double x0, double y0, double x1, double y1) { _min = minimum; _height = height; _x0 = x0; _y0 = y0; _x1 = x1; _y1 = y1; }
    public void Forget() { _min = 0; _height = 0; }
}

/// <summary>Which space a zoom works in, from what the drawing says (pure; AutoCAD supplies the facts).</summary>
public enum ZoomSpace
{
    /// <summary>Model space (TILEMODE 1).</summary>
    Model,
    /// <summary>The paper space of the current layout, no floating viewport active (CVPORT 1). Only for <c>lastEntity:NN</c>.</summary>
    Paper,
    /// <summary>The view is left alone.</summary>
    LeaveAlone,
}

public static class ZoomSpaceRule
{
    /// <summary>The space for a zoom. A layout counts only for the form with a percentage (<paramref name="percentForm"/>), and only when paper space itself is active: a floating viewport active
    /// (CVPORT above 1) or a CVPORT that is not a plain number (below 1) leaves the view alone. <paramref name="why"/> is the line for the log when the view is left alone (null otherwise).</summary>
    public static ZoomSpace Decide(bool tileMode, int cvport, bool percentForm, out string? why)
    {
        why = null;
        if (tileMode) return ZoomSpace.Model;
        if (!percentForm) { why = "a layout is current"; return ZoomSpace.LeaveAlone; }
        if (cvport == 1) return ZoomSpace.Paper;
        why = cvport > 1 ? "a floating viewport is active (CVPORT " + cvport + "); the paper space view is not changed from inside it" : "CVPORT " + cvport + " is not understood";
        return ZoomSpace.LeaveAlone;
    }

    /// <summary>True when the view read back after SetCurrentView is the one asked for (centre and size within <paramref name="relTol"/> of the window's larger side).</summary>
    public static bool ViewAgrees(ZoomWindow asked, double cx, double cy, double w, double h, double relTol = 1e-6)
    {
        var t = relTol * Math.Max(asked.Width, asked.Height);
        return Math.Abs(cx - asked.CenterX) <= t && Math.Abs(cy - asked.CenterY) <= t && Math.Abs(w - asked.Width) <= t && Math.Abs(h - asked.Height) <= t;
    }
}
