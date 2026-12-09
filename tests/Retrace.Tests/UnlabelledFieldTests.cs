using System.Text.Json;
using Retrace.Core;

namespace Retrace.Tests;

/// <summary>Fields with no label of their own and no control id of their own (a label painted by the dialog, one id for many boxes, check boxes with id 0): the place that tells them apart, the tracker that pairs
/// two reads by it, the matcher that finds the box at a recorded place, the order of the changes, the words a person is given, the settle rules. Synthetic data only.</summary>
public class UnlabelledFieldTests
{
    static FieldPlace P(int x, int y, int w = 40, int h = 12) => new(x, y, w, h);

    // a page of boxes that all have id 203: the layout the dialog has for one choice of its driving combo
    static List<DialogField> Page(string model, string type, params (string Kind, string Value, int X, int Y, long Win)[] boxes)
    {
        var raw = new List<RawControl>
        {
            new(203, "#203", "combo", model, Place: P(60, 6), Tab: "Setup"),
            new(203, "#203", "combo", type, Place: P(60, 24), Tab: "Setup"),
        };
        foreach (var b in boxes) raw.Add(new RawControl(203, "#203", b.Kind, b.Value, Place: P(b.X, b.Y), Tab: "Setup"));
        var fields = DialogFieldsCore.BuildMapped(raw).Select(x => x.Field).ToList();
        // window handles as the reader gives them: a number per box
        long w = 100;
        return fields.Select((f, i) => f with { Window = i < 2 ? ++w : boxes[i - 2].Win }).ToList();
    }

    // ---- the place -------------------------------------------------------------------------------------------------------

    [Fact]
    public void Place_in_dialog_units_does_not_change_with_the_scale()
    {
        // a box at 30,12 units: 60 x 24 px where a unit is 2 px, 90 x 36 at 3 px (the pixels of 4 x 8 units are 8 x 16 and 12 x 24)
        var small = FieldPlace.FromPixels(60, 24, 80, 24, 8, 16);
        var big = FieldPlace.FromPixels(90, 36, 120, 36, 12, 24);
        Assert.Equal(new FieldPlace(30, 12, 40, 12), small);
        Assert.Equal(small, big);
    }

    [Fact]
    public void Place_falls_back_to_pixels_at_96_dpi_when_there_is_no_dialog_unit()
    {
        Assert.Equal(new FieldPlace(100, 40, 80, 20, true), FieldPlace.FromPixels96(150, 60, 120, 30, 144));
        Assert.Equal(new FieldPlace(10, 10, 5, 5, true), FieldPlace.FromPixels(10, 10, 5, 5, 0, 0));
    }

    [Fact]
    public void Near_allows_two_units_and_never_takes_a_neighbour()
    {
        Assert.True(P(30, 12).Near(P(32, 10)));
        Assert.False(P(30, 12).Near(P(33, 12)));
        Assert.False(P(30, 12).Near(P(30, 24)));   // the next row is a box height away (12 units or more)
        Assert.False(P(30, 12).Near(new FieldPlace(30, 12, 40, 12, true)));   // another unit is never the same place
        Assert.True(new FieldPlace(30, 12, 1, 1, true).Near(new FieldPlace(33, 9, 1, 1, true)));
    }

    [Fact]
    public void Place_goes_into_json_and_comes_back()
    {
        var d = new Dictionary<string, object?>();
        FieldPlace.Write(d, P(30, 12));
        FieldPlace.Write(d, null);
        var json = JsonSerializer.Serialize(d);
        Assert.Equal("""{"place":[30,12,40,12]}""", json);
        Assert.Equal(P(30, 12), FieldPlace.FromJson(JsonDocument.Parse(json).RootElement));
        var px = new Dictionary<string, object?>(); FieldPlace.Write(px, new FieldPlace(1, 2, 3, 4, true));
        Assert.Equal(new FieldPlace(1, 2, 3, 4, true), FieldPlace.FromJson(JsonDocument.Parse(JsonSerializer.Serialize(px)).RootElement));
        Assert.Null(FieldPlace.FromJson(JsonDocument.Parse("""{"key":"id:1"}""").RootElement));
        Assert.Null(FieldPlace.FromJson(JsonDocument.Parse("""{"place":[1,2,3]}""").RootElement));
        Assert.Null(FieldPlace.FromJson(JsonDocument.Parse("""{"place":["a",2,3,4]}""").RootElement));
        Assert.Equal(7, FieldPlace.OrderFromJson(JsonDocument.Parse("""{"order":7}""").RootElement));
        Assert.Equal(0, FieldPlace.OrderFromJson(JsonDocument.Parse("""{"key":"x"}""").RootElement));
    }

