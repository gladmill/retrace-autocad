using System.Text.Json;
using Retrace.Core;
using Xunit;

namespace Retrace.Tests;

public class FileStepsTests
{
    static List<JsonElement> Events(params string[] lines) => lines.Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
    static List<Step> Build(params string[] lines) => Plan.Build(Events(lines));
    static JsonElement J(string s) => JsonDocument.Parse(s).RootElement.Clone();

    static List<Step> Real([System.Runtime.CompilerServices.CallerFilePath] string? here = null) => Plan.Build(Plan.ReadEvents(Path.Combine(Path.GetDirectoryName(here!)!, "FileStepsFixture", "insert-and-save-0.6.29.jsonl")));

    [Fact]
    public void A_block_of_the_Blocks_palette_is_inserted_from_its_file_in_a_recording_without_inserts()
    {
        var steps = Real();
        var s = steps.First(x => x.Command == "-INSERT");
        var b = Assert.Single(s.Inserts!);
        Assert.Equal("Bracket A", b.Block);
        Assert.Equal(@"C:\temp\test parts\Bracket A.dwg", b.File);
        Assert.False(b.Library);
        Assert.Equal(20.325203172699673, b.Position[1], 9);
        Assert.NotNull(b.Assumed);
        var at = steps.IndexOf(s);
        Assert.All(steps.Take(at), x => Assert.NotNull(x.CoveredBy));   // INSERT that opened the palette, the library dialog, the palette's values
    }

    [Fact]
    public void The_classic_dialog_says_the_scale_and_the_angle_and_Browse_says_the_file()
    {
        var steps = Real();
        var s = steps.First(x => x.Command == "CLASSICINSERT");
        var b = Assert.Single(s.Inserts!);
        Assert.Equal(@"C:\temp\test parts\Bracket B.dwg", b.File);
        Assert.Equal(new[] { 1.0, 1, 1 }, b.Scale);
        Assert.Null(b.Assumed);
        Assert.NotNull(steps[steps.IndexOf(s) + 1].CoveredBy);
    }

    [Fact]
    public void A_save_that_asked_for_a_name_saves_under_it()
    {
        var steps = Real();
        var s = steps.First(x => x.Command == "QSAVE");
        Assert.Equal(new SaveFile("Saved one.dwg", "2018", @"C:\temp\test parts\Saved one.dwg"), s.Save);
        Assert.NotNull(steps[steps.IndexOf(s) + 1].CoveredBy);
    }

    const string Start = """{"t":1,"n":1,"type":"cmd_start","command":"-INSERT","origin":"typed/other"}""";

    [Fact]
    public void Inserts_of_the_end_event_are_read()
    {
        var s = Assert.Single(Build(Start,
            """{"t":2,"n":2,"type":"modal_enter","title":"Select Drawing File","windowClass":"#32770"}""",
            """{"t":3,"n":3,"type":"dialog_values","for":2,"title":"x","source":"win32","fields":[{"key":"id:13006","label":"File name","kind":"combo","before":"","after":"P 1.dwg"}],"read":5,"closedWith":"ok"}""",
            """{"t":4,"n":4,"type":"modal_leave"}""",
            """{"t":9,"n":9,"type":"cmd_end","command":"-INSERT","objects":[{"what":"new","type":"ATTRIB","layer":"0","count":1},{"what":"new","type":"INSERT","layer":"0","count":1},{"what":"new","type":"SEQEND","layer":"0","count":1}],"files":["C:\\x y\\P 1.dwg"],"inserts":[{"block":"P 1","file":"C:\\x y\\P 1.dwg","pos":[1,2,0],"scale":[2,2,2],"rot":0.5,"attrs":[["TAG","a \"b\""]]}],"made":[{"type":"INSERT","h":["9A"]}]}"""), x => x.Kind == "command");
        var b = Assert.Single(s.Inserts!);
        Assert.Equal("TAG", b.Attributes[0].Key);
        Assert.Equal(0.5, b.Rotation);
        Assert.Equal("9A", s.Made![0].Handles[0]);
    }

