using System.Text.Json;

namespace Retrace.Core;

// NO Win32 and NO AutoCAD references in this file (linked into the engine test project).
// Where a dialog field sits on its page. A field with no label of its own and no control id of its own (a label painted by the dialog, one id for many boxes, check
// boxes with id 0) is keyed by its position in the enumeration (`label:#203#3`), which moves when the page destroys and creates boxes. Its place does not: the left and
// top of the box in the units the dialog was laid out in, so that another display scale or font scale does not change it.

/// <summary>The place of a field on its page: <c>X</c>, <c>Y</c>, <c>W</c>, <c>H</c> of the box relative to the client area of the page that holds it. <c>Px</c> false: dialog units of that page
/// (<c>MapDialogRect</c>; the page is a real dialog, <c>#32770</c>). <c>Px</c> true: the documented fallback when no ancestor of the control is a dialog: pixels at 96 dpi (the window's dpi taken out),
/// relative to the client area of the window that is read. <c>PW</c> / <c>PH</c>: the size of the page's client area in the same units (0 = not known): a program that places its boxes in scaled pixels shows another
/// place in dialog units at another scale, and the page's size changes the same way, so the replay scales the recorded places by live page size / recorded page size. <c>HasAt</c>: the page's own place
/// (<c>AX</c>, <c>AY</c>: its left and top in the units of the top window) is part of the identity: written only when two pages of one tab path hold boxes (two child dialogs made from one template).</summary>
public readonly record struct FieldPlace(int X, int Y, int W, int H, bool Px = false, int PW = 0, int PH = 0, bool HasAt = false, int AX = 0, int AY = 0)
{
    /// <summary>How far apart two places may be (each axis) and still be one box: 2 dialog units. A template puts boxes on whole units, and turning pixels back into units rounds by one at most; two boxes of
    /// a page are at least a row of 10+ units or a column of 20+ units apart, so 2 never takes one for its neighbour. The pixel fallback allows 3 (one pixel of rounding at each end of a scale, one more for borders).
    /// When the recorded places are scaled (the page's size differs) one more unit is allowed for the rounding of the scale.</summary>
    public int Tolerance => Px ? 3 : 2;

    /// <summary>The identity of a place inside a key of the tracker: <c>x,y</c> (and <c>px</c>, and the page's own place when it is part of it).</summary>
    public string Text => (Px ? $"{X},{Y}px" : $"{X},{Y}") + (HasAt ? $"@{AX},{AY}" : "");

    /// <summary>How well the live place <paramref name="live"/> is this recorded place: null when it is not (another unit, further than the tolerance on either axis, a width or height that differs by more than one unit more than the tolerance,
    /// another page of the same tab path), else the distance (smaller is nearer). <paramref name="sx"/> / <paramref name="sy"/>: the scale the recorded place is taken at (1 unless <see cref="PlaceScale"/> found a uniform small drift
    /// of boxes a program places in scaled pixels).</summary>
    public int? Fit(FieldPlace live, double sx = 1.0, double sy = 1.0)
    {
        if (Px != live.Px) return null;
        bool scaled = sx != 1.0 || sy != 1.0;
        int tol = Tolerance + (scaled ? 1 : 0);
        double dx = Math.Abs(live.X - X * sx), dy = Math.Abs(live.Y - Y * sy);
        if (dx > tol || dy > tol) return null;
        if (Math.Abs(live.W - W * sx) > tol + 1 || Math.Abs(live.H - H * sy) > tol + 1) return null;
        if (HasAt && live.HasAt && (Math.Abs(live.AX - AX * sx) > tol || Math.Abs(live.AY - AY * sy) > tol)) return null;
        return (int)Math.Round(dx + dy);
    }

    /// <summary>The same box? (<see cref="Fit"/> says so, unscaled.)</summary>
    public bool Near(FieldPlace other) => Fit(other) != null;

    /// <summary>From the control's left, top, width and height in pixels, relative to the page's client area, and the pixels of 4 horizontal and 8 vertical dialog units of that page (what <c>MapDialogRect</c> gives for a 4 x 8 rectangle).</summary>
    public static FieldPlace FromPixels(int left, int top, int width, int height, int unitX, int unitY)
    {
        if (unitX <= 0 || unitY <= 0) return new FieldPlace(left, top, width, height, true);
        return new FieldPlace(Units(left, unitX, 4), Units(top, unitY, 8), Units(width, unitX, 4), Units(height, unitY, 8));
    }

    /// <summary>Pixels to dialog units (rounded).</summary>
    public static int Units(int px, int unit, int per) => (int)Math.Round(px * (double)per / unit, MidpointRounding.AwayFromZero);

    /// <summary>The fallback: pixels relative to the client area, with the window's dpi taken out (96 dpi pixels).</summary>
    public static FieldPlace FromPixels96(int left, int top, int width, int height, int dpi) =>
        new(P96(left, dpi), P96(top, dpi), P96(width, dpi), P96(height, dpi), true);

    /// <summary>Pixels at <paramref name="dpi"/> to pixels at 96 dpi (rounded).</summary>
    public static int P96(int px, int dpi) => (int)Math.Round(px * 96.0 / (dpi <= 0 ? 96 : dpi), MidpointRounding.AwayFromZero);

    // ---- the recording: "place": [x, y, w, h], "placeUnit": "px" (fallback), "page": [w, h] (the page's size), "pageAt": [x, y] (only when two pages of one tab path hold boxes) ----

    /// <summary>Adds the place to a field's JSON object (nothing when there is none).</summary>
    public static void Write(Dictionary<string, object?> d, FieldPlace? place)
    {
        if (place is not { } p) return;
        d["place"] = new[] { p.X, p.Y, p.W, p.H };
        if (p.Px) d["placeUnit"] = "px";
        if (p.PW > 0 && p.PH > 0) d["page"] = new[] { p.PW, p.PH };
        if (p.HasAt) d["pageAt"] = new[] { p.AX, p.AY };
    }

    static int[]? Ints(JsonElement field, string name, int count)
    {
        if (!field.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array) return null;
        var n = new List<int>();
        foreach (var v in a.EnumerateArray())
        {
            if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt32(out var i)) return null;
            n.Add(i);
        }
        return n.Count == count ? n.ToArray() : null;
    }

    /// <summary>The place of a field's JSON object, or null (an older recording, a malformed value).</summary>
    public static FieldPlace? FromJson(JsonElement field)
    {
        if (field.ValueKind != JsonValueKind.Object || Ints(field, "place", 4) is not { } n) return null;
        bool px = field.TryGetProperty("placeUnit", out var u) && u.ValueKind == JsonValueKind.String && u.GetString() == "px";
        var page = Ints(field, "page", 2);
        var at = Ints(field, "pageAt", 2);
        return new FieldPlace(n[0], n[1], n[2], n[3], px, page?[0] ?? 0, page?[1] ?? 0, at != null, at?[0] ?? 0, at?[1] ?? 0);
    }

    /// <summary>The <c>order</c> of a field's JSON object (the change counter, see <see cref="FieldTracker"/>), 0 when it has none.</summary>
    public static int OrderFromJson(JsonElement field) =>
        field.ValueKind == JsonValueKind.Object && field.TryGetProperty("order", out var o) && o.ValueKind == JsonValueKind.Number && o.TryGetInt32(out var n) && n > 0 ? n : 0;
}

