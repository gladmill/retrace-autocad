using Retrace.Core;

namespace Retrace.Tests;

/// <summary>The third round on fields told by place: what is judged gone and when, a resized dialog or palette is not scaled, the count fallback needs the same layout, pageAt is a property of the box, a page the program makes
/// after the filler's tab switch, Tdoc wording of recordings with and without places. Synthetic data only.</summary>
public class UnlabelledFieldThirdRoundTests
{
    static FieldPlace P(int x, int y, int w = 40, int h = 12) => new(x, y, w, h);
    static FieldPlace OnPage(int x, int y, int w, int h, int pw, int ph) => new(x, y, w, h, false, pw, ph);
    static FieldPlace Scaled(int x, int y, int pw, int ph, double s) => new((int)Math.Round(x * s), (int)Math.Round(y * s), (int)Math.Round(60 * s), (int)Math.Round(12 * s), false, (int)Math.Round(pw * s), (int)Math.Round(ph * s));

    // ---- N2: scales -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0.92)]   // a 125 % layout of boxes placed in scaled pixels: the dialog unit grows faster than the pixels (integer base units), so the boxes show at about 0.9 of their place in units
    [InlineData(0.88)]   // 150 %
    [InlineData(1.1)]
    public void Places_of_boxes_laid_out_in_scaled_pixels_are_found_at_another_scale(double s)
    {
        var rows = new[] { 100, 112, 124 };
        var rec = rows.Select((y, i) => new FieldChange($"label:#203#{i + 1}", "#203", "edit", "", "v", "", null, Scaled(10, y, 200, 300, 1.0))).ToArray();
        var live = rows.Select((y, i) => new LiveField($"label:#203#{i + 1}", "#203", "edit", "", Scaled(10, y, 200, 300, s))).ToList();
        Assert.Equal(new[] { 0, 1, 2 }, FillMatcher.Match(rec, live));
        Assert.Equal(s, PlaceScale.Decide(rec, live, "", rec[0].Place!.Value).Sx, 2);
    }

    [Fact]
    public void A_factor_beyond_the_bound_is_a_resize_not_a_scale()
    {
        var rows = new[] { 100, 112, 124 };
        var rec = rows.Select((y, i) => new FieldChange($"label:#203#{i + 1}", "#203", "edit", "", "v", "", null, Scaled(10, y, 200, 300, 1.0))).ToArray();
        var live = rows.Select((y, i) => new LiveField($"label:#203#{i + 1}", "#203", "edit", "", Scaled(10, y, 200, 300, 1.5))).ToList();
        Assert.Equal((1.0, 1.0), PlaceScale.Decide(rec, live, "", rec[0].Place!.Value));
    }

