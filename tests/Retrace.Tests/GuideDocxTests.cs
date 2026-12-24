using System.IO.Compression;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Retrace.Engine.Guide;

namespace Retrace.Tests;

public class GuideDocxTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("retrace-test-guidedocx").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    string Write(GuideDoc g, GuideOptions? o = null, string name = "g.docx")
    {
        var path = Path.Combine(_root, name);
        GuideDocx.Write(g, path, o);
        return path;
    }

    static List<string> Errors(string file)
    {
        using var pkg = WordprocessingDocument.Open(file, false);
        return new OpenXmlValidator(DocumentFormat.OpenXml.FileFormatVersions.Office2019).Validate(pkg).Select(e => $"{e.Description} @ {e.Path?.XPath}").ToList();
    }

    static XDocument Doc(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        using var s = zip.GetEntry("word/document.xml")!.Open();
        return XDocument.Load(s);
    }

    [Fact]
    public void Plate_is_valid_and_has_the_page_kinds_of_the_mock_up()
    {
        var g = GuideSamples.Plate(_root);
        var f = Write(g);
        Assert.Empty(Errors(f));
        Assert.Equal(["overview", "steps 1,2", "check 3", "steps 4,5", "check 6"], GuideDocx.PageKinds(g));
        var d = Doc(f);
        var pg = d.Descendants(W + "pgSz").Single();
        Assert.Equal("15840", (string)pg.Attribute(W + "w")!);
        Assert.Equal("12240", (string)pg.Attribute(W + "h")!);
        Assert.Equal("landscape", (string)pg.Attribute(W + "orient")!);
        Assert.Contains("It should look like this", d.Root!.Value);
        Assert.Contains("Overall", d.Root.Value);
        Assert.Contains("Tester", d.Root.Value);
    }

    [Fact]
    public void No_fields_no_page_numbers_no_product_name()
    {
        var f = Write(GuideSamples.Plate(_root));
        var xml = DocNameGuard.AllXml(f);
        Assert.DoesNotContain("fldChar", xml);
        Assert.DoesNotContain("fldSimple", xml);
        Assert.DoesNotContain("instrText", xml);
        Assert.DoesNotContain("PAGE", xml);
        DocNameGuard.AssertNoName(f);
    }

    [Fact]
    public void Contents_links_resolve_to_bookmarks()
    {
        var f = Write(GuideSamples.Plate(_root));
        var d = Doc(f);
        var marks = d.Descendants(W + "bookmarkStart").Select(b => (string)b.Attribute(W + "name")!).ToHashSet();
        var anchors = d.Descendants(W + "hyperlink").Select(h => (string)h.Attribute(W + "anchor")!).ToList();
        Assert.Equal(6, anchors.Count);
        foreach (var a in anchors) Assert.Contains(a, marks);
        var ids = d.Descendants(W + "bookmarkStart").Select(b => (string)b.Attribute(W + "id")!).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.Equal(ids.Count, d.Descendants(W + "bookmarkEnd").Count());
    }

    [Fact]
    public void Every_picture_has_alt_text_and_crops_use_srcRect()
    {
        var f = Write(GuideSamples.Plate(_root));
        var d = Doc(f);
        XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing", a = "http://schemas.openxmlformats.org/drawingml/2006/main";
        var props = d.Descendants(wp + "docPr").ToList();
        Assert.True(props.Count >= 8);
        foreach (var p in props) Assert.False(string.IsNullOrWhiteSpace((string?)p.Attribute("descr")));
        Assert.Contains(d.Descendants(a + "srcRect"), r => (int?)r.Attribute("l") > 0);
        using var zip = ZipFile.OpenRead(f);
        // the finished picture and the stage thumbnails share one image part
        Assert.True(zip.Entries.Count(e => e.FullName.StartsWith("word/media/")) < props.Count);
    }

    [Fact]
    public void Bubbles_are_shaded_bold_runs_with_the_letter()
    {
        var d = Doc(Write(GuideSamples.Plate(_root, composed: false)));
        var bubbles = d.Descendants(W + "r").Where(r => r.Element(W + "rPr")?.Element(W + "shd") != null && r.Element(W + "rPr")!.Element(W + "b") != null && ((string)r.Element(W + "t")!).Trim(' ').Length is 1 or 2).ToList();
        Assert.Contains(bubbles, r => ((string)r.Element(W + "t")!).Contains("c1"));
        Assert.Contains(bubbles, r => ((string)r.Element(W + "t")!).Contains("p3"));
    }

    [Fact]
    public void More_than_twelve_steps_say_Step_n_of_total()
    {
        var g = GuideSamples.Many(_root, 120);
        var f = Write(g);
        Assert.Empty(Errors(f));
        var text = Doc(f).Root!.Value;
        Assert.Contains("Step 15 of 120", text);
        Assert.Contains("Steps 13\u201314 of 120", text);
        Assert.DoesNotContain("Retrace", text);
        Assert.Contains("check 5", GuideDocx.PageKinds(g));   // a check between steps has a page of its own
    }

    [Fact]
    public void Twelve_steps_or_fewer_get_numbered_dots_the_current_ones_dark()
    {
        var d = Doc(Write(GuideSamples.Plate(_root)));
        var dark = d.Descendants(W + "r").Count(r => r.Element(W + "rPr")?.Element(W + "shd") is { } sh && (string?)sh.Attribute(W + "fill") == "111111");
        Assert.Equal(2 + 1 + 2 + 1, dark);   // pages: steps 1,2 - check 3 - steps 4,5 - check 6
    }

    [Fact]
    public void Without_overview_the_legend_is_on_top_of_the_first_step_page()
    {
        var g = GuideSamples.Plate(_root);
        var o = new GuideOptions { Overview = false };
        var f = Write(g, o);
        Assert.Empty(Errors(f));
        Assert.DoesNotContain("overview", GuideDocx.PageKinds(g, o));
        var text = Doc(f).Root!.Value;
        Assert.Contains("Click a control", text);
        Assert.DoesNotContain("You need", text);
    }

    [Fact]
    public void Raw_pictures_and_the_action_list_when_nothing_was_composed()
    {
        var g = GuideSamples.Plate(_root, composed: false);
        var f = Write(g);
        Assert.Empty(Errors(f));
        var text = Doc(f).Root!.Value;
        Assert.Contains("Pick the first corner", text);
        Assert.Contains("HOLES", text);
    }

    [Fact]
    public void A_long_list_gets_its_own_pages_and_nothing_is_cut()
    {
        var g = GuideSamples.Plate(_root);
        var step = g.Stages[0].Steps[1];
        step.ListActions = true;
        for (int i = 5; i <= 90; i++) step.Actions.Add(new GuideAction('i', i, "Field " + i, "value " + i));
        var f = Write(g);
        Assert.Empty(Errors(f));
        var kinds = GuideDocx.PageKinds(g);
        Assert.Contains("list 2", kinds);
        Assert.Contains(kinds, k => k.StartsWith("list 2."));
        var text = Doc(f).Root!.Value;
        for (int i = 5; i <= 90; i++) Assert.Contains("Field " + i + " ", text.Replace("Field " + i, "Field " + i + " ") );
        Assert.Contains("value 90", text);
        Assert.Contains("Field 90", text);
    }

    [Fact]
    public void A_short_list_stays_under_its_picture()
    {
        var g = GuideSamples.Plate(_root);
        g.Stages[0].Steps[1].ListActions = true;
        var kinds = GuideDocx.PageKinds(g);
        Assert.DoesNotContain(kinds, k => k.StartsWith("list"));
    }

    [Fact]
    public void All_pictures_follow_the_step_on_their_own_pages()
    {
        var g = GuideSamples.Plate(_root);
        var s = g.Stages[0].Steps[0];
        for (int i = 0; i < 8; i++) s.All.Add((GuideSamples.Png(_root, $"all{i}.png", 400, 250), "Picture " + i));
        var o = new GuideOptions { AllPictures = true };
        var f = Write(g, o);
        Assert.Empty(Errors(f));
        var kinds = GuideDocx.PageKinds(g, o);
        Assert.Equal(["overview", "steps 1,2", "pictures 1", "pictures 1.1", "check 3", "steps 4,5", "check 6"], kinds);
        Assert.Contains("Picture 7", Doc(f).Root!.Value);
        Assert.DoesNotContain(GuideDocx.PageKinds(g), k => k.StartsWith("pictures"));
    }

    [Fact]
    public void Odd_shapes_still_fit_the_page()
    {
        var g = GuideSamples.Plate(_root);
        g.Stages[0].Steps[0].Composed = (GuideSamples.Png(_root, "tall.png", 300, 4000), 300, 4000);
        g.Stages[0].Steps[1].Composed = (GuideSamples.Png(_root, "wide.png", 4000, 200), 4000, 200);
        var f = Write(g);
        Assert.Empty(Errors(f));
        XNamespace wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
        foreach (var e in Doc(f).Descendants(wp + "extent"))
        {
            Assert.InRange((long)e.Attribute("cx")!, 1, GuideDocx.W * 635L);
            Assert.InRange((long)e.Attribute("cy")!, 1, GuideDocx.H * 635L);
        }
    }

    [Fact]
    public void A_missing_picture_does_not_break_the_document()
    {
        var g = GuideSamples.Plate(_root);
        g.Stages[0].Steps[0].Composed = (Path.Combine(_root, "nope.png"), 100, 100);
        g.Finished = new GuidePicture(Path.Combine(_root, "nope2.png"), new Retrace.Core.PxRect(0, 0, 10, 10));
        var f = Write(g);
        Assert.Empty(Errors(f));
    }

    [Fact]
    public void A_test_with_no_steps_and_a_test_of_checks_only_are_valid()
    {
        Assert.Empty(Errors(Write(new GuideDoc { Title = "Empty" }, null, "e.docx")));
        var g = GuideSamples.Many(_root, 3, 1);
        Assert.Empty(Errors(Write(g, null, "c.docx")));
        Assert.Equal(["overview", "check 1", "check 2", "check 3"], GuideDocx.PageKinds(g));
    }

    [Fact]
    public void Up_to_five_checks_have_a_page_each_above_that_two_per_page()
    {
        Assert.Equal(["overview", "check 1", "check 2", "check 3", "check 4", "check 5"], GuideDocx.PageKinds(GuideSamples.Many(_root, 5, 1)));
        Assert.Equal(["overview", "check 1,2", "check 3,4", "check 5,6"], GuideDocx.PageKinds(GuideSamples.Many(_root, 6, 1)));
    }

    internal static GuideDoc HostileDoc(string dir) => Hostile(dir);

    static GuideDoc Hostile(string dir)
    {
        string Long(string w, int n) => string.Join(" ", Enumerable.Repeat(w, n));
        var g = new GuideDoc { Title = Long("Plate", 40), UsedMarkers = "cipre", EndCheck = Long("Model space has objects", 20) };
        for (int i = 0; i < 12; i++) g.Needs.Add(Long("AutoCAD 2026 needs", 20));
        for (int i = 0; i < 20; i++) g.Products.Add(new GuideProduct(i + 1, Long("Object", 8), Long("LAYER", 10), "new", [1, 2, 3]));
        var pic = GuideSamples.Png(dir, "h.png", 1360, 894);
        var tall = GuideSamples.Png(dir, "ht.png", 200, 3000);
        var wide = GuideSamples.Png(dir, "hw.png", 3000, 150);
        g.Finished = new GuidePicture(pic, new Retrace.Core.PxRect(0, 0, 1360, 894));
        for (int sNo = 1; sNo <= 3; sNo++)
        {
            var st = new GuideStage { Number = sNo, Title = Long("stage", 30), Picture = new GuidePicture(pic, new Retrace.Core.PxRect(0, 0, 600, 400)) };
            g.Stages.Add(st);
        }
        int n = 0;
        GuideStep Step(int kind)
        {
            n++;
            var f = kind == 0 ? pic : kind == 1 ? tall : wide;
            var (w, h) = kind == 0 ? (1360, 894) : kind == 1 ? (200, 3000) : (3000, 150);
            var s = new GuideStep { Number = n, Title = Long("Click", 30), Caption = Long("A very long caption that goes on", 30), Detail = Long("A long line of small print", 40), Composed = (f, w, h), ListActions = kind != 0 };
            s.Use.AddRange(Enumerable.Repeat(Long("value", 10), 6));
            for (int a = 1; a <= 12; a++) s.Actions.Add(new GuideAction(a % 2 == 0 ? 'i' : 'c', a, Long("Action text", 12), Long("long value", 6)));
            return s;
        }
        for (int i = 0; i < 6; i++) g.Stages[0].Steps.Add(Step(i % 3));
        for (int i = 0; i < 4; i++) { n++; g.Stages[1].Steps.Add(new GuideStep { Number = n, IsCheck = true, Title = "Check", CheckName = Long("A long check name", 30), CheckState = Long("many objects", 40), Detail = Long("detail", 60), Composed = (i % 2 == 0 ? pic : tall, i % 2 == 0 ? 1360 : 200, i % 2 == 0 ? 894 : 3000) }); }
        for (int i = 0; i < 3; i++) g.Stages[2].Steps.Add(Step(i));
        return g;
    }

    [Fact]
    public void Every_page_kind_stays_under_the_page_with_five_percent_reserve_even_on_hostile_input()
    {
        var limit = (int)(GuideDocx.H * GuideDocx.Fill);
        foreach (var (name, g, o) in new (string, GuideDoc, GuideOptions)[]
        {
            ("plate", GuideSamples.Plate(_root), new GuideOptions()),
            ("plate-raw", GuideSamples.Plate(_root, false), new GuideOptions { Overview = false }),
            ("hostile", Hostile(_root), new GuideOptions()),
            ("hostile-nooverview", Hostile(_root), new GuideOptions { Overview = false }),
            ("many", GuideSamples.Many(_root, 120, 5, 12), new GuideOptions()),
            ("many-checks", GuideSamples.Many(_root, 30, 1, 12), new GuideOptions()),
        })
        {
            var heights = new List<(string Kind, int Height)>();
            var f = Path.Combine(_root, name + ".docx");
            GuideDocx.Write(g, f, o, heights);
            Assert.Empty(Errors(f));
            Assert.NotEmpty(heights);
            foreach (var (kind, h) in heights) Assert.True(h <= limit, $"{name}: page '{kind}' is {h} twips, the limit is {limit}");
            Assert.Equal(GuideDocx.PageKinds(g, o), heights.Select(x => x.Kind).ToList());
        }
    }

    [Fact]
    public void Pages_start_with_a_one_point_paragraph_that_breaks_the_page_and_headers_are_tables_not_tabs()
    {
        var f = Write(GuideSamples.Plate(_root));
        var d = Doc(f);
        var breaks = d.Descendants(W + "pageBreakBefore").Select(b => b.Parent!.Parent!).ToList();
        Assert.Equal(4, breaks.Count);   // five pages
        foreach (var p in breaks) { Assert.Equal("20", (string)p.Element(W + "pPr")!.Element(W + "spacing")!.Attribute(W + "line")!); Assert.Equal(W + "tbl", p.ElementsAfterSelf().First().Name); }
        Assert.DoesNotContain(d.Descendants(W + "tab"), t => t.Parent!.Name == W + "tabs");
        Assert.DoesNotContain(d.Descendants(W + "tabs"), _ => true);
        Assert.Empty(d.Descendants(W + "br"));
    }

    [Fact]
    public void Contents_links_are_plain_dark_text_in_an_own_character_style()
    {
        var f = Write(GuideSamples.Plate(_root));
        var d = Doc(f);
        var runs = d.Descendants(W + "hyperlink").SelectMany(h => h.Elements(W + "r")).ToList();
        Assert.NotEmpty(runs);
        Assert.All(runs, r => Assert.Equal("GuideLink", (string)r.Element(W + "rPr")!.Element(W + "rStyle")!.Attribute(W + "val")!));
        var xml = DocNameGuard.AllXml(f);
        Assert.DoesNotContain("\"Hyperlink\"", xml);
        Assert.DoesNotContain("w:u ", xml);
    }

    [Fact]
    public void Text_with_control_characters_and_odd_names_is_valid()
    {
        var g = new GuideDoc { Title = "A <title> & more" };
        var st = new GuideStage { Number = 1 };
        st.Steps.Add(new GuideStep { Number = 1, Title = "x", Caption = "Type \u0001 <&> \"quoted\"", Detail = "a\tb" });
        g.Stages.Add(st);
        Assert.Empty(Errors(Write(g)));
    }
}

