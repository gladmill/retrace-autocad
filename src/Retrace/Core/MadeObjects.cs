using System.Text.Json;

namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project).

/// <summary>Objects of one kind a step made: their handles, in the order they were made.</summary>
public sealed record MadeGroup(string Type, List<string> Handles);

/// <summary>"The 2nd object step 4 made": objects a test makes get other handles in every run, so a recorded handle of one is translated into the object the same step made in this run. By kind, and only when the step made as many
/// of the kind as in the recording: then the order they were made in says which is which. Otherwise nothing is said about them (the selection falls back to its clicks).</summary>
public static class MadeObjects
{
    /// <summary>How many handles the recorder writes for one step.</summary>
    public const int MaxWritten = 500;

    /// <summary>The `made` field of an end event; null when the step made nothing or too much.</summary>
    public static object? ToJson(IReadOnlyList<MadeGroup>? groups) =>
        groups is not { Count: > 0 } || groups.Sum(g => g.Handles.Count) > MaxWritten ? null : groups.Select(g => new Dictionary<string, object?> { ["type"] = g.Type, ["h"] = g.Handles }).ToArray();

    /// <summary>Groups objects (kind, handle) by kind; a handle grows with every object made, so its order is the order of making.</summary>
    public static List<MadeGroup> Group(IEnumerable<(string Type, long Handle)> made) =>
        made.GroupBy(m => m.Type, StringComparer.OrdinalIgnoreCase).Select(g => new MadeGroup(g.Key, g.Select(m => m.Handle).OrderBy(h => h).Select(h => h.ToString("X", System.Globalization.CultureInfo.InvariantCulture)).ToList())).ToList();

    /// <summary>Fills <see cref="Step.Made"/> from the end events; called once by <see cref="Plan.Build"/>. A recording of 0.6.29 has the handles only with its pictures (the marks of new objects), and their kind only when the step made one kind.</summary>
    public static void Apply(List<Step> steps, IReadOnlyList<JsonElement> events)
    {
        var owners = steps.Where(s => s.Kind is not ("dialog" or "mark" or "tab")).ToList();
        if (owners.Count == 0) return;
        Dictionary<long, HashSet<long>>? marks = null;
        var open = new List<(string Kind, long T)>();   // the commands and LISP runs that are open, outermost first
        foreach (var e in events)
        {
            var type = Plan.Str(e, "type");
            if (type is "cmd_start" or "lisp_start") { open.Add((type.Substring(0, 3), Plan.Num(e, "t"))); continue; }
            if (type is not ("cmd_end" or "cmd_cancel" or "cmd_fail" or "lisp_end" or "lisp_cancel")) continue;
            // the step that started this run has made the objects, not one a person clicked while it waited
            var from = Plan.Num(e, "t");
            var at = open.FindLastIndex(o => type.StartsWith(o.Kind, StringComparison.Ordinal));
            if (at >= 0) { from = open[at].T; open.RemoveRange(at, open.Count - at); }
            List<MadeGroup>? groups = null;
            if (e.TryGetProperty("made", out var m) && m.ValueKind == JsonValueKind.Array)
            {
                groups = new();
                foreach (var g in m.EnumerateArray())
                    if (Plan.Str(g, "type") is { } ty && g.TryGetProperty("h", out var hs) && hs.ValueKind == JsonValueKind.Array)
                        groups.Add(new(ty, hs.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()));
            }
            else if (OnlyNewKind(e) is { } only)
            {
                marks ??= NewMarks(events);
                if (marks.TryGetValue(Plan.Num(e, "n"), out var hs) && hs.Count == only.Count) groups = Group(hs.Select(h => (only.Type, h)));
            }
            if (groups is not { Count: > 0 }) continue;
            var owner = owners.LastOrDefault(s => s.T <= from);
            if (owner == null) continue;
            owner.Made ??= new();
            foreach (var g in groups)
            {
                if (owner.Made.FirstOrDefault(x => string.Equals(x.Type, g.Type, StringComparison.OrdinalIgnoreCase)) is { } have) have.Handles.AddRange(g.Handles.Where(h => !have.Handles.Contains(h)));
                else owner.Made.Add(new(g.Type, g.Handles.ToList()));
            }
        }
    }

    static (string Type, int Count)? OnlyNewKind(JsonElement e)
    {
        if (!e.TryGetProperty("objects", out var ob) || ob.ValueKind != JsonValueKind.Array) return null;
        (string Type, int Count)? one = null;
        foreach (var o in ob.EnumerateArray())
        {
            if (Plan.Str(o, "what") != "new" || Plan.Str(o, "type") is not { } ty) continue;
            var n = (int)Plan.Num(o, "count");
            if (one is { } x && !string.Equals(x.Type, ty, StringComparison.OrdinalIgnoreCase)) return null;
            one = (ty, (one?.Count ?? 0) + n);   // the same kind on another layer
        }
        return one;
    }

    static Dictionary<long, HashSet<long>> NewMarks(IReadOnlyList<JsonElement> events)
    {
        var res = new Dictionary<long, HashSet<long>>();
        foreach (var e in events)
        {
            if (Plan.Str(e, "type") != "shot" || !e.TryGetProperty("marks", out var ms) || ms.ValueKind != JsonValueKind.Array) continue;
            foreach (var m in ms.EnumerateArray())
                if (Plan.Str(m, "k") == "r" && Plan.Str(m, "what") == "new" && Plan.Str(m, "h") is { } h && long.TryParse(h, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var v))
                {
                    if (!res.TryGetValue(Plan.Num(e, "for"), out var set)) res[Plan.Num(e, "for")] = set = new();
                    set.Add(v);
                }
        }
        return res;
    }

    /// <summary>Recorded handle to the handle of the object made in its place in this run, for every kind of which as many were made; the recorded handles of the other kinds go to <paramref name="unknown"/>.</summary>
    public static Dictionary<string, string> Link(IReadOnlyList<MadeGroup> recorded, IReadOnlyList<MadeGroup> now, ISet<string> unknown)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in recorded)
        {
            var n = now.FirstOrDefault(x => string.Equals(x.Type, g.Type, StringComparison.OrdinalIgnoreCase));
            if (n == null || n.Handles.Count != g.Handles.Count) { foreach (var h in g.Handles) unknown.Add(h); continue; }
            for (int i = 0; i < g.Handles.Count; i++) map[g.Handles[i]] = n.Handles[i];
        }
        return map;
    }
}
