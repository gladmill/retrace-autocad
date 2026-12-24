using System.Text.Json;

namespace Retrace.Core;

// NO AutoCAD, WPF or System.Drawing references in this file (linked into the engine test project).
// The recorded form of the marks (docs/recording-format.md, "Marks of a picture") and its reader. The writer's objects are plain dictionaries and arrays for SessionWriter; the reader takes a `shot` or `cmd_end` event
// as it is in a recording and never throws: what is missing or not usable is left out (an older recording has none of it).

public static class ShotMarksJson
{
    /// <summary>The fields a `shot` event gets besides `for`, `file` and `what`: `size`, `area`, `view` and `marks`, each only when there is something to say.</summary>
    public static List<(string Key, object? Value)> Fields(ShotInfo? info)
    {
        var f = new List<(string, object?)>();
        if (info == null || info.Width <= 0 || info.Height <= 0) return f;
        f.Add(("size", new[] { info.Width, info.Height }));
        if (info.Area is { } a) f.Add(("area", Rect(a)));
        if (!string.IsNullOrEmpty(info.View)) f.Add(("view", info.View));
        if (info.Marks.Count > 0) f.Add(("marks", info.Marks.Select(Mark).ToList()));
        return f;
    }

    static int[] Rect(PxRect r) => new[] { r.Left, r.Top, r.Right, r.Bottom };

    /// <summary>One mark as the dictionary the writer serialises.</summary>
    public static Dictionary<string, object?> Mark(ShotMark m)
    {
        var d = new Dictionary<string, object?> { ["k"] = m.Kind.ToString() };
        if (m.Box is { } b) d["box"] = Rect(b);
        else if (m.At is { } p) d["at"] = new[] { p.X, p.Y };
        if (m.For is { } n) d["for"] = n;
        if (!string.IsNullOrEmpty(m.Key)) d["key"] = m.Key;
        if (!string.IsNullOrEmpty(m.What)) d["what"] = m.What;
        if (!string.IsNullOrEmpty(m.Handle)) d["h"] = m.Handle;
        if (m.Path is { Count: >= 2 } path) d["path"] = path.SelectMany(q => new[] { q.X, q.Y }).ToArray();
        if (m.Ink) d["ink"] = true;
        return d;
    }

    /// <summary>`objects` of a `cmd_end`, `cmd_cancel` or `lisp_end` event; null (the field is left out) when there is nothing.</summary>
    public static List<Dictionary<string, object?>>? ObjectsJson(IReadOnlyList<ObjectChange>? objects) =>
        objects is { Count: > 0 } ? objects.Select(o => new Dictionary<string, object?> { ["what"] = o.What, ["type"] = o.Type, ["layer"] = o.Layer, ["count"] = o.Count }).ToList() : null;

    /// <summary>What a `shot` event says about its picture; null when it has no usable `size` (an older recording). A mark that is not usable (unknown kind, no box or point, a box without area) is skipped, the rest is kept.</summary>
    public static ShotInfo? Read(JsonElement shotEvent)
    {
        try
        {
            if (shotEvent.ValueKind != JsonValueKind.Object) return null;
            if (Ints(shotEvent, "size", 2) is not { } size || size[0] <= 0 || size[1] <= 0) return null;
            PxRect? area = Ints(shotEvent, "area", 4) is { } a && a[2] > a[0] && a[3] > a[1] ? new PxRect(a[0], a[1], a[2], a[3]) : null;
            string? view = shotEvent.TryGetProperty("view", out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } vs ? vs : null;
            var marks = new List<ShotMark>();
            if (shotEvent.TryGetProperty("marks", out var ms) && ms.ValueKind == JsonValueKind.Array)
                foreach (var m in ms.EnumerateArray())
                    if (ReadMark(m) is { } mark) marks.Add(mark);
            return new ShotInfo(size[0], size[1], marks, area, view);
        }
        catch (Exception) { return null; }
    }

    static ShotMark? ReadMark(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return null;
        var k = Str(m, "k");
        if (k is not { Length: 1 } || !Markers.All.Contains(k[0])) return null;
        PxRect? box = null; (int X, int Y)? at = null;
        if (Ints(m, "box", 4) is { } b) { if (b[2] <= b[0] || b[3] <= b[1]) return null; box = new PxRect(b[0], b[1], b[2], b[3]); }
        else if (Ints(m, "at", 2) is { } p) at = (p[0], p[1]);
        else return null;
        long? forN = m.TryGetProperty("for", out var f) && f.ValueKind == JsonValueKind.Number && f.TryGetInt64(out var fn) ? fn : null;
        IReadOnlyList<(int X, int Y)>? path = null;
        if (box != null && m.TryGetProperty("path", out var pe) && pe.ValueKind == JsonValueKind.Array && pe.GetArrayLength() >= 4 && pe.GetArrayLength() % 2 == 0 && pe.GetArrayLength() <= 2 * 4000)
        {
            var flat = new List<int>();
            foreach (var x in pe.EnumerateArray())
            {
                if (x.ValueKind != JsonValueKind.Number || !x.TryGetDouble(out var d) || !double.IsFinite(d) || Math.Abs(d) > 1e8) { flat = null; break; }
                flat.Add((int)Math.Round(d));
            }
            if (flat != null) path = Enumerable.Range(0, flat.Count / 2).Select(i => (flat[2 * i], flat[2 * i + 1])).ToList();
        }
        bool ink = box != null && m.TryGetProperty("ink", out var ie) && ie.ValueKind == JsonValueKind.True;
        return new ShotMark(k[0], box, at, forN, Str(m, "key"), Str(m, "what"), Str(m, "h"), path, ink);
    }

    /// <summary>`objects` of a `cmd_end`, `cmd_cancel` or `lisp_end` event; empty when there is none or it is garbage. An entry without a type or with a count below 1 is skipped.</summary>
    public static List<ObjectChange> ReadObjects(JsonElement endEvent)
    {
        var res = new List<ObjectChange>();
        try
        {
            if (endEvent.ValueKind != JsonValueKind.Object || !endEvent.TryGetProperty("objects", out var os) || os.ValueKind != JsonValueKind.Array) return res;
            foreach (var o in os.EnumerateArray())
            {
                if (o.ValueKind != JsonValueKind.Object) continue;
                var what = Str(o, "what"); var type = Str(o, "type");
                if (what is not ("new" or "changed" or "erased") || string.IsNullOrEmpty(type)) continue;
                int count = o.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var cn) ? cn : 1;
                if (count < 1) continue;
                res.Add(new ObjectChange(what, type!, Str(o, "layer") ?? "", count));
            }
        }
        catch (Exception) { }
        return res;
    }

    static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>An array of exactly <paramref name="count"/> numbers (whole, or fractions rounded); null when it is not.</summary>
    static int[]? Ints(JsonElement e, string name, int count)
    {
        if (!e.TryGetProperty(name, out var a) || a.ValueKind != JsonValueKind.Array || a.GetArrayLength() != count) return null;
        var r = new int[count]; int i = 0;
        foreach (var x in a.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Number || !x.TryGetDouble(out var d) || !double.IsFinite(d) || Math.Abs(d) > 1e7) return null;
            r[i++] = (int)Math.Round(d);
        }
        return r;
    }
}