/// <summary>Whether recorded places are taken at a scale. Dialog units already take out the display scale and the font, so what is left is the rounding drift of boxes a program places in pixels it scaled itself: a small, uniform
/// factor (the same on both axes, within <see cref="MinFactor"/> .. <see cref="MaxFactor"/>, beyond which it is a resize, not a drift) that is read from the pages' sizes and that most of the recorded places of the page confirm.
/// A resized dialog or palette (one axis, or a large factor, or boxes that did not move) is never scaled: its places are tried as recorded, then the count rule decides.</summary>
public static class PlaceScale
{
    public const double MinFactor = 0.8, MaxFactor = 1.25, AxisAgree = 0.10, Confirmed = 0.6, Gain = 0.3, AlreadyFit = 0.8;

    static bool Counted(FieldChange r) => r.Place != null && FillMatcher.OccurrenceOf(TabPath.Unqualified(r.Key)) != null && FieldWords.IsFallbackLabel(r.Label);

    static double Share(IReadOnlyList<FieldChange> rec, IReadOnlyList<LiveField> live, double sx, double sy)
    {
        int ok = 0;
        foreach (var r in rec)
            if (live.Any(l => l.Place is { } lp && FillMatcher.KindsMatch(r.Kind, l.Kind) && r.Place!.Value.Fit(lp, sx, sy) != null)) ok++;
        return rec.Count == 0 ? 0 : ok / (double)rec.Count;
    }

