namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project). What a regression test changes in the steps of its recording before they run.

/// <summary>Changes to the steps of a recording for a regression test. Each throws <see cref="InvalidOperationException"/> with a sentence for the person when the recording does not have what is asked for: a test never runs
/// something else than it names.</summary>
public static class RegressionPlan
{
    /// <summary>One ribbon button of the recording: its click, the dialogs that follow it and the checkpoints right after those. The button must be in the recording exactly once.</summary>
    public static List<Step> OnlyButton(IReadOnlyList<Step> steps, string itemId)
    {
        var first = IndexOf(steps, itemId);
        var end = first + 1;
        while (end < steps.Count && steps[end].Kind == "dialog") end++;
        while (end < steps.Count && steps[end].Kind == "mark") end++;
        return steps.Skip(first).Take(end - first).ToList();
    }

    static int IndexOf(IReadOnlyList<Step> steps, string itemId)
    {
        var found = Enumerable.Range(0, steps.Count).Where(i => steps[i].Kind == "ribbon" && string.Equals(steps[i].ItemId, itemId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count != 1) throw new InvalidOperationException($"the recording has {found.Count} clicks on the ribbon button '{itemId}'; it must have exactly one");
        return found[0];
    }

    /// <summary>Says which button closes a dialog whose recording does not (the recorder saw no press): the one dialog that follows the click on <paramref name="itemId"/>. Refused when the recording knows how it closed, or has values or presses.</summary>
    public static void CloseDialogWith(IReadOnlyList<Step> steps, string itemId, string title, string button)
    {
        if (string.IsNullOrWhiteSpace(button)) throw new InvalidOperationException("a button is needed to close the dialog with");
        var at = IndexOf(steps, itemId) + 1;
        if (at >= steps.Count || steps[at].Kind != "dialog" || (at + 1 < steps.Count && steps[at + 1].Kind == "dialog"))
            throw new InvalidOperationException($"the recording does not have exactly one dialog after the ribbon button '{itemId}'");
        var d = steps[at];
        if (!string.Equals(d.DialogTitle, title, StringComparison.Ordinal)) throw new InvalidOperationException($"the dialog after the ribbon button '{itemId}' is \"{d.DialogTitle}\", not \"{title}\"");
        if (d.ClosedWith != null || d.Clicks.Count > 0 || d.Values is { Count: > 0 }) throw new InvalidOperationException($"the recording already says what is done in the dialog \"{title}\"");
        d.Clicks.Add(new DialogClick { Button = button });
        d.ClosedWith = "click";   // the last press closes it
    }

    /// <summary>Replaces recorded dialog and palette values: the key is a field's label (or its key in the recording). Every field of that name changes. A name the recording never fills in is an error.</summary>
    public static void SetValues(IReadOnlyList<Step> steps, IEnumerable<KeyValuePair<string, string>> values)
    {
        foreach (var v in values)
        {
            var hits = 0;
            void InDialog(Step s)
            {
                if (s.Values != null) Change(s.Values);
                foreach (var c in s.Clicks) { Change(c.Values); foreach (var n in c.Nested) InDialog(n); }
            }
            void Change(List<FieldChange> list)
            {
                for (var i = 0; i < list.Count; i++)
                {
                    if (!Same(list[i].Label, v.Key) && !Same(list[i].Key, v.Key)) continue;
                    list[i] = list[i] with { After = v.Value };
                    hits++;
                }
            }
            foreach (var s in steps) InDialog(s);
            if (hits == 0) throw new InvalidOperationException($"the recording does not fill in a field named \"{v.Key}\"");
        }
    }

    static bool Same(string a, string b) => string.Equals(a.Trim().TrimEnd(':'), b.Trim().TrimEnd(':'), StringComparison.OrdinalIgnoreCase);

    /// <summary>The names in <paramref name="required"/> that are no checkpoint of the steps. A renamed checkpoint must not make a test's code silently not run.</summary>
    public static List<string> MissingCheckpoints(IReadOnlyList<Step> steps, IEnumerable<string> required) =>
        required.Where(r => !steps.Any(s => s.Kind == "mark" && string.Equals((s.Note ?? "").Trim(), r.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();

    /// <summary>The recorded dialog steps the open message box could be: the step that is next, the one after it (a chain), and every dialog their buttons opened.</summary>
    public static IEnumerable<Step> DialogsAround(IReadOnlyList<Step> steps, int at)
    {
        for (var i = Math.Max(0, at); i <= at + 1 && i < steps.Count; i++)
        {
            if (steps[i].Kind != "dialog") yield break;
            foreach (var d in WithNested(steps[i])) yield return d;
        }
    }

    static IEnumerable<Step> WithNested(Step d)
    {
        yield return d;
        foreach (var c in d.Clicks) foreach (var n in c.Nested) foreach (var x in WithNested(n)) yield return x;
    }
}
