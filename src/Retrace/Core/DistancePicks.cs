// The points a person gave inside a distance or angle prompt (GetDistance / GetAngle run point prompts inside their own): which results count, when the list is cleared, mouse or keys.
// The recorder only feeds it facts it already has (no AutoCAD object is read here); the result goes on the distance / angle `prompt` event as `picks`.
namespace Retrace.Core;

/// <summary>Which input a point result may be credited to (the evidence <c>Recorder.ClaimInput</c> uses, read without claiming anything).</summary>
public static class InputEvidence
{
    /// <summary>True when a click or key press reached AutoCAD shortly before now and neither the prompt result that owns it nor an earlier point of the same distance prompt has used it:
    /// <paramref name="inputTick"/> is the newest input, <paramref name="claimedTick"/> the one a prompt result claimed, <paramref name="usedTick"/> the one a point of a distance / angle prompt was credited to.
    /// Mouse-move noise (a result nothing was pressed for) is none of these. Same 500 ms window as <c>ClaimInput</c>.</summary>
    public static bool IsFresh(long inputTick, long claimedTick, long usedTick, long nowMs, long lastInputMs) =>
        inputTick != claimedTick && inputTick != usedTick && nowMs - lastInputMs <= 500;
}

/// <summary>The points of the open distance / angle prompt. One instance lives in the recorder.</summary>
public sealed class DistancePicks
{
    readonly List<Dictionary<string, object?>> _points = new();

    public int Count => _points.Count;

    /// <summary>A prompt starts with none open: whatever an earlier prompt left behind goes.</summary>
    public void OutermostPromptStarted() => _points.Clear();

    /// <summary>A point or corner result. Counts only when it came from a point prompt that runs directly inside a distance or angle prompt (<paramref name="openKinds"/>, outermost first, ends with the point prompt itself),
    /// it was OK, and an input is behind it (<paramref name="freshInput"/>, see <see cref="InputEvidence"/>). <paramref name="click"/>: a left click in the drawing gave it, else it was typed. Returns true when it counted.</summary>
    public bool NotePoint(string kind, IReadOnlyList<string> openKinds, double[]? pt, bool freshInput, bool click)
    {
        if (kind is not ("point" or "corner") || pt == null || !freshInput) return false;
        if (openKinds.Count < 2 || openKinds[^2] is not ("distance" or "angle")) return false;
        _points.Add(new() { ["pt"] = pt, ["by"] = click ? "mouse" : "keys" });
        return true;
    }

    /// <summary>A distance or angle prompt that is itself nested inside another prompt ended: its points are not the enclosing result's.</summary>
    public void NestedEnded(string kind) { if (kind is "distance" or "angle") _points.Clear(); }

    /// <summary>The outermost prompt ended. For an OK distance or angle result: the `picks` value, an empty list when no point was given (a number was typed), so a reader can tell it from an older recording that has no field.
    /// Null for every other result. The list is cleared either way.</summary>
    public List<Dictionary<string, object?>>? Result(string kind, bool ok)
    {
        var r = kind is "distance" or "angle" && ok ? _points.ToList() : null;
        _points.Clear();
        return r;
    }
}
