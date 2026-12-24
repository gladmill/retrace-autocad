using System.Globalization;
using System.Text.Json;

namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project).

/// <summary>What a selection of the recording was: how many objects, and their kinds (null = the recording kept only part of them).</summary>
public sealed record SelectionFacts(int Count, IReadOnlyList<string>? Types)
{
    public static SelectionFacts? Of(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty("count", out var c) || c.ValueKind != JsonValueKind.Number || !c.TryGetInt32(out var n)) return null;
        var types = value.TryGetProperty("dxf", out var d) && d.ValueKind == JsonValueKind.Array ? d.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : "?").ToList() : null;
        return new(n, types != null && types.Count == n && !types.Contains("?") ? types : null);
    }

    public bool Same(SelectionFacts other) => Count == other.Count
        && (Types == null || other.Types == null || Types.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).SequenceEqual(other.Types.OrderBy(x => x, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase));

    public string Words()
    {
        var kinds = Types?.GroupBy(t => t, StringComparer.OrdinalIgnoreCase).Select(g => $"{g.Count()} {g.Key}").ToList();
        return kinds is { Count: > 0 } ? string.Join(", ", kinds) : Count == 1 ? "1 object" : $"{Count} objects";
    }
}

/// <summary>How the object selections of one step are replayed in a run that is meant to go by itself. A handle is typed only for an object that is surely the recorded one: it was in the drawing when the test started, or it is the
/// object an earlier step made in its place (<see cref="MadeObjects"/>). Otherwise the clicks of the recording select, in the view they were made in. Never only some of the objects.
/// At a prompt of a LISP routine AutoCAD takes no `(handent ..)`: nothing is selected (checked in AutoCAD 2026: `ssget` returns nil, `entsel` asks again). There the clicks select; without usable clicks the objects are selected before the
/// routine starts and it is answered with `P` (previous).</summary>
public sealed class SelectionPlan
{
    /// <summary>The step's prompts are asked by a LISP routine.</summary>
    public bool Lisp { get; init; }
    /// <summary>The handle in this drawing of the object recorded as (handle, dxf name); null = it is not there, or it cannot be told which one it is.</summary>
    public Func<string, string?, string?> Resolve { get; init; } = (h, _) => h;
    /// <summary>Whether the recorded clicks (points in the current UCS) can have meant these objects (current handles): they are where the clicks are. Null = cannot tell.</summary>
    public Func<IReadOnlyList<string>, IReadOnlyList<double[]>, bool?> Near { get; init; } = (_, _) => null;
    /// <summary>The object was in the drawing when the test started: its handle is its own in every run.</summary>
    public Func<string, bool> FromStart { get; init; } = _ => true;

    /// <summary>What the selections of the step must come to, in order: compared with what AutoCAD reports.</summary>
    public List<SelectionFacts> Expected { get; } = new();
    /// <summary>How each selection is made, one line each: for the step's message and the log.</summary>
    public List<string> Notes { get; } = new();
    /// <summary>Why a selection cannot be made; the step must not run then.</summary>
    public string? Problem { get; private set; }
    /// <summary>The objects to select before the routine starts (current handles); null = none.</summary>
    public List<string>? Previous { get; private set; }

    int _selections; bool _afterDialog;
    public void AfterDialog() => _afterDialog = true;

    /// <summary>A selection that is typed as recorded (a typed window, the clicks of attributes): only what it must come to is noted.</summary>
    public void Expect(JsonElement value) { _selections++; if (SelectionFacts.Of(value) is { } f) Expected.Add(f); }

