using System.Text;

namespace Retrace.Core;

// NO Win32 and NO AutoCAD references in this file (linked into the engine test project).
// RETRACESTEP at a recorded dialog: a live checklist of what to select, set and press, built from the recording's segments (DialogSegments.Of). The AutoCAD side only reads the open dialog
// (a second DialogWatch, reading) and feeds this class what it sees: the fields now (Live), the presses (Pressed), a dialog a press opens (NestedOpened / NestedClosed) and the close (Closed).
// This class never touches the dialog; every rule (what a part holds, whether the dialog has it now, where the list goes next, every word) is here so it can be tested without AutoCAD.

/// <summary>A press the person made, as the dialog watch saw it: the kind ("click", "dblclick", "toolbar"), the button's text (a tree item's text for a double-click), the item path and the tree's label (double-click),
/// a context menu choice; and what tells two buttons of one text apart: <see cref="Index"/> (which of the enabled buttons with that text), <see cref="Tab"/>, <see cref="Tree"/> (the key of the tree of a double-click), <see cref="Id"/> (the command id of a toolbar button).</summary>
public sealed record GuidePress(string Kind, string Button, string Path = "", string TreeLabel = "", MenuChoice? Menu = null, int Index = 0, string Tab = "", string Tree = "", int Id = 0, bool OnTab = false)
{
    /// <summary>"press Add" / "double-click A › B in Tree" / the menu choice.</summary>
    public string Phrase => Menu != null ? Menu.Phrase() : DialogClickKinds.Phrase(Kind, Button, Path, TreeLabel);
}

/// <summary>Does the live dialog have a recorded value? The same matching of a recorded field to a live one (<see cref="FillMatcher.Match"/>, a group of values together, with the used-once rule) and the same comparison
/// (<see cref="FillMatcher.Satisfied"/>) the unattended replay uses.</summary>
public static class GuideLive
{
    /// <summary>The dialog at a press or at the close as fields: the changed ones with the value they have now, and the others (`state`).</summary>
    public static List<DialogField> Fields(IEnumerable<FieldChange> changes, IEnumerable<DialogField>? state) =>
        changes.Select(c => new DialogField(c.Key, c.Label, c.Kind, c.After, c.Tab, c.Items, c.Place)).Concat(state ?? Array.Empty<DialogField>()).Where(f => f.Kind != TreeChecks.Kind).ToList();

    /// <summary>The answer for one recorded value: <see cref="Known"/> false when the guide cannot tell (a tick of a tree item, a list view whose selection was not stored); <see cref="Found"/> false when no live field matches
    /// (the control is not there, or it sits on a tab page that is not showing); <see cref="Same"/> when the live value is the recorded one; <see cref="Shown"/> what the dialog shows.</summary>
    public readonly record struct Check(bool Known, bool Found, bool Same, string Shown)
    {
        public static readonly Check Unknown = new(false, false, false, "");
    }

    /// <summary>The live fields as the matcher takes them, made once per read.</summary>
    public sealed class View
    {
        public readonly List<DialogField> Fields;
        public readonly List<LiveField> Live;
        /// <summary>Do places decide strictly (the recording saw boxes of the dialog made or destroyed)? Otherwise a field keyed by count with no box at its place is matched by count, as the replay does.</summary>
        public bool Strict { get; set; } = true;
        /// <summary>The recorded fields of the part (values, selections and `state`): the layout the matcher confirms a scale and the count fallback against.</summary>
        public IReadOnlyList<FieldChange>? Layout { get; set; }
        public View(List<DialogField> fields) { Fields = fields; Live = fields.Select(LiveField.Of).ToList(); }
    }

    /// <summary>One recorded value against the dialog (for a single value; a group goes through <see cref="OfMany"/>).</summary>
    public static Check Of(FieldChange recorded, IReadOnlyList<DialogField> live) => OfMany(new[] { recorded }, new View(live.ToList()))[0];

    /// <summary>A group of recorded values (a segment's selections, its values, its others) against the dialog, matched together the way the replay matches a segment (<see cref="FillMatcher.Match"/>: two fields with the same
    /// label are two live fields, a live field is used once).</summary>
    public static Check[] OfMany(IReadOnlyList<FieldChange> recorded, View view)
    {
        var result = new Check[recorded.Count];
        if (recorded.Count == 0) return result;
        var at = FillMatcher.Match(recorded, view.Live, view.Strict, null, view.Layout);
        for (int i = 0; i < recorded.Count; i++)
        {
            var rec = recorded[i];
            if (TreeChecks.Is(rec.Kind) || (rec.Kind == ListSelection.Kind && ListSelection.IsNotRecorded(rec.After))) { result[i] = Check.Unknown; continue; }
            if (at[i] < 0) { result[i] = new Check(true, false, false, ""); continue; }
            var f = view.Fields[at[i]];
            if (rec.Kind == ListSelection.Kind)
            {
                if (f.Items == null && ListSelection.IsNotRecorded(f.Value)) { result[i] = new Check(false, true, false, ""); continue; }   // the live read failed: nothing to say
                var items = f.Items ?? ListSelection.Parse(f.Value);
                result[i] = new Check(true, true, FillMatcher.Satisfied(rec, ListSelection.Key(items)), items.Count == 0 ? "nothing selected" : ListSelection.Format(items));
            }
            else result[i] = new Check(true, true, FillMatcher.Satisfied(rec, f.Value), ShownText(rec, f.Value));
        }
        return result;
    }

