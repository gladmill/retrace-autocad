using System.Text.Json;
using Retrace.Core;
using Xunit;

namespace Retrace.Tests;

/// <summary>The value "lastEntity:NN" (the last created object in context of the drawing extents) and the window arithmetic of <see cref="ZoomWindow.InContext"/>.</summary>
public class ZoomInContextTests
{
    const double Margin = 0.15;
    static readonly int[] Allowed = { 10, 20, 30, 40, 50, 75, 80, 90, 100 };

    // ---- the value ----

    [Fact]
    public void Allowed_percentages_are_exactly_the_listed_ones() => Assert.Equal(Allowed, PostTestZoomModes.AllowedPercents);

    [Theory]
    [InlineData(10)] [InlineData(20)] [InlineData(30)] [InlineData(40)] [InlineData(50)] [InlineData(75)] [InlineData(80)] [InlineData(90)] [InlineData(100)]
    public void Every_allowed_percentage_is_canonical_and_known(int p)
    {
        var text = "lastEntity:" + p;
        Assert.Equal(text, PostTestZoomModes.Normalize(text, out var known));
        Assert.True(known);
        Assert.Equal(p, PostTestZoomModes.PercentOf(text));
        Assert.Equal(text, RecordZoomRules.Normalize(text));
        Assert.Equal(text, PostTestZoomModes.LastEntityInContext(p));
        Assert.True(PostTestZoomModes.IsLastEntity(text));
    }

    [Theory]
    [InlineData("last 40", "lastEntity:40")]
    [InlineData("lastEntity 40%", "lastEntity:40")]
    [InlineData("lastentity:40", "lastEntity:40")]
    [InlineData("LASTENTITY:75", "lastEntity:75")]
    [InlineData(" \"last_object 50 %\" ", "lastEntity:50")]
    [InlineData("last-created:100", "lastEntity:100")]
    [InlineData("last40", "lastEntity:40")]
    [InlineData("lastEntity:040", "lastEntity:40")]
    public void Lenient_spellings_read_as_the_canonical_form(string text, string expected)
    {
        Assert.Equal(expected, PostTestZoomModes.Normalize(text, out var known));
        Assert.True(known);
    }

    [Theory]
    [InlineData("lastEntity:35", "lastEntity:40")]   // halfway goes to the larger
    [InlineData("last 34", "lastEntity:30")]
    [InlineData("lastEntity:60", "lastEntity:50")]
    [InlineData("lastEntity:62", "lastEntity:50")]
    [InlineData("lastEntity:63", "lastEntity:75")]
    [InlineData("lastEntity:70", "lastEntity:75")]
    [InlineData("lastEntity:0", "lastEntity:10")]
    [InlineData("lastEntity:5", "lastEntity:10")]
    [InlineData("lastEntity:200", "lastEntity:100")]
    [InlineData("lastEntity:99999999999999999999", "lastEntity:100")]
    [InlineData("lastEntity:42.5", "lastEntity:40")]
    public void An_unlisted_percentage_goes_to_the_nearest_allowed_one_never_to_none_and_is_not_known(string text, string expected)
    {
        Assert.Equal(expected, PostTestZoomModes.Normalize(text, out var known));
        Assert.False(known);
        Assert.False(PostTestZoomModes.IsKnown(text));
        Assert.Equal(expected, RecordZoomRules.Normalize(text));
    }

    [Theory]
    [InlineData("lastEntity:")] [InlineData("lastEntity:abc")] [InlineData("lastEntity:4x0")] [InlineData("lastly 40")] [InlineData("40")] [InlineData("extents:40")] [InlineData("none:40")] [InlineData("last.")]
    public void Other_text_is_still_unknown_and_none(string text)
    {
        var v = PostTestZoomModes.Normalize(text, out var known);
        Assert.Equal("none", v);
        Assert.False(known);
    }

    [Fact]
    public void Plain_values_are_unchanged()
    {
        Assert.Equal("lastEntity", PostTestZoomModes.Normalize("lastEntity"));
        Assert.Equal("lastEntity", PostTestZoomModes.Normalize("last"));
        Assert.Equal("lastEntity", PostTestZoomModes.Normalize("2"));
        Assert.Equal("extents", PostTestZoomModes.Normalize("extents"));
        Assert.Equal("none", PostTestZoomModes.Normalize("none"));
        Assert.Null(PostTestZoomModes.PercentOf("lastEntity"));
        Assert.Null(PostTestZoomModes.PercentOf("extents"));
        Assert.Null(PostTestZoomModes.PercentOf(null));
        Assert.Null(PostTestZoomModes.PercentOf("lastEntity:35"));
        Assert.True(PostTestZoomModes.IsLastEntity("lastEntity"));
        Assert.False(PostTestZoomModes.IsLastEntity("extents"));
    }