    public List<string>? Lines(JsonElement v, PickReplay? pick)
    {
        int nth = _selections;
        Expect(v);
        var handles = Strings(v, "handles"); var dxf = Strings(v, "dxf");
        var distinct = new List<(string H, string? D)>();
        for (int i = 0; i < handles.Count; i++) if (!distinct.Any(x => string.Equals(x.H, handles[i], StringComparison.OrdinalIgnoreCase))) distinct.Add((handles[i], i < dxf.Count ? dxf[i] : null));
        var now = distinct.Select(x => x.H.Length > 0 && x.H.All(Uri.IsHexDigit) ? Resolve(x.H, x.D) : null).ToList();
        int missing = now.Count(x => x == null);
        bool all = now.Count > 0 && missing == 0;
        var clicks = SelectionReplay.ClickLines(v);
        var points = Points(clicks);
        bool? near = all && points.Count > 0 ? Near(now!, points) : null;
        var what = SelectionFacts.Of(v)?.Words() ?? $"{handles.Count} objects";

        if (!Lisp)
        {
            // an object that was there from the start, or the one made in its place, is the recorded one wherever it is now; a handle that merely exists must be where the click was
            bool sure = all && (distinct.All(x => FromStart(x.H)) || near != false);
            if (sure || (all && clicks == null)) { Notes.Add($"{what} by handle"); return Handles(now!); }
            if (clicks != null) return Click(v, clicks, pick, missing > 0 ? $"{missing} of {distinct.Count} handles of the test are not in this drawing" : "its handles are other objects here", what);
        }
        else
        {
            if (clicks != null && near != false) return Click(v, clicks, pick, "a LISP prompt takes no handles", what);
            if (all && nth == 0 && !_afterDialog) { Previous = now!; Notes.Add($"{what} as the previous selection (a LISP prompt takes no handles)"); return new List<string> { "_P", "" }; }
            if (clicks != null) return Click(v, clicks, pick, "a LISP prompt takes no handles", what);
        }
        Problem ??= all ? $"{what} cannot be selected: a LISP prompt takes no handles, and the recording has no clicks for it"
            : $"{what} cannot be selected: {missing} of {distinct.Count} are not in this drawing ({string.Join(", ", distinct.Where((_, i) => now[i] == null).Take(5).Select(x => x.H))}), and the recording has no clicks for them";
        return null;
    }

    List<string> Click(JsonElement v, List<string> clicks, PickReplay? pick, string why, string what)
    {
        pick?.ClicksNeedView(v);
        pick?.OtherSelection();
        Notes.Add($"{what} by clicks ({why})");
        // the Enter that ends the selection is recorded with the clicks, or comes as its own answer
        return clicks;
    }

    /// <summary>The LISP form that makes <paramref name="handles"/> the previous selection. Nothing stays highlighted (with PICKADD 2 `SELECT` leaves it so): a routine would take that at once, without asking.</summary>
    public static string PreviousForm(IReadOnlyList<string> handles) =>
        "((lambda (/ s) (setq s (ssadd))\n" + string.Concat(handles.Select(h => $"(ssadd (handent \"{h}\") s)\n")) + "(command \"_.SELECT\" s \"\") (sssetfirst nil nil) (princ)))\n";

    public List<string>? EntityLines(Answer a, JsonElement v, PickReplay? pick)
    {
        var h = Plan.Str(v, "handle"); var dxf = Plan.Str(v, "dxf"); var nested = a.Kind == "nestedEntity";
        var now = h != null ? Resolve(h, dxf) : null;
        var pt = ViewSpec.Nums(v, "pick", 2);
        if (!Lisp && now != null && (FromStart(h!) || pt == null || nested || Near(new[] { now }, new[] { pt }) != false))
            return new List<string> { pick?.EntityPoint(nested, now, dxf, v, a.Message ?? "") ?? $"(handent \"{now}\")" };
        if (pt != null)
        {
            pick?.ClicksNeedView(v);
            Notes.Add($"{dxf ?? "the object"} by its point ({(Lisp ? "a LISP prompt takes no handles" : "its handle is another object here")})");
            return new List<string> { TypedSelection.PointLine(pt[0], pt[1], pt.Length > 2 ? pt[2] : 0) };
        }
        Problem ??= $"{dxf ?? "the object"} {h} cannot be picked: it is not in this drawing, and the recording has no point for it";
        return null;
    }

    static List<string> Handles(List<string> hs) => hs.Distinct(StringComparer.OrdinalIgnoreCase).Select(h => $"(handent \"{h}\")").Append("").ToList();

    static List<string> Strings(JsonElement v, string key) =>
        v.ValueKind == JsonValueKind.Object && v.TryGetProperty(key, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : "").ToList() : new();

    static List<double[]> Points(List<string>? lines)
    {
        var res = new List<double[]>();
        foreach (var l in lines ?? new())
        {
            if (!TypedInput.IsPointLine(l)) continue;
            var p = l.Split(',').Select(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NaN).ToArray();
            if (p.Length >= 2 && !p.Any(double.IsNaN)) res.Add(p);
        }
        return res;
    }

    /// <summary>The first expected selection that AutoCAD did not report, in words; null when all came. Other selections in between (a program's own) do not matter.</summary>
    public static string? Missing(IReadOnlyList<SelectionFacts> expected, IReadOnlyList<SelectionFacts> seen)
    {
        int at = 0;
        foreach (var x in expected)
        {
            int k = at;
            while (k < seen.Count && !seen[k].Same(x)) k++;
            if (k < seen.Count) { at = k + 1; continue; }
            var got = at < seen.Count ? seen[at] : null;
            return $"selected {(got == null || got.Count == 0 ? "nothing" : got.Words())}, expected {x.Words()}";
        }
        return null;
    }
}
