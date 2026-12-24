namespace Retrace.Core;

// NO Win32 and NO AutoCAD references in this file (linked into the engine test project).
// The pure parts of reading a dialog's field values: label matching, radio grouping, keys, before/after diff.

public readonly record struct Box(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>One field of a dialog. Kind: edit | check | radio | combo | list | slider | tree | listview. Value: the text; check "on"/"off"/"mixed"; for a radio group the text of the checked radio;
/// for a tree the texts of the selected item and its parents from the top level down, joined with " › " ("" when nothing is selected: see <see cref="TreePath"/>).</summary>
/// <remarks>Tab: the tab the field sits on (<see cref="TabPath"/>: "Lines", "Fit › Text placement"), "" for a field on no tab and in every dialog without tab controls. In a dialog with tabs the
/// key names the tab too (<c>tab:Lines|id:1001</c>), so two pages that reuse a control id are two fields.</remarks>
/// <remarks>Place: where the field sits on its page (<see cref="FieldPlace"/>); only in a dialog that has a field with no label and no control id of its own (the fallback key <c>label:#203#3</c>), then for every field of it. Window: the handle of the control in the
/// read that made this field (never recorded): the tracker tells a box that was destroyed and created again from the same box.</remarks>
public sealed record DialogField(string Key, string Label, string Kind, string Value, string Tab = "", IReadOnlyList<ListItem>? Items = null, FieldPlace? Place = null, long Window = 0, long PageWindow = 0);

/// <summary>A control as the reader saw it, before grouping and keying.
/// Kind "radio" = a Win32 radio button (value "on"/"off"; consecutive radios form a group), "radio1" = a stand-alone radio (UI Automation).
/// Name: the control's own name where the toolkit has one (WinForms <c>Control.Name</c>): stable between runs, unlike WinForms window ids.
/// Tab: the tab it sits on, "" for none.</summary>
public sealed record RawControl(int Id, string Label, string Kind, string Value, bool GroupStart = false, long Parent = 0, string? Name = null, string Tab = "", IReadOnlyList<ListItem>? Items = null, FieldPlace? Place = null);

/// <summary>One field that changed. Tab: the tab it is on ("" = none or not recorded: a recording from before tabs was read).</summary>
public sealed record FieldChange(string Key, string Label, string Kind, string Before, string After, string Tab = "", IReadOnlyList<ListItem>? Items = null, FieldPlace? Place = null, int Order = 0)
{
    /// <summary>What a person calls the field when it has only the fallback label: "the 2nd box in row 3" (<see cref="FieldWords"/>). Null: the label is its name. Never recorded; made when a recording is read.</summary>
    public string? Words { get; init; }
    /// <summary>The field's name for a person: <see cref="Words"/> when it has them, else its label.</summary>
    public string Shown => Words ?? Label;
    /// <summary>The recorder saw a box of the dialog made or destroyed while the dialog was open (<c>rebuilt</c> of the event): places decide for the count-keyed fields of such a step (see <see cref="FillMatcher.Match"/>).</summary>
    public bool Rebuilt { get; init; }
}

public static class DialogFieldsCore
{
    public const int MaxValueLength = 200;

    /// <summary>Trees and list views are numbered, keyed and matched among their own sort, so a recording from before they were read keys every other field as it did: 1 tree, 2 list view, 0 the rest.
    /// The one place for <see cref="BuildMapped"/>, <see cref="Qualify"/> and <see cref="FillMatcher.Match"/>.</summary>
    public static int SortOf(string kind) => kind == "tree" ? 1 : kind == ListSelection.Kind ? 2 : 0;
    /// <summary>A label directly above its control may be at most this far above it (pixels).</summary>
    public const int AboveReach = 30;
    /// <summary>A label left of its control may be at most this far from it (pixels).</summary>
    public const int LeftReach = 400;

    public static string Clip(string? s)
    {
        s ??= "";
        return s.Length <= MaxValueLength ? s : s[..MaxValueLength];
    }

    /// <summary>Removes mnemonic ampersands ("&amp;&amp;" stays one "&amp;") and a trailing ':'; trims.</summary>
    public static string CleanLabel(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new System.Text.StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '&') { if (i + 1 < s.Length && s[i + 1] == '&') { sb.Append('&'); i++; } continue; }
            sb.Append(s[i]);
        }
        var t = sb.ToString().Trim();
        while (t.EndsWith(':')) t = t[..^1].TrimEnd();
        return t.Replace('\r', ' ').Replace('\n', ' ');
    }

    /// <summary>The label of a control from the static texts around it: the nearest one left of it on the same row (vertical overlap),
    /// else the nearest directly above it (within <see cref="AboveReach"/> px and overlapping it horizontally). Null if none.</summary>
    public static string? FindLabel(Box control, IReadOnlyList<(Box Rect, string Text)> statics)
    {
        string? best = null;
        int bestDist = int.MaxValue;
        foreach (var (r, text) in statics)
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            int overlap = Math.Min(r.Bottom, control.Bottom) - Math.Max(r.Top, control.Top);
            if (overlap <= 0 || r.Right > control.Left + 2) continue;
            int dist = control.Left - r.Right;
            if (dist > LeftReach) continue;
            if (dist < bestDist) { bestDist = dist; best = text; }
        }
        if (best != null) return CleanLabel(best) is { Length: > 0 } l ? l : null;
        bestDist = int.MaxValue;
        foreach (var (r, text) in statics)
        {
            if (string.IsNullOrWhiteSpace(text)) continue;
            int gap = control.Top - r.Bottom;
            if (gap < -2 || gap > AboveReach) continue;
            if (r.Right < control.Left || r.Left > control.Right) continue;
            if (gap < bestDist) { bestDist = gap; best = text; }
        }
        return best == null ? null : CleanLabel(best) is { Length: > 0 } l2 ? l2 : null;
    }

    /// <summary>One change in plain words for the pause message: "Set Rows to 5", "Clear Name", "Tick Snap", "Untick Snap", "Choose Metric", "Select A › B in Parts";
    /// null when it says nothing (a radio that became "off").</summary>
    public static string? Describe(FieldChange c)
    {
        switch (c.Kind)
        {
            case "check":
                return c.After == "on" ? $"Tick {c.Shown}" : c.After == "off" ? $"Untick {c.Shown}" : $"Set {c.Shown} to {c.After}";
            case "radio":
                var chosen = c.After == "on" ? c.Label : c.After is "off" or "" ? null : c.After;
                return chosen == null ? null : $"Choose {chosen}";
            case "treecheck":
                return TreeChecks.Describe(c);
            case "tree":
                return c.After.Length == 0 ? $"Clear the selection in {c.Shown}" : $"Select {c.After} in {c.Shown}";
            case ListSelection.Kind:
                return ListSelection.Sentence(c.After, c.Shown, x => x, x => x, c.Items);
            default:
                return c.After.Length == 0 ? $"Clear {c.Shown}" : $"Set {c.Shown} to {c.After}";
        }
    }

    /// <summary>Labels that occur more than once get the title of the smallest group box around the control: "Length › Precision".
    /// <paramref name="rects"/> parallels <paramref name="raw"/>; a label with no surrounding group box stays as it is.</summary>
    public static List<RawControl> Qualify(IReadOnlyList<RawControl> raw, IReadOnlyList<Box> rects, IReadOnlyList<(Box Rect, string Text)> groups)
    {
        // a tree is counted among trees only: a dialog's other fields are qualified (and so keyed) exactly as before trees were read
        static string Class(RawControl r) => SortOf(r.Kind).ToString() + ":";
        var dup = raw.GroupBy(r => Class(r) + r.Label, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = new List<RawControl>(raw.Count);
        for (int i = 0; i < raw.Count; i++)
        {
            var r = raw[i];
            string? group = null;
            if (dup.Contains(Class(r) + r.Label) && i < rects.Count)
            {
                var c = rects[i];
                group = groups.Where(g => g.Rect.Left <= c.Left && g.Rect.Top <= c.Top && g.Rect.Right >= c.Right && g.Rect.Bottom >= c.Bottom)
                    .OrderBy(g => (long)(g.Rect.Right - g.Rect.Left) * (g.Rect.Bottom - g.Rect.Top)).Select(g => g.Text).FirstOrDefault();
            }
            list.Add(group == null ? r : r with { Label = $"{group} › {r.Label}" });
        }
        return list;
    }

    /// <summary>Groups consecutive Win32 radios (a group ends at a WS_GROUP radio, a different parent, or any other control) into one
    /// "radio" field whose value is the text of the checked radio ("" if none), and builds the keys.</summary>
    public static List<DialogField> Build(IReadOnlyList<RawControl> raw) => BuildMapped(raw).Select(x => x.Field).ToList();

    /// <summary>Like <see cref="Build"/>, and says which raw controls (indexes into <paramref name="raw"/>) make up each field
    /// (one, or all radios of a group). The filler uses it to find the live control behind a field.</summary>
    public static List<(DialogField Field, IReadOnlyList<int> Raw)> BuildMapped(IReadOnlyList<RawControl> raw)
    {
        var items = new List<(int Id, string Label, string Kind, string Value, List<int> Raw, string? Name, string Tab, IReadOnlyList<ListItem>? Sel, FieldPlace? Place)>();
        var group = new List<RawControl>();
        var groupIdx = new List<int>();
        void Flush()
        {
            if (group.Count == 0) return;
            var sel = group.FirstOrDefault(r => r.Value == "on");
            items.Add((group[0].Id, string.Join(" / ", group.Select(r => r.Label)), "radio", sel?.Label ?? "", new List<int>(groupIdx), null, group[0].Tab, null, group[0].Place));
            group.Clear(); groupIdx.Clear();
        }
        for (int ri = 0; ri < raw.Count; ri++)
        {
            var r = raw[ri];
            if (r.Kind == "radio")
            {
                if (group.Count > 0 && (r.GroupStart || r.Parent != group[0].Parent)) Flush();
                group.Add(r); groupIdx.Add(ri);
                continue;
            }
            Flush();
            items.Add((r.Id, r.Label, r.Kind == "radio1" ? "radio" : r.Kind, r.Value, new List<int> { ri }, r.Name, r.Tab, r.Items, r.Place));
        }
        Flush();

        // Ids, names and occurrence numbers are counted among trees and among the other fields apart: a tree takes no number of another
        // field's label, id or name, so a recording made before trees were read keys its other fields as it did. They are counted per tab too (a dialog
        // without tabs has the one tab "", so nothing changes there): two pages that reuse id 1001 are two fields, `tab:Lines|id:1001` and `tab:Text|id:1001`
        // (a list view is a class of its own too: a recording from before list views were read keys everything else as it did)
        var idCount = new Dictionary<(int, string, int), int>();
        foreach (var i in items) idCount[(SortOf(i.Kind), i.Tab, i.Id)] = idCount.GetValueOrDefault((SortOf(i.Kind), i.Tab, i.Id)) + 1;
        var nameCount = new Dictionary<(int, string, string), int>();
        foreach (var i in items) if (!string.IsNullOrEmpty(i.Name)) nameCount[(SortOf(i.Kind), i.Tab, i.Name)] = nameCount.GetValueOrDefault((SortOf(i.Kind), i.Tab, i.Name)) + 1;
        var labelSeen = new Dictionary<(int, string, string), int>();
        var result = new List<(DialogField, IReadOnlyList<int>)>();
        // a field keyed by its count alone (no name, no unique id, and no label of its own: the id stands in for it) is told by its place; when the dialog has one, every field of it carries its place
        // (the rows and columns a person is told are counted among all of them). A dialog without such a field is read and recorded exactly as before.
        bool anyUnlabelled = false;
        foreach (var i in items)
        {
            bool byName = !string.IsNullOrEmpty(i.Name) && nameCount[(SortOf(i.Kind), i.Tab, i.Name)] == 1;
            bool byId = i.Id is not (0 or -1 or 0xFFFF) && idCount[(SortOf(i.Kind), i.Tab, i.Id)] == 1;
            if (!byName && !byId && i.Place != null && FieldWords.IsFallbackLabel(i.Label)) anyUnlabelled = true;
        }
        foreach (var i in items)
        {
            int sort = SortOf(i.Kind);
            var occ = labelSeen[(sort, i.Tab, i.Label)] = labelSeen.GetValueOrDefault((sort, i.Tab, i.Label)) + 1;
            var key = !string.IsNullOrEmpty(i.Name) && nameCount[(sort, i.Tab, i.Name)] == 1 ? $"name:{i.Name}"
                    : i.Id is not (0 or -1 or 0xFFFF) && idCount[(sort, i.Tab, i.Id)] == 1 ? $"id:{i.Id}" : $"label:{i.Label}#{occ}";
            // a list view's value is the set of selected items: never cut (the items are kept beside it)
            result.Add((new DialogField(TabPath.Qualify(key, i.Tab), i.Label, i.Kind, i.Kind == ListSelection.Kind ? i.Value : Clip(i.Value), i.Tab, i.Sel, anyUnlabelled ? i.Place : null), i.Raw));
        }
        // A list view is numbered among list views only, so its key can equal the key of another field (an unlabelled control with id 0 next to an edit with the same label): the list view is then told
        // by its kind, so the tracker and the matcher keep two fields. Only list views are touched; a tree sharing a key with another field is as it always was, and a key that did not collide is unchanged.
        var others = result.Where(r => r.Item1.Kind != ListSelection.Kind).Select(r => r.Item1.Key).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int n = 0; n < result.Count; n++)
        {
            var (f, idx) = result[n];
            if (f.Kind != ListSelection.Kind) continue;
            var k = f.Key;
            if (others.Contains(k) || !seen.Add(k)) { k += "~" + ListSelection.Kind; seen.Add(k); result[n] = (f with { Key = k }, idx); }
        }
        // two fields of one read that would have one identity by place (the page is not told apart, or the places agree) keep the count identity and get no place: a collision never merges two boxes
        var byIdent = result.GroupBy(r => IdentOf(r.Item1), StringComparer.Ordinal).Where(g => g.Key.StartsWith("place:", StringComparison.Ordinal) && g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
        if (byIdent.Count > 0)
            for (int n = 0; n < result.Count; n++)
                if (byIdent.Contains(IdentOf(result[n].Item1))) result[n] = (result[n].Item1 with { Place = null }, result[n].Item2);
        return result;
    }

    /// <summary>Same value? A list view's selections are compared by their items (the text of the value is for display); anything else by its text.</summary>
    internal static bool SameValue(DialogField a, DialogField b) =>
        a.Kind == ListSelection.Kind && a.Items != null && b.Items != null
            ? ListSelection.Key(a.Items) == ListSelection.Key(b.Items)   // text and occurrence; the row only of a blank item: a sorted or inserted row is no change
            : string.Equals(a.Value, b.Value, StringComparison.Ordinal);

    /// <summary>Fields whose value differs between the two snapshots (matched by key; fields only in one of them are not changes).</summary>
    public static List<FieldChange> Diff(IReadOnlyList<DialogField> before, IReadOnlyList<DialogField> after, Func<string, int>? orderOf = null)
    {
        var b = new Dictionary<string, DialogField>();
        foreach (var f in before) b[IdentOf(f)] = f;
        var changes = new List<FieldChange>();
        foreach (var f in after)
            if (b.TryGetValue(IdentOf(f), out var o) && !SameValue(o, f))
                changes.Add(new FieldChange(f.Key, f.Label, f.Kind, o.Value, f.Value, f.Tab, f.Items, f.Place, orderOf?.Invoke(IdentOf(f)) ?? 0));
        return changes;
    }

    /// <summary>What makes two reads of a dialog one field: its key, except for a field keyed by its count (<c>label:#203#3</c>) that has a place: that one is its tab, kind, label and place, because the count moves when the page
    /// destroys and creates boxes while the place of a box does not. A field without a place (every field of an older recording or of a dialog with proper labels) is its key, as before.</summary>
    public static string IdentOf(DialogField f) =>
        f.Place is { } p && FillMatcher.OccurrenceOf(f.Key) != null && FieldWords.IsFallbackLabel(f.Label) ? $"place:{f.Tab}|{f.Kind}|{f.Label}@{p.Text}" : f.Key;

    /// <summary>The identity of a recorded change, the same as <see cref="IdentOf(DialogField)"/> of the field it was made from.</summary>
    public static string IdentOf(FieldChange c) =>
        c.Place is { } p && FillMatcher.OccurrenceOf(c.Key) != null && FieldWords.IsFallbackLabel(c.Label) ? $"place:{c.Tab}|{c.Kind}|{c.Label}@{p.Text}" : c.Key;
}

