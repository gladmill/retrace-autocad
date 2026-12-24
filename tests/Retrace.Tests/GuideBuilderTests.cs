using System.Runtime.CompilerServices;
using Retrace.Engine.Guide;
using Retrace.Engine.Recordings;
using Xunit.Abstractions;

namespace Retrace.Tests;

public class GuideBuilderTests
{
    readonly ITestOutputHelper output;
    public GuideBuilderTests(ITestOutputHelper output) { this.output = output; }

    /// <summary>The example test (a plate with holes) with marks and `objects` added to its recording; a temp copy of the folder, no pictures.</summary>
    internal static string ExampleFolder(string fixture = "example-marks.jsonl", [CallerFilePath] string? here = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "retrace-guide-" + Guid.NewGuid().ToString("N"), "Plate-with-holes");
        Directory.CreateDirectory(dir);
        File.Copy(Path.Combine(Path.GetDirectoryName(here!)!, "GuideFixture", fixture), Path.Combine(dir, "recording.jsonl"));
        return dir;
    }

    internal static GuideDoc BuildExample(GuideOptions? o = null, string fixture = "example-marks.jsonl")
    {
        var dir = ExampleFolder(fixture);
        var s = RecordingReader.Load(Path.Combine(dir, "recording.jsonl"));
        RecordingAnalysis.Run([s], null);
        return GuideBuilder.Build(s, o ?? new GuideOptions());
    }

    [Fact]
    public void Dump()
    {
        var d = BuildExample();
        output.WriteLine($"{d.Title} | {d.Meta}");
        foreach (var n in d.Needs) output.WriteLine("need: " + n);
        foreach (var p in d.Products) output.WriteLine($"product {p.Count}x {p.Object} {p.Layer} {p.Change} [{string.Join(",", p.Steps)}]");
        output.WriteLine("layers: " + string.Join(",", d.NewLayers) + " finished: " + d.Finished + " endcheck: " + d.EndCheck + " used: " + d.UsedMarkers);
        foreach (var g in d.Stages)
        {
            output.WriteLine($"== Stage {g.Number}: {g.Title}");
            foreach (var s in g.Steps)
            {
                output.WriteLine($"{s.Number} [{s.Title}] check={s.IsCheck} name={s.CheckName} state={s.CheckState}");
                output.WriteLine($"   use: {string.Join(" | ", s.Use)}");
                output.WriteLine($"   caption: {s.Caption}");
                output.WriteLine($"   detail: {s.Detail}");
                foreach (var a in s.Actions) output.WriteLine($"   {a.Label}: {a.Text} = {a.Value} (n={a.EventN} key={a.Key})");
            }
        }
    }

    static string Plain(string md) => System.Text.RegularExpressions.Regex.Replace(md, @"^\d+\.\s*", "").Trim();

    [Fact]
    public void Step_numbers_are_those_of_the_script()
    {
        var dir = ExampleFolder();
        var s = RecordingReader.Load(Path.Combine(dir, "recording.jsonl"));
        RecordingAnalysis.Run([s], null);
        var doc = GuideBuilder.Build(s, new GuideOptions());
        var script = ScriptWriter.Build(s, null, dir, new List<string>());
        var nums = System.Text.RegularExpressions.Regex.Matches(script, @"^(\d+)\. ", System.Text.RegularExpressions.RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value)).ToList();
        Assert.Equal(nums, doc.Steps.Select(x => x.Number).ToList());
        Assert.Equal(6, doc.Steps.Count());
    }

    [Fact]
    public void Stages_end_at_a_checkpoint_and_are_titled_by_their_commands()
    {
        var d = BuildExample();
        Assert.Equal(2, d.Stages.Count);
        Assert.Equal(new[] { 1, 2, 3 }, d.Stages[0].Steps.Select(x => x.Number));
        Assert.True(d.Stages[0].Steps[^1].IsCheck);
        Assert.Equal("Rectangle, DRAWGRID", d.Stages[0].Title);   // the checkpoints have automatic names
        Assert.Equal("DRAWLABEL, MOVE", d.Stages[1].Title);
        Assert.Equal("", d.Stages[0].Steps[^1].CheckName);
    }

    [Fact]
    public void A_name_a_person_gave_titles_the_stage()
    {
        var dir = ExampleFolder();
        var f = Path.Combine(dir, "recording.jsonl");
        File.WriteAllText(f, File.ReadAllText(f).Replace("\"note\":\"checkpoint1_draw_grid_button_ok\"", "\"note\":\"Plate and holes\""));
        var s = RecordingReader.Load(f);
        var d = GuideBuilder.Build(s, new GuideOptions());
        Assert.Equal("Plate and holes", d.Stages[0].Title);
        Assert.Equal("Plate and holes", d.Stages[0].Steps[^1].CheckName);
    }

    [Fact]
    public void Titles_join_at_most_three_commands()
    {
        Assert.Equal("A, B, C and 2 more", GuideWords.JoinNames(new[] { "A", "B", "C", "D", "E" }));
        Assert.Equal("A, B", GuideWords.JoinNames(new[] { "A", "B", "A" }));
    }

    [Fact]
    public void Actions_are_numbered_in_the_order_done_and_results_have_no_number()
    {
        var d = BuildExample();
        var s2 = d.Steps.First(x => x.Number == 2);
        Assert.Equal(new[] { "i1", "i2", "i3", "c4", "p5", "r" }, s2.Actions.Select(a => a.Label));
        var s5 = d.Steps.First(x => x.Number == 5);
        Assert.Equal(new[] { "i1", "e2", "p3", "p4", "r" }, s5.Actions.Select(a => a.Label));
        Assert.Null(s5.Actions[^1].Order);
        var s4 = d.Steps.First(x => x.Number == 4);
        Assert.Equal("Label text", s4.Actions[1].Text);
        Assert.Equal("PLATE-A", s4.Actions[1].Value);
    }

    [Fact]
    public void Wording_is_short_and_plain()
    {
        var d = BuildExample();
        Assert.Equal("Click Rectangle, then pick two corners.", d.Steps.First(x => x.Number == 1).Caption);
        Assert.Equal("Type DRAWGRID, fill in the dialog, then pick the lower-left point.", d.Steps.First(x => x.Number == 2).Caption);
        Assert.Equal("Type MOVE, select the text, then pick two points.", d.Steps.First(x => x.Number == 5).Caption);
        var s5 = d.Steps.First(x => x.Number == 5);
        Assert.Contains("Press Enter after you select it.", s5.Detail);
        Assert.Contains("p3 at 50.06, 27.48.", s5.Detail);
        Assert.Contains("Ribbon \u203A Home \u203A Draw.", d.Steps.First(x => x.Number == 1).Detail);
        Assert.DoesNotContain(d.Steps.SelectMany(x => x.Actions.Select(a => a.Text + a.Value + x.Detail + x.Caption)), t => t.Contains("Retrace") || t.Contains("recorded"));
    }

    [Theory]
    [InlineData("LWPOLYLINE", "polyline")]
    [InlineData("INSERT", "block reference")]
    [InlineData("MTEXT", "multiline text")]
    [InlineData("ACDBSOMETHING", "ACDBSOMETHING")]
    public void Object_names_are_plain(string dxf, string name) => Assert.Equal(name, GuideWords.ObjectName(dxf));

    [Fact]
    public void Selections_read_plain()
    {
        static System.Text.Json.JsonElement J(string s) => System.Text.Json.JsonDocument.Parse(s).RootElement;
        Assert.Equal("Select the text", GuideWords.Selection(J("{\"count\":1,\"dxf\":[\"TEXT\"],\"method\":\"Unavailable\"}")));
        Assert.Equal("Select 3 objects (2 lines, 1 circle)", GuideWords.Selection(J("{\"count\":3,\"dxf\":[\"LINE\",\"LINE\",\"CIRCLE\"],\"method\":\"Window\"}")));
        Assert.Equal("Select 2 polylines", GuideWords.Selection(J("{\"count\":2,\"dxf\":[\"LWPOLYLINE\",\"POLYLINE\"]}")));
    }

    [Fact]
    public void Overview_has_needs_products_layers_and_the_finished_picture()
    {
        var d = BuildExample();
        Assert.Equal(new[] { "AutoCAD 2026", "A new, empty drawing", "The commands DRAWGRID and DRAWLABEL" }, d.Needs);
        Assert.Equal(new[] { "Polyline:1:0:1", "Point:12:HOLES:2", "Text:1:0:4,5" }, d.Products.Select(p => $"{p.Object}:{p.Count}:{p.Layer}:{string.Join(",", p.Steps)}"));
        Assert.Equal(new[] { "HOLES" }, d.NewLayers);
        Assert.False(d.MakesNothing);
        Assert.EndsWith("step-06-check.png", d.Finished!.File);
        Assert.Equal("Model space has 14 objects, 2 layers, 2 layouts", d.EndCheck);
        Assert.Equal("cipre".Length, d.UsedMarkers.Length);
    }

    [Fact]
    public void Products_come_from_the_states_when_the_recording_has_no_objects()
    {
        var dir = ExampleFolder();
        var f = Path.Combine(dir, "recording.jsonl");
        var lines = File.ReadAllLines(f).Select(l => System.Text.RegularExpressions.Regex.Replace(l, "\"objects\":\\[.*?\\\\]\\}?\\]?", "")).ToList();
        File.WriteAllLines(f, File.ReadAllLines(f).Select(l => { var i = l.IndexOf(",\"objects\":", StringComparison.Ordinal); return i < 0 ? l : l[..i] + "}"; }));
        var s = RecordingReader.Load(f);
        var d = GuideBuilder.Build(s, new GuideOptions());
        Assert.Equal(new[] { "Point:12:HOLES", "Polyline:1:0", "Text:1:0" }, d.Products.OrderBy(p => p.Object).Select(p => $"{p.Object}:{p.Count}:{p.Layer}"));
        Assert.All(d.Products, p => Assert.Empty(p.Steps));
    }

    [Fact]
    public void An_old_recording_without_marks_lists_its_actions()
    {
        var dir = ExampleFolder();
        var f = Path.Combine(dir, "recording.jsonl");
        File.WriteAllLines(f, File.ReadAllLines(f).Select(l =>
        {
            if (!l.Contains("\"type\":\"shot\"")) return l;
            var o = System.Text.Json.Nodes.JsonNode.Parse(l)!.AsObject();
            foreach (var k in new[] { "size", "area", "view", "marks" }) o.Remove(k);
            return o.ToJsonString();
        }));
        var s = RecordingReader.Load(f);
        var d = GuideBuilder.Build(s, new GuideOptions());
        Assert.All(d.Steps.Where(x => !x.IsCheck), x => { Assert.True(x.ListActions); Assert.Null(SceneLayout.Compose(x, new GuideOptions())); });
        Assert.Equal(6, d.Steps.Count());
    }

    [Fact]
    public void The_example_composes_a_scene_per_step_that_obeys_the_marker_option()
    {
        var d = BuildExample();
        foreach (var step in d.Steps)
        {
            var sc = SceneLayout.Compose(step, new GuideOptions());
            Assert.NotNull(sc);
            Assert.False(step.ListActions);
            Assert.Equal(SceneLayout.SceneW, sc!.Width);
        }
        var s2 = d.Steps.First(x => x.Number == 2);
        var only = SceneLayout.Compose(s2, new GuideOptions { PictureMarkers = "p" })!;
        Assert.All(only.Ops.OfType<BubbleOp>(), b => Assert.Equal('p', b.Marker));
        Assert.DoesNotContain(SceneLayout.Compose(s2, new GuideOptions())!.Ops, op => op is BoxOp { Marker: 'e' });
    }

    [Fact]
    public void More_than_six_values_go_in_a_list()
    {
        var dir = ExampleFolder();
        var f = Path.Combine(dir, "recording.jsonl");
        // a typed command with eight typed answers
        var lines = File.ReadAllLines(f).ToList();
        var evs = new List<string> { "{\"t\":60000,\"n\":200,\"type\":\"cmd_start\",\"doc\":\"Drawing2.dwg\",\"command\":\"MANY\",\"origin\":\"typed/other\",\"script\":false,\"active\":1}" };
        for (int i = 0; i < 8; i++) evs.Add($"{{\"t\":{60100 + i},\"n\":{201 + i},\"type\":\"prompt\",\"doc\":\"Drawing2.dwg\",\"kind\":\"double\",\"seq\":{100 + i},\"input\":true,\"by\":\"keys\",\"message\":\"Value {i}:\",\"status\":\"OK\",\"value\":{i}}}");
        evs.Add("{\"t\":60200,\"n\":210,\"type\":\"cmd_end\",\"doc\":\"Drawing2.dwg\",\"command\":\"MANY\"}");
        evs.Add("{\"t\":60300,\"n\":211,\"type\":\"shot\",\"for\":210,\"file\":\"screenshots/step-07-end.png\",\"what\":\"window\",\"size\":[1360,894],\"area\":[10,192,1320,738],\"view\":\"v1\"}");
        var idx = lines.FindIndex(l => l.Contains("\"type\":\"end_counts\""));
        lines.InsertRange(idx, evs);
        File.WriteAllLines(f, lines);
        var s = RecordingReader.Load(f);
        var d = GuideBuilder.Build(s, new GuideOptions());
        var step = d.Steps.Last();
        Assert.Equal(9, step.Actions.Count(a => a.Marker == 'i'));
        var sc = SceneLayout.Compose(step, new GuideOptions());
        Assert.True(step.ListActions);
        if (sc != null) Assert.All(sc.Ops.OfType<BubbleOp>(), b => Assert.Equal(0, b.ValueWidth));
    }

    [Fact]
    public void Build_never_throws_on_the_recordings_of_the_repo()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(CallerPath())!, "..", ".."));
        var files = new[] { "samples", "tests" }.SelectMany(d => Directory.Exists(Path.Combine(root, d)) ? Directory.GetFiles(Path.Combine(root, d), "recording.jsonl", SearchOption.AllDirectories) : Array.Empty<string>()).ToList();
        foreach (var f in files)
        {
            var s = RecordingReader.Load(f);
            RecordingAnalysis.Run([s], null);
            var d = GuideBuilder.Build(s, new GuideOptions());
            foreach (var step in d.Steps) SceneLayout.Compose(step, new GuideOptions());
        }
        output.WriteLine($"{files.Count} recordings");
    }

    static string CallerPath([CallerFilePath] string? p = null) => p!;

    [Fact]
    public void A_zoomed_step_shows_the_picks_as_an_inset_and_the_end_picture_with_dashed_result_boxes()
    {
        var d = BuildExample(fixture: "example-zoom.jsonl");
        var step = d.Steps.First(x => x.Number == 5);
        var sc = SceneLayout.Compose(step, new GuideOptions())!;
        Assert.NotNull(sc);
        Assert.False(step.ListActions);
        var pics = sc.Ops.OfType<PictureOp>().ToList();
        Assert.Equal(2, pics.Count);                                   // the inset of the picks and the end picture
        Assert.All(pics, p => Assert.Equal(1.0, p.Fade));              // no fading across views
        Assert.Null(pics[^1].Fresh);
        Assert.Contains(sc.Ops, op => op is BoxOp { Marker: 'r', Dashed: true });
        Assert.Equal(2, sc.Ops.OfType<RingOp>().Count());
        Assert.Contains(sc.Ops, op => op is BoxOp { Marker: 'e' });
        Assert.Contains(sc.Ops, op => op is ArrowOp);
        Assert.Single(sc.Ops.OfType<BubbleOp>(), b => b.Marker == 'r');
        Assert.True(pics[0].Target.Bottom < pics[1].Target.Y);          // the inset is above the end picture
    }

    [Fact]
    public void Several_result_boxes_that_do_not_touch_get_one_bubble_with_the_whole_result()
    {
        var dir = ExampleFolder();
        var f = Path.Combine(dir, "recording.jsonl");
        File.WriteAllText(f, File.ReadAllText(f).Replace("\"marks\":[{\"k\":\"r\",\"box\":[486,370,890,660],\"what\":\"new\"}]", "\"marks\":[{\"k\":\"r\",\"box\":[486,370,600,450],\"what\":\"new\"},{\"k\":\"r\",\"box\":[700,500,890,660],\"what\":\"new\"}]"));
        var d = GuideBuilder.Build(RecordingReader.Load(f), new GuideOptions());
        var sc = SceneLayout.Compose(d.Steps.First(x => x.Number == 2), new GuideOptions())!;
        var r = Assert.Single(sc.Ops.OfType<BubbleOp>(), b => b.Marker == 'r');
        Assert.Equal("12 points", r.Value);
    }

    [Fact]
    public void A_ribbon_crop_near_the_edge_of_its_picture_goes_to_the_edge()
    {
        var d = BuildExample();
        var sc = SceneLayout.Compose(d.Steps.First(x => x.Number == 1), new GuideOptions())!;
        var ribbon = sc.Ops.OfType<PictureOp>().First();
        Assert.Equal(0, ribbon.Source.Left);
        Assert.Equal(28, ribbon.Source.Top);   // never extended upwards: it starts at the tab row
        // the bubble of the clicked button stands above the inset, with a leader to the box
        var bubble = sc.Ops.OfType<BubbleOp>().First(b => b.Marker == 'c');
        Assert.True(bubble.Y + bubble.Height / 2 <= ribbon.Target.Y + 1);
        Assert.Contains(sc.Ops, op => op is LeaderOp { Marker: 'c' });
    }

    [Fact]
    public void The_finished_picture_is_cropped_to_what_the_test_made()
    {
        var d = BuildExample();
        var area = new Retrace.Core.PxRect(10, 192, 1320, 738);
        var crop = d.Finished!.Crop;
        Assert.True(crop.Width < area.Width || crop.Height < area.Height);
        Assert.True(crop.Left <= 408 && crop.Right >= 969 && crop.Top <= 262 && crop.Bottom >= 698);   // the plate and the label
        Assert.True(crop.Width >= 0.45 * area.Width - 2 && crop.Height >= 0.45 * area.Height - 2);
        double aspect = (double)crop.Width / crop.Height;
        Assert.InRange(aspect, 1.19, 1.91);
        var check = SceneLayout.Compose(d.Steps.First(x => x.Number == 6), new GuideOptions())!;
        Assert.Equal(crop, check.Ops.OfType<PictureOp>().Single().Source);
    }

    static string EditShots(string dir, string fileEnd, Action<System.Text.Json.Nodes.JsonObject> edit)
    {
        var f = Path.Combine(dir, "recording.jsonl");
        File.WriteAllLines(f, File.ReadAllLines(f).Select(l =>
        {
            if (!l.Contains("\"type\":\"shot\"") || !l.Contains(fileEnd)) return l;
            var o = System.Text.Json.Nodes.JsonNode.Parse(l)!.AsObject();
            edit(o);
            return o.ToJsonString();
        }));
        return f;
    }

    [Fact]
    public void An_opened_palette_is_a_box_and_the_bubble_opens_not_a_result()
    {
        var dir = ExampleFolder();
        var f = EditShots(dir, "step-04-end.png", o => o["marks"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("{\"k\":\"r\",\"box\":[100,300,300,400],\"what\":\"opened\"}")));
        var d = GuideBuilder.Build(RecordingReader.Load(f), new GuideOptions());
        var step = d.Steps.First(x => x.Number == 4);
        Assert.Single(step.Actions, a => a.Marker == 'r');          // the result of the step only
        var sc = SceneLayout.Compose(step, new GuideOptions())!;
        Assert.Contains(sc.Ops.OfType<BubbleOp>(), b => b.Marker == 'r' && b.Value == "opens");
        Assert.Contains(sc.Ops.OfType<BubbleOp>(), b => b.Marker == 'r' && b.Value == "1 text");
    }

    [Fact]
    public void An_erased_objects_box_is_drawn_on_a_picture_from_before_the_erase()
    {
        var dir = ExampleFolder();
        var f = EditShots(dir, "step-05-enter-1.png", o => { foreach (var m in o["marks"]!.AsArray()) if (m!["k"]!.GetValue<string>() == "e") m["what"] = "erased"; });
        var d = GuideBuilder.Build(RecordingReader.Load(f), new GuideOptions());
        var sc = SceneLayout.Compose(d.Steps.First(x => x.Number == 5), new GuideOptions())!;
        var pic = sc.Ops.OfType<PictureOp>().First(p => p.Target.W >= SceneLayout.SceneW - 1);
        Assert.DoesNotContain("enter-1", pic.File);                  // not the picture the erased selection was made on
        Assert.Contains(sc.Ops, op => op is BoxOp { Marker: 'e' });
    }

    [Fact]
    public void A_result_with_a_path_is_drawn_as_a_stroke_on_a_faded_picture()
    {
        var dir = ExampleFolder();
        var f = EditShots(dir, "step-01-end.png", o => foreach_r(o, m => m["path"] = System.Text.Json.Nodes.JsonNode.Parse("[[300,300],[900,300],[900,700],[300,700],[300,300]]")));
        var d = GuideBuilder.Build(RecordingReader.Load(f), new GuideOptions());
        var sc = SceneLayout.Compose(d.Steps.First(x => x.Number == 1), new GuideOptions())!;
        var stroke = sc.Ops.OfType<StrokeOp>().Single();
        Assert.Equal(5, stroke.Points.Count);
        var pic = sc.Ops.OfType<PictureOp>().Last();
        Assert.True(pic.Fade < 1);
        Assert.Null(pic.Fresh);                                       // a path needs no pixels
        Assert.DoesNotContain(sc.Ops, op => op is BoxOp { Marker: 'r' });
    }

    static void foreach_r(System.Text.Json.Nodes.JsonObject shot, Action<System.Text.Json.Nodes.JsonObject> edit)
    {
        foreach (var m in shot["marks"]!.AsArray()) if (m!["k"]!.GetValue<string>() == "r") edit(m.AsObject());
    }

    [Fact]
    public void Ink_marks_without_a_before_picture_are_fresh_pixels_with_no_before_file()
    {
        var dir = ExampleFolder();
        var f = EditShots(dir, "step-04-end.png", o => foreach_r(o, m => m["ink"] = true));
        var s = RecordingReader.Load(f);
        var d = GuideBuilder.Build(s, new GuideOptions());
        var sc = SceneLayout.Compose(d.Steps.First(x => x.Number == 4), new GuideOptions())!;
        var pic = sc.Ops.OfType<PictureOp>().Last();
        Assert.NotNull(pic.Fresh);
        Assert.True(pic.Fade < 1);
    }

    [Fact]
    public void A_chosen_zoom_shows_the_whole_area_everywhere()
    {
        var dir = ExampleFolder();
        var f = Path.Combine(dir, "recording.jsonl");
        var lines = File.ReadAllLines(f);
        lines[0] = lines[0].Replace("\"recordZoom\":\"none\"", "\"recordZoom\":\"lastEntity:40\"");
        File.WriteAllLines(f, lines);
        var d = GuideBuilder.Build(RecordingReader.Load(f), new GuideOptions());
        var area = d.Finished!.Crop;
        foreach (var step in d.Steps.Where(x => x.Number is 4 or 5 or 6))
        {
            var sc = SceneLayout.Compose(step, new GuideOptions())!;
            var pic = sc.Ops.OfType<PictureOp>().First(p => p.Target.W >= SceneLayout.SceneW - 1);
            Assert.Equal(area, pic.Source);
        }
        Assert.All(d.Stages, g => { if (g.Picture != null) Assert.Equal(area, g.Picture.Crop); });
    }

    [Fact]
    public void Crops_have_one_shape_and_are_not_enlarged_too_much()
    {
        var area = new Retrace.Core.PxRect(10, 192, 1320, 738);
        foreach (var r in new[] { new RectD(600, 500, 20, 20), new RectD(100, 250, 700, 300), new RectD(300, 300, 50, 400) })
        {
            var c = SceneLayout.CropDrawing(area, new[] { r });
            Assert.InRange((double)c.Width / c.Height, 1.40, 1.60);   // 1.45 unless the area is too low for it
            Assert.True(SceneLayout.SceneW / c.Width <= SceneLayout.MaxEnlarge + 0.01);
        }
    }

    [Fact]
    public void A_selection_of_several_objects_has_every_box_one_bubble_and_one_arrow()
    {
        var dir = ExampleFolder();
        var f = EditShots(dir, "step-05-enter-1.png", o => o["marks"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("{\"k\":\"e\",\"box\":[100,300,200,350],\"for\":46,\"h\":\"8B\"}")));
        f = EditShots(dir, "step-05-enter-1.png", o => o["marks"]!.AsArray().Add(System.Text.Json.Nodes.JsonNode.Parse("{\"k\":\"e\",\"box\":[300,300,400,350],\"for\":46,\"h\":\"8C\"}")));
        var d = GuideBuilder.Build(RecordingReader.Load(f), new GuideOptions());
        var sc = SceneLayout.Compose(d.Steps.First(x => x.Number == 5), new GuideOptions())!;
        Assert.Equal(3, sc.Ops.OfType<BoxOp>().Count(b => b.Marker == 'e'));
        Assert.Single(sc.Ops.OfType<BubbleOp>(), b => b.Marker == 'e');
        Assert.Single(sc.Ops.OfType<ArrowOp>(), a => a.Dashed);
    }

    [Fact]
    public void The_erased_bubble_stands_at_the_boxes_of_the_erased_objects()
    {
        var dir = ExampleFolder();
        var f = Path.Combine(dir, "recording.jsonl");
        var lines = File.ReadAllLines(f).Select(l => l.Contains("\"command\":\"MOVE\"") && l.Contains("\"type\":\"cmd_end\"") ? System.Text.RegularExpressions.Regex.Replace(l, "\"objects\":\\[.*?\\]", "\"objects\":[{\"what\":\"erased\",\"type\":\"TEXT\",\"layer\":\"0\",\"count\":1}]") : l).ToList();
        File.WriteAllLines(f, lines);
        f = EditShots(dir, "step-05-enter-1.png", o => foreach_e(o, m => m["what"] = "erased"));
        f = EditShots(dir, "step-05-end.png", o => o["marks"] = new System.Text.Json.Nodes.JsonArray());
        var d = GuideBuilder.Build(RecordingReader.Load(f), new GuideOptions());
        var step = d.Steps.First(x => x.Number == 5);
        Assert.Contains(step.Actions, a => a.Marker == 'r' && a.Value == "erased");
        var sc = SceneLayout.Compose(step, new GuideOptions())!;
        var box = sc.Ops.OfType<BoxOp>().First(b => b.Marker == 'e').Rect;
        var bub = sc.Ops.OfType<BubbleOp>().First(b => b.Marker == 'r');
        double dx = Math.Max(0, Math.Max(box.X - (bub.X + bub.LabelWidth + bub.ValueWidth), bub.X - box.Right)), dy = Math.Max(0, Math.Max(box.Y - (bub.Y + bub.Height / 2), bub.Y - bub.Height / 2 - box.Bottom));
        Assert.True(Math.Sqrt(dx * dx + dy * dy) < 80);
    }

    static void foreach_e(System.Text.Json.Nodes.JsonObject shot, Action<System.Text.Json.Nodes.JsonObject> edit)
    {
        foreach (var m in shot["marks"]!.AsArray()) if (m!["k"]!.GetValue<string>() == "e") edit(m.AsObject());
    }

    /// <summary>The recordings the labels are compared on: the fixtures and every recording of the repo's samples and tests.</summary>
    static IEnumerable<string> AllRecordings([CallerFilePath] string? here = null)
    {
        foreach (var fx in Directory.GetFiles(Path.Combine(Path.GetDirectoryName(here!)!, "GuideFixture"), "*.jsonl"))
        {
            var dir = Path.Combine(Path.GetTempPath(), "retrace-guide-" + Guid.NewGuid().ToString("N"), Path.GetFileNameWithoutExtension(fx));
            Directory.CreateDirectory(dir);
            File.Copy(fx, Path.Combine(dir, "recording.jsonl"));
            yield return Path.Combine(dir, "recording.jsonl");
        }
        // more recordings on a developer's machine: GUIDE_RECORDINGS is a folder searched for recording.jsonl
        if (Environment.GetEnvironmentVariable("GUIDE_RECORDINGS") is { Length: > 0 } extra && Directory.Exists(extra))
            foreach (var f in Directory.GetFiles(extra, "recording.jsonl", SearchOption.AllDirectories)) yield return f;
        var root = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here!)!, "..", ".."));
        foreach (var d in new[] { "samples", "tests" })
            if (Directory.Exists(Path.Combine(root, d)))
                foreach (var f in Directory.GetFiles(Path.Combine(root, d), "recording.jsonl", SearchOption.AllDirectories)) yield return f;
    }

    [Fact]
    public void The_markers_of_steps_md_are_those_of_the_guides_actions_in_order()
    {
        var bad = new List<string>();
        foreach (var file in AllRecordings())
        {
            var s = RecordingReader.Load(file);
            RecordingAnalysis.Run([s], null);
            var doc = GuideBuilder.Build(s, new GuideOptions());
            var md = ScriptWriter.Build(s, null, Path.GetDirectoryName(file)!, new List<string>(), null, doc, new GuideOptions());
            var blocks = System.Text.RegularExpressions.Regex.Split(md, @"(?m)^(?=\d+\. )");
            foreach (var step in doc.Steps)
            {
                var block = blocks.FirstOrDefault(b => b.StartsWith(step.Number + ". ", StringComparison.Ordinal));
                if (block == null) { bad.Add($"{file}: step {step.Number} missing"); continue; }
                var inMd = System.Text.RegularExpressions.Regex.Matches(block, @"\*\*\[([cipe]\d+)\]\*\*").Select(m => m.Groups[1].Value).ToList();
                var wanted = step.Actions.Where(a => a.Marker != 'r').Select(a => a.Label).ToList();
                // numbers run 1, 2, 3 ... without a gap, and every label of the md is one of the actions, in order
                for (int i = 0; i < inMd.Count; i++)
                    if (!(wanted.IndexOf(inMd[i]) is var at && at >= 0 && (i == 0 || wanted.IndexOf(inMd[i - 1]) < at))) { bad.Add($"{Path.GetFileName(Path.GetDirectoryName(file))} step {step.Number}: md {string.Join(" ", inMd)} vs actions {string.Join(" ", wanted)}"); break; }
                if (inMd.Count != wanted.Count && !bad.Any(b => b.Contains($"step {step.Number}:") && b.Contains(Path.GetFileName(Path.GetDirectoryName(file))!)))
                    bad.Add($"{Path.GetFileName(Path.GetDirectoryName(file))} step {step.Number}: md {string.Join(" ", inMd)} vs actions {string.Join(" ", wanted)}");
            }
        }
        output.WriteLine(string.Join("\n", bad));
        Assert.Empty(bad);
    }

    [Fact]
    public void Values_typed_after_a_dialog_stand_below_it_and_what_came_before_stands_left()
    {
        var dir = ExampleFolder();
        var f = Path.Combine(dir, "recording.jsonl");
        File.WriteAllLines(f, File.ReadAllLines(f).Select(l => l.Contains("Lower-left point of the grid") && l.Contains("\"type\":\"prompt\"") ? l.Replace("\"by\":\"mouse\"", "\"by\":\"keys\"") : l));
        var d = GuideBuilder.Build(RecordingReader.Load(f), new GuideOptions());
        var step = d.Steps.First(x => x.Number == 2);
        Assert.Equal(new[] { "i1", "i2", "i3", "c4", "i5" }, step.Actions.Where(a => a.Marker != 'r').Select(a => a.Label));
        var sc = SceneLayout.Compose(step, new GuideOptions())!;
        var inset = sc.Ops.OfType<PictureOp>().First(p => p.Border);
        var b1 = sc.Ops.OfType<BubbleOp>().First(b => b.Label == "i1");
        var b5 = sc.Ops.OfType<BubbleOp>().First(b => b.Label == "i5");
        Assert.True(b1.X + b1.LabelWidth + b1.ValueWidth <= inset.Target.X);      // before the dialog: on its left
        Assert.True(b5.Y - b5.Height / 2 >= inset.Target.Bottom);                  // after it: below
        Assert.True(sc.Ops.OfType<ArrowOp>().Count(a => !a.Dashed) >= 3);   // into the dialog, down to the values, down to the drawing
    }

    [Fact]
    public void An_old_recording_with_dialog_clicks_and_no_marks_lists_its_actions()
    {
        var d = BuildExample(fixture: "old-norec2.jsonl");
        var step = d.Steps.First();
        Assert.Equal(new[] { "c1", "c2", "c3", "c4", "i5", "i6" }, step.Actions.Select(a => a.Label));
        Assert.True(SceneLayout.Compose(step, new GuideOptions()) == null && step.ListActions);
    }

    /// <summary>For looking at the layouts: set GUIDE_EXAMPLE (a test folder) and GUIDE_OUT, the SVG of every step is written there. Does nothing otherwise.</summary>
    [Fact]
    public void Render_svgs_when_asked()
    {
        var src = Environment.GetEnvironmentVariable("GUIDE_EXAMPLE"); var outDir = Environment.GetEnvironmentVariable("GUIDE_OUT");
        if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(outDir)) return;
        var s = RecordingReader.Load(Path.Combine(src, "recording.jsonl"));
        RecordingAnalysis.Run([s], null);
        var d = GuideBuilder.Build(s, new GuideOptions());
        Directory.CreateDirectory(outDir);
        foreach (var step in d.Steps)
        {
            var scene = SceneLayout.Compose(step, new GuideOptions());
            output.WriteLine($"step {step.Number}: scene={(scene == null ? "null" : $"{scene.Width}x{scene.Height} ops={scene.Ops.Count}")} list={step.ListActions}");
            if (scene != null) SvgScene.Write(scene, Path.Combine(outDir, $"step-{step.Number:00}.svg"));
        }
    }
}