    [Fact]
    public void An_insert_typed_with_its_name_stays_typed()
    {
        var s = Assert.Single(Build(Start,
            """{"t":2,"n":2,"type":"prompt","kind":"string","input":true,"by":"keys","message":"Enter block name or [?]:","status":"OK","value":"BOLT"}""",
            """{"t":3,"n":3,"type":"prompt","kind":"point","input":true,"by":"mouse","message":"Specify insertion point:","status":"OK","value":[1,2,0]}""",
            """{"t":9,"n":9,"type":"cmd_end","command":"-INSERT","inserts":[{"block":"BOLT","pos":[1,2,0],"scale":[1,1,1],"rot":0}]}"""));
        Assert.Null(s.Inserts);
    }

    [Theory]
    [InlineData("""{"t":9,"n":9,"type":"cmd_cancel","command":"-INSERT"}""", true)]
    [InlineData("""{"t":9,"n":9,"type":"cmd_end","command":"-INSERT","objects":[{"what":"new","type":"INSERT","layer":"0","count":2}]}""", true)]    // two blocks and one point: not understood
    [InlineData("""{"t":9,"n":9,"type":"cmd_end","command":"-INSERT","objects":[{"what":"new","type":"INSERT","layer":"0","count":1}]}""", false)]   // the person gave a scale as well
    public void What_an_older_recording_does_not_say_is_not_guessed(string end, bool plain)
    {
        var lines = new List<string> { Start,
            """{"t":2,"n":2,"type":"modal_enter","title":"Select Drawing File","windowClass":"#32770"}""",
            """{"t":3,"n":3,"type":"dialog_values","for":2,"source":"win32","fields":[{"key":"id:13006","label":"File name","kind":"combo","before":"","after":"C:\\a\\P1.dwg"}],"read":5,"closedWith":"ok"}""",
            """{"t":4,"n":4,"type":"modal_leave"}""",
            """{"t":5,"n":5,"type":"prompt","kind":"point","input":true,"by":"mouse","message":"Specify insertion point:","status":"OK","value":[1,2,0]}""" };
        if (!plain) lines.Add("""{"t":6,"n":6,"type":"prompt","kind":"double","input":true,"by":"keys","message":"Enter X scale factor","status":"OK","value":3}""");
        lines.Add(end);
        var steps = Build(lines.ToArray());
        Assert.All(steps, s => { Assert.Null(s.Inserts); Assert.Null(s.CoveredBy); });
    }

    [Fact]
    public void A_cancelled_save_is_left_out_and_a_dxf_is_left_to_its_dialog()
    {
        List<Step> Save(string name, string closed) => Build(
            """{"t":1,"n":1,"type":"cmd_start","command":"SAVEAS","origin":"typed/other"}""",
            """{"t":2,"n":2,"type":"modal_enter","title":"Save Drawing As","windowClass":"#32770"}""",
            $$$"""{"t":3,"n":3,"type":"dialog_values","for":2,"source":"win32","fields":[{"key":"id:13006","label":"File name","kind":"combo","before":"","after":"{{{name}}}"}],"read":5,"closedWith":"{{{closed}}}"}""",
            """{"t":4,"n":4,"type":"modal_leave"}""", """{"t":5,"n":5,"type":"cmd_end","command":"SAVEAS"}""");
        Assert.All(Save("a.dwg", "cancel"), s => { Assert.NotNull(s.CoveredBy); Assert.Null(s.Save); });
        Assert.All(Save("a.dxf", "ok"), s => { Assert.Null(s.CoveredBy); Assert.Null(s.Save); });
        Assert.Equal("a.b.dwg", Save("a.b", "ok")[0].Save!.FileName);
    }

    const string Dlg = """{"t":2,"n":2,"type":"modal_enter","title":"Select Drawing File","windowClass":"#32770"}""";
    const string DlgClosed = """{"t":4,"n":4,"type":"modal_leave"}""";
    static string DlgValues(string file, int n = 2) => $$$"""{"t":3,"n":3,"type":"dialog_values","for":{{{n}}},"source":"win32","fields":[{"key":"id:13006","label":"File name","kind":"combo","before":"","after":"{{{file.Replace("\\", "\\\\")}}}"}],"read":5,"closedWith":"ok"}""";

