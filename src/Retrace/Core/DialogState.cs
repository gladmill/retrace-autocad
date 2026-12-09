using System.Text.Json;

namespace Retrace.Core;

// NO Win32 and NO AutoCAD references in this file (linked into the engine test project).
// The whole state of a dialog at a button press or at its close: `state` of `dialog_click` and `dialog_values`. `fields` holds what the person CHANGED; `state` holds every other field that was
// SHOWING at that press (the fields of the latest read, not every field ever seen; tree check boxes are left out: they are recorded only when they change), with the value it had (what `after` would be),
// so that `fields` + `state` is the dialog as it was at that press. A dialog can remember what was selected the last time it was open (a tree node, a list row): the replay puts the selections of `state`
// back before it applies the recorded changes and once more right before it presses the button (see DialogAutoFiller); the other kinds are only compared and named. The decisions are pure rules here.

public static class DialogState
{
    /// <summary>How many names a note lists before it says "and N more".</summary>
    public const int MaxNamed = 5;

    /// <summary>The <c>state</c> of a recording: the fields as <see cref="DialogField"/>s (Value = what the recording says). Tree check boxes are never part of it (<see cref="TreeChecks.Kind"/>).</summary>
    public static List<Dictionary<string, object?>> ToJson(IEnumerable<DialogField> state) =>
        state.Where(f => f.Kind != TreeChecks.Kind).Select(f =>
        {
            var d = new Dictionary<string, object?> { ["key"] = f.Key, ["label"] = f.Label, ["kind"] = f.Kind, ["value"] = f.Value };
            if (f.Tab.Length > 0) d["tab"] = f.Tab;
            if (f.Items != null) d["items"] = ListSelection.ToJson(f.Items);
            FieldPlace.Write(d, f.Place);
            return d;
        }).ToList();

