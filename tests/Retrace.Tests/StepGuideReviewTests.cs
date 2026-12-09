using System.Text.Json;

namespace Retrace.Tests;

/// <summary>RETRACESTEP checklist, second round: several nested dialogs from one click, context menu parts, fields with the same label, which button was pressed, the close, and the layout of the window text. Synthetic data only.</summary>
public class StepGuideReviewTests
{
    static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();
    static Step Dialog(params string[] lines) => Plan.Build(lines.Select(Json)).Single(s => s.Kind == "dialog");
    static DialogField F(string key, string label, string kind, string value, string tab = "") => new(key, label, kind, value, tab, null);
    const string Open = """{"t":100,"n":1,"type":"modal_enter","title":"Items"}""";
    const string Close = """{"t":900,"n":99,"type":"dialog_values","for":1,"fields":[],"read":1,"closedWith":"ok"}""";

    // ---- A1: several nested dialogs from one click, and nested dialogs inside nested dialogs ------------------------------------

    static Step TwoNested() => Dialog(Open,
        """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Clear","fields":[],"read":1}""",
        """{"t":210,"n":3,"type":"modal_enter","title":"Sure?"}""",
        """{"t":250,"n":4,"type":"dialog_values","for":3,"parent":1,"title":"Sure?","fields":[{"key":"id:20","label":"Keep notes","kind":"check","before":"off","after":"on"}],"read":1,"closedWith":"ok"}""",
        """{"t":255,"n":5,"type":"modal_leave"}""",
        """{"t":260,"n":6,"type":"modal_enter","title":"Done"}""",
        """{"t":280,"n":7,"type":"dialog_values","for":6,"parent":1,"title":"Done","fields":[{"key":"id:21","label":"Say","kind":"edit","before":"","after":"ok"}],"read":1,"closedWith":"ok"}""",
        """{"t":285,"n":8,"type":"modal_leave"}""", Close);

    [Fact]
    public void Two_nested_dialogs_of_one_click_are_both_followed()
    {
        var step = TwoNested();
        Assert.Equal(2, step.Clicks[0].Nested.Count);
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Clear"), null);
        g.NestedOpened("Sure?");
        Assert.Contains("→ Tick Keep notes", g.Text());
        g.NestedClosed("ok", null, new() { F("id:20", "Keep notes", "check", "on") });
        g.NestedOpened("Done");
        Assert.Contains("\"Done\"", g.Text());
        g.Live(new() { F("id:21", "Say", "edit", "") });
        Assert.Contains("→ Set Say to ok (now: empty)", g.Text());
        g.NestedClosed("ok", null, new() { F("id:21", "Say", "edit", "no") });
        var end = g.Closed("ok", null, null);
        Assert.DoesNotContain(end.Warnings, w => w.Contains("not in the recording"));
        Assert.Single(end.Warnings);   // Say = ok was not what the second dialog closed with
        Assert.StartsWith("\"Done\": ", end.Warnings[0]);
    }

    [Fact]
    public void A_nested_dialog_inside_a_nested_dialog_three_levels_deep()
    {
        var step = Dialog(Open,
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Options...","fields":[],"read":1}""",
            """{"t":210,"n":3,"type":"modal_enter","title":"Options"}""",
            """{"t":220,"n":4,"type":"dialog_click","for":3,"button":"More...","fields":[],"read":1}""",
            """{"t":225,"n":5,"type":"modal_enter","title":"More"}""",
            """{"t":240,"n":6,"type":"dialog_values","for":5,"parent":3,"title":"More","fields":[{"key":"id:9","label":"Depth","kind":"edit","before":"1","after":"4"}],"read":1,"closedWith":"ok"}""",
            """{"t":245,"n":7,"type":"modal_leave"}""",
            """{"t":250,"n":8,"type":"dialog_values","for":3,"parent":1,"title":"Options","fields":[],"read":1,"closedWith":"ok"}""",
            """{"t":255,"n":9,"type":"modal_leave"}""", Close);
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Options..."), null);
        g.NestedOpened("Options");
        g.Pressed(new GuidePress("click", "More..."), null);
        g.NestedOpened("More");
        var t = g.Text();
        Assert.StartsWith("Nested dialog \"More\" (opened from \"Options\"):", t);
        Assert.Contains("→ Set Depth to 4", t);
        g.NestedClosed("ok", null, new() { F("id:9", "Depth", "edit", "4") });
        Assert.StartsWith("Nested dialog \"Options\" (opened from \"Items\"):", g.Text());
        g.NestedClosed("ok", null, null);
        Assert.StartsWith("✓ Pressed Options...", g.Text());
        Assert.Empty(g.Closed("ok", null, null).Warnings);
    }