    // ---- which fields carry it -------------------------------------------------------------------------------------------

    [Fact]
    public void A_dialog_with_labels_and_ids_carries_no_place_and_keys_as_before()
    {
        var raw = new List<RawControl> { new(1001, "Name", "edit", "a", Place: P(10, 10)), new(1002, "Rows", "edit", "5", Place: P(10, 30)) };
        var f = DialogFieldsCore.Build(raw);
        Assert.All(f, x => Assert.Null(x.Place));
        Assert.Equal(new[] { "id:1001", "id:1002" }, f.Select(x => x.Key));
    }

    [Fact]
    public void A_dialog_with_a_field_told_by_its_count_gives_every_field_its_place_and_keeps_the_keys()
    {
        var raw = new List<RawControl>
        {
            new(203, "#203", "combo", "A", Place: P(60, 6)), new(203, "#203", "edit", "1", Place: P(60, 40)),
            new(1004, "Lock", "check", "on", Place: P(10, 80)), new(0, "#0", "check", "off", Place: P(200, 6)), new(0, "#0", "check", "off", Place: P(200, 20)),
        };
        var f = DialogFieldsCore.Build(raw);
        Assert.Equal(new[] { "label:#203#1", "label:#203#2", "id:1004", "label:#0#1", "label:#0#2" }, f.Select(x => x.Key));
        Assert.All(f, x => Assert.NotNull(x.Place));
    }

    // ---- the tracker -----------------------------------------------------------------------------------------------------

    [Fact]
    public void The_tracker_pairs_the_open_and_the_close_scan_by_place_not_by_count()
    {
        // open layout: Model, Type, Width, Length, Height (an edit), Finish (a combo); close layout (another model): the boxes that were made again sit at the end, so the counts shifted
        var open = Page("Model A", "Std", ("edit", "10", 60, 50, 1), ("edit", "20", 60, 66, 2), ("edit", "0", 60, 82, 3), ("combo", "Plain", 60, 98, 4));
        var close = Page("Model B", "Light", ("combo", "Plain", 60, 98, 9), ("edit", "15", 60, 50, 7), ("edit", "20", 60, 66, 8));
        var t = new FieldTracker();
        t.Observe(open);
        t.Observe(close);
        var ch = t.Changes();
        // Model and Type are the same boxes; the Width box was made again (another window): its baseline is the new default, so no change; Height is gone; nothing is paired by count
        Assert.Contains(ch, c => c.Label == "#203" && c.Place == P(60, 6) && c.Before == "Model A" && c.After == "Model B");
        Assert.Contains(ch, c => c.Place == P(60, 24) && c.Before == "Std" && c.After == "Light");
        Assert.DoesNotContain(ch, c => c.Place == P(60, 50));   // made again, 15 is its default
        Assert.DoesNotContain(ch, c => c.Place == P(60, 98));   // the combo kept its place, but is another window with the same value
        Assert.Equal(2, ch.Count);
    }

    [Fact]
    public void A_change_in_a_box_that_stays_is_a_change_even_when_the_count_moved()
    {
        var a = Page("Model A", "Std", ("edit", "10", 60, 50, 1), ("combo", "Plain", 60, 66, 2));
        var b = Page("Model A", "Std", ("combo", "Plain", 60, 66, 2), ("edit", "30", 60, 50, 1));   // the same windows, listed in another order
        var t = new FieldTracker();
        t.Observe(a); t.Observe(b);
        var ch = Assert.Single(t.Changes());
        Assert.Equal("10", ch.Before); Assert.Equal("30", ch.After); Assert.Equal(P(60, 50), ch.Place);
    }