    /// <summary>The <c>state</c> array of a <c>dialog_values</c> / <c>dialog_click</c> event, as changes (Before "", After = the recorded value) so that the replay finds and sets a field through the code
    /// that applies a recorded change. Anything that is not an array of objects gives none (a recording from before <c>state</c>).</summary>
    public static List<FieldChange> OfEvent(JsonElement e)
    {
        var list = new List<FieldChange>();
        if (!e.TryGetProperty("state", out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
        string S(JsonElement f, string k) => f.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        foreach (var f in arr.EnumerateArray())
            if (f.ValueKind == JsonValueKind.Object) list.Add(new FieldChange(S(f, "key"), S(f, "label"), S(f, "kind"), "", S(f, "value"), S(f, "tab"), ListSelection.ItemsFromJson(f), FieldPlace.FromJson(f), FieldPlace.OrderFromJson(f)));
        return list;
    }

    /// <summary>A kind the replay puts back: a tree's selected path, a list view's selected rows, a list box's selection.</summary>
    public static bool IsSelection(string kind) => kind is "tree" or ListSelection.Kind or "list";

    /// <summary>May the replay put this entry back? A selection that has a value: "nothing selected" and a list view whose selection was not stored are not set (they are compared and named like the other kinds).</summary>
    public static bool CanPutBack(FieldChange c) =>
        IsSelection(c.Kind) && c.After.Length > 0 && !(c.Kind == ListSelection.Kind && ListSelection.IsNotRecorded(c.After));

    static int Rank(string kind) => kind == "tree" ? 0 : kind == ListSelection.Kind ? 1 : 2;

    /// <summary>An entry the replay never looks at: tree check boxes (a recording of the first build may have them), and a control the recorded changes of the same press set (a recorded change wins; the recorder never writes both for one key).</summary>
    static bool Skipped(FieldChange c, IReadOnlyList<FieldChange> changes) =>
        c.Kind == TreeChecks.Kind || changes.Any(x => string.Equals(DialogFieldsCore.IdentOf(x), DialogFieldsCore.IdentOf(c), StringComparison.Ordinal));

    /// <summary>The selections to put back, in the order they are set: the trees, then the list views, then the list boxes (a list may refill when the tree selection changes), each group in recorded order.
    /// They are looked at <see cref="Moment.BeforeChanges"/> (the changes may depend on them: a row edited, a list changed in the tree node that is selected) and again <see cref="Moment.BeforePress"/>
    /// (a change may have moved one), in the same order both times. A double-click selects its own item: nothing is put back for it.</summary>
    public static List<FieldChange> Selections(IReadOnlyList<FieldChange>? state, IReadOnlyList<FieldChange>? changes = null, bool doubleClick = false) =>
        doubleClick ? new List<FieldChange>()
        : (state ?? Array.Empty<FieldChange>()).Where(c => CanPutBack(c) && !Skipped(c, changes ?? Array.Empty<FieldChange>())).Select((c, i) => (c, i)).OrderBy(x => Rank(x.c.Kind)).ThenBy(x => x.i).Select(x => x.c).ToList();

    /// <summary>The entries that are not put back and are only compared with the dialog (named when they differ): every other kind, and a selection that cannot be set. A double-click names no selection.</summary>
    public static List<FieldChange> Others(IReadOnlyList<FieldChange>? state, IReadOnlyList<FieldChange>? changes = null, bool doubleClick = false) =>
        (state ?? Array.Empty<FieldChange>()).Where(c => !CanPutBack(c) && !Skipped(c, changes ?? Array.Empty<FieldChange>()) && !(doubleClick && IsSelection(c.Kind))).ToList();

    /// <summary>May this selection be looked at before the recorded changes are applied? Not a list view or a list box when the recorded changes hold a change of a selection kind ranked before it (a tree):
    /// the list's recorded value belongs to the node AFTER that change, so in the first look it would be compared in the old node's list. It is looked at before the press.</summary>
    public static bool FirstLookAllowed(FieldChange selection, IReadOnlyList<FieldChange> changes) =>
        !changes.Any(c => IsSelection(c.Kind) && Rank(c.Kind) < Rank(selection.Kind));

    /// <summary>The keys that are in both the recorded changes and `state` of one press (our recorder never writes that): the recorded change wins, and the replay logs the key.</summary>
    public static List<string> Conflicts(IReadOnlyList<FieldChange>? state, IReadOnlyList<FieldChange>? changes) =>
        (state ?? Array.Empty<FieldChange>()).Where(c => (changes ?? Array.Empty<FieldChange>()).Any(x => string.Equals(DialogFieldsCore.IdentOf(x), DialogFieldsCore.IdentOf(c), StringComparison.Ordinal))).Select(c => c.Key).Distinct().ToList();

    /// <summary>When the selections are looked at: before the recorded changes are applied, and once more right before the button is pressed (or OK / Cancel is).</summary>
    public enum Moment { BeforeChanges, BeforePress }

    /// <summary>What to do with one selection: <c>Same</c> (nothing, no message), <c>Set</c>, <c>ControlMissing</c> (no such control is showing: noted), <c>Disabled</c> (it differs but the control is disabled: noted, not set).</summary>
    public enum PutBackKind { Same, Set, ControlMissing, Disabled }

    public static PutBackKind Decide(bool controlFound, bool enabled, bool same) =>
        !controlFound ? PutBackKind.ControlMissing : same ? PutBackKind.Same : !enabled ? PutBackKind.Disabled : PutBackKind.Set;

    /// <summary>Does a failed set mean the item is not there ("no item X under A in the tree", "no item "X" in the list", "no entry "X" in the list")? Then it is noted and the test goes on. Any other
    /// reason (the control and the item are there and setting did not work) stops for a person, as a recorded change that cannot be set does.</summary>
    public static bool IsMissingItem(string error) =>
        error.StartsWith("no item ", StringComparison.Ordinal) || error.StartsWith("no entry ", StringComparison.Ordinal);

    /// <summary>The words for one selection put back: <c>put back the recorded selection: Catalog = "Parts › Bolts" (the dialog showed "Parts › Beds")</c>. <paramref name="shown"/> empty: "nothing selected".</summary>
    public static string PutBack(string label, string recorded, string shown) =>
        $"put back the recorded selection: {label} = \"{recorded}\" (the dialog showed {Showing(shown)})";

    static string Showing(string shown) => shown.Length == 0 ? "nothing selected" : "\"" + shown + "\"";

    /// <summary>The note for a selection that was not put back while the test goes on: the control is not in the dialog, the item is not there, the control is disabled.</summary>
    public static string NotPutBack(PutBackKind why, bool itemMissing, string kind, string label, string recorded, string shown) =>
        why == PutBackKind.Disabled ? $"the recorded selection was not put back: {label} is disabled (the dialog shows {Showing(shown)})"
        : why == PutBackKind.ControlMissing || !itemMissing ? $"the recorded selection could not be put back: {label} was not found in the dialog"
        : $"the recorded selection could not be put back: {label} = \"{recorded}\" is not in the {(kind == "tree" ? "tree" : "list")} (the dialog shows {Showing(shown)})";

    /// <summary>The message when the control and the item are there and setting the selection still failed (the replay stops for a person).</summary>
    public static string PutBackFailed(string label, string recorded, string error) =>
        $"could not put back the recorded selection {label} = \"{recorded}\": {error}";

    /// <summary>The note for the fields that differ from the recording and were left as they are; null when none. At most <see cref="MaxNamed"/> names, then "and N more".</summary>
    public static string? DifferNote(IReadOnlyList<string> labels, bool closing)
    {
        if (labels.Count == 0) return null;
        var shown = string.Join(", ", labels.Take(MaxNamed).Select(n => "\"" + (n.Length == 0 ? "(unnamed)" : n) + "\""));
        var more = labels.Count > MaxNamed ? $" and {labels.Count - MaxNamed} more" : "";
        return $"differ from the recording at {(closing ? "the close" : "the press")} and were left as they are: {shown}{more}";
    }

    /// <summary>"a", "a and b", "a, b and c".</summary>
    public static string And(IReadOnlyList<string> parts) =>
        parts.Count <= 1 ? string.Concat(parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    /// <summary>The words for a document, one per tab the selections sit on (a selection is worded under its own tab): <c>With `Parts › Bolts` selected in **Catalog** and `Bolt M6` selected in **Rows**</c>.
    /// Three or more read "X, Y and Z". Empty when the click has none. Only what was showing is in `state`, so only that is worded.</summary>
    public static List<(string Tab, string Text)> Selected(IReadOnlyList<FieldChange> state, IReadOnlyList<FieldChange>? changes, Func<string, string> value, Func<FieldChange, string> field)
    {
        var runs = new List<(string Tab, List<string> Parts)>();
        foreach (var c in Selections(state, changes))
        {
            string? part = null;
            if (c.Kind == ListSelection.Kind)
            {
                var names = ListSelection.ItemsOf(c).OrderBy(i => i.Row).Select(ListSelection.Label).ToList();
                if (names.Count > 0) part = $"{And(names.Select(value).ToList())} selected in {field(c)}";
            }
            else part = $"{value(c.After)} selected in {field(c)}";
            if (part == null) continue;
            if (runs.Count > 0 && runs[^1].Tab == c.Tab) runs[^1].Parts.Add(part); else runs.Add((c.Tab, new List<string> { part }));
        }
        return runs.Select(r => (r.Tab, "With " + And(r.Parts))).ToList();
    }
}