    [Fact]
    public void A_warning_in_a_nested_dialog_stays_in_the_list_under_the_press_that_opened_it()
    {
        var step = TwoNested();
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Clear"), null);
        g.NestedOpened("Sure?");
        g.NestedClosed("cancel", null, null);
        var lines = g.Text().Split('\n');
        Assert.Equal("✓ Pressed Clear", lines[0]);
        Assert.Equal("! \"Sure?\": closed with Cancel (the recording: OK)", lines[1]);
    }

    // ---- A2: a context menu part ------------------------------------------------------------------------------------------------

    static Step WithMenu() => Dialog(Open,
        """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[],"read":1}""",
        """{"t":250,"n":3,"type":"context_menu","for":1,"target":"id:1","targetLabel":"Items","targetKind":"listview","kind":"win32","path":["Open"],"fields":[],"read":1}""",
        """{"t":300,"n":4,"type":"dialog_click","for":1,"button":"Apply","fields":[],"read":1}""",
        Close);

    [Fact]
    public void A_menu_part_is_listed_and_followed_when_the_choice_is_seen()
    {
        var step = WithMenu();
        var menu = step.Clicks[1].Menu;
        Assert.NotNull(menu);
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Add"), null);
        Assert.Contains(menu!.Phrase(), g.Text(), StringComparison.OrdinalIgnoreCase);
        g.Pressed(new GuidePress("click", menu.Phrase(), Menu: menu), null);
        Assert.Equal("dialog \"Items\", part 3 of 4", g.Head());
        Assert.Empty(g.Closed("ok", null, null).Warnings.Where(w => w.Contains("not followed")));
    }

    [Fact]
    public void A_menu_part_the_guide_cannot_see_is_passed_at_the_next_recorded_press_and_never_counted_undone()
    {
        var g = new StepGuide(WithMenu()) { MenusFollowed = false };
        g.Pressed(new GuidePress("click", "Add"), null);
        Assert.Contains("Retrace cannot see a menu choice", g.Text());
        g.Pressed(new GuidePress("click", "Apply"), null);   // the next recorded press: the menu choice was made
        Assert.DoesNotContain("You pressed", g.Text());
        Assert.Equal("dialog \"Items\", part 4 of 4", g.Head());
        Assert.Contains("a menu choice Retrace did not see", g.Text());
        Assert.Empty(g.Closed("ok", null, null).Warnings);

        var left = new StepGuide(WithMenu()) { MenusFollowed = false };
        left.Pressed(new GuidePress("click", "Add"), null);
        var end = left.Closed("ok", null, null);
        Assert.DoesNotContain(end.Warnings, w => w.Contains("left undone") && !w.Contains("Apply"));
        Assert.Contains(end.Warnings, w => w.StartsWith("not followed (Retrace cannot see them in this dialog)"));
    }

    [Fact]
    public void Presses_the_guide_cannot_see_are_said_once_and_never_counted_undone()
    {
        var g = new StepGuide(Selected()) { PressesFollowed = false };
        Assert.Equal("Presses in this dialog are not followed while a recording runs: do the parts in order", g.Text().Split('\n')[0]);
        var end = g.Closed("ok", null, Catalog("Group A"));
        Assert.DoesNotContain(end.Warnings, w => w.Contains("left undone"));
        Assert.Contains(end.Warnings, w => w.StartsWith("not followed (Retrace cannot see them in this dialog): press Add"));
    }