    [Fact]
    public void The_order_is_the_read_in_which_the_value_was_first_seen_to_change()
    {
        var read0 = Page("Model A", "Std", ("edit", "10", 60, 50, 1), ("edit", "20", 60, 66, 2));
        var t = new FieldTracker();
        t.Observe(read0);
        var read1 = read0.Select(f => f.Place == P(60, 66) ? f with { Value = "25" } : f).ToList();   // the second edit first
        t.Observe(read1);
        t.Observe(read1);
        var read2 = read1.Select(f => f.Place == P(60, 50) ? f with { Value = "12" } : f).ToList();
        t.Observe(read2);
        var ch = t.Changes();
        var second = ch.Single(c => c.Place == P(60, 66)); var first = ch.Single(c => c.Place == P(60, 50));
        Assert.True(second.Order > 0 && first.Order > second.Order);
        t.Rebase();
        Assert.Empty(t.Changes());
    }

    [Fact]
    public void A_field_without_a_place_is_tracked_by_its_key_as_before()
    {
        var t = new FieldTracker();
        t.Observe(new[] { new DialogField("id:1001", "Name", "edit", "a") });
        t.Observe(new[] { new DialogField("id:1001", "Name", "edit", "b") });
        var c = Assert.Single(t.Changes());
        Assert.Null(c.Place);
        Assert.Equal("a", c.Before);
    }

    [Fact]
    public void State_leaves_out_the_fields_that_changed_by_place()
    {
        var a = Page("Model A", "Std", ("edit", "10", 60, 50, 1));
        var b = a.Select(f => f.Place == P(60, 50) ? f with { Value = "11" } : f).ToList();
        var t = new FieldTracker();
        t.Observe(a); t.Observe(b);
        var ch = t.Changes();
        var st = t.State(ch);
        Assert.Equal(2, st.Count);
        Assert.DoesNotContain(st, f => f.Place == P(60, 50));
    }

    // ---- the matcher -----------------------------------------------------------------------------------------------------

    static LiveField L(string key, string kind, int x, int y, string tab = "Setup") => new($"tab:{tab}|{key}", "#203", kind, tab, P(x, y));

    [Fact]
    public void A_recorded_field_with_a_place_is_the_live_field_at_that_place_not_the_nth()
    {
        // recorded `label:#203#5` was an edit at 60,66; in this layout the 5th box is a combo and the edit is the 4th
        var rec = new[] { new FieldChange("tab:Setup|label:#203#5", "#203", "edit", "1", "0", "Setup", null, P(60, 66)) };
        var live = new List<LiveField>
        {
            L("label:#203#1", "combo", 60, 6), L("label:#203#2", "combo", 60, 24), L("label:#203#3", "edit", 60, 50), L("label:#203#4", "edit", 60, 66), L("label:#203#5", "combo", 60, 82),
        };
        Assert.Equal(3, FillMatcher.Match(rec, live)[0]);
    }

    [Fact]
    public void A_recorded_place_with_no_live_box_there_is_no_field_never_the_nth()
    {
        var rec = new[] { new FieldChange("tab:Setup|label:#203#3", "#203", "edit", "1", "0", "Setup", null, P(60, 90)) };
        var live = new List<LiveField> { L("label:#203#1", "combo", 60, 6), L("label:#203#2", "combo", 60, 24), L("label:#203#3", "edit", 60, 50) };
        Assert.Equal(-1, FillMatcher.Match(rec, live)[0]);
    }

    [Fact]
    public void A_recording_without_a_place_matches_as_before()
    {
        var rec = new[] { new FieldChange("tab:Setup|label:#203#2", "#203", "combo", "1", "0", "Setup") };
        var live = new List<LiveField> { L("label:#203#1", "combo", 60, 6), L("label:#203#2", "combo", 60, 24) };
        Assert.Equal(1, FillMatcher.Match(rec, live)[0]);
        // and a live dialog that gives no places (UI Automation) is matched by count even when the recording has them
        var recPlace = new[] { new FieldChange("tab:Setup|label:#203#2", "#203", "combo", "1", "0", "Setup", null, P(60, 24)) };
        var noPlaces = live.Select(l => l with { Place = null }).ToList();
        Assert.Equal(1, FillMatcher.Match(recPlace, noPlaces)[0]);
    }