    /// <summary>The fewest recorded places a page needs before a scale may be believed: with one or two the shares are 0 or 1 and a coincidence confirms anything.</summary>
    public const int MinPlaces = 3;

    static bool SamePage(FieldPlace a, FieldPlace b, double slack) =>
        a.HasAt == b.HasAt && (!a.HasAt || (Math.Abs(a.AX - b.AX) <= 3 + slack * Math.Max(a.AX, b.AX) && Math.Abs(a.AY - b.AY) <= 3 + slack * Math.Max(a.AY, b.AY)));

    /// <summary>The factors (horizontal, vertical) to take the recorded places of the page of <paramref name="want"/> (its tab, and its own place when it has one) at; (1, 1) when no scale is justified. <paramref name="layout"/> are the
    /// recorded fields of the step (the values and its `state`). The factors and the shares are those of that page alone, from at least <see cref="MinPlaces"/> recorded places. The two factors come from the page's sizes and agree within
    /// <see cref="AxisAgree"/> (the integer base units of a font round the two axes differently, so up to 10 % between them, also in opposite directions, is the drift itself).</summary>
    public static (double Sx, double Sy) Decide(IReadOnlyList<FieldChange> layout, IReadOnlyList<LiveField> live, string tab, FieldPlace want)
    {
        var rec = layout.Where(r => Counted(r) && TabPath.Same(FillMatcher.TabOfChange(r), tab) && SamePage(r.Place!.Value, want, 0)).ToList();
        var lv = live.Where(l => l.Place != null && FieldWords.IsFallbackLabel(l.Label) && (tab.Length == 0 || TabPath.Same(l.Tab, tab)) && SamePage(l.Place!.Value, want, 0.3)).ToList();
        if (rec.Count < MinPlaces || lv.Count == 0) return (1.0, 1.0);
        double without = Share(rec, lv, 1.0, 1.0);
        if (without >= AlreadyFit) return (1.0, 1.0);   // the places as recorded fit: nothing moved by a scale (a resize leaves them)
        var r0 = rec.FirstOrDefault(r => r.Place!.Value.PW > 0 && r.Place!.Value.PH > 0);
        var l0 = lv.FirstOrDefault(l => l.Place!.Value.PW > 0 && l.Place!.Value.PH > 0);
        if (r0 == null || l0 == null) return (1.0, 1.0);
        double fx = l0.Place!.Value.PW / (double)r0.Place!.Value.PW, fy = l0.Place!.Value.PH / (double)r0.Place!.Value.PH;
        if (Math.Abs(fx - fy) > AxisAgree * Math.Max(fx, fy)) return (1.0, 1.0);   // one axis only: a resize
        if (fx < MinFactor || fx > MaxFactor || fy < MinFactor || fy > MaxFactor) return (1.0, 1.0);
        if (Math.Abs(fx - 1) <= 0.01 && Math.Abs(fy - 1) <= 0.01) return (1.0, 1.0);
        double with = Share(rec, lv, fx, fy);
        return with >= Confirmed && with >= without + Gain ? (fx, fy) : (1.0, 1.0);
    }

    /// <summary>How much the size of a page may differ (each axis) and its places still be taken as recorded: three times the place tolerance (6 dialog units, 9 pixels in the fallback). A page measures a few units
    /// more or less although no box moved (a tab header whose height is in pixels at another display scale, a page a program sizes in pixels, a border): stopping there would be a stop for nothing. A box anchored to the
    /// bottom or right edge moves by the difference, so by at most this much: with the place tolerance that is 8 units, less than the 10+ units between two rows (20+ between two columns), so it can never be taken for
    /// its neighbour. It only stops fitting its own place, and the replay stops with the words it has for that.</summary>
    public static int SizeSlack(FieldPlace recorded) => 3 * recorded.Tolerance;

    /// <summary>Is the live page the size of the recorded one (within <see cref="SizeSlack"/>; a size that is not known counts as the same)?</summary>
    public static bool SameSize(FieldPlace recorded, FieldPlace live) =>
        recorded.PW <= 0 || recorded.PH <= 0 || live.PW <= 0 || live.PH <= 0 || (Math.Abs(recorded.PW - live.PW) <= SizeSlack(recorded) && Math.Abs(recorded.PH - live.PH) <= SizeSlack(recorded));
}