    /// <summary>What a live value is called in "(now: ...)".</summary>
    public static string ShownText(FieldChange recorded, string value) => recorded.Kind switch
    {
        "check" => value switch { "on" => "ticked", "off" => "unticked", _ => value },
        "radio" => value switch { "on" => "chosen", "off" => "not chosen", "" => "none chosen", _ => value },
        "tree" or "list" => value.Length == 0 ? "nothing selected" : value,
        _ => value.Length == 0 ? "empty" : value,
    };

    /// <summary>What the recording has, in the words of <see cref="ShownText"/>.</summary>
    public static string ExpectedText(FieldChange c) => c.Kind switch
    {
        ListSelection.Kind => ListSelection.IsNotRecorded(c.After) ? c.After : (ListSelection.Format(ListSelection.ItemsOf(c)) is { Length: > 0 } s ? s : "nothing selected"),
        "check" or "tree" or "list" => ShownText(c, c.After),
        "radio" => c.After == "on" ? c.Label : ShownText(c, c.After),
        _ => ShownText(c, c.After),
    };
}

/// <summary>One line of the checklist. Kind: select | set | press | close.</summary>
public sealed class GuideItem
{
    public string Kind = "";
    public string Text = "";
    public FieldChange? Change;
    public GuideMark Mark = GuideMark.Todo;
    /// <summary>What the dialog shows instead (a line of the current part that is not done), or "not showing"; null when there is nothing to add.</summary>
    public string? Now;
    /// <summary>A press that is a context menu choice.</summary>
    public bool Menu;
    public bool IsValue => Kind is "select" or "set";
}

/// <summary>Later: a part that is not current (no mark). Done: it is as recorded (the current part's live mark, or a part before it). Todo: still to do.</summary>
public enum GuideMark { Later, Done, Todo }

/// <summary>What closing the dialog came to: the warnings of the whole dialog (what differed at a press, parts left undone, closed another way than recorded).</summary>
public sealed record GuideEnd(IReadOnlyList<string> Warnings)
{
    /// <summary>The result line's message: null when nothing differed.</summary>
    public string? Message => Warnings.Count == 0 ? null : string.Join("; ", Warnings);
}

/// <summary>The live checklist of one recorded dialog (and of the nested dialogs its presses open).</summary>
public sealed class StepGuide
{
    public const string Done = "✓ ", Todo = "→ ", Later = "· ", Warn = "! ";
    /// <summary>More finished parts than this are shown as "N parts done".</summary>
    public const int MaxFinishedLines = 4;

    sealed class Run
    {
        public Step Step = null!;
        public string Title = "";
        public List<DialogSegment> Segs = new();
        public List<List<GuideItem>> Items = new();
        public int Current;
        public bool NotInRecording;
        public int Pending = -1;                         // the part whose press may have opened the dialogs announced next: kept until the next press
        public readonly HashSet<Step> Used = new();      // nested dialog steps taken
        public readonly HashSet<int> Skipped = new();    // menu parts the list moved past without seeing the choice
        public readonly Dictionary<int, List<string>> PartWarnings = new();   // the warnings that belong to a finished part
        public string? OthersNote;
        public bool LastCloses;
        public string Out = "";                          // a press that was not the recorded one: said until the next right one
    }

    readonly List<Run> _runs = new();
    readonly List<string> _warnings = new();
    readonly HashSet<string> _warnedAt = new();   // "Label = shown (the recording: x)" already warned at a press: not again at the close
    int _said;                    // warnings already announced
    string _announcedPart = "";
    string _announcedOut = "";
    bool _announcedUnreadable;

    /// <summary>The dialog cannot be read live (a kind of dialog or control the recorder does not read): the list is shown from the recording without marks.</summary>
    public bool CannotRead { get; set; }

    /// <summary>The guide can see a context menu choice in this dialog. False (a WPF dialog): a menu part says so and the list moves on at the next recorded press.</summary>
    public bool MenusFollowed { get; set; } = true;

    /// <summary>The dialog's window is hidden now (it waits for a pick in the drawing, or is about to be over): the list says so and stays.</summary>
    public bool Hidden { get; set; }