/// <summary>Writes the sample documents to the folder named by RETRACE_GUIDE_OUT for a look at them (nothing happens when it is not set).</summary>
public class GuideDocxLook
{
    static GuideDoc Hostile(string dir) => GuideDocxTests.HostileDoc(dir);
    [Fact]
    public void Write_samples_for_a_look()
    {
        var outDir = Environment.GetEnvironmentVariable("RETRACE_GUIDE_OUT");
        if (string.IsNullOrEmpty(outDir)) return;
        Directory.CreateDirectory(outDir);
        var tmp = Path.Combine(outDir, "pics");
        GuideDocx.Write(GuideSamples.Plate(tmp), Path.Combine(outDir, "plate.docx"));
        GuideDocx.Write(GuideSamples.Plate(tmp, composed: false), Path.Combine(outDir, "plate-raw.docx"));
        GuideDocx.Write(GuideSamples.Plate(tmp), Path.Combine(outDir, "plate-nooverview.docx"), new GuideOptions { Overview = false });
        GuideDocx.Write(GuideSamples.Many(tmp, 40), Path.Combine(outDir, "many.docx"));
        // one document per page kind (a viewer that renders only the first page shows each)
        GuideDoc Only(params int[] numbers)
        {
            var g = GuideSamples.Plate(tmp);
            foreach (var st in g.Stages) { var keep = st.Steps.Where(x => numbers.Contains(x.Number)).ToList(); st.Steps.Clear(); st.Steps.AddRange(keep); }
            g.Stages.RemoveAll(st => st.Steps.Count == 0);
            return g;
        }
        var no = new GuideOptions { Overview = false };
        GuideDocx.Write(Only(1, 2), Path.Combine(outDir, "p-steps12.docx"), no);
        GuideDocx.Write(Only(4, 5), Path.Combine(outDir, "p-steps45.docx"), no);
        GuideDocx.Write(Only(3), Path.Combine(outDir, "p-check3.docx"), no);
        var longList = GuideSamples.Plate(tmp, composed: false);
        longList.Stages[0].Steps[1].ListActions = true;
        for (int i = 5; i <= 60; i++) longList.Stages[0].Steps[1].Actions.Add(new GuideAction('i', i, "Field " + i, "value " + i));
        GuideDocx.Write(longList, Path.Combine(outDir, "p-longlist.docx"), no);
        var ap = GuideSamples.Plate(tmp);
        for (int i = 0; i < 8; i++) ap.Stages[0].Steps[0].All.Add((GuideSamples.Png(tmp, $"all{i}.png", 600, 380), "Picture " + i));
        var hs = new List<(string, int)>();
        GuideDocx.Write(ap, Path.Combine(outDir, "allpics.docx"), new GuideOptions { AllPictures = true, Overview = false }, hs);
        GuideDocx.Write(Hostile(tmp), Path.Combine(outDir, "hostile.docx"), null, hs);
        GuideDocx.Write(GuideSamples.Plate(tmp), Path.Combine(outDir, "plate-h.docx"), null, hs);
        File.WriteAllLines(Path.Combine(outDir, "heights.txt"), hs.Select(x => $"{x.Item1}\t{x.Item2}"));
    }
}