/// <summary>A field with no label and no id of its own, named by where it is: "the 2nd drop-down list in row 3". The nouns are the ones the documents use (<see cref="ControlWords"/>: the drop-down list, the field, the check box,
/// the option, the list); the ordinal counts the boxes of that noun in the row, so it is what a person counts. Rows are counted among the fields of the same page (tab) that have a place, in reading order.
/// A person can follow it without knowing a control id; the key keeps the id.</summary>
public static class FieldWords
{
    /// <summary>Boxes whose tops are this far apart or less (dialog units; pixels for the fallback: 1.5 times) are in one row.</summary>
    public const int RowGap = 6;

    /// <summary>Is the label the fallback for a control with no label: <c>#203</c>, <c>#0</c>, <c>#-1</c> (the id in its place), also behind a group box title (<c>Length › #203</c>)? The one rule the reader, the key and the words use.</summary>
    public static bool IsFallbackLabel(string label)
    {
        var at = label.LastIndexOf(" › ", StringComparison.Ordinal);   // a group box title in front of it (DialogFieldsCore.Qualify)
        var leaf = at < 0 ? label : label[(at + 3)..];
        int s = leaf.Length > 1 && leaf[0] == '#' && leaf[1] == '-' ? 2 : 1;
        return leaf.Length > s && leaf[0] == '#' && leaf.Skip(s).All(char.IsDigit);
    }

