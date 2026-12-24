namespace Retrace.Tests;

/// <summary>Core/DrawingPicks: which picture shows which click in the drawing, where the arrow ends (the mouse point while the view is the same, the world point through the view now when it changed and the mapping is proven), when none is drawn.
/// Synthetic views and pictures only.</summary>
public class DrawingPicksTests
{
    static readonly PxRect Window = new(0, 0, 400, 300);        // a picture of the whole window, logical pixels
    static readonly PxRect Canvas = new(100, 50, 300, 250);     // the drawing view inside it: 200 x 200

    static ViewSpec View(double cx, double cy, double height, double twist = 0, double tx = 0, double ty = 0) =>
        new("model", "Model", 2, new[] { cx, cy }, height, height, new[] { 0.0, 0, 1 }, new[] { tx, ty, 0.0 }, twist);

    static DrawingPick Pick(int n, int x, int y, double[]? world = null, string? key = "k1", ViewSpec? view = null) =>
        new(n, x, y, world, key, view, (IntPtr)1);

    // ---- which picture shows which pick ---------------------------------------------------------------------------------

    [Fact]
    public void A_prompt_picture_shows_the_picks_of_its_own_event_only()
    {
        var pending = new[] { Pick(7, 10, 10), Pick(5, 20, 20), Pick(9, 30, 30), Pick(5, 40, 40) };
        Assert.Equal(new[] { (20, 20), (40, 40) }, DrawingPicks.Shown(pending, 5, "prompt").Select(p => (p.ScreenX, p.ScreenY)));   // both corners of one window, in order picked
        Assert.Equal(new[] { 7 }, DrawingPicks.Shown(pending, 7, "prompt").Select(p => p.N));
        Assert.Empty(DrawingPicks.Shown(pending, 6, "prompt"));   // an event without a pick of its own shows none
    }

    [Fact]
    public void A_pick_whose_own_picture_was_dropped_is_not_shown_by_the_prompt_picture_of_another_event()
    {
        // LINE: the first point (event 5) was clicked and its picture dropped; the second point (event 8) was typed and has a prompt picture of its own
        var pending = new[] { Pick(5, 100, 100) };
        Assert.Empty(DrawingPicks.Shown(pending, 8, "prompt"));
    }

    [Fact]
    public void The_end_picture_of_the_command_shows_what_is_left_in_the_order_picked()
    {
        var pending = new[] { Pick(9, 1, 1), Pick(5, 2, 2), Pick(7, 3, 3), Pick(14, 4, 4) };
        Assert.Equal(new[] { 5, 7, 9 }, DrawingPicks.Shown(pending, 12, "cmd-end").Select(p => p.N));   // 14 belongs to a later event
        Assert.Equal(new[] { 5 }, DrawingPicks.Shown(pending, 6, "cmd-cancel").Select(p => p.N));
        Assert.Equal(new[] { 5, 7 }, DrawingPicks.Shown(pending, 8, "cmd-fail").Select(p => p.N));
    }

    [Fact]
    public void A_command_start_drops_the_picks_noted_before_it()
    {
        var pending = new List<DrawingPick> { Pick(3, 1, 1), Pick(9, 2, 2), Pick(12, 3, 3) };
        Assert.Equal(1, DrawingPicks.DropBefore(pending, 9));
        Assert.Equal(new[] { 9, 12 }, pending.Select(p => p.N));
        Assert.Equal(0, DrawingPicks.DropBefore(pending, 9));
        Assert.Equal(2, DrawingPicks.DropBefore(pending, 100));
        Assert.Empty(pending);
    }

    [Fact]
    public void A_retaken_picture_keeps_its_arrows_only_while_the_view_is_the_one_they_were_placed_in()
    {
        var spots = new List<(int X, int Y)> { (10, 10), (20, 20) };
        Assert.Same(spots, DrawingPicks.RetakeSpots("k1", spots, "k1"));
        Assert.Null(DrawingPicks.RetakeSpots("k1", spots, "k2"));   // the view changed since
        Assert.Null(DrawingPicks.RetakeSpots(null, spots, null));   // both unknown: not the same view
        Assert.Null(DrawingPicks.RetakeSpots("k1", spots, null));
        Assert.Null(DrawingPicks.RetakeSpots("k1", (List<(int X, int Y)>?)null, "k1"));    // the first picture had none
    }