    [Fact]
    public void The_dialog_a_menu_choice_opens_shows_the_choice_was_made()
    {
        var step = Dialog(Open,
            """{"t":200,"n":2,"type":"context_menu","for":1,"target":"id:1","targetLabel":"Items","targetKind":"listview","kind":"win32","path":["Edit..."],"fields":[],"read":1}""",
            """{"t":210,"n":3,"type":"modal_enter","title":"Edit item"}""",
            """{"t":250,"n":4,"type":"dialog_values","for":3,"parent":1,"title":"Edit item","fields":[{"key":"id:5","label":"Name","kind":"edit","before":"","after":"q"}],"read":1,"closedWith":"ok"}""",
            """{"t":255,"n":5,"type":"modal_leave"}""", Close);
        Assert.Single(step.Clicks[0].Nested);
        var g = new StepGuide(step) { MenusFollowed = false };
        g.NestedOpened("Edit item");
        Assert.Contains("→ Set Name to q", g.Text());
        g.NestedClosed("ok", null, new() { F("id:5", "Name", "edit", "q") });
        Assert.StartsWith("· ", g.Text().Split('\n')[0]);   // the menu part: passed, not followed
        Assert.Empty(g.Closed("ok", null, null).Warnings);
    }

    // ---- A3: two fields with the same label whose ids changed ---------------------------------------------------------------------

    [Fact]
    public void Two_fields_with_one_label_are_matched_together_like_the_replay_does()
    {
        var step = Dialog(Open,
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Go","fields":[{"key":"id:5","label":"Name","kind":"edit","before":"","after":"a"},{"key":"id:6","label":"Name","kind":"edit","before":"","after":"b"}],"read":2}""", Close);
        var g = new StepGuide(step);
        g.Live(new() { F("id:15", "Name", "edit", "a"), F("id:16", "Name", "edit", "b") });
        var lines = g.Text().Split('\n');
        Assert.Equal("✓ Set Name to a", lines[0]);
        Assert.Equal("✓ Set Name to b", lines[1]);
        g.Live(new() { F("id:15", "Name", "edit", "a"), F("id:16", "Name", "edit", "x") });
        Assert.Equal("→ Set Name to b (now: x)", g.Text().Split('\n')[1]);
        // and at a press
        g.Pressed(new GuidePress("click", "Go"), new() { F("id:15", "Name", "edit", "a"), F("id:16", "Name", "edit", "b") });
        Assert.Empty(g.Closed("ok", null, null).Warnings);
    }

    // ---- A4: which button was pressed ------------------------------------------------------------------------------------------------

    [Fact]
    public void Two_buttons_with_one_text_are_told_apart_by_index_and_by_tab()
    {
        var byIndex = Dialog(Open, """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","index":2,"fields":[],"read":1}""", Close);
        var g = new StepGuide(byIndex);
        g.Pressed(new GuidePress("click", "Add", Index: 1), null);
        Assert.Contains("You pressed Add (button 1 of that name); the recording presses Add (button 2 of that name) here", g.Text());
        Assert.Equal("dialog \"Items\", part 1 of 2", g.Head());
        g.Pressed(new GuidePress("click", "Add", Index: 2), null);
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());

