using System.Text.Json;
using Xunit;

namespace Retrace.Tests;

public class ShotMarksTests
{
    static readonly ViewSpec Plan = new("model", "Model", 2, new[] { 50.0, 40.0 }, 100, 200, new[] { 0.0, 0, 1 }, new[] { 0.0, 0, 0 }, 0);   // 200 x 100 units centred on (50,40)
    static readonly PxRect Area = new(100, 100, 500, 300);   // 400 x 200 px: 2 px per unit

    // ---- projection ----

    [Fact]
    public void A_world_box_lands_where_the_view_puts_it()
    {
        // world (0,0)-(10,20): x from 100 + (0.5 + (0-50)/200) * 400 = 100 + 0.25*400 = 200 ; y top = 100 + (0.5 - (20-40)/100) * 200 = 100 + 0.7*200 = 240
        var b = MarkPlacement.ScreenBox(Plan, Area, new[] { 0.0, 0, 0 }, new[] { 10.0, 20, 0 });
        Assert.Equal(new PxRect(200, 240, 220, 280), b);
    }

    [Fact]
    public void A_twisted_view_turns_the_box()
    {
        var turned = Plan with { Twist = Math.PI / 2, Center = new[] { 0.0, 0 }, Target = new[] { 0.0, 0, 0 } };
        // a point on the +X axis is at (x cos t - y sin t, x sin t + y cos t) of the view's axes: (0, x) for 90 degrees; the view's own box here is 200 wide, 100 high, so 10 units up is 20 px
        var b = MarkPlacement.ScreenBox(turned, Area, new[] { 10.0, 0, 0 }, new[] { 10.0, 0, 0 })!.Value;
        Assert.InRange((b.Left + b.Right) / 2, 299, 301);
        Assert.InRange((b.Top + b.Bottom) / 2, 179, 181);
    }

    [Fact]
    public void No_box_without_a_usable_view_or_area()
    {
        Assert.Null(MarkPlacement.ScreenBox(Plan, new PxRect(0, 0, 0, 0), new[] { 0.0, 0, 0 }, new[] { 1.0, 1, 0 }));
        Assert.Null(MarkPlacement.ScreenBox(Plan with { Height = 0 }, Area, new[] { 0.0, 0, 0 }, new[] { 1.0, 1, 0 }));
        Assert.Null(MarkPlacement.ScreenBox(Plan, Area, new[] { double.NaN, 0, 0 }, new[] { 1.0, 1, 0 }));
        Assert.Null(MarkPlacement.ScreenBox(Plan, Area, new[] { 0.0 }, new[] { 1.0 }));
    }

    [Fact]
    public void A_point_object_gets_a_frame_you_can_see()
    {
        var pic = MarkPlacement.ObjectBox(Plan, Area, new PxRect(0, 0, 800, 600), 800, 600, new[] { 50.0, 40, 0 }, new[] { 50.0, 40, 0 }, out var why);
        Assert.Null(why);
        Assert.Equal(MarkPlacement.MinSide, pic!.Value.Width);
        Assert.Equal(MarkPlacement.MinSide, pic.Value.Height);
        Assert.Equal(300, (pic.Value.Left + pic.Value.Right) / 2);
        Assert.Equal(200, (pic.Value.Top + pic.Value.Bottom) / 2);
    }

    [Fact]
    public void An_object_outside_the_drawing_area_has_no_box_and_one_sticking_out_keeps_its_visible_part()
    {
        var src = new PxRect(0, 0, 800, 600);
        Assert.Null(MarkPlacement.ObjectBox(Plan, Area, src, 800, 600, new[] { 1000.0, 40, 0 }, new[] { 1010.0, 50, 0 }, out var why));
        Assert.NotNull(why);
        var part = MarkPlacement.ObjectBox(Plan, Area, src, 800, 600, new[] { 90.0, 30, 0 }, new[] { 400.0, 50, 0 }, out _)!.Value;
        Assert.Equal(Area.Right, part.Right);   // clipped at the edge of the drawing area, not the picture
    }