/// <summary>Remembers, per field (<see cref="DialogFieldsCore.IdentOf(DialogField)"/>: its key, or for a field with no label and no id of its own its place), the first value ever read (the baseline) and the latest one. A field that only
/// becomes visible later (another tab page) gets its first-seen value as baseline. A field with a place whose window is not the one it was read in before is a box the dialog made again: it is a new field,
/// its baseline is the value it has now (what the person changed in the box that is gone is not a change of this one). Every read is counted, and a field remembers the count of the read that first saw its
/// value changed (<see cref="FieldChange.Order"/>: the order in which the person changed the fields). Thread safe: UI Automation reads arrive from a pool thread.</summary>
public sealed class FieldTracker
{
    readonly object _gate = new();
    readonly List<string> _order = new();
    readonly Dictionary<string, DialogField> _first = new(), _last = new();
    readonly Dictionary<string, int> _changedAt = new();
    int _reads;
    bool _rebuilt;

    /// <summary>Is a window still there? Set by the recorder (<c>IsWindow</c>); null in tests that do not care. Used to tell a box that was destroyed from one that is hidden on another tab.</summary>
    public Func<long, bool>? Alive { get; set; }

    /// <summary>A box of the dialog was made again or destroyed while it was open (a field with a place whose window changed, or whose window is gone): written as <c>rebuilt</c> on the events of the step.</summary>
    public bool Rebuilt { get { lock (_gate) return _rebuilt; } }

