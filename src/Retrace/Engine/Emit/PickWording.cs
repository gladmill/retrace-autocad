// What a person did at a distance or angle prompt that took points (LISP getdist / getangle, OFFSET's distance, ...): the points they gave, not always "Enter 540".
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Retrace.Engine.Util;

namespace Retrace.Engine.Emit;

/// <summary>One point that gave a distance or an angle: a `picks` entry of a `prompt` event. <c>X, Y, Z</c> are the point AutoCAD resolved (WCS), which is not always what was typed
/// (direct distance entry, <c>@540&lt;0</c>, another UCS); <c>By</c> is `mouse` (a click) or `keys` (typed).</summary>
public sealed record PickedPoint(double X, double Y, double Z, string? By);

/// <summary>How a distance or angle answer was given, from what the recording says.</summary>
public enum DistanceGiven
{
    /// <summary>A number was typed: `picks` is present and empty, or the recording has no `by: mouse` (the old recorder wrote `keys` for a number typed and Enter pressed on the keyboard).</summary>
    Typed,
    /// <summary>Points were given: `picks` holds them.</summary>
    Points,
    /// <summary>An older recording (no `picks`) whose answer came with a mouse button: it does not say whether a typed number was confirmed with the mouse (right-click as Enter) or the points were picked.</summary>
    Unknown,
}

/// <summary>The one place that words a distance or angle answer, for every writer (steps.md and its Word / Excel files, the guide, the recordings report, Tdoc, the messages that ask a person to repeat an answer).
/// Pure text; no markdown. The recording's number is still what a replay types.</summary>
public static class PickWording
{
    static string Num(double d) => Math.Round(d, 4).ToString("0.####", CultureInfo.InvariantCulture);

    /// <summary>The `picks` field of a `prompt` event: null when the field is absent (0.6.26 and older recorders) or not an array; otherwise the points, an empty list when the recorder saw no point (a number was typed).</summary>
    public static IReadOnlyList<PickedPoint>? Read(JsonElement prompt)
    {
        if (prompt.ValueKind != JsonValueKind.Object || !prompt.TryGetProperty("picks", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<PickedPoint>();
        foreach (var p in arr.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("pt", out var pt) || pt.ValueKind != JsonValueKind.Array) continue;
            var c = pt.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number).Select(x => x.GetDouble()).ToArray();
            if (c.Length < 2) continue;
            list.Add(new PickedPoint(c[0], c[1], c.Length > 2 ? c[2] : 0, p.TryGetProperty("by", out var by) && by.ValueKind == JsonValueKind.String ? by.GetString() : null));
        }
        return list;
    }

    /// <summary>How the answer was given. Only a distance or angle can come by points; the rule: `picks` with points = points; `picks` present and empty = typed; no `picks` and `by: mouse` = unknown (a typed number
    /// confirmed with a right-click records `by: mouse` too); no `picks` and anything else = typed.</summary>
    public static DistanceGiven Classify(string kind, string? by, IReadOnlyList<PickedPoint>? picks)
    {
        if (kind is not ("distance" or "angle")) return DistanceGiven.Typed;
        if (picks is { Count: > 0 }) return DistanceGiven.Points;
        if (picks == null && by == "mouse") return DistanceGiven.Unknown;
        return DistanceGiven.Typed;
    }