    [Fact]
    public void Boxes_follow_the_scale_of_the_picture()
    {
        // the picture is the screen rectangle (0,0)-(800,600) saved at half size
        Assert.Equal(new PxRect(50, 25, 150, 75), MarkPlacement.ToPicture(new PxRect(0, 0, 800, 600), 400, 300, new PxRect(100, 50, 300, 150)));
        Assert.Equal((200, 150), MarkPlacement.PointToPicture(new PxRect(0, 0, 800, 600), 400, 300, 400, 300));
        Assert.Null(MarkPlacement.PointToPicture(new PxRect(0, 0, 800, 600), 400, 300, 900, 300));
        Assert.Null(MarkPlacement.ToPicture(new PxRect(0, 0, 800, 600), 400, 300, new PxRect(900, 0, 1000, 10)));
    }

    // ---- which marks survive ----

    [Fact]
    public void A_click_mark_follows_the_mark_guard()
    {
        var src = new PxRect(0, 0, 1000, 800);
        var m = MarkPlacement.ClickMark(src, 1000, 800, new PxRect(10, 10, 60, 30), (20, 20), out var why)!;
        Assert.Null(why);
        Assert.Equal(Markers.Click, m.Kind);
        Assert.Equal(new PxRect(10, 10, 60, 30), m.Box);
        // a click that is not on the rectangle leaves the mark out, with a reason for the log
        Assert.Null(MarkPlacement.ClickMark(src, 1000, 800, new PxRect(10, 10, 60, 30), (400, 400), out why));
        Assert.NotNull(why);
        // a rectangle outside the picture
        Assert.Null(MarkPlacement.ClickMark(src, 1000, 800, new PxRect(2000, 10, 2060, 30), null, out why));
        Assert.NotNull(why);
        // nothing known
        Assert.Null(MarkPlacement.ClickMark(src, 1000, 800, null, null, out why));
    }

    [Fact]
    public void A_known_point_without_a_rectangle_is_an_at()
    {
        var m = MarkPlacement.ClickMark(new PxRect(0, 0, 1000, 800), 500, 400, null, (200, 100), out _)!;
        Assert.Null(m.Box);
        Assert.Equal((100, 50), m.At);
        Assert.Null(MarkPlacement.ClickMark(new PxRect(0, 0, 1000, 800), 500, 400, null, (2000, 100), out var why));
        Assert.NotNull(why);
    }

    [Fact]
    public void Up_to_sixty_objects_each_get_a_box_more_get_one()
    {
        var items = Enumerable.Range(0, 60).Select(i => new MarkPlacement.Boxed(new PxRect(i, i, i + 10, i + 10), "A" + i, "new")).ToList();
        var each = MarkPlacement.Boxes(Markers.Result, items, 60, null);
        Assert.Equal(60, each.Count);
        Assert.All(each, m => { Assert.Equal("new", m.What); Assert.NotNull(m.Handle); });

        var many = MarkPlacement.Boxes(Markers.Result, items, 61, null);
        var one = Assert.Single(many);
        Assert.Null(one.Handle);
        Assert.Equal(new PxRect(0, 0, 69, 69), one.Box);

        var entities = MarkPlacement.Boxes(Markers.Entity, items.Take(3).ToList(), 3, 31);
        Assert.All(entities, m => { Assert.Equal(Markers.Entity, m.Kind); Assert.Equal(31, m.For); Assert.Null(m.What); });
    }

    [Fact]
    public void One_union_box_says_changed_only_when_all_changed()
    {
        var a = new MarkPlacement.Boxed(new PxRect(0, 0, 10, 10), "1", "changed");
        var b = new MarkPlacement.Boxed(new PxRect(20, 0, 30, 10), "2", "new");
        Assert.Equal("changed", MarkPlacement.Boxes(Markers.Result, new[] { a, a }, 100, null).Single().What);
        Assert.Equal("new", MarkPlacement.Boxes(Markers.Result, new[] { a, b }, 100, null).Single().What);
    }