    /// <summary>The guide can see the presses in this dialog. False (a WPF dialog while a recording runs): the list says so, stays where it is, and the close never counts parts as left undone.</summary>
    public bool PressesFollowed { get; set; } = true;

    /// <summary>After <see cref="Text"/>: the line (0-based) where the current part starts, for a window that scrolls.</summary>
    public int CurrentLine { get; private set; }

    public string Title => _runs[0].Title;

    public StepGuide(Step dialog) { _runs.Add(MakeRun(dialog)); }

    static Run MakeRun(Step step)
    {
        var run = new Run { Step = step, Title = step.DialogTitle?.Trim() ?? "" };
        var cancel = step.ClosedWith == "cancel";
        var segs = DialogSegments.Of(step, closingValues: !cancel);
        run.LastCloses = DialogSegments.LastClickCloses(step);
        var last = segs[^1];
        if (run.LastCloses && last.Values.Count == 0) segs.RemoveAt(segs.Count - 1);   // the last click closes it: nothing more to do after it (what `state` held at that close is what the click had)
        run.Segs = segs;
        foreach (var seg in segs) run.Items.Add(ItemsOf(seg, step));
        return run;
    }

    static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
    static string Low(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];

    static string CloseWord(Step step) => step.ClosedWith == "cancel" ? "Cancel" : "OK";

    static List<GuideItem> ItemsOf(DialogSegment seg, Step step)
    {
        var rows = new List<(string Tab, string Phrase, GuideItem Item)>();
        foreach (var s in seg.Selections)
        {
            var d = s.Kind == "list" && s.After.Length > 0 ? $"Select {s.After} in {s.Shown}" : DialogFieldsCore.Describe(s);
            if (d != null) rows.Add((FillMatcher.TabOfChange(s), Low(d), new GuideItem { Kind = "select", Change = s }));
        }
        foreach (var v in seg.Values)
            if (DialogFieldsCore.Describe(v) is { } d) rows.Add((FillMatcher.TabOfChange(v), Low(d), new GuideItem { Kind = "set", Change = v }));
        if (seg.Button != null) rows.Add((seg.Tab, seg.Phrase, new GuideItem { Kind = "press", Menu = seg.Menu != null }));
        var texts = TabWording.Phrases(rows.Select(r => (r.Tab, r.Phrase)));
        var items = new List<GuideItem>();
        for (int i = 0; i < rows.Count; i++) { rows[i].Item.Text = Cap(texts[i]); items.Add(rows[i].Item); }
        if (seg.Button == null)
            items.Add(new GuideItem { Kind = "close", Text = step.ClosedWith == null && step.Clicks.Count > 0 ? "Close the dialog" : $"Close it with {CloseWord(step)}" });
        return items;
    }

    Run Top => _runs[^1];

    // ---- the text -------------------------------------------------------------------------------------------------------

    /// <summary>The heading after "Step n/m: ": the dialog and the part the list is at.</summary>
    public string Head()
    {
        var run = Top;
        var name = run.Title.Length == 0 ? "dialog" : $"dialog \"{run.Title}\"";
        if (run.NotInRecording) return $"{name} (not in the recording)";
        var n = Math.Max(1, run.Segs.Count);
        var head = run.Segs.Count <= 1 ? name : $"{name}, part {Math.Min(run.Current + 1, n)} of {n}";
        // boxes the recording names by the noun alone: said once, here
        return run.Segs.Any(g => g.Values.Any(FieldWords.NeedsNoPlaceNote)) ? $"{head} ({FieldWords.NoPlaceNote})" : head;
    }

    /// <summary>"Pressed Add" / "Double-clicked A › B in Tree": the line of a finished part.</summary>
    static string FinishedLine(DialogSegment seg) => Cap(Past(seg.Phrase));