    [Fact]
    public void A_button_that_inserts_by_its_macro_is_clicked_and_one_of_a_palette_keeps_its_dialog()
    {
        var s = Build("""{"t":0,"n":1,"type":"ribbon","id":"T.TITLE","text":"Title","macro":"^C^C-INSERT;TITLE;0,0;1;1;0;","tab":"T","panel":"P"}""",
            """{"t":1,"n":2,"type":"cmd_start","command":"-INSERT","origin":"ribbon"}""",
            """{"t":2,"n":3,"type":"prompt","kind":"string","input":false,"message":"Enter block name or [?]:","status":"OK","value":"TITLE"}""",
            """{"t":3,"n":4,"type":"prompt","kind":"point","input":false,"message":"Specify insertion point:","status":"OK","value":[0,0,0]}""",
            """{"t":4,"n":5,"type":"cmd_end","command":"-INSERT","inserts":[{"block":"TITLE","file":"C:\\t\\TITLE.dwg","pos":[0,0,0],"scale":[1,1,1],"rot":0}]}""")[0];
        Assert.Equal("ribbon", s.Kind);
        Assert.Null(s.Inserts);
        var steps = Build("""{"t":0,"n":1,"type":"palette_click","palette":"Tools","set":"Mine","button":"Save as"}""",
            """{"t":1,"n":7,"type":"cmd_start","command":"SAVEAS","origin":"palette","via":"Save as"}""", Dlg, DlgValues(@"C:\w\a.dwg"), DlgClosed, """{"t":5,"n":5,"type":"cmd_end","command":"SAVEAS"}""");
        Assert.All(steps, x => { Assert.Null(x.Save); Assert.Null(x.CoveredBy); });
    }

    [Fact]
    public void A_drawing_that_was_exploded_is_not_taken_for_a_block_inside_it()
    {
        var s = Build(Start, Dlg, DlgValues(@"C:\t\assembly.dwg"), DlgClosed,
            """{"t":5,"n":5,"type":"prompt","kind":"point","input":true,"by":"mouse","message":"Specify insertion point:","status":"OK","value":[1,2,0]}""",
            """{"t":9,"n":9,"type":"cmd_end","command":"-INSERT","objects":[{"what":"new","type":"LINE","layer":"0","count":40},{"what":"new","type":"INSERT","layer":"0","count":1}],"inserts":[{"block":"BOLT","pos":[7,7,0],"scale":[1,1,1],"rot":0}],"files":["C:\\t\\assembly.dwg"]}""")[0];
        var b = Assert.Single(s.Inserts!);
        Assert.True(b.Exploded);
        Assert.Equal(@"C:\t\assembly.dwg", b.File);
        Assert.Equal(new[] { 1.0, 2, 0 }, b.Position);
    }

    [Fact]
    public void A_block_of_the_Recent_tab_comes_from_the_file_the_palette_names_not_from_the_copy()
    {
        var steps = Build("""{"t":1,"n":1,"type":"cmd_start","command":"INSERT","origin":"typed/other"}""", """{"t":2,"n":2,"type":"cmd_end","command":"INSERT"}""",
            """{"t":3,"n":3,"type":"palette_click","palette":"Recent","set":"Blocks","button":"System.Windows.Controls.Image","index":2}""",
            """{"t":10,"n":4,"type":"cmd_start","command":"-INSERT","origin":"typed/other"}""",
            """{"t":11,"n":5,"type":"prompt","kind":"point","input":false,"message":"Specify insertion point:","status":"OK","value":[4,2,0]}""",
            """{"t":12,"n":6,"type":"palette_values","palette":"Recent","set":"Blocks","source":"wpf","fields":[{"key":"name:mylistbox","label":"mylistbox","kind":"list","before":"","after":"URL=C:\\p q\\Bracket A.dwg,Name=*Bracket A.dwg,IsPinnged=False,InsertTime=0"}],"read":14}""",
            """{"t":13,"n":7,"type":"cmd_end","command":"-INSERT","objects":[{"what":"new","type":"INSERT","layer":"0","count":1}],"inserts":[{"block":"Bracket A","pos":[4,2,0],"scale":[1,1,1],"rot":0}],"files":["C:\\u\\RecentBlocks\\.8641b29eab.dwg"]}""");
        var s = steps.Single(x => x.Inserts != null);
        Assert.Equal(@"C:\p q\Bracket A.dwg", s.Inserts![0].File);
        Assert.False(s.Inserts[0].Exploded);
        Assert.All(steps.Where(x => x != s), x => Assert.NotNull(x.CoveredBy));
    }

