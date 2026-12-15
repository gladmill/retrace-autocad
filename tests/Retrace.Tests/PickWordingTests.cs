using System.Text.Json;
using Retrace.Core;
using Retrace.Engine;
using Retrace.Engine.Emit;
using Retrace.Engine.Recordings;

namespace Retrace.Tests;

/// <summary>A distance or angle given by points reads as what the person did; a typed number stays "Enter"; an older recording that cannot say is worded neutrally; the replay still types the number.</summary>
public class PickWordingTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("retrace-pick").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static PickedPoint M(double x, double y) => new(x, y, 0, "mouse");
    static PickedPoint K(double x, double y) => new(x, y, 0, "keys");
    static readonly PickedPoint[] None = Array.Empty<PickedPoint>();

    /// <param name="picks">null = the `picks` field is absent (an older recording); empty = present and empty (a number was typed)</param>
    static RecordingAnswer Ans(string kind, string message, double value, string? by, PickedPoint[]? picks) => new()
    {
        Kind = kind, Status = "OK", Message = message, By = by, Picks = picks,
        Value = JsonDocument.Parse(value.ToString(System.Globalization.CultureInfo.InvariantCulture)).RootElement.Clone(),
    };

    [Fact]
    public void Two_picks_for_a_noun_prompt()
        => Assert.Equal("Pick two points for the spacing (distance 540; picked at 10, 20 and 550, 20)",
            StepWording.AnswerText(Ans("distance", "Specify the spacing:", 540, "mouse", [M(10, 20), M(550, 20)])));

    [Fact]
    public void A_prompt_that_is_itself_an_instruction_is_quoted_not_repeated()
    {
        Assert.Equal("Pick two points at the prompt \"Pick two points to define spacing\" (distance 540; picked at 0, 0 and 540, 0)",
            StepWording.AnswerText(Ans("distance", "\nPick two points to define spacing: ", 540, "mouse", [M(0, 0), M(540, 0)])));
        // "Specify two points ..." loses its verb in PromptSubject; the original text decides
        Assert.Contains("at the prompt \"Specify two points to define spacing\"",
            StepWording.AnswerText(Ans("distance", "Specify two points to define spacing:", 5, "mouse", [M(0, 0), M(5, 0)])));
        // a prompt that names the points
        Assert.Contains("at the prompt \"Specify second point\"", StepWording.AnswerText(Ans("distance", "Specify second point:", 5, "mouse", [M(0, 0), M(5, 0)])));
    }

    [Fact]
    public void A_multi_line_prompt_is_quoted_whole_and_a_quote_mark_in_it_is_escaped()
    {
        // an instruction on the first line, the question on the last: both lines are shown
        Assert.Equal("Pick two points at the prompt \"Pick the wall edges Spacing\" (distance 5; picked at 0, 0 and 5, 0)",
            StepWording.AnswerText(Ans("distance", "Pick the wall edges\nSpacing: ", 5, "mouse", [M(0, 0), M(5, 0)])));
        // a noun prompt over two lines is one subject
        Assert.Equal("Enter 5 for the Wall width in mm", StepWording.AnswerText(Ans("distance", "Wall width\nin mm:", 5, "keys", None)));
        Assert.Contains("at the prompt \"Pick the \\\"far\\\" end\"", StepWording.AnswerText(Ans("distance", "Pick the \"far\" end:", 5, "mouse", [M(0, 0), M(5, 0)])));
    }

    [Fact]
    public void One_pick_from_a_base_point_the_program_gave()
        => Assert.Equal("Pick a point for the offset distance (distance 20; picked at 20, 5)",
            StepWording.AnswerText(Ans("distance", "Specify offset distance <1.0000>:", 20, "mouse", [M(20, 5)])));

    [Fact]
    public void Typed_points_are_worded_as_the_result_not_as_text_to_type()
    {
        Assert.Equal("Type two points for the spacing (distance 10; the points were 0, 0 and 10, 0)",
            StepWording.AnswerText(Ans("distance", "Specify the spacing:", 10, "keys", [K(0, 0), K(10, 0)])));
        Assert.Equal("Give two points for the spacing (distance 10; typed, giving 0, 0 and picked at 10, 0)",
            StepWording.AnswerText(Ans("distance", "Specify the spacing:", 10, "mouse", [K(0, 0), M(10, 0)])));
        Assert.Equal("Give 3 points for the spacing (distance 10; typed, giving 0, 0, picked at 5, 0, and picked at 10, 0)",
            StepWording.AnswerText(Ans("distance", "Specify the spacing:", 10, "mouse", [K(0, 0), M(5, 0), M(10, 0)])));
    }

    [Fact]
    public void A_typed_number_is_Enter_also_when_it_was_confirmed_with_the_mouse()
    {
        // `picks` present and empty: no point was given, whatever `by` says (a right-click as Enter records by mouse)
        Assert.Equal("Enter 540 for the offset distance", StepWording.AnswerText(Ans("distance", "Specify offset distance:", 540, "mouse", None)));
        Assert.Equal("Enter 540 for the spacing", StepWording.AnswerText(Ans("distance", "Specify the spacing:", 540, "keys", None)));
        Assert.Equal("Enter 540 at the prompt \"Pick two points to define spacing\"", StepWording.AnswerText(Ans("distance", "Pick two points to define spacing:", 540, "mouse", None)));
        // field absent, typed on the keyboard or no `by` (an older recorder): as before
        Assert.Equal("Enter 540 for the spacing", StepWording.AnswerText(Ans("distance", "Specify the spacing:", 540, "keys", null)));
        Assert.Equal("Enter 540 for the spacing", StepWording.AnswerText(Ans("distance", "Specify the spacing:", 540, null, null)));
        Assert.Equal("Enter 3.5 for the width", StepWording.AnswerText(Ans("double", "Specify width:", 3.5, "mouse", [M(0, 0)])));   // only distance and angle take picks
    }

    [Fact]
    public void An_older_recording_with_only_by_mouse_claims_neither_typed_nor_picked()
    {
        Assert.Equal("Give 540 for the spacing (typed or by picking points; this older recording does not say which)",
            StepWording.AnswerText(Ans("distance", "Specify the spacing:", 540, "mouse", null)));
        Assert.Equal("Give 540 at the prompt \"Pick two points to define spacing\" (typed or by picking points; this older recording does not say which)",
            StepWording.AnswerText(Ans("distance", "Pick two points to define spacing:", 540, "mouse", null)));
        Assert.Equal("Give 45 degrees for the rotation angle (typed or by picking points; this older recording does not say which)",
            StepWording.AnswerText(Ans("angle", "Specify rotation angle:", Math.PI / 4, "mouse", null)));
    }

    [Fact]
    public void Angles_are_worded_in_degrees()
    {
        Assert.Equal("Pick two points for the rotation angle (angle 90 degrees; picked at 0, 0 and 0, 5)",
            StepWording.AnswerText(Ans("angle", "Specify rotation angle:", Math.PI / 2, "mouse", [M(0, 0), M(0, 5)])));
        Assert.Equal("Enter 90 degrees for the rotation angle", StepWording.AnswerText(Ans("angle", "Specify rotation angle:", Math.PI / 2, "keys", None)));
    }

    [Fact]
    public void Picks_are_read_from_the_prompt_event_and_a_missing_field_is_not_an_empty_one()
    {
        var e = JsonDocument.Parse("""{"picks":[{"pt":[1,2,0],"by":"mouse"},{"pt":[3],"by":"mouse"},{"pt":[5,6],"by":"keys"},{"x":1}]}""").RootElement;
        Assert.Equal(new[] { M(1, 2), K(5, 6) }, PickWording.Read(e));
        Assert.Empty(PickWording.Read(JsonDocument.Parse("""{"picks":[]}""").RootElement)!);
        Assert.Null(PickWording.Read(JsonDocument.Parse("""{"value":5}""").RootElement));
        Assert.Null(PickWording.Read(JsonDocument.Parse("""{"picks":"x"}""").RootElement));
    }

    [Theory]
    [InlineData("distance", "mouse", null, DistanceGiven.Unknown)]
    [InlineData("distance", "keys", null, DistanceGiven.Typed)]
    [InlineData("distance", null, null, DistanceGiven.Typed)]
    [InlineData("distance", "mouse", 0, DistanceGiven.Typed)]
    [InlineData("distance", "keys", 2, DistanceGiven.Points)]
    [InlineData("angle", "mouse", 1, DistanceGiven.Points)]
    [InlineData("double", "mouse", null, DistanceGiven.Typed)]
    public void How_an_answer_was_given(string kind, string? by, int? points, DistanceGiven expected)
        => Assert.Equal(expected, PickWording.Classify(kind, by, points == null ? null : Enumerable.Range(0, points.Value).Select(i => M(i, 0)).ToList()));

    const string Header = """{"type":"header","schema":1,"name":"t","autocad":"25.1.0.0","product":"AutoCAD 2026","locale":"en","workspace":"Drafting","started":"2026-10-08T10:00:00"}""";

    string Record(params string[] events)
    {
        var folder = Path.Combine(_dir, "rec");
        Directory.CreateDirectory(folder);
        var p = Path.Combine(folder, "recording.jsonl");
        File.WriteAllLines(p, new[] { Header, """{"t":10,"type":"doc_active","doc":"a.dwg"}""", """{"t":1000,"type":"cmd_start","doc":"a.dwg","command":"SPACING","origin":"typed/other"}""" }.Concat(events));
        return p;
    }

    [Fact]
    public void Steps_md_docx_and_xlsx_say_what_was_done_and_the_replay_still_types_the_number()
    {
        var rec = Record(
            """{"t":1200,"type":"prompt","kind":"distance","seq":1,"input":true,"by":"mouse","message":"Pick two points to define spacing:","status":"OK","value":540,"picks":[{"pt":[0,0,0],"by":"mouse"},{"pt":[540,0,0],"by":"mouse"}]}""",
            """{"t":3000,"type":"cmd_end","command":"SPACING"}""");
        var r = EngineRunner.WriteSteps(rec, docx: true, xlsx: true);
        Assert.True(r.Success, r.Error);
        var md = File.ReadAllText(Path.Combine(_dir, "rec", "steps.md"));
        Assert.Contains("Pick two points at the prompt \"Pick two points to define spacing\" (distance 540; picked at 0, 0 and 540, 0)", md);
        Assert.DoesNotContain("Enter 540", md);
        // Word and Excel are built from the same text
        using (var z = System.IO.Compression.ZipFile.OpenRead(Path.Combine(_dir, "rec", "steps.docx")))
        using (var rd = new StreamReader(z.GetEntry("word/document.xml")!.Open()))
            Assert.Contains("picked at 0, 0 and 540, 0", rd.ReadToEnd());
        using (var z = System.IO.Compression.ZipFile.OpenRead(Path.Combine(_dir, "rec", "steps.xlsx")))
            Assert.Contains(z.Entries, en => en.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal) && new StreamReader(en.Open()).ReadToEnd().Contains("picked at 0, 0 and 540, 0"));

        // the replay: the same number is typed, from the same answer
        var step = Plan.Build(File.ReadAllLines(rec).Select(l => JsonDocument.Parse(l).RootElement.Clone())).Single(s => s.Kind == "command");
        var a = Assert.Single(step.Answers);
        Assert.Equal(new[] { "540" }, Plan.TypedLines(a));
        Assert.Equal(2, a.Picks!.Count);
        Assert.Equal("mouse", a.By);
    }

    [Fact]
    public void A_number_typed_and_confirmed_with_a_right_click_reads_Enter_in_the_document_and_the_plan()
    {
        // the new recorder writes picks: [] with it (the right button counts as `by: mouse`)
        var rec = Record("""{"t":1200,"type":"prompt","kind":"distance","seq":1,"input":true,"by":"mouse","message":"Specify offset distance or [Through/Erase/Layer] <1.0000>:","status":"OK","value":540,"picks":[]}""",
            """{"t":3000,"type":"cmd_end","command":"SPACING"}""");
        Assert.True(EngineRunner.WriteSteps(rec, docx: false, xlsx: false).Success);
        var md = File.ReadAllText(Path.Combine(_dir, "rec", "steps.md"));
        Assert.Contains("Enter 540 for the offset distance", md);
        Assert.DoesNotContain("picking", md);
        var a = Assert.Single(Plan.Build(File.ReadAllLines(rec).Select(l => JsonDocument.Parse(l).RootElement.Clone())).Single(s => s.Kind == "command").Answers);
        Assert.Empty(a.Picks!);
        Assert.Equal("type 540", TdocPlan.AnswerAction(a));
        Assert.Equal("distance at \"Specify offset distance or [Through/Erase/Layer] <1.0000>:\" 540", ReplayRules.GivenText(a));
    }

    [Fact]
    public void An_older_recording_without_picks_reads_neutrally_in_every_writer()
    {
        var rec = Record("""{"t":1200,"type":"prompt","kind":"distance","seq":1,"input":true,"by":"mouse","message":"Pick two points to define spacing:","status":"OK","value":540}""",
            """{"t":3000,"type":"cmd_end","command":"SPACING"}""");
        Assert.True(EngineRunner.WriteSteps(rec, docx: false, xlsx: false).Success);
        var md = File.ReadAllText(Path.Combine(_dir, "rec", "steps.md"));
        Assert.Contains("Give 540 at the prompt \"Pick two points to define spacing\" (typed or by picking points; this older recording does not say which)", md);
        Assert.DoesNotContain("Enter 540", md);
        var a = Assert.Single(Plan.Build(File.ReadAllLines(rec).Select(l => JsonDocument.Parse(l).RootElement.Clone())).Single(s => s.Kind == "command").Answers);
        Assert.Null(a.Picks);
        Assert.StartsWith("give 540 (typed or by picking points", TdocPlan.AnswerAction(a));
        Assert.StartsWith("give 540 (typed or by picking points", ReplayRules.GivenText(a));
        Assert.Equal(new[] { "540" }, Plan.TypedLines(a));
    }

    [Fact]
    public void The_pause_message_the_test_plan_and_the_recordings_report_agree()
    {
        var picked = new Answer("distance", "OK", JsonDocument.Parse("540").RootElement.Clone(), null, "Specify the spacing:", true, 1, 5, "mouse", new[] { M(0, 0), M(540, 0) });
        Assert.Equal("pick two points (distance 540; picked at 0, 0 and 540, 0) at \"Specify the spacing:\"", ReplayRules.GivenText(picked));
        Assert.Equal("pick two points (distance 540; picked at 0, 0 and 540, 0)", TdocPlan.AnswerAction(picked));
        // what the replay types is unchanged
        Assert.Equal("distance at \"Specify the spacing:\" 540", ReplayRules.AnswerText(picked));
        Assert.Equal(new[] { "540" }, Plan.TypedLines(picked));
        var typed = picked with { By = "keys", Picks = None };
        Assert.Equal("distance at \"Specify the spacing:\" 540", ReplayRules.GivenText(typed));
        Assert.Equal("type 540", TdocPlan.AnswerAction(typed));
    }

    [Fact]
    public void Describe_uses_the_same_rule_as_the_other_writers()
    {
        Assert.Equal("pick two points (distance 540; picked at 0, 0 and 540, 0)", Ans("distance", "Specify the spacing:", 540, "mouse", [M(0, 0), M(540, 0)]).Describe());
        Assert.Equal("540", Ans("distance", "Specify the spacing:", 540, "keys", None).Describe());
        Assert.Equal("540", Ans("distance", "Specify the spacing:", 540, "mouse", None).Describe());   // a right-click as Enter
        Assert.Equal("give 540 (typed or by picking points; this older recording does not say which)", Ans("distance", "Specify the spacing:", 540, "mouse", null).Describe());
        Assert.Equal("540", Ans("distance", "Specify the spacing:", 540, "keys", null).Describe());
    }
}