    public static string Ordinal(int n) => n + (n % 100 is >= 11 and <= 13 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

    /// <summary>The noun of a kind, without "the ": the one <see cref="ControlWords.Generic"/> uses ("drop-down list", "check box", "field").</summary>
    public static string NounOf(string kind) => ControlWords.Generic(kind)[4..];

    /// <summary>Row (1 = top), the place among the boxes of the same noun in that row (1 = left) and how many boxes of that noun the row has, of <paramref name="at"/> (a box of <paramref name="kind"/>) among <paramref name="page"/>
    /// (the kind and place of every field of the page, itself included); null when it is not among them.</summary>
    public static (int Row, int Col, int OfNoun)? Locate(string kind, FieldPlace at, IReadOnlyList<(string Kind, FieldPlace Place)> page)
    {
        var same = page.Where(p => p.Place.Px == at.Px).OrderBy(p => p.Place.Y).ThenBy(p => p.Place.X).ToList();
        int gap = at.Px ? RowGap * 3 / 2 : RowGap;
        var rows = new List<List<(string Kind, FieldPlace Place)>>();
        foreach (var p in same)
        {
            if (rows.Count > 0 && p.Place.Y - rows[^1][0].Place.Y <= gap) rows[^1].Add(p); else rows.Add(new List<(string, FieldPlace)> { p });
        }
        var noun = NounOf(kind);
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r].Where(p => NounOf(p.Kind) == noun).OrderBy(p => p.Place.X).ToList();
            int c = row.FindIndex(p => p.Place == at);
            if (c >= 0) return (r + 1, c + 1, row.Count);
        }
        return null;
    }

    /// <summary>"the 2nd drop-down list in row 3", "the check box in row 5" (the only one of its noun in its row), or null when the place is not on the page.</summary>
    public static string? Name(string kind, FieldPlace at, IReadOnlyList<(string Kind, FieldPlace Place)> page)
    {
        if (Locate(kind, at, page) is not var (row, col, ofNoun)) return null;
        var noun = NounOf(kind);
        return ofNoun == 1 ? $"the {noun} in row {row}" : $"the {Ordinal(col)} {noun} in row {row}";
    }

    /// <summary>The words of a field with only the fallback label whose recording does not tell where it is: the noun alone ("the drop-down list"). No count: the key's n counts all boxes of the dialog, which a person cannot.</summary>
    public static string Generic(string kind) => ControlWords.Generic(kind);

    /// <summary>The sentence for a person when boxes with no label are not found because the dialog has another size than when the test was made: both sizes in dialog units, that these boxes are found by where they are, and what to do.</summary>
    public static string OtherSize(int recordedW, int recordedH, int liveW, int liveH) =>
        $"The dialog is {liveW} x {liveH} units, when the test was made it was {recordedW} x {recordedH}; boxes with no label are found by where they are, so the dialog needs that size (or the test needs to be made again).";

    /// <summary>The note a pause message or a checklist says once when a recording names boxes by the noun alone.</summary>
    public const string NoPlaceNote = "this test does not say where those boxes are; recording it again with this version names them by their place";

    /// <summary>Does the field need the note: only the fallback label, and no place to say more?</summary>
    public static bool NeedsNoPlaceNote(FieldChange c) => c.Words != null && c.Place == null && IsFallbackLabel(c.Label) && c.Kind is not ("tree" or "listview");

    /// <summary>The values of a recorded dialog step as the replay and the words use them: in the order the person changed them for the values that carry that order (<see cref="FieldChange.Order"/>; each such value takes one of the
    /// slots the ordered values had, the others stay where they were recorded, so a value without an order keeps its position among its neighbours), then named (<see cref="Apply"/>).</summary>
    public static List<FieldChange> Prepare(IReadOnlyList<FieldChange> values, IReadOnlyList<FieldChange>? state)
    {
        var list = values.ToList();
        var slots = Enumerable.Range(0, list.Count).Where(i => list[i].Order > 0).ToList();
        if (slots.Count > 1)
        {
            var sorted = slots.Select((s, k) => (v: list[s], k)).OrderBy(x => x.v.Order).ThenBy(x => x.k).Select(x => x.v).ToList();
            for (int k = 0; k < slots.Count; k++) list[slots[k]] = sorted[k];
        }
        return Apply(list, state);
    }

    /// <summary>Gives every change of <paramref name="values"/> that has only the fallback label its <see cref="FieldChange.Words"/>: by place when it has one (counting rows among the fields of its page: the values, the entries of
    /// <paramref name="state"/> and the <paramref name="extra"/> fields), else the noun alone. A change with a proper label is returned as it is.</summary>
    public static List<FieldChange> Apply(IReadOnlyList<FieldChange> values, IReadOnlyList<FieldChange>? state, IEnumerable<FieldChange>? extra = null)
    {
        var all = values.Concat(state ?? Array.Empty<FieldChange>()).Concat(extra ?? Array.Empty<FieldChange>()).Where(c => c.Place != null).ToList();
        return values.Select(c => Named(c, all)).ToList();
    }

    /// <summary>The state entries named the same way as <see cref="Apply"/> names the values (the rows count among values and state together).</summary>
    public static List<FieldChange> ApplyToState(IReadOnlyList<FieldChange> state, IReadOnlyList<FieldChange> values)
    {
        var all = values.Concat(state).Where(c => c.Place != null).ToList();
        return state.Select(c => Named(c, all)).ToList();
    }

    static FieldChange Named(FieldChange c, List<FieldChange> all)
    {
        if (!IsFallbackLabel(c.Label) || c.Words != null) return c;
        if (c.Kind is "treecheck") return c;
        if (c.Place is not { } p) return c with { Words = Generic(c.Kind) };
        var tab = FillMatcher.TabOfChange(c);
        var onTab = all.Where(o => TabPath.Same(FillMatcher.TabOfChange(o), tab)).ToList();
        var page = onTab.Where(o => SamePage(o.Place!.Value, p)).Select(o => (o.Kind, o.Place!.Value)).Distinct().ToList();
        // two panes on one tab (child dialogs made from one template): the pane is named too, counted from the top and then from the left
        var panes = onTab.Where(o => o.Place!.Value.HasAt).Select(o => (o.Place!.Value.AY, o.Place!.Value.AX)).Distinct().OrderBy(x => x.AY).ThenBy(x => x.AX).ToList();
        string pane = p.HasAt && panes.Count > 1 ? $" of the {Ordinal(panes.IndexOf((p.AY, p.AX)) + 1)} pane" : "";
        return Name(c.Kind, p, page) is { } w ? c with { Words = w + pane } : c with { Words = Generic(c.Kind) };
    }

    /// <summary>Do two places belong to one page (no page place on one of them, or the same)? Rows are counted per page.</summary>
    static bool SamePage(FieldPlace a, FieldPlace b) => !(a.HasAt && b.HasAt) || (a.AX == b.AX && a.AY == b.AY);
}