    // ---- merging the database events ----

    [Fact]
    public void Made_and_changed_is_new_made_and_erased_is_nothing()
    {
        var c = new ChangeSet();
        c.Appended(1); c.Modified(1);                       // made, then touched up: new
        c.Appended(2); c.Erased(2, true);                   // made and erased within the step: not listed
        c.Modified(3);                                      // an old object changed
        c.Erased(4, true);                                  // an old object erased
        c.Erased(5, true); c.Erased(5, false);              // erased and brought back (undo): nothing
        c.Erased(6, true); c.Erased(6, false); c.Modified(6);   // brought back and changed
        Assert.Equal(new[] { (1L, "new"), (3L, "changed"), (4L, "erased"), (6L, "changed") }, c.Resolve());
    }

    [Fact]
    public void Events_in_any_order_give_the_same_result_and_repeats_do_not_count_twice()
    {
        var c = new ChangeSet();
        for (int i = 0; i < 100; i++) c.Modified(7);
        c.Appended(8);
        for (int i = 0; i < 100; i++) c.Modified(8);
        Assert.Equal(2, c.Tracked);
        Assert.Equal(new[] { (7L, "changed"), (8L, "new") }, c.Resolve());
    }

    [Fact]
    public void A_bulk_step_stops_being_followed()
    {
        var c = new ChangeSet();
        for (int i = 0; i < ChangeSet.MaxTracked + 10; i++) c.Appended(i);
        Assert.True(c.Overflow);
        Assert.Equal(ChangeSet.MaxTracked, c.Tracked);
        c.Clear();
        Assert.False(c.Overflow);
        Assert.Empty(c.Resolve());
    }

    [Fact]
    public void The_summary_counts_by_what_type_and_layer()
    {
        var s = ChangeSet.Summarize(new[]
        {
            ("changed", "LINE", "0"), ("new", "POINT", "HOLES"), ("new", "POINT", "HOLES"), ("new", "LWPOLYLINE", "PLATE"), ("erased", "CIRCLE", "0"), ("new", "POINT", "HOLES"),
        });
        Assert.Equal(new[]
        {
            new ObjectChange("new", "POINT", "HOLES", 3), new ObjectChange("new", "LWPOLYLINE", "PLATE", 1), new ObjectChange("changed", "LINE", "0", 1), new ObjectChange("erased", "CIRCLE", "0", 1),
        }, s);
    }

    // ---- view ----

    [Fact]
    public void Only_a_plan_view_of_the_model_tab_has_a_view_text()
    {
        Assert.NotNull(ViewKeys.Of(Plan));
        Assert.NotNull(ViewKeys.Of(Plan with { Space = "paper", Layout = "Layout1" }));   // a layout's paper space has one too, naming the layout
        Assert.Null(ViewKeys.Of(Plan with { Space = "viewport" }));
        Assert.Null(ViewKeys.Of(Plan with { Direction = new[] { 1.0, 1, 1 } }));      // isometric
        Assert.Null(ViewKeys.Of(Plan with { Direction = new[] { 0.0, 0, -1 } }));     // looking up
        Assert.Null(ViewKeys.Of(null));
    }

    [Fact]
    public void The_view_text_is_stable_against_noise_and_changes_with_the_view()
    {
        var a = ViewKeys.Of(Plan)!;
        Assert.Equal(a, ViewKeys.Of(Plan with { Height = 100.00000000001, Center = new[] { 50.000000000001, 40.0 } }));
        Assert.NotEqual(a, ViewKeys.Of(Plan with { Height = 101 }));
        Assert.NotEqual(a, ViewKeys.Of(Plan with { Center = new[] { 51.0, 40.0 } }));
        Assert.NotEqual(a, ViewKeys.Of(Plan with { Target = new[] { 1.0, 0, 0 } }));
        Assert.NotEqual(a, ViewKeys.Of(Plan with { Twist = 0.5 }));
        Assert.DoesNotContain("-0", ViewKeys.Of(Plan with { Center = new[] { -0.0, 40.0 } })!);
    }