    [Theory]
    [InlineData("ribbon")]
    [InlineData("palette")]
    [InlineData("dialog")]
    [InlineData("cmd-start")]
    [InlineData("mark")]
    public void Pictures_of_other_events_show_no_pick(string kind)
    {
        Assert.Empty(DrawingPicks.Shown(new[] { Pick(1, 1, 1) }, 5, kind));
    }

    // ---- the mapping ---------------------------------------------------------------------------------------------------

    [Fact]
    public void The_view_centre_is_the_middle_of_the_area_and_up_is_up()
    {
        var v = View(50, 50, 100);   // shows 0..100 in both directions in a square area
        var sq = new PxRect(100, 50, 200, 150);
        Assert.Equal((150, 100), DrawingPicks.WorldToScreen(v, new[] { 50.0, 50, 0 }, sq));
        Assert.Equal((110, 140), DrawingPicks.WorldToScreen(v, new[] { 10.0, 10, 0 }, sq));   // low and left in the drawing: low and left on the screen
        Assert.Equal((190, 60), DrawingPicks.WorldToScreen(v, new[] { 90.0, 90, 0 }, sq));
    }

    [Fact]
    public void A_wider_area_shows_more_to_the_sides_and_the_same_height()
    {
        var v = View(50, 50, 100);
        var wide = new PxRect(0, 0, 400, 100);   // aspect 4: shows x from -100 to 200
        Assert.Equal((200, 50), DrawingPicks.WorldToScreen(v, new[] { 50.0, 50, 0 }, wide));
        Assert.Equal((100, 50), DrawingPicks.WorldToScreen(v, new[] { -50.0, 50, 0 }, wide));
        Assert.Equal((300, 50), DrawingPicks.WorldToScreen(v, new[] { 150.0, 50, 0 }, wide));
    }

    [Fact]
    public void A_twisted_view_turns_the_picture_the_way_ViewMath_InView_does()
    {
        var v = View(0, 0, 100, twist: Math.PI / 2);
        var sq = new PxRect(0, 0, 100, 100);
        var spot = DrawingPicks.WorldToScreen(v, new[] { 10.0, 0, 0 }, sq);
        Assert.Equal((50, 40), spot);   // a point 10 along X lies 10 up in the view's own axes
        Assert.True(ViewMath.InView(v, 1, new[] { 10.0, 0, 0 }));
        Assert.False(ViewMath.InView(v, 1, new[] { 60.0, 0, 0 }));
        Assert.Null(DrawingPicks.WorldToScreen(v, new[] { 60.0, 0, 0 }, sq));   // outside the area: no spot
    }

    [Fact]
    public void A_view_that_looks_from_another_target_shifts_the_point()
    {
        var v = View(0, 0, 100, tx: 20, ty: 0);   // target 20 along X: the world point 20 is in the middle
        Assert.Equal((50, 50), DrawingPicks.WorldToScreen(v, new[] { 20.0, 0, 0 }, new PxRect(0, 0, 100, 100)));
    }

    [Fact]
    public void No_mapping_without_a_usable_area_or_view()
    {
        var v = View(0, 0, 100);
        Assert.Null(DrawingPicks.WorldToScreen(v, new[] { 0.0, 0, 0 }, new PxRect(0, 0, 0, 100)));
        Assert.Null(DrawingPicks.WorldToScreen(v, new[] { 0.0, 0 }, new PxRect(0, 0, 100, 100)));
        Assert.Null(DrawingPicks.WorldToScreen(View(0, 0, 0), new[] { 0.0, 0, 0 }, new PxRect(0, 0, 100, 100)));
    }

    // ---- where the arrow ends ------------------------------------------------------------------------------------------

    [Fact]
    public void Same_view_the_arrow_ends_on_the_mouse_point()
    {
        var v = DrawingPicks.Decide(Pick(3, 180, 120), Window, "k1", () => throw new InvalidOperationException("the view is not read when it did not change"), null);
        Assert.Equal((180, 120), (v.X, v.Y));
        Assert.Null(v.Why);
    }