    /// <summary>The fields with a place whose window is gone are not changes any more: the person changed a box the dialog has destroyed since (a model that was switched back).</summary>
    readonly HashSet<string> _gone = new();

    bool Dead(string id) => Alive != null && _last.TryGetValue(id, out var f) && f.Place != null && f.Window != 0 && !Alive(f.Window);

    /// <summary>Decided while the dialog lives (in <see cref="Observe"/>): the box's window is dead and the window that holds it (its page) is still there: the dialog destroyed that box (a model switched back). A box that goes with its page
    /// (a tab page the program destroys when another one shows) is not gone: its change is the person's. Nothing is judged at or after the close.</summary>
    bool DestroyedOnLivingPage(string id) => Dead(id) && _last[id].PageWindow != 0 && Alive!(_last[id].PageWindow);

    /// <summary>Number of fields seen so far.</summary>
    public int ReadCount { get { lock (_gate) return _order.Count; } }

    /// <summary>The identities of the latest read that found fields: what was showing the last time the dialog was looked at (<see cref="State"/>).</summary>
    List<string> _latest = new();

    public void Observe(IEnumerable<DialogField> fields)
    {
        lock (_gate)
        {
            var keys = new List<string>();
            _reads++;
            var now = fields as IList<DialogField> ?? fields.ToList();
            if (Alive != null && _order.Count > 0)
            {
                var nowIds = now.Select(DialogFieldsCore.IdentOf).ToHashSet(StringComparer.Ordinal);
                foreach (var id in _order.Where(id => !nowIds.Contains(id)).ToList()) { if (Dead(id)) _rebuilt = true; if (DestroyedOnLivingPage(id)) _gone.Add(id); }   // a box that was showing is destroyed (not just on a page that is not showing)
            }
            foreach (var f in now)
            {
                var id = DialogFieldsCore.IdentOf(f);
                if (!_first.TryGetValue(id, out _)) { _first[id] = f; _order.Add(id); }
                else
                {
                    var was = _last[id];
                    if (f.Place != null && f.Window != 0 && was.Window != 0 && was.Window != f.Window) { _first[id] = f; _changedAt.Remove(id); _rebuilt = true; }   // a box made again
                    else if (!DialogFieldsCore.SameValue(was, f)) _changedAt[id] = _reads;
                }
                _last[id] = f;
                _gone.Remove(id);
                keys.Add(id);
            }
            if (keys.Count > 0) _latest = keys;
        }
    }