    /// <summary>The checklist, top to bottom: a line per finished part (with its warnings), the current part in full with live marks, the wrong-press line, every later part in one line, the other fields that differ.</summary>
    public string Text()
    {
        var run = Top;
        var lines = new List<string>();
        CurrentLine = 0;
        if (_runs.Count > 1) lines.Add($"Nested dialog \"{run.Title}\" (opened from \"{_runs[^2].Title}\"):");
        if (run.NotInRecording)
        {
            lines.Add(Warn + $"this dialog is not in the recording: \"{run.Title}\"");
            lines.Add("Close it; the checklist of the dialog under it comes back.");
            return string.Join("\n", lines);
        }
        if (SaysUnreadable(run)) lines.Add("This dialog cannot be read live: the list is from the recording, without marks");
        if (Hidden) lines.Add("The dialog is hidden: it waits for a pick in the drawing, and comes back");
        if (!PressesFollowed) lines.Add("Presses in this dialog are not followed while a recording runs: do the parts in order");
        // finished parts: one line each (nothing else of them), their warnings right under; many of them: a count, then only the warnings
        int fin = Math.Min(run.Current, run.Segs.Count);
        int notSeen = Enumerable.Range(0, fin).Count(run.Skipped.Contains);
        if (fin > MaxFinishedLines)
        {
            // a tick only for what the guide followed; the menu choices it did not see are said apart
            if (fin - notSeen > 0) lines.Add(Done + $"{fin - notSeen} parts done");
            if (notSeen > 0) lines.Add(Later + $"{notSeen} menu {(notSeen == 1 ? "choice" : "choices")} not seen");
        }
        for (int p = 0; p < fin; p++)
        {
            if (fin <= MaxFinishedLines) lines.Add(run.Skipped.Contains(p) ? Later + $"{Cap(run.Segs[p].Phrase)} (a menu choice Retrace did not see)" : Done + FinishedLine(run.Segs[p]));
            if (run.PartWarnings.TryGetValue(p, out var ws)) foreach (var w in ws) lines.Add(Warn + w);
        }
        CurrentLine = lines.Count;
        if (run.Current < run.Items.Count)
        {
            int partStart = lines.Count;
            foreach (var it in run.Items[run.Current]) lines.Add(ItemLine(it, run.Segs[run.Current]));
            // a long part scrolls to its first line still to do (one done line above it for context), so what the person does next is in view
            for (int k = partStart; k < lines.Count; k++)
                if (lines[k].StartsWith(Todo, StringComparison.Ordinal)) { CurrentLine = Math.Max(partStart, k - 1); break; }
        }
        else lines.Add(Todo + "Close it");
        if (run.Out.Length > 0) lines.Add(Warn + run.Out);
        // every later part in one line: its presses and the close only
        var later = new List<string>();
        for (int p = run.Current + 1; p < run.Items.Count; p++)
            foreach (var it in run.Items[p]) if (it.Kind is "press" or "close") later.Add(Low(it.Text));
        if (later.Count > 0) lines.Add(Later + "Then: " + string.Join(", ", later));
        if (run.OthersNote != null) lines.Add(run.OthersNote);
        return string.Join("\n", lines);
    }

    /// <summary>The "cannot be read live" line: only where there is something to mark (a message box has no field to read, and says nothing).</summary>
    bool SaysUnreadable(Run run) => CannotRead && !run.NotInRecording && run.Items.Any(p => p.Any(i => i.IsValue));

    /// <summary>Can the guide see this part's menu choice? Only where menus are followed in this dialog, and never a WPF menu (a WPF control hosted in a WinForms dialog has one; the guide's menu watch does not listen to WPF).</summary>
    bool SeesMenu(DialogSegment seg) => MenusFollowed && seg.Menu is { Kind: not "wpf" };

    string ItemLine(GuideItem it, DialogSegment seg)
    {
        // the current part's lines carry the live mark; a line with nothing to compare (a press, the close) is still to do
        var m = it.IsValue && !CannotRead ? it.Mark : GuideMark.Todo;
        var s = (m == GuideMark.Done ? Done : Todo) + it.Text;
        if (!CannotRead && it.IsValue && it.Mark == GuideMark.Todo && it.Now != null) s += $" (now: {it.Now})";
        if (it.Menu && !SeesMenu(seg)) s += " (Retrace cannot see a menu choice in this dialog: go on with the next press)";
        return s;
    }

    // ---- live marks -----------------------------------------------------------------------------------------------------

    /// <summary>The checks of a part's selections, then its values, each group matched together (as the replay does); the items parallel the checks.</summary>
    static List<(GuideItem Item, GuideLive.Check Check)> CheckPart(Run run, int part, GuideLive.View view)
    {
        // matched as the replay matches a segment: the WHOLE lists of the segment (also what is not worded, a dropped radio "off"), each group together, so the used-once rule agrees with the filler; only the items shown are returned
        var result = new List<(GuideItem, GuideLive.Check)>();
        var seg = run.Segs[part];
        view.Strict = seg.Rebuilt; view.Layout = seg.Values.Concat(seg.Selections).Concat(seg.Others).ToList();
        foreach (var (kind, list) in new[] { ("select", seg.Selections), ("set", seg.Values) })
        {
            var all = list.ToList();
            var checks = GuideLive.OfMany(all, view);
            foreach (var item in run.Items[part].Where(i => i.Kind == kind))
            {
                var at = all.FindIndex(c => ReferenceEquals(c, item.Change));
                if (at >= 0) result.Add((item, checks[at]));
            }
        }
        return result;
    }