    [Fact]
    public void A_click_outside_the_picture_gets_no_arrow()
    {
        var v = DrawingPicks.Decide(Pick(3, 500, 120), Window, "k1", () => null, null);
        Assert.Null(v.X);
        Assert.Contains("outside the picture", v.Why);
    }

    [Fact]
    public void A_changed_view_without_a_world_point_gets_no_arrow()
    {
        var v = DrawingPicks.Decide(Pick(3, 180, 120), Window, "k2", () => View(50, 50, 50), Canvas);
        Assert.Null(v.X);
        Assert.Contains("no world point", v.Why);
    }

    [Fact]
    public void A_view_that_cannot_be_compared_is_treated_as_changed()
    {
        Assert.Contains("cannot be compared", DrawingPicks.Decide(Pick(3, 180, 120, key: null), Window, "k1", () => null, Canvas).Why);
        Assert.Contains("cannot be compared", DrawingPicks.Decide(Pick(3, 180, 120), Window, null, () => null, Canvas).Why);
    }

    [Fact]
    public void A_zoom_after_the_click_moves_the_arrow_to_where_the_world_point_is_now()
    {
        var before = View(50, 50, 100);
        var world = new[] { 30.0, 70, 0 };
        var (cx, cy) = DrawingPicks.WorldToScreen(before, world, Canvas)!.Value;   // where the person clicked
        var after = View(50, 50, 50);   // zoomed in twice around the same centre
        var v = DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", before), Window, "k2", () => after, Canvas);
        Assert.Null(v.Why);
        var expect = DrawingPicks.WorldToScreen(after, world, Canvas)!.Value;
        Assert.Equal(expect, (v.X!.Value, v.Y!.Value));
        Assert.NotEqual((cx, cy), expect);   // it moved: the mouse point would have been wrong
    }

    [Fact]
    public void A_zoom_that_pushes_the_spot_out_of_the_picture_leaves_the_arrow_out()
    {
        var before = View(50, 50, 100);
        var world = new[] { 95.0, 95, 0 };
        var (cx, cy) = DrawingPicks.WorldToScreen(before, world, Canvas)!.Value;
        var v = DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", before), Window, "k2", () => View(0, 0, 20), Canvas);
        Assert.Null(v.X);
        Assert.Contains("outside", v.Why);
    }

    [Fact]
    public void A_mapping_that_does_not_reproduce_the_click_is_not_used()
    {
        var before = View(50, 50, 100);
        var world = new[] { 30.0, 70, 0 };
        var (cx, cy) = DrawingPicks.WorldToScreen(before, world, Canvas)!.Value;
        // the view the recorder had was stale (the person zoomed just before the click), or the window rectangle is another one: the click does not land where the world point says
        var v = DrawingPicks.Decide(Pick(3, cx + 12, cy, world, "k1", before), Window, "k2", () => View(50, 50, 50), Canvas);
        Assert.Null(v.X);
        Assert.Contains("not proven", v.Why);
        var other = DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", before), Window, "k2", () => View(50, 50, 50), new PxRect(100, 50, 300, 150));
        Assert.Null(other.X);
    }