    [Fact]
    public void The_place_tolerates_a_unit_of_rounding_and_the_kind_and_tab_must_agree()
    {
        var rec = new[] { new FieldChange("tab:Setup|label:#203#2", "#203", "combo", "a", "b", "Setup", null, P(60, 24)) };
        Assert.Equal(0, FillMatcher.Match(rec, new List<LiveField> { L("label:#203#9", "combo", 61, 25) })[0]);
        Assert.Equal(-1, FillMatcher.Match(rec, new List<LiveField> { L("label:#203#9", "edit", 60, 24) })[0]);   // an edit at the place is no combo
        Assert.Equal(-1, FillMatcher.Match(rec, new List<LiveField> { L("label:#203#9", "combo", 60, 24, "Other") })[0]);
    }

    [Fact]
    public void Two_recorded_fields_do_not_take_one_live_box_and_check_boxes_with_id_zero_are_told_by_place()
    {
        LiveField Chk(int n, int y) => new($"label:#0#{n}", "#0", "check", "", P(200, y));
        var rec = new[]
        {
            new FieldChange("label:#0#1", "#0", "check", "off", "on", "", null, P(200, 36)),
            new FieldChange("label:#0#2", "#0", "check", "off", "on", "", null, P(200, 6)),
        };
        var live = new List<LiveField> { Chk(1, 6), Chk(2, 21), Chk(3, 36) };
        Assert.Equal(new[] { 2, 0 }, FillMatcher.Match(rec, live));
    }

    // ---- the words -------------------------------------------------------------------------------------------------------

    static List<(string Kind, FieldPlace Place)> Pg(params (string Kind, int X, int Y)[] boxes) => boxes.Select(b => (b.Kind, P(b.X, b.Y))).ToList();

    [Fact]
    public void Words_count_rows_and_boxes_of_one_noun_in_reading_order_on_the_page()
    {
        var page = Pg(("combo", 60, 6), ("combo", 60, 24), ("edit", 60, 50), ("edit", 130, 50), ("edit", 60, 66), ("check", 200, 6));
        Assert.Equal("the 2nd field in row 3", FieldWords.Name("edit", P(130, 50), page));
        Assert.Equal("the 1st field in row 3", FieldWords.Name("edit", P(60, 50), page));
        Assert.Equal("the field in row 4", FieldWords.Name("edit", P(60, 66), page));
        Assert.Equal("the drop-down list in row 1", FieldWords.Name("combo", P(60, 6), page));   // the only drop-down list of its row, a check box beside it does not count
        Assert.Equal("the check box in row 1", FieldWords.Name("check", P(200, 6), page));
        Assert.Null(FieldWords.Name("edit", P(5, 5), page));
        Assert.Equal("1st 2nd 3rd 4th 11th 12th 13th 21st 22nd", string.Join(" ", new[] { 1, 2, 3, 4, 11, 12, 13, 21, 22 }.Select(FieldWords.Ordinal)));
    }

    [Fact]
    public void A_row_of_mixed_kinds_counts_the_check_boxes_a_person_counts()
    {
        // a drop-down list, then check box A, then check box B, in one row: B is the 2nd check box, not the 3rd box
        var page = Pg(("combo", 10, 20), ("check", 70, 20), ("check", 120, 20));
        Assert.Equal("the 1st check box in row 1", FieldWords.Name("check", P(70, 20), page));
        Assert.Equal("the 2nd check box in row 1", FieldWords.Name("check", P(120, 20), page));
        Assert.Equal("the drop-down list in row 1", FieldWords.Name("combo", P(10, 20), page));
    }

    [Fact]
    public void Boxes_a_few_units_apart_are_one_row()
    {
        var page = Pg(("edit", 10, 20), ("edit", 100, 22), ("edit", 10, 40));
        Assert.Equal("the 2nd field in row 1", FieldWords.Name("edit", P(100, 22), page));
    }

