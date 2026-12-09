using System.Text.Json;

namespace Retrace.Tests;

/// <summary>RETRACESTEP checklist, third round: buttons outside the tabs, menu parts where menus are followed, a press that ends the one before, parts done, the filler's lists, a dialog hidden for a pick. Synthetic data only.</summary>
public class StepGuideThirdTests
{
    static JsonElement Json(string s) => JsonDocument.Parse(s).RootElement.Clone();
    static Step Dialog(params string[] lines) => Plan.Build(lines.Select(Json)).Single(s => s.Kind == "dialog");
    static DialogField F(string key, string label, string kind, string value) => new(key, label, kind, value, "", null);
    const string Open = """{"t":100,"n":1,"type":"modal_enter","title":"Items"}""";
    const string Close = """{"t":900,"n":99,"type":"dialog_values","for":1,"fields":[],"read":1,"closedWith":"ok"}""";

    // ---- F1 ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_button_outside_the_tabs_pressed_with_another_tab_showing_is_the_right_press()
    {
        // recorded with General showing: an Apply below the tab control carries the tab that was showing
        var step = Dialog(Open, """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Apply","tab":"General","fields":[],"read":1}""", Close);
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Apply", Tab: "Advanced", OnTab: false), null);
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());
        Assert.DoesNotContain("You pressed", g.Text());
        Assert.Empty(g.Closed("ok", null, null).Warnings);
    }

    [Fact]
    public void A_toolbar_button_pressed_with_another_tab_showing_is_found_by_its_command_id()
    {
        var step = Dialog(Open, """{"t":200,"n":2,"type":"dialog_click","for":1,"kind":"toolbar","button":"Zoom","id":4001,"tab":"General","fields":[],"read":1}""", Close);
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("toolbar", "Zoom", Id: 4001, Tab: "Advanced", OnTab: true), null);   // even a mistaken OnTab does not matter for a toolbar button
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());
    }

    [Fact]
    public void The_same_button_on_the_wrong_page_still_warns()
    {
        var step = Dialog(Open, """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","tab":"Lines","fields":[],"read":1}""", Close);
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Add", Tab: "Text", OnTab: true), null);
        Assert.Contains("You pressed Add on the Text tab; the recording presses Add on the Lines tab here", g.Text());
    }

    // ---- F2 / F4 / F5 ------------------------------------------------------------------------------------------------------------

    static Step WithMenu() => Dialog(Open,
        """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Add","fields":[],"read":1}""",
        """{"t":250,"n":3,"type":"context_menu","for":1,"target":"id:1","targetLabel":"Items","targetKind":"listview","kind":"win32","path":["Open"],"fields":[],"read":1}""",
        """{"t":300,"n":4,"type":"dialog_click","for":1,"button":"Apply","fields":[],"read":1}""", Close);

    [Fact]
    public void Where_menus_are_followed_a_press_of_the_next_part_while_a_menu_part_is_current_is_a_wrong_press()
    {
        var g = new StepGuide(WithMenu()) { MenusFollowed = true };
        g.Pressed(new GuidePress("click", "Add"), null);
        g.Pressed(new GuidePress("click", "Apply"), null);
        Assert.Contains("! You pressed Apply;", g.Text());
        Assert.Equal("dialog \"Items\", part 2 of 4", g.Head());
        var end = g.Closed("ok", null, null);
        Assert.Contains(end.Warnings, w => w.Contains("left undone"));
    }

    [Fact]
    public void Where_menus_are_followed_a_menu_part_left_out_is_left_undone_at_the_close()
    {
        var g = new StepGuide(WithMenu()) { MenusFollowed = true };
        g.Pressed(new GuidePress("click", "Add"), null);
        var end = g.Closed("ok", null, null);
        Assert.Contains(end.Warnings, w => w.StartsWith("closed with 2 parts left undone"));
        Assert.DoesNotContain(end.Warnings, w => w.StartsWith("not followed"));
    }

    [Fact]
    public void Where_menus_are_not_followed_the_same_press_passes_the_menu_part()
    {
        var g = new StepGuide(WithMenu()) { MenusFollowed = false };
        g.Pressed(new GuidePress("click", "Add"), null);
        g.Pressed(new GuidePress("click", "Apply"), null);
        Assert.DoesNotContain("You pressed", g.Text());
        Assert.Equal("dialog \"Items\", part 4 of 4", g.Head());
    }

    [Fact]
    public void A_dialog_opened_after_a_menu_part_is_taken_for_the_menu_choices_only_where_menus_are_not_followed()
    {
        var step = Dialog(Open,
            """{"t":200,"n":2,"type":"context_menu","for":1,"target":"id:1","targetLabel":"Items","targetKind":"listview","kind":"win32","path":["Edit..."],"fields":[],"read":1}""",
            """{"t":210,"n":3,"type":"modal_enter","title":"Edit item"}""",
            """{"t":250,"n":4,"type":"dialog_values","for":3,"parent":1,"title":"Edit item","fields":[],"read":1,"closedWith":"ok"}""",
            """{"t":255,"n":5,"type":"modal_leave"}""", Close);
        var followed = new StepGuide(step) { MenusFollowed = true };
        followed.NestedOpened("Edit item");
        Assert.Contains("this dialog is not in the recording", followed.Text());
        var notFollowed = new StepGuide(step) { MenusFollowed = false };
        notFollowed.NestedOpened("Edit item");
        Assert.StartsWith("Nested dialog \"Edit item\"", notFollowed.Text());
    }

    [Fact]
    public void A_press_ends_the_one_before_so_a_dialog_a_wrong_press_opens_is_not_the_earlier_ones()
    {
        var step = Dialog(Open,
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Options...","fields":[],"read":1}""",
            """{"t":210,"n":3,"type":"modal_enter","title":"Item options"}""",
            """{"t":250,"n":4,"type":"dialog_values","for":3,"parent":1,"title":"Item options","fields":[],"read":1,"closedWith":"ok"}""",
            """{"t":255,"n":5,"type":"modal_leave"}""",
            """{"t":300,"n":6,"type":"dialog_click","for":1,"button":"Add","fields":[],"read":1}""", Close);
        var g = new StepGuide(step);
        g.Pressed(new GuidePress("click", "Options..."), null);
        g.Pressed(new GuidePress("click", "Remove"), null);   // wrong, and it opens a dialog that has the same title as the nested one of Options...
        g.NestedOpened("Item options");
        Assert.Contains("this dialog is not in the recording", g.Text());
    }

    [Fact]
    public void Finished_parts_over_the_limit_count_only_followed_ones_and_keep_their_warnings()
    {
        var clicks = Enumerable.Range(1, 6).Select(i => $$"""{"t":{{200 + i}},"n":{{i + 1}},"type":"dialog_click","for":1,"button":"B{{i}}","fields":[{"key":"id:{{i}}","label":"F{{i}}","kind":"edit","before":"","after":"x"}],"read":1}""");
        var step = Dialog(new[] { Open }.Concat(clicks).Append(Close).ToArray());
        var g = new StepGuide(step);
        for (int i = 1; i <= 5; i++) g.Pressed(new GuidePress("click", "B" + i), new() { F("id:" + i, "F" + i, "edit", i == 2 ? "y" : "x") });
        var lines = g.Text().Split('\n');
        Assert.Equal("✓ 5 parts done", lines[0]);
        Assert.Equal("! B2 was pressed with F2 = y (the recording: x)", lines[1]);
        Assert.Equal("→ Set F6 to x", lines[2]);   // the current part follows
    }

    [Fact]
    public void Menu_parts_the_guide_did_not_see_are_said_apart_from_the_done_count()
    {
        var clicks = new List<string>();
        for (int i = 1; i <= 4; i++) clicks.Add($$"""{"t":{{200 + i}},"n":{{i + 1}},"type":"dialog_click","for":1,"button":"B{{i}}","fields":[],"read":1}""");
        clicks.Add("""{"t":210,"n":9,"type":"context_menu","for":1,"target":"id:1","targetLabel":"Items","targetKind":"listview","kind":"win32","path":["Open"],"fields":[],"read":1}""");
        clicks.Add("""{"t":220,"n":10,"type":"dialog_click","for":1,"button":"B6","fields":[],"read":1}""");
        var step = Dialog(new[] { Open }.Concat(clicks).Append(Close).ToArray());
        Assert.True(step.Clicks.Count >= 6);
        var g = new StepGuide(step) { MenusFollowed = false };
        foreach (var c in step.Clicks.Take(4)) g.Pressed(new GuidePress("click", c.Button), null);
        g.Pressed(new GuidePress("click", "B6"), null);   // passes the menu part
        var t = g.Text();
        var lines = t.Split((char)10);
        Assert.Equal("✓ 5 parts done", lines[0]);
        Assert.Equal("· 1 menu choice not seen", lines[1]);
    }

    // ---- F8 / F9 -----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_dropped_radio_still_takes_its_live_field_so_the_next_one_is_matched_like_the_filler_does()
    {
        var step = Dialog(Open,
            """{"t":200,"n":2,"type":"dialog_click","for":1,"button":"Go","fields":[{"key":"id:5","label":"Mode","kind":"radio","before":"on","after":"off"},{"key":"id:6","label":"Mode","kind":"radio","before":"off","after":"on"}],"read":2}""", Close);
        var g = new StepGuide(step);
        g.Live(new() { F("id:15", "Mode", "radio", "off"), F("id:16", "Mode", "radio", "on") });
        Assert.Contains("✓ Choose Mode", g.Text());
    }

    [Fact]
    public void Fields_with_one_label_are_matched_together_at_the_close_too()
    {
        var step = Dialog(Open,
            """{"t":300,"n":3,"type":"dialog_values","for":1,"fields":[{"key":"id:5","label":"Name","kind":"edit","before":"","after":"a"},{"key":"id:6","label":"Name","kind":"edit","before":"","after":"b"}],"read":2,"closedWith":"ok"}""");
        var g = new StepGuide(step);
        Assert.Empty(g.Closed("ok", null, new() { F("id:15", "Name", "edit", "a"), F("id:16", "Name", "edit", "b") }).Warnings);
        g = new StepGuide(step);
        Assert.Equal("OK was pressed with Name = x (the recording: b)", Assert.Single(g.Closed("ok", null, new() { F("id:15", "Name", "edit", "a"), F("id:16", "Name", "edit", "x") }).Warnings));
    }

    // ---- F3 ----------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_window_that_is_gone_is_over_at_once_and_a_hidden_one_only_when_nothing_is_left_for_a_while()
    {
        Assert.True(DialogOver.Decide(windowExists: false, visible: false, modalOpen: true, commandActive: true, hiddenSinceMs: -1, nowMs: 0));
        // hidden for a pick: the command waits at a prompt, so it never counts
        long since = DialogOver.HiddenSince(visible: false, modalOpen: false, commandActive: true, hiddenSinceMs: -1, nowMs: 1000);
        Assert.Equal(-1, since);
        Assert.False(DialogOver.Decide(true, false, false, true, since, 60000));
        // hidden for good: no modal state and no command; over after HiddenMs, not before
        since = DialogOver.HiddenSince(false, false, false, -1, 1000);
        Assert.Equal(1000, since);
        Assert.Equal(1000, DialogOver.HiddenSince(false, false, false, since, 2000));
        Assert.False(DialogOver.Decide(true, false, false, false, since, 1000 + DialogOver.HiddenMs - 1));
        Assert.True(DialogOver.Decide(true, false, false, false, since, 1000 + DialogOver.HiddenMs));
        // it comes back: the clock starts again
        Assert.Equal(-1, DialogOver.HiddenSince(true, false, false, since, 5000));
        Assert.False(DialogOver.Decide(true, true, false, false, -1, 60000));
    }

    [Fact]
    public void A_hidden_dialog_says_it_waits_for_a_pick()
    {
        var g = new StepGuide(Dialog(Open, Close)) { Hidden = true };
        Assert.StartsWith("The dialog is hidden: it waits for a pick in the drawing", g.Text());
    }

    // ---- the same menu choice on other data; a WPF menu inside a dialog whose menus are followed -----------------------------

    static Step MenuOn(string item, string kind = "win32") => Dialog(Open,
        $$"""{"t":250,"n":3,"type":"context_menu","for":1,"target":"id:1","label":"Items","targetKind":"listview","item":"{{item}}","kind":"{{kind}}","path":["Edit","&Rename..."],"fields":[],"read":1}""",
        """{"t":300,"n":4,"type":"dialog_click","for":1,"button":"Apply","fields":[],"read":1}""", Close);

    static MenuChoice Choice(string item, string target = "id:1", string label = "Items", params string[] path) =>
        new("win32", target, label, item, path.Length > 0 ? path : new[] { "Edit", "Rename" }, TargetKind: "listview");

    [Fact]
    public void The_same_menu_choice_on_another_item_is_followed_and_said_as_a_warning()
    {
        var g = new StepGuide(MenuOn("Hammer")) { MenusFollowed = true };
        g.Pressed(new GuidePress("click", "", Menu: Choice("Wrench")), null);
        Assert.Equal("dialog \"Items\", part 2 of 3", g.Head());
        Assert.DoesNotContain("You ", g.Text());
        var w = Assert.Single(g.Closed("ok", null, null).Warnings, x => x.StartsWith("the menu choice was made another way"));
        Assert.Contains("Wrench", w);
        Assert.Contains("(the recording: right-click Hammer in Items, choose Edit", w);
    }

    [Fact]
    public void The_same_menu_choice_on_the_same_item_gives_no_warning_whatever_the_mnemonics_and_the_control_key()
    {
        var g = new StepGuide(MenuOn("Hammer")) { MenusFollowed = true };
        g.Pressed(new GuidePress("click", "", Menu: Choice("Hammer", target: "id:77", path: new[] { "edit", "Rename…" })), null);   // the id changed, the label is the same
        Assert.Equal("dialog \"Items\", part 2 of 3", g.Head());
        g.Pressed(new GuidePress("click", "Apply"), null);
        Assert.Empty(g.Closed("ok", null, null).Warnings);
    }

    [Fact]
    public void Another_menu_item_or_the_menu_of_another_control_is_a_wrong_press()
    {
        var other = new StepGuide(MenuOn("Hammer")) { MenusFollowed = true };
        other.Pressed(new GuidePress("click", "", Menu: Choice("Hammer", path: new[] { "Edit", "Delete" })), null);
        Assert.Equal("dialog \"Items\", part 1 of 3", other.Head());
        Assert.Contains("! You ", other.Text());
        var elsewhere = new StepGuide(MenuOn("Hammer")) { MenusFollowed = true };
        elsewhere.Pressed(new GuidePress("click", "", Menu: Choice("Hammer", target: "id:2", label: "Tools")), null);
        Assert.Equal("dialog \"Items\", part 1 of 3", elsewhere.Head());
    }

    [Fact]
    public void A_WPF_menu_in_a_dialog_whose_menus_are_followed_is_not_seen_so_the_next_press_passes_it()
    {
        // a WinForms dialog that hosts a WPF control: its context menu is recorded as kind "wpf", and the guide's menu watch does not listen to WPF
        var g = new StepGuide(MenuOn("Hammer", "wpf")) { MenusFollowed = true };
        Assert.Contains("Retrace cannot see a menu choice in this dialog", g.Text());
        g.Pressed(new GuidePress("click", "Apply"), null);
        Assert.DoesNotContain("You pressed", g.Text());
        Assert.Equal("dialog \"Items\", part 3 of 3", g.Head());
        Assert.DoesNotContain(g.Closed("ok", null, null).Warnings, x => x.Contains("left undone"));
    }

    [Fact]
    public void A_WPF_menu_part_left_at_the_close_is_not_followed_never_left_undone()
    {
        var g = new StepGuide(MenuOn("Hammer", "wpf")) { MenusFollowed = true };
        var end = g.Closed("ok", null, null);
        Assert.Contains(end.Warnings, x => x.StartsWith("not followed"));
        Assert.Contains(end.Warnings, x => x.StartsWith("closed with 1 part left undone: press Apply"));
    }

    [Fact]
    public void The_same_menu_items_on_another_control_with_the_same_label_are_a_wrong_press()
    {
        // two lists that both show "Files": the recorder keys them label:Files#1 / label:Files#2, and the label alone cannot tell them apart
        var step = Dialog(Open,
            """{"t":250,"n":3,"type":"context_menu","for":1,"target":"label:Files#1","label":"Files","targetKind":"listview","item":"a.txt","kind":"win32","path":["Remove"],"fields":[],"read":1}""", Close);
        var g = new StepGuide(step) { MenusFollowed = true };
        g.Pressed(new GuidePress("click", "", Menu: new MenuChoice("win32", "label:Files#2", "Files", "a.txt", new[] { "Remove" }, TargetKind: "listview")), null);
        Assert.Equal("dialog \"Items\", part 1 of 2", g.Head());
        Assert.Contains("! You ", g.Text());
        g.Pressed(new GuidePress("click", "", Menu: new MenuChoice("win32", "label:Files#1", "Files", "a.txt", new[] { "Remove" }, TargetKind: "listview")), null);
        Assert.Equal("dialog \"Items\", part 2 of 2", g.Head());
        Assert.Empty(g.Closed("ok", null, null).Warnings);
    }

    [Fact]
    public void A_recording_without_the_selection_or_the_item_gives_no_warning_for_them()
    {
        // an older recording: no "selection", no "item", no "noItem"
        var step = Dialog(Open,
            """{"t":250,"n":3,"type":"context_menu","for":1,"target":"id:1","label":"Items","targetKind":"listview","kind":"win32","path":["Refresh"],"fields":[],"read":1}""", Close);
        var several = new StepGuide(step) { MenusFollowed = true };
        several.Pressed(new GuidePress("click", "", Menu: new MenuChoice("win32", "id:1", "Items", "", new[] { "Refresh" }, TargetKind: "listview", NoItem: true, Selection: new[] { "A", "B" })), null);
        Assert.Equal("dialog \"Items\", part 2 of 2", several.Head());
        Assert.Empty(several.Closed("ok", null, null).Warnings);
    }

    [Fact]
    public void A_recording_with_an_item_warns_when_the_menu_was_opened_on_empty_space()
    {
        var g = new StepGuide(MenuOn("Hammer")) { MenusFollowed = true };
        g.Pressed(new GuidePress("click", "", Menu: new MenuChoice("win32", "id:1", "Items", "", new[] { "Edit", "Rename" }, TargetKind: "listview", NoItem: true)), null);
        Assert.Equal("dialog \"Items\", part 2 of 3", g.Head());
        Assert.Contains(g.Closed("ok", null, null).Warnings, x => x.Contains("empty space in Items"));
    }
}