    [Fact]
    public void SAVE_in_a_named_drawing_writes_a_copy()
    {
        var s = Build("""{"t":1,"n":1,"type":"cmd_start","command":"SAVE","origin":"typed/other"}""", Dlg, DlgValues(@"C:\w\B.dwg"), DlgClosed, """{"t":5,"n":5,"type":"cmd_end","command":"SAVE","saved":"C:\\w\\A.dwg"}""")[0].Save!;
        Assert.True(s.Copy);
        Assert.Equal(@"C:\w\B.dwg", s.Path);
        Assert.Contains("_.SAVE\" \"C:/t/B.dwg\"", FileSteps.SaveForm(@"C:\t\B.dwg", s.Format, s.Copy));
    }

    [Fact]
    public void Only_dialogs_of_the_command_itself_are_left_out()
    {
        // a dialog an add-in shows when the save is over
        var steps = Build("""{"t":1,"n":1,"type":"cmd_start","command":"SAVEAS","origin":"typed/other"}""", Dlg, DlgValues(@"C:\w\a.dwg"), DlgClosed,
            """{"t":5,"n":5,"type":"cmd_end","command":"SAVEAS","saved":"C:\\w\\a.dwg"}""",
            """{"t":6,"n":6,"type":"modal_enter","title":"Check in","windowClass":"#32770"}""", """{"t":7,"n":7,"type":"modal_leave"}""");
        Assert.Equal(@"C:\w\a.dwg", steps[0].Save!.Path);
        Assert.NotNull(steps[1].CoveredBy);
        Assert.Null(steps[2].CoveredBy);
        // a file dialog of something else, then an insert typed with its name
        steps = Build("""{"t":0,"n":1,"type":"palette_click","palette":"Tools","set":"Mine","button":"Browse"}""", Dlg, DlgValues(@"C:\w\list.csv"), DlgClosed,
            """{"t":10,"n":10,"type":"cmd_start","command":"-INSERT","origin":"typed/other"}""",
            """{"t":11,"n":11,"type":"prompt","kind":"string","input":true,"by":"keys","message":"Enter block name or [?]:","status":"OK","value":"A"}""",
            """{"t":12,"n":12,"type":"prompt","kind":"point","input":true,"by":"mouse","message":"Specify insertion point:","status":"OK","value":[1,2,0]}""",
            """{"t":13,"n":13,"type":"cmd_end","command":"-INSERT","inserts":[{"block":"A","pos":[1,2,0],"scale":[1,1,1],"rot":0}]}""");
        Assert.All(steps, x => { Assert.Null(x.CoveredBy); Assert.Null(x.Inserts); });
    }

    [Fact]
    public void What_a_waiting_LISP_makes_belongs_to_it_and_not_to_a_click_made_meanwhile()
    {
        var steps = Build("""{"t":1,"n":1,"type":"lisp_start","firstLine":"(C:FOO)"}""",
            """{"t":5,"n":2,"type":"ribbon","id":"ACAD.ZOOM","text":"Extents","tab":"View","panel":"Navigate"}""",
            """{"t":9,"n":3,"type":"lisp_end","made":[{"type":"CIRCLE","h":["2A5"]}]}""");
        Assert.NotNull(steps.First(s => s.Kind == "lisp").Made);
        Assert.All(steps.Where(s => s.Kind != "lisp"), s => Assert.Null(s.Made));
    }