    /// <summary>The dialog as it is now (every field of the latest read); null when nothing could be read. Sets the marks of the current part and the line naming the other fields that differ.</summary>
    public void Live(List<DialogField>? fields)
    {
        var run = Top;
        if (run.NotInRecording || run.Current >= run.Items.Count) return;
        var seg = run.Segs[run.Current];
        run.OthersNote = null;
        if (fields == null || CannotRead)
        {
            foreach (var it in run.Items[run.Current]) if (it.IsValue) { it.Mark = GuideMark.Todo; it.Now = null; }
            return;
        }
        var view = new GuideLive.View(fields);   // once per read
        foreach (var (it, c) in CheckPart(run, run.Current, view))
        {
            if (!c.Known) { it.Mark = GuideMark.Todo; it.Now = null; }
            else if (!c.Found) { it.Mark = GuideMark.Todo; it.Now = "not showing"; }
            else if (c.Same) { it.Mark = GuideMark.Done; it.Now = null; }
            else { it.Mark = GuideMark.Todo; it.Now = c.Shown; }
        }
        run.OthersNote = OthersNote(seg.Others, view);
    }

    /// <summary>"Other fields differ from the recording now (information only): "Rows", "Name" and 2 more", or null.</summary>
    static string? OthersNote(IReadOnlyList<FieldChange> others, GuideLive.View view)
    {
        var names = new List<string>();
        var checks = GuideLive.OfMany(others, view);
        for (int i = 0; i < others.Count; i++)
        {
            var c = checks[i];
            if (c.Known && c.Found && !c.Same) names.Add(others[i].Shown.Length == 0 ? "(unnamed)" : others[i].Shown);
        }
        if (names.Count == 0) return null;
        var shown = string.Join(", ", names.Take(DialogState.MaxNamed).Select(n => "\"" + n + "\""));
        var more = names.Count > DialogState.MaxNamed ? $" and {names.Count - DialogState.MaxNamed} more" : "";
        return $"Other fields differ from the recording now (information only): {shown}{more}";
    }

    // ---- presses ----------------------------------------------------------------------------------------------------------

    /// <summary>Is the press the one the recorded part has? A button is told by its text, which of the buttons with that text it is, and its tab; a double-click by its tree and item path; a toolbar button by its command id;
    /// a menu choice by its words. A detail one side does not have (an older recording) is not compared.</summary>
    internal static bool Same(DialogSegment seg, GuidePress p)
    {
        if (seg.Button == null) return false;
        if (seg.Menu != null || p.Menu != null) return seg.Menu != null && p.Menu != null && SameMenu(seg.Menu, p.Menu);
        if (seg.Kind != p.Kind) return false;
        // the tab is part of a button's identity only when the live button sits on a tab page (OnTab); a button outside the tabs (Apply) is recorded and read with the tab that was showing, a toolbar button and a menu choice likewise: those tabs say nothing
        if (p.OnTab && p.Kind == DialogClickKinds.Click && seg.Tab.Length > 0 && p.Tab.Length > 0 && !TabPath.Same(seg.Tab, p.Tab)) return false;
        if (seg.Kind == DialogClickKinds.DoubleClick)
            return TreePath.Same(seg.Path, p.Path) && (seg.Tree.Length == 0 || p.Tree.Length == 0 || seg.Tree == p.Tree);
        if (seg.Kind == DialogClickKinds.Toolbar && seg.ButtonId != 0 && p.Id != 0) return seg.ButtonId == p.Id;
        if (!string.Equals(DialogFieldsCore.CleanLabel(seg.Button), DialogFieldsCore.CleanLabel(p.Button), StringComparison.OrdinalIgnoreCase)) return false;
        return seg.ButtonIndex <= 0 || p.Index <= 0 || seg.ButtonIndex == p.Index;
    }