    /// <summary>The latest read of the field with this key (its window, for its rectangle); null when it was never read. A key shared by fields on different tabs: the one on <paramref name="tab"/>.</summary>
    public DialogField? LastOf(string key, string tab = "")
    {
        lock (_gate)
        {
            DialogField? any = null;
            foreach (var id in _order)
                if (_last.TryGetValue(id, out var f) && f.Key == key) { if (f.Tab == tab) return f; any ??= f; }
            return any;
        }
    }

    public List<FieldChange> Changes()
    {
        lock (_gate)
        {
            var ids = _order.Where(k => !_gone.Contains(k)).ToList();
            return DialogFieldsCore.Diff(ids.Select(k => _first[k]).ToList(), ids.Select(k => _last[k]).ToList(), id => _changedAt.GetValueOrDefault(id)).Select(c => c with { Rebuilt = _rebuilt }).ToList();
        }
    }

    /// <summary><see cref="Changes"/> as they would be if <paramref name="latest"/> had been observed now, without observing it (nothing is changed: a read that is kept only for the case it is needed).</summary>
    public List<FieldChange> ChangesWith(IEnumerable<DialogField> latest)
    {
        lock (_gate)
        {
            var last = new Dictionary<string, DialogField>(_last);
            var at = new Dictionary<string, int>(_changedAt);
            var first = new Dictionary<string, DialogField>(_first);
            foreach (var f in latest)
            {
                var id = DialogFieldsCore.IdentOf(f);
                if (!_first.ContainsKey(id)) continue;
                var was = last[id];
                if (f.Place != null && f.Window != 0 && was.Window != 0 && was.Window != f.Window) { first[id] = f; at.Remove(id); }
                else if (!DialogFieldsCore.SameValue(was, f)) at[id] = _reads + 1;
                last[id] = f;
            }
            var ids = _order.Where(k => !_gone.Contains(k)).ToList();
            return DialogFieldsCore.Diff(ids.Select(k => first[k]).ToList(), ids.Select(k => last[k]).ToList(), id => at.GetValueOrDefault(id)).Select(c => c with { Rebuilt = _rebuilt }).ToList();
        }
    }