    [Fact]
    public void The_pixel_fallback_counts_rows_with_a_wider_gap()
    {
        FieldPlace Px(int x, int y) => new(x, y, 60, 18, true);
        var page = new List<(string, FieldPlace)> { ("edit", Px(10, 100)), ("edit", Px(120, 108)), ("edit", Px(10, 130)) };   // 8 px apart: one row at the pixel gap (9), 30 px: the next
        Assert.Equal("the 2nd field in row 1", FieldWords.Name("edit", Px(120, 108), page));
        Assert.Equal("the field in row 2", FieldWords.Name("edit", Px(10, 130), page));
        Assert.Null(FieldWords.Name("edit", P(10, 100), page));   // a place in dialog units is not on a page of pixels
    }

    [Theory]
    [InlineData("#203", true)]
    [InlineData("#0", true)]
    [InlineData("#-1", true)]
    [InlineData("Length › #203", true)]
    [InlineData("Length › #-1", true)]
    [InlineData("#", false)]
    [InlineData("#-", false)]
    [InlineData("#12a", false)]
    [InlineData("Width", false)]
    public void The_fallback_label_rule_is_one_rule(string label, bool expected) => Assert.Equal(expected, FieldWords.IsFallbackLabel(label));

    [Fact]
    public void A_value_with_the_fallback_label_is_named_by_where_it_is_and_the_id_stays_out_of_the_text()
    {
        var state = new List<FieldChange> { new("label:#203#1", "#203", "combo", "", "A", "Setup", null, P(60, 6)), new("id:3", "Units", "radio", "", "mm", "", null, P(10, 120)) };
        var values = new List<FieldChange> { new("tab:Setup|label:#203#4", "#203", "edit", "0\"", "0\"", "Setup", null, P(130, 50)) };
        var one = Assert.Single(FieldWords.Apply(values, state));
        Assert.Equal("the field in row 2", one.Words);
        var text = DialogFieldsCore.Describe(one)!;
        Assert.DoesNotContain("#203", text);
        Assert.StartsWith("Set the field in row 2 to", text);
        var plain = new FieldChange("id:1001", "Name", "edit", "", "x", "", null, P(10, 10));
        Assert.Equal("Set Name to x", DialogFieldsCore.Describe(FieldWords.Apply(new[] { plain }, state).Single()));
    }

    [Fact]
    public void The_state_entries_are_named_too_so_no_note_says_the_id()
    {
        var values = new List<FieldChange> { new("tab:Setup|label:#203#4", "#203", "edit", "1", "2", "Setup", null, P(130, 50)) };
        var state = new List<FieldChange> { new("tab:Setup|label:#203#1", "#203", "combo", "", "A", "Setup", null, P(60, 6)), new("tab:Setup|label:#203#2", "#203", "list", "", "x", "Setup", null, P(60, 24)) };
        var named = FieldWords.ApplyToState(state, values);
        Assert.Equal(new[] { "the drop-down list in row 1", "the list in row 3" }.Length, named.Count);
        Assert.All(named, n => Assert.DoesNotContain("#", n.Shown));
        Assert.DoesNotContain("#", DialogState.DifferNote(named.Select(n => n.Shown).ToList(), true));
    }

    [Fact]
    public void A_recording_without_places_gets_the_noun_alone_never_a_count()
    {
        var c = new FieldChange("label:#203#3", "#203", "combo", "a", "b");
        var named = Assert.Single(FieldWords.Apply(new[] { c }, null));
        Assert.Equal("the drop-down list", named.Words);
        Assert.True(FieldWords.NeedsNoPlaceNote(named));
        var msg = FillMatcher.FallbackMessage("Part", null, null, new[] { named }, new[] { FieldFillResult.Fail(named.Shown, "x") }, "ok", null);
        Assert.Contains("set the drop-down list to b", msg);
        Assert.Contains("recording it again with this version names them by their place", msg);
        Assert.DoesNotContain("#", msg);
    }