    // ---- the recorded form ----

    static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();

    [Fact]
    public void Marks_survive_the_writer_and_the_reader()
    {
        var info = new ShotInfo(1400, 788, new List<ShotMark>
        {
            new(Markers.Click, Box: new PxRect(10, 20, 60, 40)),
            new(Markers.Click, At: (5, 6)),
            new(Markers.Point, At: (700, 400), For: 33),
            new(Markers.Input, Box: new PxRect(300, 200, 380, 220), For: 31, Key: "spacingBox"),
            new(Markers.Entity, Box: new PxRect(100, 100, 200, 150), For: 52, Handle: "2A4"),
            new(Markers.Result, Box: new PxRect(100, 100, 200, 150), What: "new", Handle: "2A5"),
        }, new PxRect(0, 120, 1400, 700), "plan 0,0 50,40 h100 t0");
        var fields = ShotMarksJson.Fields(info);
        var e = new Dictionary<string, object?> { ["type"] = "shot", ["n"] = 9 };
        foreach (var (k, v) in fields) e[k] = v;
        var back = ShotMarksJson.Read(Parse(JsonSerializer.Serialize(e)))!;
        Assert.Equal(1400, back.Width);
        Assert.Equal(788, back.Height);
        Assert.Equal(info.Area, back.Area);
        Assert.Equal(info.View, back.View);
        Assert.Equal(info.Marks, back.Marks);
    }

    [Fact]
    public void The_written_event_has_the_names_of_the_spec()
    {
        var info = new ShotInfo(100, 50, new List<ShotMark> { new(Markers.Point, At: (7, 8), For: 3), new(Markers.Result, Box: new PxRect(1, 2, 30, 40), What: "changed", Handle: "FF") }, new PxRect(0, 10, 100, 50), "plan");
        var json = JsonSerializer.Serialize(ShotMarksJson.Fields(info).ToDictionary(x => x.Key, x => x.Value));
        Assert.Equal("[100,50]", Parse(json).GetProperty("size").GetRawText());
        Assert.Equal("[0,10,100,50]", Parse(json).GetProperty("area").GetRawText());
        var marks = Parse(json).GetProperty("marks");
        Assert.Equal("{\"k\":\"p\",\"at\":[7,8],\"for\":3}", marks[0].GetRawText());
        Assert.Equal("{\"k\":\"r\",\"box\":[1,2,30,40],\"what\":\"changed\",\"h\":\"FF\"}", marks[1].GetRawText());
    }

    [Fact]
    public void Nothing_to_say_writes_nothing_and_a_picture_without_marks_has_size_only()
    {
        Assert.Empty(ShotMarksJson.Fields(null));
        Assert.Empty(ShotMarksJson.Fields(new ShotInfo(0, 0, new List<ShotMark>())));
        var f = ShotMarksJson.Fields(new ShotInfo(10, 20, new List<ShotMark>()));
        Assert.Equal(new[] { "size" }, f.Select(x => x.Key));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{\"size\":[0,0]}")]
    [InlineData("{\"size\":\"big\"}")]
    [InlineData("{\"size\":[1,2,3]}")]
    [InlineData("{\"size\":[100,\"x\"]}")]
    public void An_older_or_broken_event_has_no_info(string json) => Assert.Null(ShotMarksJson.Read(Parse(json)));

    [Fact]
    public void Garbage_marks_are_skipped_and_the_good_ones_kept()
    {
        var shot = Parse("""
            {"size":[100,50],"area":[5,5,5,5],"view":7,"marks":[
              "x", 3, null,
              {"k":"z","box":[1,1,5,5]},
              {"k":"c"},
              {"k":"c","box":[1,1]},
              {"k":"c","box":[5,5,1,1]},
              {"k":"cc","box":[1,1,5,5]},
              {"k":"c","box":[1,1,"a",5]},
              {"k":"p","at":[10,20],"for":"seven","key":4,"what":false,"h":1},
              {"k":"i","box":[1.4,2.6,50,60],"for":31,"key":"a"}
            ]}
            """);
        var info = ShotMarksJson.Read(shot)!;
        Assert.Null(info.Area);           // an empty area is no area
        Assert.Null(info.View);           // a number is not a view text
        Assert.Equal(2, info.Marks.Count);
        Assert.Equal(new ShotMark(Markers.Point, At: (10, 20)), info.Marks[0]);
        Assert.Equal(new ShotMark(Markers.Input, Box: new PxRect(1, 3, 50, 60), For: 31, Key: "a"), info.Marks[1]);
    }

