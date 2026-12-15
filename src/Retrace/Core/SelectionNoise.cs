using System.Text.Json;

namespace Retrace.Core;

/// <summary>A selection result that no selection asked for: AutoCAD, an add-in or a handler read the selection (at document events, after a ribbon click, while a drawing opens: `Editor.SelectImplied`,
/// `(ssget "I")` and the like, or AutoCAD itself) and the "prompted for selection" event came with nothing in it (status None or Error, no objects). It is a program's query, not a person's answer.
/// Recorders up to 0.6.26 wrote each of those as a `prompt` event of kind `selection` (`input` true when a click or key was within 500 ms: the click was then taken from the prompt that followed),
/// and the documents showed them as "Press Enter" rows that nobody pressed; a replay typed those Enters (at the command prompt an Enter repeats the last command).
/// Pure logic (no AutoCAD): the recorder skips such a result when it happens, and every reader of a recording skips it in a file an older recorder wrote (<see cref="DragRuns.Collapse"/>).</summary>
public static class SelectionNoise
{
    /// <summary>The shape of a result with nothing in it: a `selection` prompt, status None or Error (or none), no objects, no keyword answer, no message. Older recorders wrote the selection results of built-in
    /// commands without a message too, so the shape alone does not say a query from the Enter that ends a real selection: see <see cref="Find"/>.</summary>
    public static bool IsEmptyResult(JsonElement e)
    {
        if (Plan.Str(e, "type") != "prompt" || Plan.Str(e, "kind") != "selection") return false;
        if (Plan.Str(e, "status") is not (null or "None" or "Error")) return false;
        if (!string.IsNullOrWhiteSpace(Plan.Str(e, "message"))) return false;
        if (e.TryGetProperty("keywords", out var kw) && kw.ValueKind == JsonValueKind.Array && kw.GetArrayLength() > 0) return false;
        if (e.TryGetProperty("value", out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) return false;
        return true;
    }

    /// <summary>Whether a prompt is part of a selection a person is making: a window corner, a point or keyword at a "Select objects:" prompt, a selection result with objects or a keyword.</summary>
    public static bool IsSelectionActivity(string? kind, string? status, string? message, bool emptyResult)
    {
        if (kind == "selection") return !emptyResult || status is "OK" or "Keyword";
        if (kind == "corner") return true;
        return kind == "point" && (SelectionReplay.IsSelectionInput(new Answer(kind, "", null, null, message)) || (message ?? "").Contains("remove objects", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Longest time (ms) a query takes between its "prompting" and "prompted" events (seen: 5 to 80 ms). A prompt that waited this long was waiting for a person (or a script that answers slowly): it is real.</summary>
    public const long WaitedMs = 250;

    /// <summary>What the recorder knows when a selection result comes back, for <see cref="IsPersons"/>.</summary>
    /// <param name="Empty">status None or Error and no objects</param>
    /// <param name="HasMessage">the prompt that raised it carried a message of its own (an add-in's `MessageForAdding`)</param>
    /// <param name="InputDuringPrompt">a key or a mouse button (any: the right button ends a selection too) went down between the "prompting" and the "prompted" event: a real prompt waits for it, a query returns at once</param>
    /// <param name="WaitedMs">time between the two events</param>
    /// <param name="AfterSelectionActivity">the prompt event written just before was part of a selection (<see cref="IsSelectionActivity(string?, string?, string?, bool)"/>)</param>
    public readonly record struct Facts(bool Empty, bool HasMessage, bool InputDuringPrompt, long WaitedMs, bool AfterSelectionActivity);

    /// <summary>The one decision of the recorder for a selection result (a unit-tested pure function): a result with objects or a keyword, a prompt with a message, one that waited for input or for time, and an empty result that ends a
    /// selection the recording shows as made are a person's; an empty result with none of that is a program's query.</summary>
    public static bool IsPersons(Facts f) => !f.Empty || f.HasMessage || f.InputDuringPrompt || f.WaitedMs >= SelectionNoise.WaitedMs || f.AfterSelectionActivity;

    /// <summary>Events a person's click on the user interface writes (before the program's reaction to it): an empty selection result right after one of them, claimed by that same click, is a handler's query.</summary>
    static bool IsUiClick(string? type) => type is "ribbon" or "tab" or "palette_click" or "palette_values" or "statusbar_click" or "native_click" or "native_select" or "context_menu" or "dialog_click";

    static bool IsSelectionActivity(JsonElement p) =>
        IsSelectionActivity(Plan.Str(p, "kind"), Plan.Str(p, "status"), Plan.Str(p, "message"), IsEmptyResult(p));

    /// <summary>The indexes of the queries in a recording: an empty selection result that does not close a selection the recording shows as made. The Enter that ends a real selection follows the selection's own
    /// events (a corner or a point at "Select objects:", a selection with objects; only the recorder's pictures and other empty results are between), or the Enter key claimed it; one a mouse click claimed is a query only when
    /// the event before it is the click on the user interface that explains it (a ribbon, tab, palette or status bar click), else it is a right-click that ended the selection. Anything else is a query: the start of a command or LISP, another query.</summary>
    public static HashSet<int> Find(IReadOnlyList<JsonElement> events)
    {
        var result = new HashSet<int>();
        for (int i = 0; i < events.Count; i++)
        {
            if (!IsEmptyResult(events[i])) continue;
            bool byKeys = Plan.Bool(events[i], "input") == true && Plan.Str(events[i], "by") == "keys";
            bool byMouse = Plan.Bool(events[i], "input") == true && !byKeys;
            bool closesSelection = byKeys;   // the Enter key answers a real selection prompt
            if (!closesSelection)
                for (int j = i - 1; j >= 0; j--)
                {
                    var e = events[j];
                    var type = Plan.Str(e, "type");
                    if (type is "shot" or "view_stale" or "state" or DragRuns.DroppedType) continue;
                    if (type == "prompt" && result.Contains(j)) continue;   // another query between
                    if (type == "prompt") closesSelection = IsSelectionActivity(e);
                    // claimed by a click (a right-click ends a selection too): a query only when the click that explains it is the one the event before it records, within 500 ms
                    if (byMouse && !closesSelection) closesSelection = !(IsUiClick(type) && Plan.Num(events[i], "t") - Plan.Num(e, "t") <= 500);
                    break;
                }
            else { }
            if (!closesSelection) result.Add(i);
        }
        return result;
    }
}