        var byTab = Dialog(Open, """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","tab":"Lines","fields":[],"read":1}""", Close);
        g = new StepGuide(byTab);
        g.Pressed(new GuidePress("click", "Add", Tab: "Text", OnTab: true), null);
        Assert.Equal("dialog \"Items\", part 1 of 2", g.Head());
        g.Pressed(new GuidePress("click", "Add", Tab: "Lines", OnTab: true), null);
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());
    }

    [Fact]
    public void A_wrong_press_of_the_same_text_says_which_page_or_which_button()
    {
        var step = Dialog(Open, """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","index":2,"tab":"Lines","fields":[],"read":1}""", Close);
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Add", Tab: "Text", Index: 2, OnTab: true), null);
        Assert.Contains("! You pressed Add on the Text tab; the recording presses Add on the Lines tab here", g.Text());
        g.Pressed(new GuidePress("click", "Add", Tab: "Lines", Index: 1, OnTab: true), null);
        Assert.Contains("! You pressed Add (button 1 of that name); the recording presses Add (button 2 of that name) here", g.Text());
    }

    [Fact]
    public void A_double_click_is_told_by_its_tree_and_a_toolbar_button_by_its_command_id()
    {
        var dbl = Dialog(Open, """{"t":200,"n":2,"type":"dialog_click","for":1,"kind":"dblclick","button":"B","tree":"id:1","treeLabel":"Parts","path":"A › B","fields":[],"read":1}""", Close);
        Assert.Equal("A › B", dbl.Clicks[0].Path);
        var g = new StepGuide(dbl);
        g.Pressed(new GuidePress("dblclick", "B", "A › B", "Other", Tree: "id:2"), null);
        Assert.Equal("dialog \"Items\", part 1 of 2", g.Head());
        g.Pressed(new GuidePress("dblclick", "B", "A › C", "Parts", Tree: "id:1"), null);
        Assert.Equal("dialog \"Items\", part 1 of 2", g.Head());
        g.Pressed(new GuidePress("dblclick", "B", "A › B", "Parts", Tree: "id:1"), null);
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());
        Assert.Equal("✓ Double-clicked A › B in Parts", g.Text().Split('\n')[0]);

        var tb = Dialog(Open, """{"t":200,"n":2,"type":"dialog_click","for":1,"kind":"toolbar","button":"Zoom","id":4001,"fields":[],"read":1}""", Close);
        g = new StepGuide(tb);
        g.Pressed(new GuidePress("toolbar", "Zoom", Id: 4002), null);
        Assert.Equal("dialog \"Items\", part 1 of 2", g.Head());
        g.Pressed(new GuidePress("toolbar", "button 4001", Id: 4001), null);   // a button without text is known by its id alone
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());
    }

    // ---- A10 / A11: the close --------------------------------------------------------------------------------------------------------

    static Step Selected() => Dialog(Open,
        """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[],"state":[{"key":"id:1","label":"Catalog","kind":"tree","value":"Group A"}],"read":1}""",
        """{"t":900,"n":99,"type":"dialog_values","for":1,"fields":[],"state":[{"key":"id:1","label":"Catalog","kind":"tree","value":"Group A"}],"read":1,"closedWith":"ok"}""");

    static List<DialogField> Catalog(string v) => new() { F("id:1", "Catalog", "tree", v) };

    [Fact]
    public void A_difference_said_at_a_press_is_not_said_again_at_the_close_when_the_close_part_has_it_too()
    {
        var g = new StepGuide(Selected());
        g.Pressed(new GuidePress("click", "Add"), Catalog("Group B"));
        g.Live(Catalog("Group B"));
        Assert.Contains("→ Select Group A in Catalog (now: Group B)", g.Text());   // the close part has the selection too
        var end = g.Closed("ok", null, Catalog("Group B"));
        Assert.Equal("Add was pressed with Catalog = Group B (the recording: Group A)", Assert.Single(end.Warnings));
    }

    [Fact]
    public void A_difference_first_seen_at_the_close_is_worded_by_what_closed_the_dialog()
    {
        var g = new StepGuide(Selected());
        g.Pressed(new GuidePress("click", "Add"), Catalog("Group A"));
        Assert.Equal("OK was pressed with Catalog = Group B (the recording: Group A)", Assert.Single(g.Closed("ok", null, Catalog("Group B")).Warnings));

        g = new StepGuide(Selected());
        g.Pressed(new GuidePress("click", "Add"), Catalog("Group A"));
        var end = g.Closed("click", "Apply", Catalog("Group B"));
        Assert.Contains("closed with Apply (the recording: OK)", end.Warnings);
        Assert.Contains("Apply was pressed with Catalog = Group B (the recording: Group A)", end.Warnings);

        g = new StepGuide(Selected());
        g.Pressed(new GuidePress("click", "Add"), Catalog("Group A"));
        Assert.Equal("the dialog was closed with Catalog = Group B (the recording: Group A)", Assert.Single(g.Closed(null, null, Catalog("Group B")).Warnings));
    }

    [Fact]
    public void A_dialog_the_last_click_closes_that_the_person_closes_with_OK_or_Cancel_is_warned()
    {
        var step = Dialog(Open,
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Yes","fields":[],"read":1}""",
            """{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[],"read":1,"closedWith":"click","button":"Yes"}""");
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Yes"), null);
        Assert.Equal("closed with OK (the recording: the last click closes it)", Assert.Single(g.Closed("ok", null, null).Warnings));
        g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Yes"), null);
        Assert.Equal("closed with Cancel (the recording: the last click closes it)", Assert.Single(g.Closed("cancel", null, null).Warnings));
    }

    [Fact]
    public void A_dialog_that_could_not_be_read_for_a_while_gets_its_marks_back()
    {
        var g = new StepGuide(Selected()) { CannotRead = true };
        g.Live(null);
        Assert.StartsWith("This dialog cannot be read live", g.Text());
        g.CannotRead = false;
        g.Live(Catalog("Group B"));
        var t = g.Text();
        Assert.DoesNotContain("cannot be read", t);
        Assert.Contains("→ Select Group A in Catalog (now: Group B)", t);
    }

    // ---- B: the layout -----------------------------------------------------------------------------------------------------------------

    static Step ThreeParts() => Dialog(Open,
        """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[],"state":[{"key":"id:1","label":"Catalog","kind":"tree","value":"Group A"}],"read":1}""",
        """{"t":300,"n":3,"type":"dialog_click","for":1,"button":"Options...","fields":[{"key":"id:5","label":"Name","kind":"edit","before":"","after":"x"}],"read":1}""",
        Close);

    [Fact]
    public void A_finished_part_is_one_line_with_its_warning_under_it_and_later_parts_are_one_line()
    {
        var g = new StepGuide(ThreeParts());
        Assert.Equal(new[] { "→ Select Group A in Catalog", "→ Press Add", "· Then: press Options..., close it with OK" }, g.Text().Split('\n'));
        g.Pressed(new GuidePress("click", "Add"), Catalog("Group B"));
        g.Live(Catalog("Group A"));
        var lines = g.Text().Split('\n');
        Assert.Equal("✓ Pressed Add", lines[0]);
        Assert.Equal("! Add was pressed with Catalog = Group B (the recording: Group A)", lines[1]);
        Assert.Equal("→ Set Name to x (now: not showing)", lines[2]);   // a field the dialog does not have
        Assert.Equal("→ Press Options...", lines[3]);
        Assert.Equal("· Then: close it with OK", lines[4]);
        Assert.Equal(2, g.CurrentLine);   // the current part starts under the finished one and its warning
    }

    [Fact]
    public void The_wrong_press_line_sits_right_under_the_current_part()
    {
        var g = new StepGuide(ThreeParts());
        g.Pressed(new GuidePress("click", "Mark"), null);
        var lines = g.Text().Split('\n');
        Assert.Equal("→ Press Add", lines[1]);
        Assert.Equal("! You pressed Mark; the recording presses Add here", lines[2]);
        Assert.StartsWith("· Then:", lines[3]);
    }

    [Fact]
    public void More_than_four_finished_parts_are_one_count_and_only_their_warnings()
    {
        var clicks = string.Join(",", Enumerable.Range(1, 6).Select(i => $$"""{"t":{{200 + i}},"n":{{i + 1}},"type":"dialog_click","for":1,"button":"B{{i}}","fields":[],"read":1}"""));
        var step = Dialog(new[] { Open }.Concat(clicks.Split("},{\"t\"").Select((s, i) => i == 0 ? s : "{\"t\"" + s).Select(s => s.EndsWith("}") ? s : s + "}")).Append(Close).ToArray());
        var g = new StepGuide(step);
        for (int i = 1; i <= 5; i++) g.Pressed(new GuidePress("click", "B" + i), null);
        var lines = g.Text().Split('\n');
        Assert.Equal("✓ 5 parts done", lines[0]);
        Assert.Equal("→ Press B6", lines[1]);
    }

    [Fact]
    public void The_unreadable_line_is_first_and_the_other_fields_line_is_last_and_neither_has_a_prefix()
    {
        var step = Dialog(Open,
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Go","fields":[],"state":[{"key":"id:7","label":"Note","kind":"edit","value":"n"}],"read":1}""", Close);
        var g = new StepGuide(step);
        g.Live(new() { F("id:7", "Note", "edit", "other") });
        var lines = g.Text().Split('\n');
        Assert.Equal("Other fields differ from the recording now (information only): \"Note\"", lines[^1]);
        Assert.Equal("→ Press Go", lines[0]);
    }
}