    static readonly Regex Brackets = Rx.Create(@"\[[^\]]*\]|<[^>]*>", RegexOptions.Compiled, TimeSpan.FromSeconds(2));
    // a prompt that is itself an instruction ("Pick two points ...", "Click the ...") or talks about points: it does not read as the thing the answer is "for"
    static readonly Regex Instruction = Rx.Create(@"^\s*(pick|click|select|indicate|digitize|choose|show|define|mark|touch|point|identify|give|type|specify two|enter two)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(2));
    static readonly Regex NamesPoints = Rx.Create(@"\b(points?|endpoints?|corners?|click|pick)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(2));

    /// <summary>The prompt as the person saw it: options in brackets and the closing colon removed, lines joined by one space; null when nothing is left.</summary>
    public static string? CleanMessage(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return null;
        var t = Rx.Replace(Brackets.Replace(message, " "), @"\s+", " ").Trim().TrimEnd(':').Trim();
        return t.Length == 0 ? null : t;
    }

    /// <summary>The rule for the sentence's subject. A prompt that is a noun phrase ("Specify the spacing:", "Enter offset distance:") reads "for the spacing". A prompt that is itself an instruction (its first or last line starts
    /// with a verb such as Pick or Click) or talks about points ("Pick two points to define spacing:") would read "Pick two points for the Pick two points to define spacing", so the sentence quotes it instead:
    /// <c>at the prompt "Pick two points to define spacing"</c> (all its lines, joined; a quote mark inside it is escaped).</summary>
    static string? Where(string? message, out bool quoted)
    {
        quoted = false;
        var subject = StepWording.PromptSubject(message);
        if (subject == null) return null;
        var clean = CleanMessage(message);
        if (clean == null) return subject;
        var lines = (message ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        if (NamesPoints.IsMatch(subject) || (lines.Count > 0 && (Instruction.IsMatch(lines[0]) || Instruction.IsMatch(lines[^1])))) { quoted = true; return clean.Replace("\"", "\\\""); }
        return subject;
    }

    static string Where(string? message, string head)
    {
        var subject = Where(message, out var quoted);
        return subject == null ? head : quoted ? $"{head} at the prompt \"{subject}\"" : $"{head} for the {subject}";
    }

    static string Pt(PickedPoint p) => $"{Num(p.X)}, {Num(p.Y)}";

    static string JoinList(List<string> parts) => parts.Count switch { 1 => parts[0], 2 => parts[0] + " and " + parts[1], _ => string.Join(", ", parts.Take(parts.Count - 1)) + ", and " + parts[^1] };

    /// <summary>Where the points were: "picked at 0, 0 and 540, 0"; typed ones are given as the result, not as text to type (a typed point may have been a direct distance or relative entry): "the points were 0, 0 and 540, 0";
    /// mixed: "typed, giving 0, 0, and picked at 540, 0".</summary>
    static string Detail(IReadOnlyList<PickedPoint> picks)
    {
        static bool Typed(PickedPoint p) => p.By == "keys";
        if (picks.All(p => !Typed(p))) return "picked at " + JoinList(picks.Select(Pt).ToList());
        if (picks.All(Typed)) return "the points were " + JoinList(picks.Select(Pt).ToList());
        return JoinList(picks.Select(p => Typed(p) ? "typed, giving " + Pt(p) : "picked at " + Pt(p)).ToList());
    }

    static string Value(string kind, double recorded) => kind == "angle" ? $"angle {Num(recorded * 180.0 / Math.PI)} degrees" : $"distance {Num(recorded)}";
    static string Number(string kind, double recorded) => kind == "angle" ? $"{Num(recorded * 180.0 / Math.PI)} degrees" : Num(recorded);
    const string UnknownNote = "typed or by picking points; this older recording does not say which";

    static string HeadFor(IReadOnlyList<PickedPoint> picks)
    {
        var verb = picks.All(p => p.By == "keys") ? "Type" : picks.All(p => p.By != "keys") ? "Pick" : "Give";
        var noun = picks.Count == 1 ? "a point" : picks.Count == 2 ? "two points" : $"{picks.Count} points";
        return $"{verb} {noun}";
    }

    /// <summary>The sentence for a distance or angle answer (status OK, <paramref name="recorded"/> its recorded number, an angle in radians), whichever way it was given:
    /// typed "Enter 540 for the spacing"; points "Pick two points for the spacing (distance 540; picked at 0, 0 and 540, 0)", "Pick a point for the offset distance (distance 20; picked at 20, 5)",
    /// <c>Pick two points at the prompt "Pick two points to define spacing" (distance 540; picked at 0, 0 and 540, 0)</c>, typed points "Type two points for the spacing (distance 540; the points were 0, 0 and 540, 0)";
    /// an older recording that does not say: "Give 540 for the spacing (typed or by picking points; this older recording does not say which)".</summary>
    public static string Sentence(string kind, double recorded, string? message, string? by, IReadOnlyList<PickedPoint>? picks)
    {
        switch (Classify(kind, by, picks))
        {
            case DistanceGiven.Points: return $"{Where(message, HeadFor(picks!))} ({Value(kind, recorded)}; {Detail(picks!)})";
            case DistanceGiven.Unknown: return $"{Where(message, "Give " + Number(kind, recorded))} ({UnknownNote})";
            default: return Where(message, "Enter " + Number(kind, recorded));
        }
    }

    /// <summary>The same as a phrase for a sentence that has its own prompt ("At the prompt 'X', pick two points (distance 540; picked at 0, 0 and 540, 0)"); null when the number was typed (the caller words it: "type 540").</summary>
    public static string? Action(string kind, double recorded, string? by, IReadOnlyList<PickedPoint>? picks)
    {
        switch (Classify(kind, by, picks))
        {
            case DistanceGiven.Points:
                var head = HeadFor(picks!);
                return $"{char.ToLowerInvariant(head[0])}{head[1..]} ({Value(kind, recorded)}; {Detail(picks!)})";
            case DistanceGiven.Unknown: return $"give {Number(kind, recorded)} ({UnknownNote})";
            default: return null;
        }
    }
}