    [Fact]
    public void The_objects_of_an_end_event_go_both_ways_and_garbage_is_left_out()
    {
        var list = new List<ObjectChange> { new("new", "POINT", "HOLES", 12), new("changed", "LINE", "0", 1) };
        var e = new Dictionary<string, object?> { ["type"] = "cmd_end", ["objects"] = ShotMarksJson.ObjectsJson(list) };
        Assert.Equal(list, ShotMarksJson.ReadObjects(Parse(JsonSerializer.Serialize(e))));
        Assert.Null(ShotMarksJson.ObjectsJson(new List<ObjectChange>()));
        Assert.Null(ShotMarksJson.ObjectsJson(null));

        var bad = Parse("""{"objects":[1,{"what":"made","type":"X"},{"what":"new"},{"what":"new","type":"LINE","count":0},{"what":"erased","type":"CIRCLE","layer":5,"count":"two"}]}""");
        Assert.Equal(new[] { new ObjectChange("erased", "CIRCLE", "", 1) }, ShotMarksJson.ReadObjects(bad));
        Assert.Empty(ShotMarksJson.ReadObjects(Parse("{}")));
        Assert.Empty(ShotMarksJson.ReadObjects(Parse("{\"objects\":3}")));
        Assert.Empty(ShotMarksJson.ReadObjects(Parse("[]")));
    }

    [Fact]
    public void A_point_symbol_reaches_as_far_as_it_is_drawn()
    {
        Assert.Equal(5, MarkPlacement.PointReach(34, 4, 110));          // PDSIZE in drawing units
        Assert.Equal(6.875, MarkPlacement.PointReach(3, 0, 110), 6);      // 0 = 5 % of the viewport
        Assert.Equal(13.75, MarkPlacement.PointReach(35, -10, 110), 6);    // negative = that percentage
        Assert.Equal(0, MarkPlacement.PointReach(0, 4, 110));           // a dot
        Assert.Equal(0, MarkPlacement.PointReach(1, 4, 110));           // nothing
        Assert.Equal(5, MarkPlacement.PointReach(32, 4, 110));          // a circle alone
        Assert.Equal(0, MarkPlacement.PointReach(34, double.NaN, 110));
    }

    [Fact]
    public void An_edit_that_is_part_of_a_control_gives_the_whole_control()
    {
        var edit = new PxRect(97, 102, 180, 118);
        Assert.Equal(new PxRect(95, 100, 200, 120), MarkPlacement.FieldOuter(edit, new PxRect(95, 100, 200, 120)));   // NumericUpDown
        Assert.Equal(edit, MarkPlacement.FieldOuter(edit, new PxRect(0, 0, 400, 300)));                              // the dialog's page
        Assert.Equal(edit, MarkPlacement.FieldOuter(edit, new PxRect(100, 100, 200, 120)));                          // does not surround it
        Assert.Equal(edit, MarkPlacement.FieldOuter(edit, null));
    }

    [Fact]
    public void Every_object_box_has_a_margin()
    {
        var src = new PxRect(0, 0, 800, 600);
        var b = MarkPlacement.ObjectBox(Plan, Area, src, 800, 600, new[] { 0.0, 0, 0 }, new[] { 10.0, 20, 0 }, out _)!.Value;
        Assert.Equal(new PxRect(198, 238, 222, 282), b);   // 200..220 x 240..280 plus 2 px
    }