    [Fact]
    public void A_dialog_twenty_percent_taller_with_unmoved_boxes_gets_the_same_box()
    {
        var ys = new[] { 28, 42, 56, 70, 84, 98 };
        var rec = ys.Select((y, i) => new FieldChange($"label:#203#{i + 1}", "#203", "edit", "", "v", "", null, OnPage(10, y, 40, 12, 200, 200))).ToArray();
        var live = ys.Select((y, i) => new LiveField($"label:#203#{i + 1}", "#203", "edit", "", OnPage(10, y, 40, 12, 200, 240))).ToList();
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5 }, FillMatcher.Match(rec, live, false));   // a step without the flag: the count decides, as in 0.6.24
        Assert.Equal(new[] { -1, -1, -1, -1, -1, -1 }, FillMatcher.Match(rec, live, true));   // a step with the flag on a page of another size: no place is trusted, nothing is guessed
        Assert.Equal((1.0, 1.0), PlaceScale.Decide(rec, live, "", rec[0].Place!.Value));
    }

    [Fact]
    public void A_palette_twenty_five_percent_wider_with_unmoved_check_boxes_gets_the_same_box()
    {
        var xs = new[] { 20, 40, 60, 80, 100 };
        var rec = xs.Select((x, i) => new FieldChange($"label:#0#{i + 1}", "#0", "check", "", "on", "", null, OnPage(x, 10, 10, 10, 200, 100))).ToArray();
        var live = xs.Select((x, i) => new LiveField($"label:#0#{i + 1}", "#0", "check", "", OnPage(x, 10, 10, 10, 250, 100))).ToList();
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, FillMatcher.Match(rec, live, false));
        Assert.Equal(new[] { -1, -1, -1, -1, -1 }, FillMatcher.Match(rec, live, true));
        Assert.Equal((1.0, 1.0), PlaceScale.Decide(rec, live, "", rec[0].Place!.Value));
    }

    [Fact]
    public void A_font_that_rounds_the_two_axes_differently_is_one_drift()
    {
        // measured with the PX sample at font 12: the page is 297 x 112 units recorded and 308 x 107 live; a combo at 151,4 80x12 shows at 156,4 83x11; an edit at 6,34 at 7,32
        var xs = new[] { 6, 56, 121, 151, 178 };
        var rec = xs.Select((x, i) => new FieldChange($"label:#203#{i + 1}", "#203", i == 3 ? "combo" : "edit", "", "v", "", null, new FieldPlace(x, 34, 46, 13, false, 297, 112))).ToArray();
        var live = xs.Select((x, i) => new LiveField($"label:#203#{i + 1}", "#203", i == 3 ? "combo" : "edit", "", new FieldPlace((int)Math.Round(x * 1.037), 32, 48, 12, false, 308, 107))).ToList();
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, FillMatcher.Match(rec, live));
    }

    [Fact]
    public void A_scale_needs_most_of_the_places_to_fit_under_it()
    {
        var rec = new[]
        {
            new FieldChange("label:#203#1", "#203", "edit", "", "v", "", null, OnPage(10, 100, 40, 12, 200, 300)),
            new FieldChange("label:#203#2", "#203", "edit", "", "v", "", null, OnPage(10, 150, 40, 12, 200, 300)),
            new FieldChange("label:#203#3", "#203", "edit", "", "v", "", null, OnPage(10, 200, 40, 12, 200, 300)),
        };
        var live = new List<LiveField> { new("a", "#203", "edit", "", OnPage(9, 90, 36, 11, 180, 270)), new("b", "#203", "edit", "", OnPage(9, 160, 36, 11, 180, 270)) };
        Assert.Equal((1.0, 1.0), PlaceScale.Decide(rec, live, "", rec[0].Place!.Value));
    }

    [Fact]
    public void Palettes_never_match_by_place()
    {
        var rec = new[] { new FieldChange("label:#203#2", "#203", "edit", "", "v", "", null, P(60, 24)) };
        var live = new List<LiveField> { new("a", "#203", "edit", "", P(60, 24)), new("b", "#203", "edit", "", P(60, 50)) };
        Assert.Equal(0, FillMatcher.Match(rec, live)[0]);
        Assert.Equal(1, FillMatcher.Match(rec, live, false, null, null, false)[0]);
    }

    // ---- N3 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_count_is_used_only_when_the_live_layout_is_the_recorded_one()
    {
        var layout = new[]
        {
            new FieldChange("label:#203#1", "#203", "edit", "", "1", "", null, P(10, 10)),
            new FieldChange("label:#203#2", "#203", "edit", "", "2", "", null, P(60, 10)),
            new FieldChange("label:#203#3", "#203", "combo", "", "Dotted", "", null, P(110, 10)),
        };
        var rec = new[] { layout[2] };
        var sameKinds = new List<LiveField> { new("label:#203#1", "#203", "edit", "", P(10, 10)), new("label:#203#2", "#203", "edit", "", P(60, 10)), new("label:#203#3", "#203", "combo", "", P(200, 90)) };
        var otherKinds = new List<LiveField> { new("label:#203#1", "#203", "edit", "", P(10, 10)), new("label:#203#2", "#203", "edit", "", P(60, 10)), new("label:#203#3", "#203", "edit", "", P(200, 90)) };
        var fell = new List<int>();
        Assert.Equal(2, FillMatcher.Match(rec, sameKinds, false, fell, layout)[0]);
        Assert.Equal(new[] { 0 }, fell);
        Assert.Equal(-1, FillMatcher.Match(rec, otherKinds, false, null, layout)[0]);
        var fewer = new List<LiveField> { new("label:#203#1", "#203", "edit", "", P(10, 10)), new("label:#203#2", "#203", "edit", "", P(60, 10)) };
        Assert.Equal(-1, FillMatcher.Match(rec, fewer, false, null, layout)[0]);
        Assert.Equal(1, FillMatcher.Match(new[] { new FieldChange("label:#203#2", "#203", "edit", "", "2", "", null, P(300, 300)) }, fewer, false)[0]);   // no state: today's count rule
    }

    [Fact]
    public void Two_equal_fits_are_a_stop_in_a_recording_with_the_flag_and_the_count_without()
    {
        var rec = new[] { new FieldChange("label:#203#2", "#203", "edit", "", "v", "", null, P(60, 50)) };
        var live = new List<LiveField> { new("label:#203#1", "#203", "edit", "", P(60, 50)), new("label:#203#2", "#203", "edit", "", P(61, 50)) };
        Assert.Equal(-1, FillMatcher.Match(rec, live, true)[0]);
        Assert.Equal(1, FillMatcher.Match(rec, live, false)[0]);
    }

    // ---- N4 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_second_pane_appearing_does_not_change_the_identity_of_the_first_panes_boxes()
    {
        FieldPlace At(int ax) => new(10, 10, 40, 12, false, 130, 60, true, ax, 21);
        DialogField F(string key, string v, long w, int ax) => new(key, "#203", "edit", v, "", null, At(ax), w);
        var t = new FieldTracker();
        t.Observe(new[] { F("label:#203#1", "1", 1, 10) });
        t.Observe(new[] { F("label:#203#1", "5", 1, 10) });
        t.Observe(new[] { F("label:#203#1", "5", 1, 10), F("label:#203#2", "2", 2, 146) });
        t.Observe(new[] { F("label:#203#1", "5", 1, 10), F("label:#203#2", "9", 2, 146) });
        var ch = t.Changes();
        Assert.Equal(2, ch.Count);
        Assert.Contains(ch, c => c.Before == "1" && c.After == "5");
        Assert.Contains(ch, c => c.Before == "2" && c.After == "9");
    }

    [Fact]
    public void The_words_say_pane_only_when_the_layout_has_two_panes()
    {
        FieldPlace At(int ax) => new(10, 10, 40, 12, false, 130, 60, true, ax, 21);
        var one = FieldWords.Apply(new[] { new FieldChange("label:#203#1", "#203", "edit", "1", "5", "", null, At(10)) }, null);
        Assert.Equal("the field in row 1", one[0].Words);
        var two = FieldWords.Apply(new[] { new FieldChange("label:#203#1", "#203", "edit", "1", "5", "", null, At(10)), new FieldChange("label:#203#2", "#203", "edit", "2", "9", "", null, At(146)) }, null);
        Assert.Equal("the field in row 1 of the 2nd pane", two[1].Words);
    }

    // ---- N1 --------------------------------------------------------------------------------------------------------------

    static DialogField Box(string key, string v, long w, long page, int y) => new(key, "#203", "edit", v, "", null, new FieldPlace(10, y, 40, 12, false, 100, 100, true, 1, 1), w, page);

    [Fact]
    public void Nothing_is_judged_at_the_close_when_every_window_is_gone()
    {
        var alive = new HashSet<long> { 1, 2, 100 };
        var t = new FieldTracker { Alive = h => alive.Contains(h) };
        t.Observe(new[] { Box("label:#203#1", "a", 1, 100, 10), Box("label:#203#2", "b", 2, 100, 30) });
        t.Observe(new[] { Box("label:#203#1", "A", 1, 100, 10), Box("label:#203#2", "B", 2, 100, 30) });
        alive.Clear();   // a nested dialog's close is taken once its window is gone: every window is dead
        Assert.Equal(2, t.Changes().Count);
    }

    [Fact]
    public void A_box_that_goes_with_its_page_is_not_gone()
    {
        var alive = new HashSet<long> { 1, 2, 100, 200 };
        var t = new FieldTracker { Alive = h => alive.Contains(h) };
        t.Observe(new[] { Box("label:#203#1", "a", 1, 100, 10), Box("label:#203#2", "b", 2, 200, 30) });
        t.Observe(new[] { Box("label:#203#1", "a", 1, 100, 10), Box("label:#203#2", "B", 2, 200, 30) });
        alive.Remove(2); alive.Remove(200);   // another tab is shown: the program destroys the second page with its boxes
        t.Observe(new[] { Box("label:#203#1", "a", 1, 100, 10) });
        var ch = Assert.Single(t.Changes());
        Assert.Equal("B", ch.After);
    }

    [Fact]
    public void A_box_destroyed_while_its_page_lives_is_dropped_and_flags_a_rebuild()
    {
        var alive = new HashSet<long> { 1, 2, 100 };
        var t = new FieldTracker { Alive = h => alive.Contains(h) };
        t.Observe(new[] { Box("label:#203#1", "a", 1, 100, 10), Box("label:#203#2", "b", 2, 100, 30) });
        t.Observe(new[] { Box("label:#203#1", "a", 1, 100, 10), Box("label:#203#2", "B", 2, 100, 30) });
        alive.Remove(2);   // the model is switched back: the box is destroyed, its page stays
        t.Observe(new[] { Box("label:#203#1", "a", 1, 100, 10) });
        Assert.Empty(t.Changes());
        Assert.True(t.Rebuilt);
    }

    // ---- small 5 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_page_the_program_makes_a_tick_after_the_tab_switch_is_no_box_made()
    {
        var s = new FillSettle();
        Func<long, bool> alive = _ => true;
        s.Look(10, new long[] { 1 }, alive);
        s.TabShown();
        Assert.False(s.Look(10, new long[] { 1 }, alive).BoxesChanged);
        Assert.False(s.Look(20, new long[] { 1, 5, 6 }, alive).BoxesChanged);
        Assert.False(s.Look(21, new long[] { 1, 5, 6, 7 }, alive).BoxesChanged);
        Assert.False(s.Look(21, new long[] { 1, 5, 6, 7 }, alive).BoxesChanged);   // the set stopped changing: quiet ends
        Assert.True(s.Look(21, new long[] { 1, 5, 6, 7, 8 }, alive).BoxesChanged);
        Assert.Equal(1, s.Boxes);
    }

    // ---- Tdoc ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_tdoc_text_of_a_recording_with_places_uses_the_words_and_without_places_is_what_it_was()
    {
        var withPlace = FieldWords.Apply(new[] { new FieldChange("label:#203#1", "#203", "edit", "", "7", "", null, P(10, 10)) }, null)[0];
        Assert.Equal("The field in row 1: 7", TdocPlan.FieldCallout(withPlace));
        Assert.Equal("Set the field in row 1 to 7", TdocPlan.Describe(withPlace));
        var old = FieldWords.Apply(new[] { new FieldChange("label:#203#1", "#203", "edit", "", "7") }, null)[0];
        Assert.Equal("#203: 7", TdocPlan.FieldCallout(old));   // as 0.6.24 wrote it
        Assert.Equal("Set #203 to 7", TdocPlan.Describe(old));
    }

    // ---- R1: boxes anchored to the bottom or right of a resized dialog ---------------------------------------------------

    [Fact]
    public void Check_boxes_anchored_to_the_bottom_of_a_taller_dialog_are_found_by_count()
    {
        // seven id-0 check boxes 14 units apart, anchored to the bottom; the dialog is 40 units taller, so every box moved by 40 and lands on (or near) another box's recorded place
        var ys = new[] { 10, 24, 38, 52, 66, 80, 94 };
        var rec = ys.Select((y, i) => new FieldChange($"label:#0#{i + 1}", "#0", "check", "", "on", "", null, OnPage(10, y, 10, 10, 200, 200))).ToArray();
        var live = ys.Select((y, i) => new LiveField($"label:#0#{i + 1}", "#0", "check", "", OnPage(10, y + 40, 10, 10, 200, 240))).ToList();
        Assert.Equal(new[] { 0, 1, 2, 3, 4, 5, 6 }, FillMatcher.Match(rec, live, false));
        var fell = new List<int>();
        FillMatcher.Match(rec, live, false, fell);
        Assert.NotEmpty(fell);   // the place would have named another box: the filler logs it
        Assert.Equal(new[] { -1, -1, -1, -1, -1, -1, -1 }, FillMatcher.Match(rec, live, true));   // a step with the flag on a page of another size: stop, nothing set in a wrong box
    }

    [Fact]
    public void A_row_of_check_boxes_anchored_to_the_right_is_found_by_count()
    {
        var xs = new[] { 10, 30, 50, 70, 90 };
        var rec = xs.Select((x, i) => new FieldChange($"label:#0#{i + 1}", "#0", "check", "", "on", "", null, OnPage(x, 10, 10, 10, 200, 100))).ToArray();
        var live = xs.Select((x, i) => new LiveField($"label:#0#{i + 1}", "#0", "check", "", OnPage(x + 40, 10, 10, 10, 240, 100))).ToList();
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, FillMatcher.Match(rec, live, false));
    }

    [Fact]
    public void A_rebuilt_step_on_a_page_of_the_recorded_size_is_matched_by_place()
    {
        var rec = new[] { new FieldChange("label:#203#5", "#203", "edit", "", "v", "", null, OnPage(10, 50, 40, 12, 200, 200)) };
        var live = new List<LiveField> { new("label:#203#1", "#203", "edit", "", OnPage(10, 20, 40, 12, 200, 200)), new("label:#203#2", "#203", "edit", "", OnPage(10, 50, 40, 12, 200, 200)) };
        Assert.Equal(1, FillMatcher.Match(rec, live, true)[0]);   // places decide, the count (the 5th) would have found none
    }

    [Fact]
    public void Layouts_that_do_not_agree_in_a_step_without_the_flag_are_matched_by_place()
    {
        var layout = new[]
        {
            new FieldChange("label:#203#1", "#203", "edit", "", "1", "", null, P(10, 10)), new FieldChange("label:#203#2", "#203", "combo", "", "x", "", null, P(60, 10)),
            new FieldChange("label:#203#3", "#203", "edit", "", "3", "", null, P(110, 10)),
        };
        var rec = new[] { layout[2] };
        var other = new List<LiveField> { new("label:#203#1", "#203", "edit", "", P(10, 10)), new("label:#203#2", "#203", "edit", "", P(110, 10)), new("label:#203#3", "#203", "edit", "", P(160, 10)) };
        Assert.Equal(1, FillMatcher.Match(rec, other, false, null, layout)[0]);   // the count (3rd) would be the box at 160: the place decides
    }

    [Fact]
    public void A_value_on_a_page_of_another_size_says_so_in_the_pause_message()
    {
        var v = new FieldChange("label:#203#2", "#203", "edit", "", "7", "", null, OnPage(10, 50, 40, 12, 200, 200)) { Words = "the field in row 3" };
        var failed = FieldFillResult.Fail(v.Shown, "no matching control in the dialog"); failed.Hint = FieldWords.OtherSize(200, 200, 240, 240);
        var msg = FillMatcher.FallbackMessage("Part", null, null, new[] { v }, new[] { failed }, "ok", null);
        Assert.Contains("The dialog is 240 x 240 units, when the test was made it was 200 x 200", msg);
        Assert.Contains("found by where they are", msg);
        Assert.DoesNotContain("recorded", msg);
    }

    // ---- R2 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void One_or_two_places_cannot_confirm_a_scale()
    {
        var rec = new[] { new FieldChange("label:#0#1", "#0", "check", "", "on", "", null, OnPage(100, 100, 10, 10, 300, 200)) };
        var live = new List<LiveField> { new("a", "#0", "check", "", OnPage(120, 120, 10, 10, 360, 240)) };
        Assert.Equal((1.0, 1.0), PlaceScale.Decide(rec, live, "", rec[0].Place!.Value));   // the box really is at 160,140 under 1.2: a coincidence at 120,120 must not confirm it
        var two = rec.Concat(new[] { new FieldChange("label:#0#2", "#0", "check", "", "on", "", null, OnPage(100, 130, 10, 10, 300, 200)) }).ToArray();
        Assert.Equal((1.0, 1.0), PlaceScale.Decide(two, live, "", two[0].Place!.Value));
    }

    [Fact]
    public void The_factor_and_the_shares_are_those_of_the_values_own_page()
    {
        FieldPlace A(int x, int y, int pw, int ph, int ax) => new(x, y, 40, 12, false, pw, ph, true, ax, 5);
        // page one (at 5): 200 x 100 recorded, 220 x 110 live (1.1); page two (at 215): 100 x 100 and 100 x 100 (1.0, its boxes unmoved)
        var rec = new List<FieldChange>();
        var live = new List<LiveField>();
        foreach (var (y, i) in new[] { 10, 30, 50, 70 }.Select((y, i) => (y, i)))
        {
            rec.Add(new FieldChange($"label:#203#{i + 1}", "#203", "edit", "", "v", "", null, A(10, y, 200, 100, 5)));
            live.Add(new LiveField($"label:#203#{i + 1}", "#203", "edit", "", A(11, (int)Math.Round(y * 1.1), 220, 110, 5)));
        }
        foreach (var (y, i) in new[] { 10, 30, 50 }.Select((y, i) => (y, i)))
        {
            rec.Add(new FieldChange($"label:#203#{i + 5}", "#203", "edit", "", "v", "", null, A(10, y, 100, 100, 215)));
            live.Add(new LiveField($"label:#203#{i + 5}", "#203", "edit", "", A(10, y, 100, 100, 215)));
        }
        var f = PlaceScale.Decide(rec, live, "", rec[0].Place!.Value);
        Assert.Equal(1.1, f.Sx, 2);
        Assert.Equal((1.0, 1.0), PlaceScale.Decide(rec, live, "", rec[4].Place!.Value));   // the second page's own sizes agree: no scale
    }

    // ---- small 2, 3, 5 ---------------------------------------------------------------------------------------------------

    [Fact]
    public void A_value_that_only_creates_boxes_after_the_tab_switch_is_a_box_made()
    {
        var s = new FillSettle();
        Func<long, bool> alive = _ => true;
        s.Look(10, new long[] { 1 }, alive);
        s.TabShown();
        s.Look(20, new long[] { 1, 5, 6 }, alive);   // the page appears (quiet)
        s.Applied();                                  // the filler sets the first value on that page
        Assert.True(s.Look(21, new long[] { 1, 5, 6, 7 }, alive).BoxesChanged);   // it made a box (nothing destroyed)
        Assert.Equal(1, s.Boxes);
    }

    [Fact]
    public void Labels_of_the_recorded_layout_are_compared_as_the_matcher_does()
    {
        var layout = new[]
        {
            new FieldChange("label:#203#1", "#203", "edit", "", "1", "", null, P(10, 10)),
            new FieldChange("label:Length › #203#2", "Length › #203", "combo", "", "x", "", null, P(60, 10)),
        };
        var rec = new[] { layout[0] };
        var live = new List<LiveField> { new("label:#203#1", "#203", "edit", "", P(500, 10)), new("label:#203#2", "#203", "edit", "", P(60, 10)) };
        // the 2nd recorded box is a combo, the live one an edit: the leaf label is the same label, so the layouts do not agree and the place decides (nothing at 10,10 here)
        Assert.Equal(-1, FillMatcher.Match(rec, live, false, null, layout)[0]);
    }

    // ---- Q1: a page that measures a few units more or less although no box moved ------------------------------------------

    [Fact]
    public void A_rebuilt_step_on_a_page_a_few_units_taller_finds_the_boxes_at_their_places()
    {
        // four edits exactly at their recorded places; the page is 3 units taller (a tab header whose height is in pixels at another display scale)
        var ys = new[] { 20, 34, 48, 62 };
        var rec = ys.Select((y, i) => new FieldChange($"label:#203#{i + 1}", "#203", "edit", "", "v", "", null, OnPage(10, y, 40, 12, 280, 100))).ToArray();
        var live = ys.Select((y, i) => new LiveField($"label:#203#{i + 1}", "#203", "edit", "", OnPage(10, y, 40, 12, 280, 103))).ToList();
        Assert.Equal(new[] { 0, 1, 2, 3 }, FillMatcher.Match(rec, live, true));
        Assert.True(PlaceScale.SameSize(rec[0].Place!.Value, live[0].Place!.Value));
    }

    [Theory]
    [InlineData(6, true)]
    [InlineData(7, false)]
    public void The_page_size_may_differ_by_three_times_the_place_tolerance_and_no_more(int taller, bool same)
    {
        var recorded = OnPage(10, 20, 40, 12, 280, 100);
        Assert.Equal(same, PlaceScale.SameSize(recorded, OnPage(10, 20, 40, 12, 280, 100 + taller)));
        Assert.Equal(same, PlaceScale.SameSize(recorded, OnPage(10, 20, 40, 12, 280 - taller, 100)));
        Assert.Equal(6, PlaceScale.SizeSlack(recorded));
        Assert.Equal(9, PlaceScale.SizeSlack(new FieldPlace(10, 20, 40, 12, true, 280, 100)));
    }

    [Fact]
    public void Boxes_anchored_to_the_bottom_of_a_page_six_units_taller_are_never_taken_for_their_neighbours()
    {
        // rows 10 units apart (the closest a dialog puts them), anchored to the bottom, the page 6 units taller: every box moved by 6. In a step with the flag the places decide:
        // no box fits its own place any more and none fits its neighbour's (4 units away, the tolerance is 2), so nothing is set anywhere
        var ys = new[] { 10, 20, 30, 40, 50 };
        var rec = ys.Select((y, i) => new FieldChange($"label:#0#{i + 1}", "#0", "check", "", "on", "", null, OnPage(10, y, 10, 10, 200, 100))).ToArray();
        var live = ys.Select((y, i) => new LiveField($"label:#0#{i + 1}", "#0", "check", "", OnPage(10, y + 6, 10, 10, 200, 106))).ToList();
        Assert.Equal(new[] { -1, -1, -1, -1, -1 }, FillMatcher.Match(rec, live, true));
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, FillMatcher.Match(rec, live, false));   // without the flag the count decides, as in 0.6.24
    }
}