    [Fact]
    public void The_pause_message_names_the_box_by_place_with_what_it_shows()
    {
        var v = new FieldChange("tab:Setup|label:#203#4", "#203", "edit", "", "0", "Setup", null, P(130, 50)) { Words = "the 2nd box in row 3" };
        var failed = FieldFillResult.Fail(v.Shown, "value is \"0\"\" after setting"); failed.Now = "0\"";
        var msg = FillMatcher.FallbackMessage("Part", "t.md", 4, new[] { v }, new[] { failed }, "ok", null);
        Assert.Equal("A dialog opens: Part. Filled 0 of 1 values; on the Setup tab: set the 2nd box in row 3 to 0 (it shows 0\" now) yourself, then close it with OK (see t.md, step 4).", msg);
        Assert.DoesNotContain("#", msg);
        // a box with a label of its own: the message is as it was
        var plain = new FieldChange("id:1", "Width", "edit", "", "5");
        var failed2 = FieldFillResult.Fail("Width", "x"); failed2.Now = "6";
        Assert.DoesNotContain("shows", FillMatcher.FallbackMessage("Part", null, null, new[] { plain }, new[] { failed2 }, "ok", null));
    }

    // ---- the recording ---------------------------------------------------------------------------------------------------

    static List<Step> Build(params string[] lines) => Plan.Build(lines.Select(l => JsonDocument.Parse(l).RootElement.Clone()));

    [Fact]
    public void A_recorded_dialog_is_replayed_in_the_order_the_person_changed_the_fields_and_named_by_place()
    {
        var steps = Build(
            """{"type":"modal_enter","n":1,"title":"Part"}""",
            """{"type":"dialog_values","for":1,"read":4,"closedWith":"ok","fields":[{"key":"tab:Setup|label:#203#3","label":"#203","kind":"edit","before":"1","after":"2","tab":"Setup","place":[60,50,40,12],"order":9},{"key":"tab:Setup|label:#203#1","label":"#203","kind":"combo","before":"A","after":"B","tab":"Setup","place":[60,6,40,12],"order":2}],"state":[{"key":"tab:Setup|label:#203#2","label":"#203","kind":"combo","value":"Std","tab":"Setup","place":[60,24,40,12]}]}""");
        var d = steps.Single(s => s.Kind == "dialog");
        Assert.Equal(new[] { "B", "2" }, d.Values.Select(v => v.After));
        Assert.All(d.Values, v => Assert.NotNull(v.Words));
        Assert.Equal("the drop-down list in row 1", d.Values[0].Words);
        Assert.Equal("the field in row 3", d.FieldState.Count == 1 ? d.Values[1].Words : "");
        Assert.Equal(P(60, 6), d.Values[0].Place);
        Assert.Equal(P(60, 24), d.FieldState.Single().Place);
    }

    [Fact]
    public void An_older_recording_is_read_as_it_was()
    {
        var steps = Build(
            """{"type":"modal_enter","n":1,"title":"Part"}""",
            """{"type":"dialog_values","for":1,"read":3,"closedWith":"ok","fields":[{"key":"label:#203#3","label":"#203","kind":"edit","before":"1","after":"2"},{"key":"label:#203#1","label":"#203","kind":"combo","before":"A","after":"B"}]}""");
        var d = steps.Single(s => s.Kind == "dialog");
        Assert.Equal(new[] { "label:#203#3", "label:#203#1" }, d.Values.Select(v => v.Key));   // list order, not sorted
        Assert.All(d.Values, v => Assert.Null(v.Place));
        Assert.Equal(new[] { "the field", "the drop-down list" }, d.Values.Select(v => v.Words));   // no place: the noun alone, never the id and never a count
        Assert.DoesNotContain("#", DialogFieldsCore.Describe(d.Values[0]));
    }

    [Fact]
    public void Values_that_do_not_all_carry_an_order_keep_the_recorded_order()
    {
        var values = new List<FieldChange> { new("a", "A", "edit", "", "1", Order: 5), new("b", "B", "edit", "", "2") };
        Assert.Equal(new[] { "a", "b" }, FieldWords.Prepare(values, null).Select(v => v.Key));
    }

    // ---- the settle rules ------------------------------------------------------------------------------------------------

    [Fact]
    public void The_set_of_controls_changed_only_when_two_known_keys_differ()
    {
        Assert.False(DialogSettle.Changed(0, 5));
        Assert.False(DialogSettle.Changed(5, 0));
        Assert.False(DialogSettle.Changed(5, 5));
        Assert.True(DialogSettle.Changed(5, 6));
    }
}