    [Fact]
    public void The_list_text_names_every_percentage() => Assert.Equal("10, 20, 30, 40, 50, 75, 80, 90 or 100", PostTestZoomModes.AllowedPercentsText);

    [Fact]
    public void Both_settings_keep_the_value_and_round_trip_through_json()
    {
        var s = new RetraceSettings { PostTestZoom = "last 40", RecordZoom = "lastEntity:75" };
        Assert.Equal("lastEntity:40", s.PostTestZoom);
        Assert.Equal("lastEntity:75", s.RecordZoom);
        var back = JsonSerializer.Deserialize<RetraceSettings>(JsonSerializer.Serialize(s))!;
        Assert.Equal(("lastEntity:40", "lastEntity:75"), (back.PostTestZoom, back.RecordZoom));
        Assert.Equal("lastEntity:40", JsonSerializer.Deserialize<RetraceSettings>("{\"postTestZoom\":\"lastEntity:35\"}")!.PostTestZoom);   // a settings file: nearest, not none
        Assert.Equal("lastEntity:10", JsonSerializer.Deserialize<RetraceSettings>("{\"recordZoom\":\"lastEntity:1\"}")!.RecordZoom);
    }

    [Fact]
    public void Header_status_and_difference_note_carry_the_value()
    {
        var s = new RetraceSettings { RecordZoom = "lastEntity:40" };
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(new Dictionary<string, object?> { ["type"] = "header", [SettingsHeader.Field] = SettingsHeader.Snapshot(s) }));
        var hdr = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone());
        var read = SettingsHeader.FromHeader(hdr)!;
        Assert.Contains(("recordZoom", "lastEntity:40"), read);
        Assert.Contains("recordZoom lastEntity:40", SettingsHeader.Line(read));
        var header = JsonDocument.Parse("{\"type\":\"header\",\"recordZoom\":\"last 40%\"}").RootElement;
        Assert.Equal("lastEntity:40", RecordZoomRules.FromHeader(new[] { header }));
        Assert.Null(RecordZoomRules.DifferenceNote("lastEntity:40", "lastentity:40"));
        var note = RecordZoomRules.DifferenceNote("lastEntity:40", "lastEntity");
        Assert.Contains("made with \"lastEntity:40\" and is replayed with \"lastEntity\"", note);
        Assert.NotNull(RecordZoomRules.DifferenceNote("lastEntity:40", "lastEntity:50"));
    }

    // ---- the window ----

    static ZoomWindow W(double ox0, double oy0, double ox1, double oy1, double ex0, double ey0, double ex1, double ey1, double pct, double aspect = 2) =>
        ZoomWindow.InContext(ox0, oy0, ox1, oy1, ex0, ey0, ex1, ey1, pct, aspect, Margin)!.Value;

    static void Near(double expected, double actual) => Assert.True(Math.Abs(expected - actual) <= 1e-9 * Math.Max(1, Math.Abs(expected)), $"expected {expected}, got {actual}");

    [Theory]
    [InlineData(10)] [InlineData(20)] [InlineData(30)] [InlineData(40)] [InlineData(50)] [InlineData(75)] [InlineData(80)] [InlineData(90)] [InlineData(100)]
    public void Every_percentage_gives_that_share_of_the_extents_centred_on_the_object(int p)
    {
        // extents 1000 x 600 (aspect 1.67), viewport aspect 1000/600: the window keeps the shape, so it is exactly p % of both sides; a small circle at the edge
        var w = W(990, 10, 1000, 20, 0, 0, 1000, 600, p, 1000.0 / 600);
        Near(995, w.CenterX); Near(15, w.CenterY);
        Near(1000.0 * p / 100, w.Width); Near(600.0 * p / 100, w.Height);
    }

    [Theory]
    [InlineData(10)] [InlineData(40)] [InlineData(100)]
    public void A_wider_viewport_grows_the_width_never_cuts_the_height(int p)
    {
        var w = W(500, 300, 510, 310, 0, 0, 1000, 600, p, 4);
        Near(505, w.CenterX); Near(305, w.CenterY);
        Near(600.0 * p / 100, w.Height);          // the height is the share of the extents' height
        Near(4 * w.Height, w.Width);
        Assert.True(w.Width >= 1000.0 * p / 100);
    }

    [Theory]
    [InlineData(10)] [InlineData(40)] [InlineData(100)]
    public void A_taller_viewport_grows_the_height_never_cuts_the_width(int p)
    {
        var w = W(500, 300, 510, 310, 0, 0, 1000, 600, p, 0.5);
        Near(1000.0 * p / 100, w.Width);
        Near(w.Width / 0.5, w.Height);
        Assert.True(w.Height >= 600.0 * p / 100);
    }

    [Fact]
    public void A_tall_drawing_and_a_wide_drawing_follow_their_own_sides()
    {
        var tall = W(50, 500, 52, 502, 0, 0, 100, 1000, 40, 1);   // drawing 100 x 1000, square viewport: the height decides
        Near(400, tall.Height); Near(400, tall.Width);
        var wide = W(500, 50, 502, 52, 0, 0, 1000, 100, 40, 1);
        Near(400, wide.Width); Near(400, wide.Height);
        var wideWindow = W(500, 50, 502, 52, 0, 0, 1000, 100, 40, 4);   // viewport as wide as the drawing: 400 x 40 -> shape 4:1 holds exactly
        Near(400, wideWindow.Width); Near(100, wideWindow.Height);
    }

    [Fact]
    public void Extents_not_at_the_origin_and_negative_are_handled()
    {
        var w = W(-510, -310, -500, -300, -1000, -600, -200, -100, 50, 800.0 / 500);
        Near(-505, w.CenterX); Near(-305, w.CenterY);
        Near(400, w.Width); Near(250, w.Height);
    }

    [Fact]
    public void An_object_larger_than_the_window_grows_the_window_to_hold_it_with_the_margin()
    {
        // 10 % of 1000 x 600 is 100 x 60; the object is 300 x 100
        var w = W(100, 100, 400, 200, 0, 0, 1000, 600, 10, 2);
        var own = ZoomWindow.Fit(100, 100, 400, 200, 2, Margin, 1e-6)!.Value;
        Assert.Equal(own, w);
        Near(250, w.CenterX); Near(150, w.CenterY);
        Assert.True(w.Width >= 300 * (1 + 2 * Margin) - 1e-9);
        Assert.True(w.Height >= 100 * (1 + 2 * Margin) - 1e-9);
    }

    [Fact]
    public void An_object_that_only_just_fits_keeps_the_percentage_window_and_one_that_just_does_not_gets_the_object_window()
    {
        // 40 % of 1000 x 600 = 400 x 240; object 0..200 wide needs 260 x (tall enough): fits
        var fits = W(0, 0, 200, 50, 0, 0, 1000, 600, 40, 1000.0 / 600);
        Near(400, fits.Width);
        // object 400 wide needs 520: bigger than 400
        var big = W(0, 0, 400, 50, 0, 0, 1000, 600, 40, 1000.0 / 600);
        Near(520, big.Width);
        Near(520 * 0.6, big.Height);
    }

    [Fact]
    public void The_object_is_whole_in_every_case()
    {
        var rnd = new Random(7);
        foreach (var p in Allowed)
            for (int i = 0; i < 200; i++)
            {
                double ex = rnd.NextDouble() * 5000 + 1, ey = rnd.NextDouble() * 5000 + 1;
                double ow = rnd.NextDouble() * ex, oh = rnd.NextDouble() * ey;
                double ox = rnd.NextDouble() * (ex - ow), oy = rnd.NextDouble() * (ey - oh);
                double aspect = 0.2 + rnd.NextDouble() * 5;
                var w = W(ox, oy, ox + ow, oy + oh, 0, 0, ex, ey, p, aspect);
                Near(aspect, w.Width / w.Height);
                Assert.True(w.Width >= ow * (1 + 2 * Margin) - 1e-6 * ex && w.Height >= oh * (1 + 2 * Margin) - 1e-6 * ey || w.Width >= ow + 2 * Math.Max(ow, oh) * Margin - 1e-6 * ex);
                Assert.True(w.CenterX - w.Width / 2 <= ox + 1e-9 * ex && w.CenterX + w.Width / 2 >= ox + ow - 1e-9 * ex);
                Assert.True(w.CenterY - w.Height / 2 <= oy + 1e-9 * ey && w.CenterY + w.Height / 2 >= oy + oh - 1e-9 * ey);
                Assert.True(w.Width >= ex * p / 100 - 1e-9 * ex && w.Height >= ey * p / 100 - 1e-9 * ey);   // never smaller than the share asked for
            }
    }

    [Fact]
    public void An_object_at_the_edge_of_the_drawing_is_centred_and_the_window_may_reach_beyond_the_extents()
    {
        var corner = W(0, 0, 5, 5, 0, 0, 1000, 600, 100, 1000.0 / 600);
        Near(2.5, corner.CenterX); Near(2.5, corner.CenterY);
        Near(1000, corner.Width); Near(600, corner.Height);
        var far = W(995, 595, 1000, 600, 0, 0, 1000, 600, 10, 1000.0 / 600);
        Near(997.5, far.CenterX); Near(597.5, far.CenterY);
        Near(100, far.Width);
    }

    [Fact]
    public void A_point_like_object_is_centred_with_the_percentage_window()
    {
        var w = W(300, 200, 300, 200, 0, 0, 1000, 600, 20, 1000.0 / 600);
        Near(300, w.CenterX); Near(200, w.CenterY);
        Near(200, w.Width); Near(120, w.Height);
    }

    [Fact]
    public void Zooming_again_gives_the_same_window_whatever_the_view_was()
    {
        var a = W(990, 10, 1000, 20, 0, 0, 1000, 600, 40, 1000.0 / 600);
        var b = ZoomWindow.InContext(990, 10, 1000, 20, 0, 0, 1000, 600, 40, a.Width / a.Height, Margin)!.Value;   // the view the first zoom made
        Assert.Equal(a, b);
        var c = ZoomWindow.InContext(990, 10, 1000, 20, 0, 0, 1000, 600, 40, 1000.0 / 600, Margin)!.Value;
        Assert.Equal(a, c);
        // an object larger than the window: also stable
        var big1 = W(0, 0, 600, 100, 0, 0, 1000, 600, 10, 2);
        var big2 = ZoomWindow.InContext(0, 0, 600, 100, 0, 0, 1000, 600, 10, big1.Width / big1.Height, Margin)!.Value;
        Assert.Equal(big1, big2);
    }

    [Fact]
    public void Rotated_view_boxes_in_view_coordinates_are_used_as_given()
    {
        // a plan view turned 90 degrees: the caller hands over the boxes in DCS; width and height of the extents swap, the window follows them
        double ew = 600, eh = 1000;   // the drawing's 1000 x 600 turned
        var w = W(-5, -5, 5, 5, -300, -500, 300, 500, 50, 1);
        Near(500, w.Height); Near(500, w.Width);
        var shape = W(-5, -5, 5, 5, -300, -500, 300, 500, 50, ew / eh);
        Near(ew * 0.5, shape.Width); Near(eh * 0.5, shape.Height);
    }

    [Fact]
    public void Extents_of_a_vertical_or_horizontal_line_still_work()
    {
        var w = W(0, 40, 0, 60, 0, 0, 0, 100, 50, 2);   // extents 0 wide, 100 high
        Near(50, w.Height); Near(100, w.Width);
        Near(0, w.CenterX); Near(50, w.CenterY);
    }

    [Fact]
    public void Unusable_extents_object_or_numbers_give_null_so_the_caller_falls_back_to_the_plain_zoom()
    {
        // empty drawing (reversed), one point, not finite
        Assert.Null(ZoomWindow.InContext(0, 0, 1, 1, 1e20, 1e20, -1e20, -1e20, 40, 2, Margin));
        Assert.Null(ZoomWindow.InContext(5, 5, 5, 5, 5, 5, 5, 5, 40, 2, Margin));
        Assert.Null(ZoomWindow.InContext(0, 0, 1, 1, 0, 0, 1e-9, 1e-9, 40, 2, Margin));
        Assert.Null(ZoomWindow.InContext(0, 0, 1, 1, 0, 0, double.PositiveInfinity, 10, 40, 2, Margin));
        Assert.Null(ZoomWindow.InContext(0, 0, 1, 1, double.NaN, 0, 10, 10, 40, 2, Margin));
        Assert.Null(ZoomWindow.InContext(double.NaN, 0, 1, 1, 0, 0, 10, 10, 40, 2, Margin));
        Assert.Null(ZoomWindow.InContext(3, 0, 1, 1, 0, 0, 10, 10, 40, 2, Margin));   // reversed object
        Assert.Null(ZoomWindow.InContext(0, 0, 1, 1, 0, 0, 10, 10, 0, 2, Margin));
        Assert.Null(ZoomWindow.InContext(0, 0, 1, 1, 0, 0, 10, 10, 40, 0, Margin));
        Assert.Null(ZoomWindow.InContext(0, 0, 1, 1, 0, 0, 10, 10, 40, double.NaN, Margin));
    }

    [Fact]
    public void The_window_with_100_percent_is_as_large_as_the_extents_in_a_viewport_of_the_same_shape()
    {
        var w = W(10, 10, 20, 20, 0, 0, 400, 100, 100, 4);
        Near(400, w.Width); Near(100, w.Height);
    }

    [Fact]
    public void A_drawing_that_is_one_big_object_gives_the_plain_object_window_at_any_percentage()
    {
        var plain = ZoomWindow.Fit(0, 0, 1000, 600, 1000.0 / 600, Margin, 1e-6)!.Value;
        foreach (var p in Allowed) Assert.Equal(plain.Width, W(0, 0, 1000, 600, 0, 0, 1000, 600, p, 1000.0 / 600).Width, 9);
    }

    // ---- which space ----

    [Theory]
    [InlineData(true, 1, false)] [InlineData(true, 2, false)] [InlineData(true, 1, true)] [InlineData(true, 5, true)] [InlineData(true, 0, true)]
    public void Model_space_is_model_whatever_the_form(bool tile, int cvport, bool pct)
    {
        Assert.Equal(ZoomSpace.Model, ZoomSpaceRule.Decide(tile, cvport, pct, out var why));
        Assert.Null(why);
    }

    [Fact]
    public void A_layout_with_paper_space_active_works_only_for_the_percentage_form()
    {
        Assert.Equal(ZoomSpace.Paper, ZoomSpaceRule.Decide(false, 1, true, out var why));
        Assert.Null(why);
        Assert.Equal(ZoomSpace.LeaveAlone, ZoomSpaceRule.Decide(false, 1, false, out why));
        Assert.Contains("layout", why);
    }

    [Theory]
    [InlineData(2)] [InlineData(3)] [InlineData(64)] [InlineData(0)] [InlineData(-1)]
    public void A_floating_viewport_or_an_unclear_cvport_leaves_the_view_alone(int cvport)
    {
        Assert.Equal(ZoomSpace.LeaveAlone, ZoomSpaceRule.Decide(false, cvport, true, out var why));
        Assert.False(string.IsNullOrEmpty(why));
        Assert.Equal(ZoomSpace.LeaveAlone, ZoomSpaceRule.Decide(false, cvport, false, out _));
    }

    [Fact]
    public void The_read_back_view_agrees_within_a_tiny_tolerance_only()
    {
        var w = new ZoomWindow(100, 50, 400, 240);
        Assert.True(ZoomSpaceRule.ViewAgrees(w, 100, 50, 400, 240));
        Assert.True(ZoomSpaceRule.ViewAgrees(w, 100 + 1e-5, 50, 400, 240 - 1e-5));
        Assert.False(ZoomSpaceRule.ViewAgrees(w, 100.1, 50, 400, 240));
        Assert.False(ZoomSpaceRule.ViewAgrees(w, 100, 50, 401, 240));
        Assert.False(ZoomSpaceRule.ViewAgrees(w, double.NaN, 50, 400, 240));
    }

    [Fact]
    public void A_paper_window_is_the_same_arithmetic_in_paper_units()
    {
        // an A3 sheet 420 x 297 with a title block: a small note at the edge, 20 %, viewport of the sheet's shape
        var w = W(400, 10, 410, 20, 0, 0, 420, 297, 20, 420.0 / 297);
        Near(405, w.CenterX); Near(15, w.CenterY);
        Near(84, w.Width); Near(59.4, w.Height);
    }
}