    [Fact]
    public void The_state_of_an_object_tells_changed_from_erased()
    {
        var c = new ChangeSet();
        c.Erased(1, true);                       // ERASE: gone, where it was
        c.Modified(2);                           // MOVE: not where it was
        c.Modified(3); c.Erased(3, true);        // changed, then erased: not where the answer saw it
        c.Erased(4, true); c.Erased(4, false);   // undo: brought back
        Assert.Equal(2, c.StateOf(1));
        Assert.Equal(1, c.StateOf(2));
        Assert.Equal(1, c.StateOf(3));
        Assert.Equal(1, c.StateOf(4));
        Assert.Equal(0, c.StateOf(5));
    }

    [Fact]
    public void An_erased_object_keeps_its_box_marked_erased_and_a_palette_box_is_an_opened_result()
    {
        var items = new[] { new MarkPlacement.Boxed(new PxRect(1, 1, 20, 20), "8A", "erased"), new MarkPlacement.Boxed(new PxRect(30, 1, 50, 20), "8B") };
        var e = MarkPlacement.Boxes(Markers.Entity, items, 2, 49);
        Assert.Equal("erased", e[0].What);
        Assert.Null(e[1].What);

        var src = new PxRect(0, 0, 1000, 800);
        var o = MarkPlacement.OpenedMark(src, 500, 400, new PxRect(100, 100, 300, 500))!;
        Assert.Equal(Markers.Result, o.Kind);
        Assert.Equal("opened", o.What);
        Assert.Null(o.Handle);
        Assert.Equal(new PxRect(50, 50, 150, 250), o.Box);
        Assert.Null(MarkPlacement.OpenedMark(src, 500, 400, new PxRect(2000, 0, 2100, 100)));

        Assert.True(MarkPlacement.ExtraBoxFits(src, new PxRect(100, 100, 300, 500)));
        Assert.False(MarkPlacement.ExtraBoxFits(src, new PxRect(0, 0, 1000, 700)));    // a close-up of the palette
        Assert.False(MarkPlacement.ExtraBoxFits(src, new PxRect(900, 100, 1200, 500))); // sticks out
        // and it survives the JSON
        var json = System.Text.Json.JsonSerializer.Serialize(ShotMarksJson.Mark(o));
        Assert.Equal("{\"k\":\"r\",\"box\":[50,50,150,250],\"what\":\"opened\"}", json);
        var back = ShotMarksJson.Read(Parse("{\"size\":[500,400],\"marks\":[" + json + "," + System.Text.Json.JsonSerializer.Serialize(ShotMarksJson.Mark(e[0])) + "]}"))!;
        Assert.Equal("opened", back.Marks[0].What);
        Assert.Equal("erased", back.Marks[1].What);
    }

    // ---- the shape of a curve ----

    static List<(double X, double Y)> Circle(double cx, double cy, double r, int n) =>
        Enumerable.Range(0, n + 1).Select(i => (cx + r * Math.Cos(2 * Math.PI * i / n), cy + r * Math.Sin(2 * Math.PI * i / n))).ToList();

    [Fact]
    public void A_straight_segment_is_two_points_and_a_circle_is_thinned_but_closed()
    {
        int budget = CurvePath.PerPicture;
        var line = CurvePath.ToPath(new List<(double, double)> { (10.2, 20.7), (400.4, 300.1) }, 1000, 800, ref budget)!;
        Assert.Equal(new[] { (10, 21), (400, 300) }, line);
        Assert.Equal(CurvePath.PerPicture - 2, budget);

        var circle = CurvePath.ToPath(Circle(300, 300, 100, 256), 1000, 800, ref budget)!;
        Assert.InRange(circle.Count, 20, 120);
        Assert.Equal(circle[0], circle[^1]);                 // a closed curve repeats its first point
        foreach (var p in circle) Assert.InRange(Math.Sqrt((p.X - 300.0) * (p.X - 300) + (p.Y - 300.0) * (p.Y - 300)), 98.5, 101.5);
    }