    [Fact]
    public void The_form_quotes_the_path_and_gives_the_point_last()
    {
        var b = new InsertedBlock { Block = "P 1", File = @"C:\x y\P 1.dwg", Position = new[] { 1.5, 2, 0 }, Scale = new[] { 2.0, 3, 1 } };
        var f = FileSteps.InsertForm(new[] { b }, x => (x.Position, 30));
        Assert.Contains("(command \"_.-INSERT\" \"P 1=C:/x y/P 1.dwg\" \"_X\" 2 \"_Y\" 3 \"_Z\" 1 \"_R\" \"<<30\" \"_non\" \"1.5,2,0\")", f);
        Assert.Equal(f.Count(c => c == '('), f.Count(c => c == ')'));
        b.Scale = new[] { 2.0, 2, 2 };
        Assert.Contains("\"_S\" 2 \"_R\"", FileSteps.InsertForm(new[] { b }, x => (x.Position, 30)));
        b.Exploded = true;
        var x = FileSteps.InsertForm(new[] { b }, y => (y.Position, 30));
        Assert.Contains("(command \"_.-INSERT\" \"*C:/x y/P 1.dwg\" \"_non\" \"1.5,2,0\" 2 \"<<30\")", x);
        Assert.Equal(x.Count(c => c == '('), x.Count(c => c == ')'));
        Assert.Equal("(command \"_.SAVEAS\" \"\" \"C:/t/a.dwg\")\n", FileSteps.SaveForm(@"C:\t\a.dwg", null));
    }

    [Fact]
    public void A_block_at_another_place_scale_or_angle_is_a_difference()
    {
        var b = new InsertedBlock { Block = "B", Position = new[] { 1e6, 2, 0 }, Rotation = 0 };
        Assert.Null(FileSteps.Difference(b, new[] { 1e6 + 1e-3, 2, 0 }, new[] { 1.0, 1, 1 }, 2 * Math.PI));
        Assert.Contains("expected", FileSteps.Difference(b, new[] { 1e6 + 5, 2, 0 }, new[] { 1.0, 1, 1 }, 0));
        Assert.Contains("scale", FileSteps.Difference(b, b.Position, new[] { 1.0, 2, 1 }, 0));
        Assert.Contains("degrees", FileSteps.Difference(b, b.Position, new[] { 1.0, 1, 1 }, 0.1));
    }