    /// <summary>The same menu choice: the same items chosen (<see cref="MenuText.Clean"/>, case ignored) in a menu opened on the same control (its key or its label; a side that names none is not compared).
    /// What was right-clicked and what was selected are data of the drawing or the list (a row with another name, another set of rows): they do not make it another choice; <see cref="Pressed"/> says them as a warning.</summary>
    internal static bool SameMenu(MenuChoice a, MenuChoice b)
    {
        if (a.Path.Count != b.Path.Count) return false;
        for (int i = 0; i < a.Path.Count; i++)
            if (!string.Equals(MenuText.Clean(a.Path[i]), MenuText.Clean(b.Path[i]), StringComparison.OrdinalIgnoreCase)) return false;
        if (a.TargetKind.Length > 0 && b.TargetKind.Length > 0 && a.TargetKind != b.TargetKind) return false;
        bool keys = a.Target.Length > 0 && b.Target.Length > 0, labels = a.TargetLabel.Length > 0 && b.TargetLabel.Length > 0;
        if (!keys && !labels) return true;
        if (keys && a.Target == b.Target) return true;
        // other keys: the label decides (an id that changed since the recording), unless the label is shared by several controls ("label:Files#2": the key is then what tells them apart)
        if (keys && (NumberedLabelKey(a.Target) || NumberedLabelKey(b.Target))) return false;
        return labels && string.Equals(DialogFieldsCore.CleanLabel(a.TargetLabel), DialogFieldsCore.CleanLabel(b.TargetLabel), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"label:Files#2": the key of one of several controls with the same label.</summary>
    static bool NumberedLabelKey(string key)
    {
        if (!key.StartsWith("label:", StringComparison.Ordinal)) return false;
        int hash = key.LastIndexOf('#');
        return hash > 0 && hash < key.Length - 1 && key.Skip(hash + 1).All(char.IsDigit);
    }

    /// <summary>The choice the person made, for the comparison with the recorded one: in the recording's spelling of the menu items (mnemonics, the ellipsis), and without the details the recording does not have
    /// (an older recording has no selection; one with no item says nothing about empty space or the header).</summary>
    static MenuChoice Comparable(MenuChoice made, MenuChoice recorded)
    {
        made = made with { Path = recorded.Path };
        if (recorded.Selection == null) made = made with { Selection = null, SelectionTruncated = false };
        if (recorded.Item.Length == 0 && !recorded.NoItem && !recorded.OnHeader) made = made with { NoItem = false, OnHeader = false };
        return made;
    }

    static string Past(string phrase) =>
        phrase.StartsWith("press ", StringComparison.Ordinal) ? "pressed " + phrase[6..]
        : phrase.StartsWith("double-click ", StringComparison.Ordinal) ? "double-clicked " + phrase[13..] : phrase;
    static string Present(string phrase) =>
        phrase.StartsWith("press ", StringComparison.Ordinal) ? "presses " + phrase[6..]
        : phrase.StartsWith("double-click ", StringComparison.Ordinal) ? "double-clicks " + phrase[13..] : "does: " + phrase;

    void AddWarning(Run run, int part, string text)
    {
        if (!run.PartWarnings.TryGetValue(part, out var list)) run.PartWarnings[part] = list = new List<string>();
        list.Add(text);
        _warnings.Add(text);
    }

    /// <summary>A press in the open dialog; <paramref name="fields"/> is the dialog as it was at that press (<see cref="GuideLive.Fields"/>), null when it could not be read.</summary>
    public void Pressed(GuidePress press, List<DialogField>? fields)
    {
        var run = Top;
        if (run.NotInRecording) return;
        run.Pending = -1;   // every press, right or wrong, ends the one before: a dialog it opens is its own
        if (run.Current >= run.Segs.Count || run.Segs[run.Current].Button == null)
        {
            run.Out =$"You {Past(press.Phrase)}; the recording closes the dialog here";
            return;
        }
        var seg = run.Segs[run.Current];
        if (!Same(seg, press))
        {
            // a menu choice the guide cannot see (a dialog whose menus it does not follow): the next recorded press shows it was made. Where menus are followed it is a wrong press like any other
            if (seg.Menu != null && !SeesMenu(seg) && run.Current + 1 < run.Segs.Count && Same(run.Segs[run.Current + 1], press)) { run.Skipped.Add(run.Current); run.Current++; seg = run.Segs[run.Current]; }
            else
            {
                var you = Past(press.Phrase);
                var rec = Present(seg.Phrase);
                // the same text on another page or another button of that text: say which one
                if (press.OnTab && press.Kind == DialogClickKinds.Click && press.Tab.Length > 0 && seg.Tab.Length > 0 && !TabPath.Same(press.Tab, seg.Tab)) { you += $" on the {press.Tab} tab"; rec += $" on the {seg.Tab} tab"; }
                else if (press.Index > 0 && seg.ButtonIndex > 0 && press.Index != seg.ButtonIndex) { you += $" (button {press.Index} of that name)"; rec += $" (button {seg.ButtonIndex} of that name)"; }
                run.Out = $"You {you}; the recording {rec} here";
                return;
            }
        }
        run.Out = "";
        int part = run.Current;
        // the right menu choice, made on another item or with another selection than in the recording: followed, and said
        if (seg.Menu != null && press.Menu != null && Comparable(press.Menu, seg.Menu) is var made && made.Phrase() != seg.Menu.Phrase())
            AddWarning(run, part, $"{WarnTitle(run)}the menu choice was made another way: {made.Phrase()} (the recording: {seg.Menu.Phrase()})");
        if (fields != null && !CannotRead)
            foreach (var (it, c) in CheckPart(run, part, new GuideLive.View(fields)))
            {
                if (!c.Known || c.Same) continue;
                var differs = $"{it.Change!.Shown} = {(c.Found ? c.Shown : "(not showing)")} (the recording: {GuideLive.ExpectedText(it.Change)})";
                _warnedAt.Add(WarnTitle(run) + differs);
                AddWarning(run, part, $"{WarnTitle(run)}{seg.Button} was pressed with {differs}");
            }
        run.Pending = part;
        run.Current++;
        run.OthersNote = null;
    }

    string WarnTitle(Run run) => _runs.Count > 1 && ReferenceEquals(run, Top) ? $"\"{run.Title}\": " : "";

    // ---- dialogs a press opens ------------------------------------------------------------------------------------------

    /// <summary>A dialog opened over the open one (a press opened it). When the recording has it under the press, its checklist replaces the list until it closes; else one line says it is not in the recording.
    /// A press can open several dialogs one after the other: the press stays the one they belong to until the next press.</summary>
    public void NestedOpened(string? title)
    {
        var run = Top;
        title = (title ?? "").Trim();
        Step? found = null;
        if (!run.NotInRecording)
        {
            if (run.Pending >= 0 && run.Pending < run.Segs.Count)
                found = run.Segs[run.Pending].Nested.FirstOrDefault(n => !run.Used.Contains(n) && FillMatcher.TitleMatches(n.DialogTitle, title));
            // the dialog of a menu choice the guide did not see: it shows the choice was made
            if (found == null && run.Current < run.Segs.Count && run.Segs[run.Current].Menu != null && !SeesMenu(run.Segs[run.Current])
                && run.Segs[run.Current].Nested.FirstOrDefault(n => !run.Used.Contains(n) && FillMatcher.TitleMatches(n.DialogTitle, title)) is { } viaMenu)
            {
                found = viaMenu; run.Skipped.Add(run.Current); run.Pending = run.Current; run.Current++;
            }
        }
        if (found != null)
        {
            run.Used.Add(found);
            var nested = MakeRun(found);
            if (title.Length > 0) nested.Title = title;
            _runs.Add(nested);
        }
        else _runs.Add(new Run { Title = title, NotInRecording = true, Step = new Step { Kind = "dialog", DialogTitle = title } });
    }

    /// <summary>The dialog a press opened has closed. Its warnings stay in the list of the dialog under it, under the part whose press opened it; the checklist of that dialog comes back.</summary>
    public void NestedClosed(string? closedWith, string? closedBy, List<DialogField>? fields)
    {
        if (_runs.Count < 2) return;
        var run = Top;
        _runs.RemoveAt(_runs.Count - 1);
        var parent = Top;
        int part = parent.Pending >= 0 ? parent.Pending : Math.Max(0, parent.Current - 1);
        foreach (var kv in run.PartWarnings.OrderBy(k => k.Key))
        {
            if (!parent.PartWarnings.TryGetValue(part, out var list)) parent.PartWarnings[part] = list = new List<string>();
            list.AddRange(kv.Value);   // already in _warnings (said when they happened)
        }
        foreach (var w in CloseWarnings(run, true, closedWith, closedBy, fields)) { if (!parent.PartWarnings.TryGetValue(part, out var list)) parent.PartWarnings[part] = list = new List<string>(); list.Add(w); _warnings.Add(w); }
    }

    // ---- the close --------------------------------------------------------------------------------------------------------

    /// <summary>The dialog closed. <paramref name="closedWith"/> as the dialog watch says ("ok", "cancel", "click" or null), <paramref name="closedBy"/> the button of a "click". Everything nested that is still open is closed first.</summary>
    public GuideEnd Closed(string? closedWith, string? closedBy, List<DialogField>? fields)
    {
        while (_runs.Count > 1) NestedClosed(null, null, null);
        foreach (var w in CloseWarnings(_runs[0], false, closedWith, closedBy, fields)) _warnings.Add(w);
        return new GuideEnd(_warnings.ToList());
    }

    List<string> CloseWarnings(Run run, bool nested, string? closedWith, string? closedBy, List<DialogField>? fields)
    {
        var list = new List<string>();
        if (run.NotInRecording) return list;
        var who = nested ? $"\"{run.Title}\": " : "";
        var left = run.Segs.Skip(run.Current).Where(s => s.Button != null).ToList();
        // a press or a menu choice the guide could not see is not "left undone"
        var leftMenu = left.Where(s => !PressesFollowed || (s.Menu != null && !SeesMenu(s))).ToList();
        var leftOther = left.Where(s => PressesFollowed && (s.Menu == null || SeesMenu(s))).ToList();
        if (leftMenu.Count > 0) list.Add($"{who}not followed (Retrace cannot see them in this dialog): {string.Join(", ", leftMenu.Select(s => s.Phrase))}");
        if (leftOther.Count > 0)
        {
            list.Add($"{who}closed with {leftOther.Count} {(leftOther.Count == 1 ? "part" : "parts")} left undone: {string.Join(", ", leftOther.Select(s => s.Phrase))}");
            return list;
        }
        var expectCancel = run.Step.ClosedWith == "cancel";
        var actual = closedWith;
        if (run.LastCloses)
        {
            if (actual is "ok" or "cancel") list.Add($"{who}closed with {(actual == "ok" ? "OK" : "Cancel")} (the recording: the last click closes it)");
            return list;
        }
        if (actual == "cancel" && !expectCancel) list.Add($"{who}closed with Cancel (the recording: {CloseWord(run.Step)})");
        else if (actual == "ok" && expectCancel) list.Add($"{who}closed with OK (the recording: Cancel)");
        else if (actual == "click" && !string.IsNullOrEmpty(closedBy)) list.Add($"{who}closed with {closedBy} (the recording: {CloseWord(run.Step)})");
        if (actual != "cancel" && !expectCancel && fields != null && !CannotRead && run.Current < run.Items.Count)
        {
            // worded by what closed it
            var by = actual == "ok" ? "OK was pressed with" : actual == "click" && !string.IsNullOrEmpty(closedBy) ? $"{closedBy} was pressed with" : "the dialog was closed with";
            foreach (var (it, c) in CheckPart(run, run.Current, new GuideLive.View(fields)))
            {
                if (!c.Known || c.Same) continue;
                var differs = $"{it.Change!.Shown} = {(c.Found ? c.Shown : "(not showing)")} (the recording: {GuideLive.ExpectedText(it.Change)})";
                if (!_warnedAt.Contains(who + differs)) list.Add($"{who}{by} {differs}");   // the same difference was said at a press already
            }
        }
        return list;
    }

    // ---- what goes to the command line and the log ------------------------------------------------------------------------

    /// <summary>The lines to say now: once when the list reaches a part (the part as it stands), once per new warning, once per change of the "not the recorded press" line. Never the same thing twice.</summary>
    public List<string> TakeNews()
    {
        var news = new List<string>();
        var run = Top;
        var key = $"{_runs.Count}|{run.Title}|{run.Current}|{run.NotInRecording}";
        if (key != _announcedPart)
        {
            _announcedPart = key;
            news.Add(PartText());
        }
        if (SaysUnreadable(run) && !_announcedUnreadable) { _announcedUnreadable = true; news.Add("This dialog cannot be read live: the list is from the recording, without marks."); }
        for (; _said < _warnings.Count; _said++) news.Add("WARNING: " + _warnings[_said]);
        if (run.Out != _announcedOut) { _announcedOut = run.Out; if (run.Out.Length > 0) news.Add(run.Out); }
        return news;
    }

    /// <summary>The current part: "Dialog "Items", part 2 of 3:" and its lines.</summary>
    string PartText()
    {
        var run = Top;
        var sb = new StringBuilder();
        sb.Append(_runs.Count > 1 ? "Nested " : "").Append(Cap(Head())).Append(":\n");
        if (run.NotInRecording) { sb.Append("  this dialog is not in the recording: \"").Append(run.Title).Append('"'); return sb.ToString(); }
        if (run.Current >= run.Items.Count) { sb.Append("  nothing left to do: close it"); return sb.ToString(); }
        foreach (var it in run.Items[run.Current])
            sb.Append("  ").Append(ItemLine(it, run.Segs[run.Current])).Append('\n');
        return sb.ToString().TrimEnd('\n');
    }

    // ---- before the dialog ------------------------------------------------------------------------------------------------

    /// <summary>The line the step before a dialog gets: a dialog follows and what is to do there, short (the sentence of <see cref="DialogSegments.ManualMessage"/> when it fits, else the title and the count).</summary>
    public static string Preview(Step dialog)
    {
        var title = string.IsNullOrWhiteSpace(dialog.DialogTitle) ? "(untitled dialog)" : dialog.DialogTitle!.Trim();
        var sentence = DialogSegments.ManualMessage(dialog.DialogTitle, null, null, dialog);
        const string opens = "A dialog opens: ";
        if (sentence.Length <= 150 && sentence.StartsWith(opens, StringComparison.Ordinal)) return "A dialog follows: " + sentence[opens.Length..];
        var run = MakeRun(dialog);
        var things = run.Items.SelectMany(x => x).Count(i => i.Kind is "select" or "set" or "press");
        return $"A dialog follows: {title} ({things} {(things == 1 ? "thing" : "things")} to do there).";
    }

    /// <summary>The line for a step whose command opened a dialog with another title than the recording's (or none): which dialog the recording expected.</summary>
    public static string Expected(Step dialog) =>
        string.IsNullOrWhiteSpace(dialog.DialogTitle) ? "The recording expects a dialog here." : $"The recording expects the dialog \"{dialog.DialogTitle!.Trim()}\" here.";
}