    [Fact]
    public void A_path_has_at_most_200_points_and_the_picture_has_a_budget()
    {
        int budget = CurvePath.PerPicture;
        var big = CurvePath.ToPath(Circle(5000, 5000, 4000, 4000), 1000, 800, ref budget)!;
        Assert.True(big.Count <= CurvePath.PerObject);
        int small = 30;
        Assert.Null(CurvePath.ToPath(Circle(300, 300, 100, 256), 1000, 800, ref small));   // does not fit what is left: box only
        Assert.Equal(30, small);
        int none = 0;
        Assert.Null(CurvePath.ToPath(new List<(double, double)> { (0, 0), (10, 10) }, 1000, 800, ref none));
    }

    [Fact]
    public void Points_far_outside_are_cut_and_keep_the_direction_of_their_segment()
    {
        int budget = CurvePath.PerPicture;
        // a long line from far left to far right of the picture, both ends beyond 10 widths, slope 1/10
        var p = CurvePath.ToPath(new List<(double, double)> { (-200000, 100 - 20000), (200000, 100 + 20000) }, 1000, 800, ref budget)!;
        Assert.Equal(2, p.Count);
        Assert.InRange(p[0].X, -10001, -9999);
        double slope = (double)(p[1].Y - p[0].Y) / (p[1].X - p[0].X);
        Assert.InRange(slope, 0.0999, 0.1001);
        // a line that misses the box altogether
        Assert.Null(CurvePath.ToPath(new List<(double, double)> { (-500000, -500000), (-400000, -500000) }, 1000, 800, ref budget));
        // not finite
        Assert.Null(CurvePath.ToPath(new List<(double, double)> { (double.NaN, 0), (10, 10) }, 1000, 800, ref budget));
    }

    [Fact]
    public void A_curve_that_leaves_and_comes_back_keeps_its_longest_piece()
    {
        var pts = new List<(double X, double Y)> { (10, 10), (20, 20), (1e7, 20), (1e7, 1e7), (30, 30), (40, 40), (50, 50), (60, 60) };
        var c = CurvePath.Clamp(pts, 1000, 800)!;
        Assert.Equal((10800, 10800), c[0]);      // where the piece comes back into the box, on its segment
        Assert.Equal((30, 30), c[1]);
        Assert.Equal((60, 60), c[^1]);
    }

    [Fact]
    public void Path_and_ink_survive_the_json_and_garbage_is_dropped()
    {
        var m = new ShotMark(Markers.Result, Box: new PxRect(1, 2, 50, 60), What: "new", Handle: "7C", Path: new[] { (1, 2), (30, 40), (50, 60) });
        var ink = new ShotMark(Markers.Result, Box: new PxRect(1, 2, 50, 60), What: "new", Handle: "7D", Ink: true);
        var json = System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?> { ["size"] = new[] { 100, 100 }, ["marks"] = new[] { ShotMarksJson.Mark(m), ShotMarksJson.Mark(ink) } });
        Assert.Contains("\"path\":[1,2,30,40,50,60]", json);
        Assert.Contains("\"ink\":true", json);
        var back = ShotMarksJson.Read(Parse(json))!;
        Assert.Equal(new[] { (1, 2), (30, 40), (50, 60) }, back.Marks[0].Path);
        Assert.False(back.Marks[0].Ink);
        Assert.Null(back.Marks[1].Path);
        Assert.True(back.Marks[1].Ink);