    [Fact]
    public void A_file_clicked_in_the_list_is_given_with_its_folder()
    {
        Assert.Equal(@"C:\temp\p30 parts", FileDialogFolder.FromAddress(@"Adresse : C:\temp\p30 parts"));
        Assert.Equal(@"\\srv\share\x", FileDialogFolder.FromAddress(@"Address: \\srv\share\x"));
        Assert.Null(FileDialogFolder.FromAddress("Address: This PC"));
        Assert.Equal(@"C:\temp\parts", FileDialogFolder.FromWay(new[] { "Desktop", "This PC", "Windows (C:)", "temp", "parts" }));
        Assert.Equal(@"D:\", FileDialogFolder.FromWay(new[] { "Desktop", "This PC", "Data (D:)" }));
        Assert.Null(FileDialogFolder.FromWay(new[] { "Desktop", "Documents" }));
        List<Step> D(string folder, string name) => Build("""{"t":1,"n":1,"type":"cmd_start","command":"P30OPEN","origin":"typed/other"}""", """{"t":2,"n":2,"type":"modal_enter","title":"Pick","windowClass":"#32770"}""",
            $$$"""{"t":3,"n":3,"type":"dialog_values","for":2,"source":"win32",{{{folder}}}"fields":[{"key":"id:100","label":"#100","kind":"tree","before":"a","after":"b"},{"key":"id:1148","label":"File name","kind":"comboex","before":"","after":"{{{name}}}"}],"read":5,"closedWith":"ok"}""",
            """{"t":4,"n":4,"type":"modal_leave"}""", """{"t":5,"n":5,"type":"cmd_end","command":"P30OPEN"}""");
        Assert.Equal(@"C:\p\Bracket A", Assert.Single(D("\"folder\":\"C:\\\\p\",", "Bracket A")[1].Values!).After);
        Assert.Equal(@"D:\q\B.dwg", Assert.Single(D("\"folder\":\"C:\\\\p\",", @"D:\\q\\B.dwg")[1].Values!).After);
        Assert.Equal("Bracket A", Assert.Single(D("", "Bracket A")[1].Values!).After);   // an older recording: at least the folder is not changed
    }

    // ---- made objects ---------------------------------------------------------------------------

    [Fact]
    public void Objects_are_linked_by_kind_and_order_only_when_as_many_were_made()
    {
        var was = new[] { new MadeGroup("ACMEPART", new() { "3ABA", "3ABD", "3ABF" }), new MadeGroup("LINE", new() { "3AC0" }) };
        var now = MadeObjects.Group(new[] { ("LINE", 0x50L), ("ACMEPART", 0x4AL), ("LINE", 0x51L), ("ACMEPART", 0x41L), ("ACMEPART", 0x45L) });
        var unknown = new HashSet<string>();
        var map = MadeObjects.Link(was, now, unknown);
        Assert.Equal(new[] { "41", "45", "4A" }, new[] { map["3aba"], map["3ABD"], map["3ABF"] });
        Assert.Equal(new[] { "3AC0" }, unknown);
    }

    [Fact]
    public void A_recording_of_0_6_29_has_the_handles_with_its_pictures()
    {
        var s = Build("""{"t":1,"n":1,"type":"cmd_start","command":"GRID3","origin":"typed/other"}""",
            """{"t":5,"n":5,"type":"cmd_end","command":"GRID3","objects":[{"what":"new","type":"POINT","layer":"A","count":2}]}""",
            """{"t":6,"n":6,"type":"shot","for":5,"file":"x.png","marks":[{"k":"r","what":"new","h":"B2","box":[0,0,1,1]},{"k":"r","what":"new","h":"A1","box":[0,0,1,1]},{"k":"r","what":"changed","h":"7","box":[0,0,1,1]}]}""")[0];
        Assert.Equal(new[] { "A1", "B2" }, Assert.Single(s.Made!).Handles);
    }

    // ---- selections -----------------------------------------------------------------------------

    const string Clicked = """{"count":2,"handles":["A1","A2"],"dxf":["LINE","ARC"],"clicks":"1,1\n5,5\n\n"}""";
    const string NoClicks = """{"count":2,"handles":["A1","A2"],"dxf":["LINE","ARC"]}""";
    static Answer Sel(string v) => new("selection", "OK", J(v), null, "Select objects:");

    [Fact]
    public void Handles_of_the_start_drawing_are_typed()
    {
        var p = new SelectionPlan();
        Assert.Equal(new[] { "(handent \"A1\")", "(handent \"A2\")", "" }, Plan.TypedLines(Sel(Clicked), sel: p));
        Assert.Equal(2, Assert.Single(p.Expected).Count);
    }

    [Fact]
    public void One_missing_handle_means_the_clicks_never_a_part_of_the_objects()
    {
        var p = new SelectionPlan { Resolve = (h, _) => h == "A1" ? h : null };
        Assert.Equal(new[] { "1,1", "5,5", "" }, Plan.TypedLines(Sel(Clicked), sel: p));
        Assert.Null(p.Problem);
        p = new SelectionPlan { Resolve = (h, _) => h == "A1" ? h : null };
        Assert.Null(Plan.TypedLines(Sel(NoClicks), sel: p));
        Assert.Contains("1 of 2 are not in this drawing (A2)", p.Problem);
    }

    [Fact]
    public void An_object_made_in_the_test_is_selected_by_its_handle_of_this_run_and_a_reused_handle_is_not_trusted()
    {
        var p = new SelectionPlan { Resolve = (h, _) => h == "A1" ? "F1" : "F2" };
        Assert.Equal("(handent \"F1\")", Plan.TypedLines(Sel(Clicked), sel: p)![0]);
        p = new SelectionPlan { FromStart = _ => false, Near = (_, _) => false };
        Assert.Equal("1,1", Plan.TypedLines(Sel(Clicked), sel: p)![0]);
        p = new SelectionPlan { FromStart = _ => false, Near = (_, _) => true };
        Assert.Equal("(handent \"A1\")", Plan.TypedLines(Sel(Clicked), sel: p)![0]);
    }

    [Fact]
    public void A_LISP_prompt_gets_clicks_or_the_previous_selection_never_a_handle()
    {
        var p = new SelectionPlan { Lisp = true };
        Assert.Equal(new[] { "1,1", "5,5", "" }, Plan.TypedLines(Sel(Clicked), sel: p));
        p = new SelectionPlan { Lisp = true };
        Assert.Equal(new[] { "_P", "" }, Plan.TypedLines(Sel(NoClicks), sel: p));
        Assert.Equal(new[] { "A1", "A2" }, p.Previous);
        var form = SelectionPlan.PreviousForm(p.Previous!);
        Assert.Contains("(sssetfirst nil nil)", form);
        Assert.Equal(form.Count(c => c == '('), form.Count(c => c == ')'));
        Assert.Null(Plan.TypedLines(Sel(NoClicks), sel: p));   // the second selection of the routine: "previous" is the first one now
        Assert.NotNull(p.Problem);
        p = new SelectionPlan { Lisp = true, Near = (_, _) => false };   // the objects are not where they were clicked
        Assert.Equal("_P", Plan.TypedLines(Sel(Clicked), sel: p)![0]);
    }

    [Fact]
    public void A_pick_at_a_LISP_prompt_is_its_point()
    {
        var a = new Answer("entity", "OK", J("""{"handle":"A1","dxf":"LINE","pick":[3,4,0]}"""), null, "Pick:");
        Assert.Equal(new[] { "3,4" }, Plan.TypedLines(a, sel: new SelectionPlan { Lisp = true }));
        Assert.Equal(new[] { "(handent \"A1\")" }, Plan.TypedLines(a, sel: new SelectionPlan()));
        Assert.Equal(new[] { "3,4" }, Plan.TypedLines(a, sel: new SelectionPlan { Resolve = (_, _) => null }));
    }

    static SelectionFacts F(int n, params string[] t) => new(n, t.Length == 0 ? null : t);

    [Fact]
    public void What_was_selected_is_compared_in_order_and_other_selections_do_not_matter()
    {
        Assert.Null(SelectionPlan.Missing(new[] { F(2, "LINE", "ARC") }, new[] { F(9), F(2, "ARC", "LINE") }));
        Assert.Equal("selected nothing, expected 3 ACMEPART", SelectionPlan.Missing(new[] { F(3, "ACMEPART", "ACMEPART", "ACMEPART") }, Array.Empty<SelectionFacts>()));
        Assert.Equal("selected 1 LINE, expected 1 ARC", SelectionPlan.Missing(new[] { F(1, "ARC") }, new[] { F(1, "LINE") }));
        Assert.NotNull(SelectionPlan.Missing(new[] { F(1, "ARC"), F(1, "LINE") }, new[] { F(1, "LINE"), F(1, "ARC") }));
    }

    [Fact]
    public void The_first_failure_is_near_the_top_of_the_file()
    {
        var r = new ReplayResult { Verdict = ReplayResult.Fail, StepsTotal = 3, StepsRun = 3 };
        r.Steps.Add(new() { Index = 1, Status = StepResult.Unverified });
        r.Steps.Add(new() { Index = 2, Title = "Click Report", Status = "failed", Message = "selected nothing, expected 3 LINE" });
        r.FirstFailure = r.FindFirstFailure();
        Assert.Equal(2, r.FirstFailure!.Step);
        var json = r.ToJson();
        Assert.True(json.IndexOf("firstFailure", StringComparison.Ordinal) < json.IndexOf("\"steps\"", StringComparison.Ordinal));
        r.Verdict = ReplayResult.Pass;
        Assert.Null(r.FindFirstFailure());
        r = new ReplayResult { Verdict = ReplayResult.Fail };
        r.Checkpoints.Add(new() { Index = 1, Note = "a", Pass = false, Differences = { "2 LINE instead of 3" } });   // no behavior checks
        Assert.Equal("2 LINE instead of 3", r.FindFirstFailure()!.Reason);
    }
}
