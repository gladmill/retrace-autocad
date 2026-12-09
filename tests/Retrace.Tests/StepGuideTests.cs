using System.Text.Json;
using Retrace.Engine.Recordings;

namespace Retrace.Tests;

/// <summary>RETRACESTEP at a recorded dialog: the live checklist (what to select, set and press; whether the dialog has it now; where the list goes with the person's presses and nested dialogs; what is said once). Synthetic data only.</summary>
public class StepGuideTests
{
    static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();
    static Step Dialog(params string[] lines) => Plan.Build(lines.Select(Json)).Single(s => s.Kind == "dialog");

    const string Tree = """{"key":"id:1001","label":"Catalog","kind":"tree","value":"Group A"}""";
    const string Items = """{"key":"id:1003","label":"Items","kind":"listview","value":"A2","items":[{"text":"A2","row":2,"occurrence":1}]}""";
    const string Note = """{"key":"id:1004","label":"Note","kind":"edit","value":"n1"}""";

    /// <summary>An "Items" dialog remembered with Group A and A2 selected: Add is pressed untouched, then it is closed with OK.</summary>
    static Step Remembered() => Dialog(
        """{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
        $$"""{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[],"state":[{{Tree}},{{Items}},{{Note}}],"read":3}""",
        """{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"read":3,"closedWith":"ok"}""");

    static DialogField F(string key, string label, string kind, string value, IReadOnlyList<ListItem>? items = null) => new(key, label, kind, value, "", items);
    static DialogField TreeNow(string v) => F("id:1001", "Catalog", "tree", v);
    static DialogField ItemsNow(string text, int row) => F("id:1003", "Items", "listview", text, new List<ListItem> { new(text, row, 1) });
    static DialogField NoteNow(string v) => F("id:1004", "Note", "edit", v);

    static List<DialogField> Dlg(string tree, string item, string note = "n1") => new() { TreeNow(tree), ItemsNow(item, item == "A2" ? 2 : 1), NoteNow(note) };

    [Fact]
    public void The_list_names_the_selections_then_the_press_then_the_close()
    {
        var g = new StepGuide(Remembered());
        var lines = g.Text().Split('\n');
        Assert.Equal("→ Select Group A in Catalog", lines[0]);
        Assert.Equal("→ Select A2 in Items", lines[1]);
        Assert.Equal("→ Press Add", lines[2]);
        Assert.Equal("· Then: close it with OK", lines[3]);
        Assert.Equal("dialog \"Items\", part 1 of 2", g.Head());
    }

    [Fact]
    public void A_live_dialog_with_other_selections_says_what_it_shows_now_and_turns_done_when_they_match()
    {
        var g = new StepGuide(Remembered());
        g.Live(Dlg("Group B", "B1"));
        var lines = g.Text().Split('\n');
        Assert.Equal("→ Select Group A in Catalog (now: Group B)", lines[0]);
        Assert.Equal("→ Select A2 in Items (now: B1)", lines[1]);
        g.Live(Dlg("Group A", "B1"));
        lines = g.Text().Split('\n');
        Assert.Equal("✓ Select Group A in Catalog", lines[0]);
        Assert.StartsWith("→ Select A2 in Items (now: B1)", lines[1]);
        g.Live(Dlg("Group A", "A2"));
        lines = g.Text().Split('\n');
        Assert.Equal("✓ Select A2 in Items", lines[1]);
        Assert.Equal("→ Press Add", lines[2]);
    }

    [Fact]
    public void The_mark_agrees_with_what_the_unattended_replay_decides()
    {
        // numbers compare as numbers, text ignores case: the same comparison the filler uses (FillMatcher.Satisfied)
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Size"}""",
            """{"t":200,"n":2,"type":"dialog_values","for":1,"fields":[{"key":"id:5","label":"Width","kind":"edit","before":"1","after":"20"},{"key":"id:6","label":"Snap","kind":"check","before":"off","after":"on"}],"read":2,"closedWith":"ok"}""");
        var g = new StepGuide(step);
        g.Live(new() { F("id:5", "Width", "edit", "20.00"), F("id:6", "Snap", "check", "off") });
        var lines = g.Text().Split('\n');
        Assert.Equal("✓ Set Width to 20", lines[0]);
        Assert.Equal("→ Tick Snap (now: unticked)", lines[1]);
        Assert.Equal("→ Close it with OK", lines[2]);
    }

    [Fact]
    public void A_field_that_is_not_showing_is_still_to_do_and_says_so()
    {
        var g = new StepGuide(Remembered());
        g.Live(new() { NoteNow("n1") });
        Assert.Contains("→ Select Group A in Catalog (now: not showing)", g.Text());
    }

    [Fact]
    public void An_empty_edit_is_worded()
    {
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Name"}""",
            """{"t":200,"n":2,"type":"dialog_values","for":1,"fields":[{"key":"id:5","label":"Name","kind":"edit","before":"","after":"Bracket"}],"read":1,"closedWith":"ok"}""");
        var g = new StepGuide(step);
        g.Live(new() { F("id:5", "Name", "edit", "") });
        Assert.Contains("→ Set Name to Bracket (now: empty)", g.Text());
    }

    [Fact]
    public void The_other_fields_that_differ_are_named_as_information_up_to_the_limit()
    {
        var fields = string.Join(",", Enumerable.Range(1, 7).Select(i => $$"""{"key":"id:{{i}}","label":"F{{i}}","kind":"edit","value":"x"}"""));
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Many"}""",
            $$"""{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Go","fields":[],"state":[{{fields}}],"read":7}""",
            """{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"read":7,"closedWith":"ok"}""");
        var g = new StepGuide(step);
        g.Live(Enumerable.Range(1, 7).Select(i => F($"id:{i}", $"F{i}", "edit", "y")).ToList());
        var t = g.Text();
        Assert.Contains("Other fields differ from the recording now (information only): \"F1\", \"F2\", \"F3\", \"F4\", \"F5\" and 2 more", t);
        Assert.DoesNotContain("F6\",", t);
        g.Live(Enumerable.Range(1, 7).Select(i => F($"id:{i}", $"F{i}", "edit", "x")).ToList());
        Assert.DoesNotContain("differ from the recording now", g.Text());
    }

    [Fact]
    public void A_recording_without_state_has_no_selection_and_no_differs_lines()
    {
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Old"}""",
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[{"key":"id:5","label":"Name","kind":"edit","before":"","after":"x"}],"read":1}""",
            """{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"read":1,"closedWith":"ok"}""");
        var g = new StepGuide(step);
        g.Live(new() { F("id:5", "Name", "edit", "q"), F("id:9", "Other", "edit", "z") });
        var t = g.Text();
        Assert.Equal(new[] { "→ Set Name to x (now: q)", "→ Press Add", "· Then: close it with OK" }, t.Split('\n'));
    }

    [Fact]
    public void The_list_moves_to_the_next_part_at_the_recorded_press_and_earlier_parts_are_done()
    {
        var g = new StepGuide(Remembered());
        g.Live(Dlg("Group A", "A2"));
        g.Pressed(new GuidePress("click", "Add"), Dlg("Group A", "A2"));
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());
        var lines = g.Text().Split('\n');
        Assert.Equal(new[] { "✓ Pressed Add", "→ Close it with OK" }, lines);
        var end = g.Closed("ok", null, Dlg("Group A", "A2"));
        Assert.Empty(end.Warnings);
        Assert.Null(end.Message);
    }

    [Fact]
    public void A_press_with_a_selection_that_still_differed_leaves_one_warning()
    {
        var g = new StepGuide(Remembered());
        var live = Dlg("Group A", "B1");
        g.Live(live);
        g.Pressed(new GuidePress("click", "Add"), live);
        Assert.Contains("! Add was pressed with Items = B1 (the recording: A2)", g.Text());
        Assert.DoesNotContain("Catalog =", g.Text());
        var news = g.TakeNews();
        Assert.Contains("WARNING: Add was pressed with Items = B1 (the recording: A2)", news);
        Assert.DoesNotContain(g.TakeNews(), n => n.StartsWith("WARNING"));   // said once
        var end = g.Closed("ok", null, live);
        Assert.Equal("Add was pressed with Items = B1 (the recording: A2)", end.Message);
    }

    [Fact]
    public void A_press_that_is_not_the_recorded_one_is_said_and_the_list_does_not_move()
    {
        var g = new StepGuide(Remembered());
        g.Pressed(new GuidePress("click", "Remove"), Dlg("Group A", "A2"));
        Assert.Equal("dialog \"Items\", part 1 of 2", g.Head());
        Assert.Contains("! You pressed Remove; the recording presses Add here", g.Text());
        // the right one clears it
        g.Pressed(new GuidePress("click", "&Add"), Dlg("Group A", "A2"));
        Assert.DoesNotContain("You pressed", g.Text());
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());
    }

    [Fact]
    public void Closing_another_way_or_with_parts_left_is_warned()
    {
        var g = new StepGuide(Remembered());
        var end = g.Closed("cancel", null, null);
        Assert.Single(end.Warnings);
        Assert.Equal("closed with 1 part left undone: press Add", end.Warnings[0]);

        g = new StepGuide(Remembered());
        g.Pressed(new GuidePress("click", "Add"), Dlg("Group A", "A2"));
        end = g.Closed("cancel", null, Dlg("Group A", "A2"));
        Assert.Equal("closed with Cancel (the recording: OK)", Assert.Single(end.Warnings));

        var cancelled = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"X"}""",
            """{"t":200,"n":2,"type":"dialog_values","for":1,"fields":[],"read":2,"closedWith":"cancel"}""");
        g = new StepGuide(cancelled);
        Assert.Equal("→ Close it with Cancel", g.Text());
        Assert.Equal("closed with OK (the recording: Cancel)", Assert.Single(g.Closed("ok", null, null).Warnings));
    }

    [Fact]
    public void A_last_click_that_closes_the_dialog_has_no_close_line()
    {
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Msg"}""",
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Yes","fields":[],"read":1}""",
            """{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"read":1,"closedWith":"click","button":"Yes"}""");
        var g = new StepGuide(step);
        Assert.Equal(new[] { "→ Press Yes" }, g.Text().Split('\n'));
        g.Pressed(new GuidePress("click", "Yes"), null);
        Assert.Empty(g.Closed("click", "Yes", null).Warnings);
    }

    [Fact]
    public void Values_at_the_close_that_differ_are_warned_at_OK()
    {
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Name"}""",
            """{"t":200,"n":2,"type":"dialog_values","for":1,"fields":[{"key":"id:5","label":"Name","kind":"edit","before":"","after":"Bracket"}],"read":1,"closedWith":"ok"}""");
        var g = new StepGuide(step);
        var end = g.Closed("ok", null, new() { F("id:5", "Name", "edit", "Plate") });
        Assert.Equal("OK was pressed with Name = Plate (the recording: Bracket)", Assert.Single(end.Warnings));
    }

    // ---- nested dialogs ----------------------------------------------------------------------------------------------------

    static Step WithNested() => Dialog(
        """{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
        """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Options...","fields":[],"read":1}""",
        """{"t":210,"n":3,"type":"modal_enter","title":"Item options"}""",
        """{"t":250,"n":4,"type":"dialog_values","for":3,"parent":1,"title":"Item options","fields":[{"key":"id:20","label":"Row spacing","kind":"edit","before":"4","after":"8"}],"read":1,"closedWith":"ok"}""",
        """{"t":260,"n":5,"type":"modal_leave"}""",
        """{"t":300,"n":6,"type":"dialog_values","for":1,"fields":[],"read":1,"closedWith":"ok"}""");

    [Fact]
    public void A_nested_dialog_of_the_recording_switches_the_list_and_back()
    {
        var step = WithNested();
        Assert.Single(step.Clicks[0].Nested);
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Options..."), null);
        g.NestedOpened("Item options");
        var t = g.Text();
        Assert.StartsWith("Nested dialog \"Item options\" (opened from \"Items\"):", t);
        Assert.Contains("→ Set Row spacing to 8", t);
        g.Live(new() { F("id:20", "Row spacing", "edit", "8") });
        Assert.Contains("✓ Set Row spacing to 8", g.Text());
        g.NestedClosed("ok", null, new() { F("id:20", "Row spacing", "edit", "8") });
        Assert.StartsWith("✓ Pressed Options...", g.Text());
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());
        Assert.Empty(g.Closed("ok", null, null).Warnings);
    }

    [Fact]
    public void A_nested_dialog_the_recording_does_not_have_says_so_and_a_nested_warning_names_the_dialog()
    {
        var g = new StepGuide(WithNested());
        g.Pressed(new GuidePress("click", "Options..."), null);
        g.NestedOpened("Something else");
        Assert.Contains("! this dialog is not in the recording: \"Something else\"", g.Text());
        g.NestedClosed("ok", null, null);
        Assert.DoesNotContain("not in the recording", g.Text());

        g = new StepGuide(WithNested());
        g.Pressed(new GuidePress("click", "Options..."), null);
        g.NestedOpened("Item options");
        g.NestedClosed("cancel", null, null);
        Assert.Equal("\"Item options\": closed with Cancel (the recording: OK)", Assert.Single(g.Closed("ok", null, null).Warnings));
    }

    // ---- unreadable dialogs, tabs, wording before the dialog ---------------------------------------------------------------------

    [Fact]
    public void A_dialog_that_cannot_be_read_shows_the_recording_list_without_marks_and_says_so_once()
    {
        var g = new StepGuide(Remembered()) { CannotRead = true };
        g.Live(null);
        var lines = g.Text().Split('\n');
        Assert.Equal("This dialog cannot be read live: the list is from the recording, without marks", lines[0]);
        Assert.All(lines.Skip(1).Take(3), l => Assert.StartsWith("→ ", l));
        Assert.DoesNotContain("now:", g.Text());
        Assert.Single(g.TakeNews(), n => n.StartsWith("This dialog cannot be read live"));
        Assert.DoesNotContain(g.TakeNews(), n => n.StartsWith("This dialog cannot"));
    }

    [Fact]
    public void A_value_on_a_tab_names_the_tab_on_the_first_line_of_its_run()
    {
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Pages"}""",
            """{"t":200,"n":2,"type":"dialog_values","for":1,"fields":[{"key":"tab:Text|id:5","label":"Height","kind":"edit","before":"1","after":"3","tab":"Text"},{"key":"tab:Text|id:6","label":"Gap","kind":"edit","before":"1","after":"2","tab":"Text"}],"read":2,"closedWith":"ok"}""");
        var g = new StepGuide(step);
        var lines = g.Text().Split('\n');
        Assert.Equal("→ On the Text tab: set Height to 3", lines[0]);
        Assert.Equal("→ Set Gap to 2", lines[1]);
        g.Live(new() { new DialogField("tab:Text|id:5", "Height", "edit", "3", "Text"), new DialogField("tab:Text|id:6", "Gap", "edit", "5", "Text") });
        lines = g.Text().Split('\n');
        Assert.StartsWith("✓ On the Text tab: set Height to 3", lines[0]);
        Assert.Equal("→ Set Gap to 2 (now: 5)", lines[1]);
    }

    [Fact]
    public void A_selection_the_part_before_already_has_is_not_listed_again_in_a_later_part_and_a_message_box_is_not_called_unreadable()
    {
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
            $$"""{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[],"state":[{{Tree}}],"read":1}""",
            $$"""{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"state":[{{Tree}}],"read":1,"closedWith":"ok"}""");
        var g = new StepGuide(step);
        Assert.Equal(new[] { "→ Select Group A in Catalog", "→ Press Add", "· Then: close it with OK" }, g.Text().Split('\n'));
        g.Pressed(new GuidePress("click", "Add"), null);
        Assert.Equal(new[] { "✓ Pressed Add", "→ Select Group A in Catalog", "→ Close it with OK" }, g.Text().Split('\n'));

        var box = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Added"}""",
            """{"t":200,"n":2,"type":"dialog_values","for":1,"fields":[],"read":0,"closedWith":"ok"}""");
        var m = new StepGuide(box) { CannotRead = true };
        Assert.Equal(new[] { "→ Close it with OK" }, m.Text().Split('\n'));
    }

    [Fact]
    public void A_difference_said_at_a_press_is_not_said_again_at_the_close_and_a_closing_click_has_no_close_part()
    {
        var g = new StepGuide(Remembered());
        var live = Dlg("Group B", "B1");
        g.Pressed(new GuidePress("click", "Add"), live);
        var end = g.Closed("ok", null, live);
        Assert.Equal(2, end.Warnings.Count);   // Catalog and Items at the press; nothing more at the OK
        Assert.All(end.Warnings, w => Assert.StartsWith("Add was pressed with", w));

        // a dialog the last click closes: its close part (with the selections `state` held then) is not listed
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Items"}""",
            $$"""{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[],"state":[{{Tree}}],"read":1}""",
            $$"""{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"state":[{{Tree}}],"read":1,"closedWith":"click","button":"Add"}""");
        Assert.Equal(new[] { "→ Select Group A in Catalog", "→ Press Add" }, new StepGuide(step).Text().Split('\n'));

        var nested = new StepGuide(WithNested());
        nested.Pressed(new GuidePress("click", "Options..."), null);
        nested.NestedOpened("Elsewhere");
        Assert.Equal(new[] { "Nested dialog \"Elsewhere\" (opened from \"Items\"):", "! this dialog is not in the recording: \"Elsewhere\"", "Close it; the checklist of the dialog under it comes back." }, nested.Text().Split('\n'));
    }

    [Fact]
    public void The_news_comes_once_per_part_and_not_at_every_live_read()
    {
        var g = new StepGuide(Remembered());
        Assert.Single(g.TakeNews());
        g.Live(Dlg("Group B", "B1")); Assert.Empty(g.TakeNews());
        g.Live(Dlg("Group A", "A2")); Assert.Empty(g.TakeNews());
        g.Pressed(new GuidePress("click", "Add"), Dlg("Group A", "A2"));
        var news = g.TakeNews();
        Assert.Single(news);
        Assert.StartsWith("Dialog \"Items\", part 2 of 2:", news[0]);
    }

    [Fact]
    public void The_preview_line_before_the_dialog_is_short()
    {
        var step = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Name"}""",
            """{"t":200,"n":2,"type":"dialog_values","for":1,"fields":[{"key":"id:5","label":"Name","kind":"edit","before":"","after":"Bracket"}],"read":1,"closedWith":"ok"}""");
        Assert.Equal("A dialog follows: Name. Set Name to Bracket, then close it with OK.", StepGuide.Preview(step));
        var many = Dialog("""{"t":100,"n":1,"type":"modal_enter","title":"Big dialog with a long title"}""",
            "{\"t\":200,\"n\":2,\"type\":\"dialog_values\",\"for\":1,\"fields\":[" + string.Join(",", Enumerable.Range(1, 12).Select(i => $$"""{"key":"id:{{i}}","label":"Field number {{i}}","kind":"edit","before":"","after":"value {{i}}"}""")) + "],\"read\":12,\"closedWith\":\"ok\"}");
        Assert.Equal("A dialog follows: Big dialog with a long title (12 things to do there).", StepGuide.Preview(many));
        Assert.Equal("The recording expects the dialog \"Name\" here.", StepGuide.Expected(step));
    }
}