    /// <summary>The fields the latest read held that are not among <paramref name="changes"/>, with the value they have: the dialog as it was at that press, beside what changed (<c>state</c> of a click and of
    /// the close). Only what was showing in that read: not a field of a tab page that was not showing, not a control the dialog has hidden or destroyed since an earlier read. Tree check boxes are never in it (they are
    /// recorded only when they change).</summary>
    public List<DialogField> State(IReadOnlyList<FieldChange> changes)
    {
        lock (_gate) return Unchanged(_latest.Select(k => _last[k]), changes);
    }

    /// <summary><see cref="State"/> as it would be if <paramref name="latest"/> had been observed now, without observing it (see <see cref="ChangesWith"/>): the fields of that read.</summary>
    public List<DialogField> StateWith(IEnumerable<DialogField> latest, IReadOnlyList<FieldChange> changes)
    {
        lock (_gate)
        {
            var read = latest.ToList();
            return Unchanged(read.Count > 0 ? read : _latest.Select(k => _last[k]).ToList(), changes);
        }
    }

    static List<DialogField> Unchanged(IEnumerable<DialogField> fields, IReadOnlyList<FieldChange> changes)
    {
        var changed = changes.Select(DialogFieldsCore.IdentOf).ToHashSet(StringComparer.Ordinal);
        return fields.Where(f => f.Kind != TreeChecks.Kind && !changed.Contains(DialogFieldsCore.IdentOf(f))).ToList();
    }

    /// <summary>Moves the baseline to the values seen last: <see cref="Changes"/> is empty until a value changes again. A dialog button that was
    /// clicked takes the changes made so far with it; what the dialog is changed to afterwards counts from here. Fields seen later still get
    /// their first-seen value as baseline.</summary>
    public void Rebase()
    {
        lock (_gate)
        {
            foreach (var k in _order) _first[k] = _last[k];
            _changedAt.Clear();
        }
    }
}
