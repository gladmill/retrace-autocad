// `path` and `ink` of a result mark, until Core/ShotMarksJson reads them: added to the marks it returns (same order, matched by position and kind).
using System.Text.Json;
using Retrace.Core;

namespace Retrace.Engine.Guide;

public static class ShotMarkExtras
{
    /// <summary>The info with `path` (a chain of points, `[[x,y],...]` or `[x,y,x,y,...]`) and `ink` of the event's marks set. Returns the same info when the event has neither.</summary>
    public static ShotInfo? Apply(ShotInfo? info, JsonElement shot)
    {
        if (info == null || !shot.TryGetProperty("marks", out var ms) || ms.ValueKind != JsonValueKind.Array) return info;
        // ShotMarksJson skips marks it cannot use: walk the raw marks the same way (kind known, box or point present)
        var raw = ms.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object && m.TryGetProperty("k", out var k) && k.ValueKind == JsonValueKind.String && k.GetString() is { Length: 1 } s && Markers.All.Contains(s[0])
                                                  && (m.TryGetProperty("box", out var b) && b.ValueKind == JsonValueKind.Array || m.TryGetProperty("at", out var a) && a.ValueKind == JsonValueKind.Array)).ToList();
        if (raw.Count < info.Marks.Count) return info;
        var list = new List<ShotMark>();
        int j = 0;
        foreach (var m in info.Marks)
        {
            // skip raw marks the reader dropped (a box without area): find the next raw mark of this kind
            while (j < raw.Count && raw[j].GetProperty("k").GetString()![0] != m.Kind) j++;
            if (j >= raw.Count) { list.Add(m); continue; }
            var r = raw[j++];
            var path = Path(r);
            bool ink = r.TryGetProperty("ink", out var iv) && iv.ValueKind == JsonValueKind.True;
            list.Add(path != null || ink ? m with { Path = path, Ink = ink } : m);
        }
        return info with { Marks = list };
    }

    static List<(int X, int Y)>? Path(JsonElement m)
    {
        if (!m.TryGetProperty("path", out var p) || p.ValueKind != JsonValueKind.Array) return null;
        var pts = new List<(int, int)>();
        var nums = new List<int>();
        foreach (var e in p.EnumerateArray())
        {
            if (e.ValueKind == JsonValueKind.Array)
            {
                var xy = e.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => (int)Math.Round(x.GetDouble())).ToList();
                if (xy.Count >= 2) pts.Add((xy[0], xy[1]));
            }
            else if (e.ValueKind == JsonValueKind.Number) nums.Add((int)Math.Round(e.GetDouble()));
        }
        for (int i = 0; i + 1 < nums.Count; i += 2) pts.Add((nums[i], nums[i + 1]));
        return pts.Count >= 2 ? pts : null;
    }
}
