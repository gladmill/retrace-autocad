using System.Text.Json;
using Retrace.Core;
using Retrace.Engine.Emit;
using Retrace.Engine.Recordings;

namespace Retrace.Tests;

/// <summary>`state` of `dialog_click` and `dialog_values`: the fields that were showing and did not change, recorded beside `fields`; the replay puts the selections back and names the other differences. Synthetic data only.</summary>
public class DialogStateTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("retrace-test-state").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();
    static List<Step> Build(params string[] lines) => Plan.Build(lines.Select(Json));

    static readonly DialogField Tree = new("id:1001", "Catalog", "tree", "Parts › Bolts");
    static readonly DialogField Name = new("id:1002", "Name", "edit", "A");
    static readonly DialogField Rows = new("id:1003", "Rows", "listview", "Bolt M6", "", new List<ListItem> { new("Bolt M6", 2, 1) });
    static readonly DialogField OtherPage = new("tab:More|id:7", "Extra", "edit", "old", "More");

    // ---- the tracker: fields + state is the dialog as it was at the press (M1) -------------------------------------------------

    [Fact]
    public void State_is_every_field_showing_in_the_latest_read_that_did_not_change()
    {
        var t = new FieldTracker();
        t.Observe(new[] { Tree, Name, Rows });
        t.Observe(new[] { Name with { Value = "B" } , Tree, Rows });
        var changes = t.Changes();
        Assert.Equal(new[] { "id:1002" }, changes.Select(c => c.Key));
        var state = t.State(changes);
        Assert.Equal(new[] { "id:1001", "id:1003" }, state.Select(f => f.Key));
        Assert.Equal("Parts › Bolts", state[0].Value);
        Assert.Equal(2, state[1].Items![0].Row);
        Assert.Equal(3, changes.Count + state.Count);
    }

    [Fact]
    public void A_field_on_a_page_that_is_not_showing_or_a_control_the_dialog_hid_is_not_in_state()
    {
        var t = new FieldTracker();
        t.Observe(new[] { Tree, Name, Rows });          // an earlier read: the dialog showed a list
        t.Observe(new[] { OtherPage });                  // another page was showing at one time
        t.Observe(new[] { Tree, Name });                 // the latest read: the list is hidden, the other page is not showing
        var state = t.State(t.Changes());
        Assert.Equal(new[] { "id:1001", "id:1002" }, state.Select(f => f.Key));
        Assert.DoesNotContain(state, f => f.Key == "id:1003" || f.Key.StartsWith("tab:More"));
        // they are still the baseline of changes
        Assert.Equal(4, t.ReadCount);
    }

    [Fact]
    public void State_after_a_rebase_is_everything_that_was_showing_and_StateWith_does_not_observe()
    {
        var t = new FieldTracker();
        t.Observe(new[] { Tree, Name });
        t.Rebase();
        Assert.Equal(2, t.State(t.Changes()).Count);
        var latest = new[] { Tree with { Value = "Parts › Beds" }, Name };
        var changes = t.ChangesWith(latest);
        var state = t.StateWith(latest, changes);
        Assert.Equal(new[] { "id:1002" }, state.Select(f => f.Key));
        Assert.Equal("Parts › Bolts", t.State(t.Changes()).First(f => f.Key == "id:1001").Value);   // nothing was observed
        // the read for a press that shows other fields: those are the state
        Assert.Equal(new[] { "id:7" }.Select(_ => "tab:More|id:7"), t.StateWith(new[] { OtherPage }, new List<FieldChange>()).Select(f => f.Key));
    }

    [Fact]
    public void Tree_check_boxes_are_never_in_state()
    {
        var check = new DialogField("name:T|check:A", "Layers ¦ A", "treecheck", "on");
        var t = new FieldTracker();
        t.Observe(new[] { Tree, check });
        Assert.Equal(new[] { "id:1001" }, t.State(t.Changes()).Select(f => f.Key));
        Assert.Equal(new[] { "id:1001" }, t.StateWith(new[] { Tree, check }, new List<FieldChange>()).Select(f => f.Key));
        Assert.DoesNotContain("treecheck", JsonSerializer.Serialize(DialogState.ToJson(new[] { Tree, check })));
    }

    [Fact]
    public void A_field_with_no_read_gives_no_state()
    {
        var t = new FieldTracker();
        Assert.Empty(t.State(t.Changes()));
        t.Observe(new[] { Name });
        t.Observe(new List<DialogField>());   // a read that found nothing is not "the latest read"
        Assert.Single(t.State(t.Changes()));
    }

    // ---- the recording's shape ---------------------------------------------------------------------------------------------

    [Fact]
    public void State_is_written_with_the_identification_of_a_field_and_read_back()
    {
        var tab = new DialogField("tab:Main|id:7", "Mode", "combo", "Fast", "Main");
        var json = JsonSerializer.Serialize(DialogState.ToJson(new[] { Tree, Rows, tab }));
        Assert.Contains("\"key\":\"id:1001\",\"label\":\"Catalog\",\"kind\":\"tree\",\"value\":\"Parts \\u203A Bolts\"", json);
        Assert.Contains("\"tab\":\"Main\"", json);
        Assert.Contains("\"items\":[{\"text\":\"Bolt M6\",\"row\":2,\"occurrence\":1}]", json);
        var back = DialogState.OfEvent(Json("{\"state\":" + json + "}"));
        Assert.Equal(3, back.Count);
        Assert.Equal(("id:1001", "Catalog", "tree", "", "Parts › Bolts"), (back[0].Key, back[0].Label, back[0].Kind, back[0].Before, back[0].After));
        Assert.Equal("Bolt M6", back[1].Items![0].Text);
        Assert.Equal("Main", back[2].Tab);
    }

    [Fact]
    public void An_event_without_state_or_with_a_wrong_state_has_none()
    {
        Assert.Empty(DialogState.OfEvent(Json("""{"type":"dialog_click","fields":[]}""")));
        Assert.Empty(DialogState.OfEvent(Json("""{"state":5}""")));
        Assert.Single(DialogState.OfEvent(Json("""{"state":[5,{"key":"id:1","kind":"edit","value":"x"}]}""")));
    }

    [Fact]
    public void The_plan_reads_state_of_a_click_and_of_the_close_and_not_of_a_context_menu()
    {
        var steps = Build("""{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[],"state":[{"key":"id:1","label":"Catalog","kind":"tree","value":"A › B"}],"read":2}""",
            """{"t":250,"n":3,"type":"context_menu","for":1,"target":"id:1","path":"Open","fields":[],"state":[{"key":"id:1","label":"Catalog","kind":"tree","value":"A › B"}],"read":2}""",
            """{"t":300,"n":4,"type":"dialog_values","for":1,"fields":[],"state":[{"key":"id:2","label":"Name","kind":"edit","value":"x"}],"read":2,"closedWith":"ok"}""");
        var dlg = steps.Single(s => s.Kind == "dialog");
        Assert.Equal("A › B", dlg.Clicks[0].FieldState.Single().After);
        Assert.All(dlg.Clicks.Skip(1), c => Assert.Empty(c.FieldState));   // a context menu choice reads none
        Assert.Equal("Name", dlg.FieldState.Single().Label);
        Assert.Empty(dlg.Clicks[0].Values);
    }

    // ---- what the replay does: the rules ----------------------------------------------------------------------------------------

    static readonly string Mixed = """
        {"state":[{"key":"k1","label":"Rows","kind":"listview","value":"Bolt M6","items":[{"text":"Bolt M6","row":2,"occurrence":1}]},
                  {"key":"k2","label":"Name","kind":"edit","value":"A"},
                  {"key":"k3","label":"Catalog","kind":"tree","value":"Parts › Bolts"},
                  {"key":"k4","label":"Sizes","kind":"list","value":"M6"},
                  {"key":"k5","label":"Empty tree","kind":"tree","value":""},
                  {"key":"k6","label":"Unstored","kind":"listview","value":"(selection not recorded)"},
                  {"key":"k7","label":"Snap","kind":"check","value":"on"},
                  {"key":"k8","label":"Layers ¦ A","kind":"treecheck","value":"on"}]}
        """;

    [Fact]
    public void Selections_are_put_back_trees_before_lists_and_other_kinds_only_compared()
    {
        var state = DialogState.OfEvent(Json(Mixed));
        Assert.Equal(new[] { "Catalog", "Rows", "Sizes" }, DialogState.Selections(state).Select(c => c.Label));
        Assert.Equal(new[] { "Name", "Empty tree", "Unstored", "Snap" }, DialogState.Others(state).Select(c => c.Label));   // a first-build tree check box is looked at by nobody
    }

    [Fact]
    public void A_recorded_change_wins_over_a_state_entry_of_the_same_control()
    {
        var state = DialogState.OfEvent(Json(Mixed));
        var changes = new List<FieldChange> { new("k3", "Catalog", "tree", "A", "Parts › Beds") };
        Assert.DoesNotContain(DialogState.Selections(state, changes), c => c.Key == "k3");
        Assert.DoesNotContain(DialogState.Others(state, changes), c => c.Key == "k3");
    }

    [Fact]
    public void A_double_click_puts_nothing_back_and_names_no_selection()
    {
        var state = DialogState.OfEvent(Json(Mixed));
        Assert.Empty(DialogState.Selections(state, null, doubleClick: true));
        Assert.Equal(new[] { "Name", "Snap" }, DialogState.Others(state, null, doubleClick: true).Select(c => c.Label));
    }

    [Fact]
    public void The_segments_hold_the_selections_apart_from_the_recorded_values()
    {
        var steps = Build("""{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[{"key":"id:2","label":"Name","kind":"edit","before":"","after":"x"}],"state":[{"key":"id:1","label":"Catalog","kind":"tree","value":"A › B"},{"key":"id:3","label":"Note","kind":"edit","value":"n"}],"read":3}""",
            """{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"state":[{"key":"id:1","label":"Catalog","kind":"tree","value":"A › B"}],"read":3,"closedWith":"ok"}""");
        var dlg = steps.Single(s => s.Kind == "dialog");
        var seg = DialogSegments.Of(dlg, closingValues: true);
        Assert.Equal(2, seg.Count);
        Assert.Equal(new[] { "Name" }, seg[0].Values.Select(v => v.Label));   // the values (and so every count of them) are the recorded changes only
        Assert.Equal(new[] { "Catalog" }, seg[0].Selections.Select(v => v.Label));
        Assert.Equal(new[] { "Note" }, seg[0].Others.Select(v => v.Label));
        Assert.Empty(seg[1].Values);
        Assert.Equal(new[] { "Catalog" }, seg[1].Selections.Select(v => v.Label));
        var cancel = DialogSegments.Of(dlg, closingValues: false);   // closed with Cancel: nothing is put back at the close, the click still is
        Assert.Empty(cancel[1].Selections);
        Assert.Single(cancel[0].Selections);
        Assert.Equal(1, DialogSegments.Work(dlg) - dlg.Clicks.Count - (dlg.Values?.Count ?? 0));   // the work counts changes and clicks, not state
    }

    [Fact]
    public void A_recording_without_state_gives_the_segments_it_always_gave()
    {
        var steps = Build("""{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[{"key":"id:2","label":"Name","kind":"edit","before":"","after":"x"}],"read":3}""",
            """{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"read":3,"closedWith":"ok"}""");
        var seg = DialogSegments.Of(steps.Single(s => s.Kind == "dialog"), closingValues: true);
        Assert.All(seg, s => { Assert.Empty(s.Selections); Assert.Empty(s.Others); });
        Assert.Equal(new[] { "Name" }, seg[0].Values.Select(v => v.Label));
        Assert.Empty(seg[1].Values);
    }

    [Fact]
    public void A_double_click_segment_has_no_selections()
    {
        var steps = Build("""{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"B","kind":"dblclick","tree":"id:1","path":"A › B","treeLabel":"Catalog","fields":[],"state":[{"key":"id:1","label":"Catalog","kind":"tree","value":"A › C"},{"key":"id:3","label":"Note","kind":"edit","value":"n"}],"read":3}""",
            """{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"read":3,"closedWith":"ok"}""");
        var seg = DialogSegments.Of(steps.Single(s => s.Kind == "dialog"), true)[0];
        Assert.Empty(seg.Selections);
        Assert.Equal(new[] { "Note" }, seg.Others.Select(o => o.Label));
    }

    [Theory]
    [InlineData(true, true, true, DialogState.PutBackKind.Same)]
    [InlineData(true, false, true, DialogState.PutBackKind.Same)]        // the same is the same, enabled or not: nothing is said
    [InlineData(true, true, false, DialogState.PutBackKind.Set)]
    [InlineData(true, false, false, DialogState.PutBackKind.Disabled)]   // differs but disabled: noted, not set
    [InlineData(false, true, false, DialogState.PutBackKind.ControlMissing)]
    [InlineData(false, false, true, DialogState.PutBackKind.ControlMissing)]
    public void What_to_do_with_a_selection(bool found, bool enabled, bool same, DialogState.PutBackKind expected) =>
        Assert.Equal(expected, DialogState.Decide(found, enabled, same));

    [Fact]
    public void A_failure_that_says_the_item_is_not_there_is_noted_any_other_stops()
    {
        Assert.True(DialogState.IsMissingItem("no item \"A2\" in the list"));
        Assert.True(DialogState.IsMissingItem("no item Bolts under Parts in the tree"));
        Assert.True(DialogState.IsMissingItem("no entry \"A2\" in the list"));
        Assert.False(DialogState.IsMissingItem("the control did not answer"));
        Assert.False(DialogState.IsMissingItem("cannot set a edit"));
    }

    [Fact]
    public void The_messages_say_what_was_put_back_and_what_was_not()
    {
        Assert.Equal("put back the recorded selection: Catalog = \"Parts › Bolts\" (the dialog showed \"Parts › Beds\")", DialogState.PutBack("Catalog", "Parts › Bolts", "Parts › Beds"));
        Assert.Equal("put back the recorded selection: Rows = \"Bolt M6\" (the dialog showed nothing selected)", DialogState.PutBack("Rows", "Bolt M6", ""));
        Assert.Equal("the recorded selection could not be put back: Items = \"A2\" is not in the list (the dialog shows \"B3\")", DialogState.NotPutBack(DialogState.PutBackKind.Set, true, "listview", "Items", "A2", "B3"));
        Assert.Equal("the recorded selection could not be put back: Catalog = \"A › B\" is not in the tree (the dialog shows nothing selected)", DialogState.NotPutBack(DialogState.PutBackKind.Set, true, "tree", "Catalog", "A › B", ""));
        Assert.Equal("the recorded selection was not put back: Items is disabled (the dialog shows \"B3\")", DialogState.NotPutBack(DialogState.PutBackKind.Disabled, false, "listview", "Items", "A2", "B3"));
        Assert.Equal("the recorded selection could not be put back: Items was not found in the dialog", DialogState.NotPutBack(DialogState.PutBackKind.ControlMissing, false, "listview", "Items", "A2", ""));
        Assert.Equal("could not put back the recorded selection Items = \"A2\": boom", DialogState.PutBackFailed("Items", "A2", "boom"));
        Assert.Null(DialogState.DifferNote(new List<string>(), false));
        Assert.Equal("differ from the recording at the press and were left as they are: \"Name\", \"Date\"", DialogState.DifferNote(new[] { "Name", "Date" }, false));
        Assert.Equal("differ from the recording at the close and were left as they are: \"a\", \"b\", \"c\", \"d\", \"e\" and 2 more", DialogState.DifferNote(new[] { "a", "b", "c", "d", "e", "f", "g" }, true));
        Assert.Equal("differ from the recording at the press and were left as they are: \"a\", \"b\", \"c\", \"d\", \"e\"", DialogState.DifferNote(new[] { "a", "b", "c", "d", "e" }, false));
    }

    // (the order of a segment -- put back, recorded changes, look again, press -- is tested in SelectionOrderTests, through the driver DialogAutoFiller asks)

    // ---- the documents -----------------------------------------------------------------------------------------------------

    const string Header = """{"type":"header","schema":3,"name":"state","started":"2026-11-16T10:00:00","autocad":"25.1.0.0","product":"AutoCAD 2026"}""";

    string Md(params string[] lines)
    {
        var p = Path.Combine(_dir, Guid.NewGuid().ToString("N"), "recording.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllLines(p, new[] { Header }.Concat(lines));
        return ScriptWriter.Build(RecordingReader.Load(p), null, _dir, new List<string>());
    }

    string Click(string state, string fields = "[]") =>
        Md("""{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
            "{\"t\":200,\"n\":2,\"type\":\"dialog_click\",\"for\":1,\"button\":\"Add\",\"fields\":" + fields + ",\"state\":" + state + ",\"read\":2}",
            """{"t":1800,"n":3,"type":"modal_leave"}""", """{"t":1810,"n":4,"type":"dialog_values","for":1,"fields":[],"read":2,"closedWith":"ok"}""");

    [Fact]
    public void A_click_says_what_was_selected_when_the_button_was_pressed()
    {
        var md = Click("""[{"key":"id:1","label":"Catalog","kind":"tree","value":"Parts › Bolts"},{"key":"id:2","label":"Name","kind":"edit","value":"x"}]""");
        Assert.Contains("   - With `Parts › Bolts` selected in **Catalog**, click **Add**\n", md);
        Assert.DoesNotContain("**Name**", md);   // an edit that did not change is not worded
    }

    [Fact]
    public void Three_selections_read_X_Y_and_Z()
    {
        var md = Click("""[{"key":"a","label":"One","kind":"tree","value":"A"},{"key":"b","label":"Two","kind":"list","value":"B"},{"key":"c","label":"Three","kind":"list","value":"C"}]""");
        Assert.Contains("   - With `A` selected in **One**, `B` selected in **Two** and `C` selected in **Three**, click **Add**\n", md);
        Assert.Equal("a, b and c", DialogState.And(new[] { "a", "b", "c" }));
        Assert.Equal("a and b", DialogState.And(new[] { "a", "b" }));
        Assert.Equal("a", DialogState.And(new[] { "a" }));
    }

    [Fact]
    public void A_selection_is_worded_under_its_own_tab_not_the_buttons()
    {
        var md = Click("""[{"key":"tab:Main|id:1","label":"Catalog","kind":"tree","value":"A","tab":"Main"}]""");
        Assert.Contains("On the **Main** tab: with `A` selected in **Catalog**", md);
        Assert.Contains("Click **Add**", md);
    }

    [Fact]
    public void A_list_selection_and_a_click_with_a_change_read_in_order()
    {
        var md = Click("""[{"key":"id:3","label":"Rows","kind":"listview","value":"Bolt M6","items":[{"text":"Bolt M6","row":2,"occurrence":1}]}]""",
            """[{"key":"id:2","label":"Name","kind":"edit","before":"","after":"x"}]""");
        Assert.Contains("   - Set **Name** to `x`, with `Bolt M6` selected in **Rows**, click **Add**\n", md);
    }

    [Fact]
    public void Without_state_a_click_reads_as_before()
    {
        var md = Md("""{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[],"read":2}""",
            """{"t":1800,"n":3,"type":"modal_leave"}""", """{"t":1810,"n":4,"type":"dialog_values","for":1,"fields":[],"read":2,"closedWith":"ok"}""");
        Assert.Contains("   - Click **Add**\n", md);
        Assert.DoesNotContain("selected in", md);
    }
}