    [Fact]
    public void A_changed_view_needs_the_view_of_the_click_the_window_and_the_view_now()
    {
        var before = View(50, 50, 100);
        var world = new[] { 30.0, 70, 0 };
        var (cx, cy) = DrawingPicks.WorldToScreen(before, world, Canvas)!.Value;
        Assert.Contains("view of the click is not known", DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", null), Window, "k2", () => before, Canvas).Why);
        Assert.Contains("rectangle is not known", DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", before), Window, "k2", () => before, null).Why);
        Assert.Contains("cannot be read", DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", before), Window, "k2", () => null, Canvas).Why);
    }

    [Fact]
    public void A_click_in_a_layout_or_a_viewport_of_one_gets_no_mapped_arrow_after_a_view_change()
    {
        var model = View(50, 50, 100);
        var world = new[] { 30.0, 70, 0 };
        var (cx, cy) = DrawingPicks.WorldToScreen(model, world, Canvas)!.Value;
        var layout = model with { Space = "paper" };
        var viewport = model with { Space = "viewport" };
        Assert.Contains("layout", DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", layout), Window, "k2", () => model, Canvas).Why);
        Assert.Contains("layout", DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", viewport), Window, "k2", () => model, Canvas).Why);
        Assert.Contains("layout", DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", model), Window, "k2", () => layout, Canvas).Why);
        // unchanged view: the mouse point is still true there
        Assert.Equal(cx, DrawingPicks.Decide(Pick(3, cx, cy, world, "k1", layout), Window, "k1", () => null, Canvas).X);
    }

    // ---- the arrows ---------------------------------------------------------------------------------------------------

    static byte[] Plain(int w, int h) { var px = new byte[w * h * 4]; Array.Fill(px, (byte)0x80); return px; }

    [Fact]
    public void One_arrow_ends_exactly_on_the_spot_scaled_to_the_picture()
    {
        // the window 400 x 300 saved at half size: the spot 200,150 is at 100,75 in the picture
        var a = DrawingPicks.Arrows(new[] { (200, 150) }, Window, 200, 150, Plain(200, 150));
        Assert.Single(a);
        Assert.Equal((100, 75), (a[0].TipX, a[0].TipY));
        Assert.True(a[0].StartX != a[0].TipX || a[0].StartY != a[0].TipY);
    }

    [Fact]
    public void Several_spots_get_one_arrow_each_in_the_order_picked_each_ending_on_its_spot()
    {
        var spots = new[] { (100, 100), (200, 200), (300, 120), (150, 250) };
        var a = DrawingPicks.Arrows(spots, Window, 400, 300, Plain(400, 300));
        Assert.Equal(4, a.Count);
        for (int i = 0; i < spots.Length; i++) Assert.Equal(spots[i], (a[i].TipX, a[i].TipY));
    }

    [Fact]
    public void Two_clicks_on_the_same_spot_get_one_arrow()
    {
        var a = DrawingPicks.Arrows(new[] { (100, 100), (200, 150), (100, 100) }, Window, 400, 300, Plain(400, 300));
        Assert.Equal(2, a.Count);
        Assert.Equal((100, 100), (a[0].TipX, a[0].TipY));
        Assert.Equal((200, 150), (a[1].TipX, a[1].TipY));
        Assert.Single(DrawingPicks.Arrows(new[] { (100, 100), (100, 100) }, Window, 400, 300, Plain(400, 300)));
    }

    [Fact]
    public void No_spots_no_arrows()
    {
        Assert.Empty(DrawingPicks.Arrows(Array.Empty<(int, int)>(), Window, 400, 300, Plain(400, 300)));
    }

    // ---- which clicks are picks ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData("point", true, "mouse", true, true, true)]
    [InlineData("corner", true, "mouse", true, true, true)]
    [InlineData("selection", true, "mouse", true, true, true)]
    [InlineData("entity", true, "mouse", true, true, true)]
    [InlineData("distance", true, "mouse", true, true, true)]
    [InlineData("point", false, "mouse", true, true, false)]    // not claimed as input (a toolbar button of ours, a scripted answer)
    [InlineData("point", true, "keys", true, true, false)]      // typed
    [InlineData("point", true, null, true, true, false)]
    [InlineData("point", true, "mouse", false, true, false)]    // the press was not in the drawing window
    [InlineData("point", true, "mouse", true, false, false)]    // another input came after the press
    [InlineData("keyword", true, "mouse", true, true, false)]   // a keyword from a menu or the dynamic input is no point in the drawing
    [InlineData("string", true, "mouse", true, true, false)]
    [InlineData("integer", true, "mouse", true, true, false)]
    public void Only_a_claimed_left_click_in_the_drawing_answering_a_pointing_prompt_is_a_pick(string kind, bool claimed, string? by, bool inDrawing, bool newest, bool expected)
    {
        Assert.Equal(expected, DrawingPicks.IsPick(kind, claimed, by, inDrawing, newest));
    }
}