        var bad = ShotMarksJson.Read(Parse("""{"size":[100,100],"marks":[{"k":"r","box":[1,1,9,9],"path":[1,2,3]},{"k":"r","box":[1,1,9,9],"path":[1,2],"ink":"yes"},{"k":"r","box":[1,1,9,9],"path":[1,"a",3,4]},{"k":"r","at":[3,4],"path":[1,2,3,4],"ink":true}]}"""))!;
        Assert.Equal(4, bad.Marks.Count);
        Assert.All(bad.Marks, x => { Assert.Null(x.Path); Assert.False(x.Ink); });
    }

    [Fact]
    public void A_layout_has_a_view_text_that_names_it()
    {
        var paper = new ViewSpec("paper", "Layout1", 1, new[] { 5.0, 4.0 }, 8.5, 11, new[] { 0.0, 0, 1 }, new[] { 0.0, 0, 0 }, 0);
        var a = ViewKeys.Of(paper)!;
        Assert.StartsWith("paper Layout1 ", a);
        Assert.NotEqual(a, ViewKeys.Of(paper with { Layout = "Layout2" }));
        Assert.Null(ViewKeys.Of(paper with { Space = "viewport" }));
        Assert.Equal(new[] { 5.0, 4.0 }.Length, 2);
    }

    [Fact]
    public void A_world_point_goes_through_the_view_like_a_box_corner()
    {
        var p = MarkPlacement.ScreenPoint(Plan, Area, new[] { 0.0, 20, 0 })!.Value;
        Assert.Equal(200, p.X, 6);
        Assert.Equal(240, p.Y, 6);
        Assert.Null(MarkPlacement.ScreenPoint(Plan, Area, new[] { double.NaN, 0, 0 }));
    }

    [Fact]
    public void An_arc_across_zero_degrees_sweeps_the_short_way()
    {
        Assert.Equal(20 * Math.PI / 180, ArcSamples.Sweep(350 * Math.PI / 180, 10 * Math.PI / 180), 9);
        Assert.Equal(90 * Math.PI / 180, ArcSamples.Sweep(0, Math.PI / 2), 9);
        Assert.Equal(2 * Math.PI, ArcSamples.Sweep(1, 1), 9);                  // equal ends: the full circle
        Assert.Equal(Math.PI, ArcSamples.BulgeSweep(1), 9);                    // a bulge of 1 is a half circle
        Assert.Equal(ArcSamples.BulgeSweep(0.5), ArcSamples.BulgeSweep(-0.5), 12);
        Assert.Equal(8, ArcSamples.Count(5 * Math.PI / 180));                   // a thin arc keeps the minimum
        Assert.Equal(128, ArcSamples.Count(Math.PI));
        Assert.Equal(ArcSamples.Full, ArcSamples.Count(2 * Math.PI));
        Assert.Equal(ArcSamples.Full, ArcSamples.Count(100));
        Assert.Equal(8, ArcSamples.Count(double.NaN));
    }

    [Fact]
    public void A_second_ok_in_a_dialog_gives_one_event_for_the_last_picture()
    {
        var g = new EndShotGate();
        g.Hold(7);
        Assert.True(g.EarlyStarted(7));                                   // first OK
        Assert.Null(g.EarlyFinished(7, true, "screenshots/007-dialog-after.png", "dialog-after"));   // the dialog is still open: nothing yet
        Assert.True(g.EarlyStarted(7));                                   // a validation message: second OK
        Assert.Null(g.EarlyFinished(7, true, "screenshots/007-dialog-after.png", "dialog-after"));
        var a = g.Release(7)!.Value;                                      // the dialog closed
        Assert.Equal(7, a.N);
        Assert.Equal("dialog-after", a.What);
        Assert.False(a.Opened);
        Assert.Null(g.Release(7));                                        // once
    }

    [Fact]
    public void A_failed_second_write_still_announces_the_first_picture_and_a_write_in_flight_delays_the_event()
    {
        var g = new EndShotGate();
        g.Hold(8);
        g.EarlyStarted(8); g.EarlyFinished(8, true, "a.png", "dialog-after");
        g.EarlyStarted(8);                                                // second write running when the dialog closes
        Assert.Null(g.Release(8));
        var a = g.EarlyFinished(8, false, "a.png", "dialog-after");       // it failed: the first picture is what is on disk
        Assert.NotNull(a);
        Assert.Equal("a.png", a!.Value.Rel);
        var none = new EndShotGate();
        none.Hold(9); none.EarlyStarted(9); none.EarlyFinished(9, false, "b.png", "dialog-after");
        Assert.Null(none.Release(9));                                     // nothing was written: no event
    }
}
