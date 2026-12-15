using System.Text.Json;
using Retrace.Core;
using Retrace.Engine.Recordings;
using Xunit;

namespace Retrace.Tests;

/// <summary>What a LISP run does until its `lisp_end` (the commands it runs, the prompts it asks, the dialogs it opens) belongs to the step that started it: the ribbon click or the typed expression. Both builders (the replay's plan
/// and the document's session) give the same steps. Synthetic recordings, generic names.</summary>
public class LispOwnsTests
{
    static List<JsonElement> Events(IEnumerable<string> lines) => lines.Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
    static List<Step> Plan_(params string[] lines) => Plan.Build(Events(lines));
    static RecordingSession Session(params string[] lines)
    {
        var s = new RecordingSession { Name = "t", File = "" };
        foreach (var root in Events(lines))
            s.Events.Add(new RecordingEvent { T = root.GetProperty("t").GetInt64(), N = root.TryGetProperty("n", out var n) ? n.GetInt64() : null, Type = root.GetProperty("type").GetString()!, Raw = root });
        RecordingReader.BuildSteps(s);
        return s;
    }

    const string Click = """{"t":1000,"n":1,"type":"ribbon","id":"FN_BTN","text":"Run","itemType":"RibbonButton","macro":"^C^C(C:SOMEFUNC)","tabId":"T","tab":"Home","panel":"Tools"}""";
    const string Start = """{"t":1030,"n":2,"type":"lisp_start","doc":"a.dwg","firstLine":"(C:SOMEFUNC)","startup":false,"script":false}""";
    const string End = """{"t":2000,"n":30,"type":"lisp_end","doc":"a.dwg"}""";
    static string Ask(int n, long t, string kind, string msg, string value, bool input, string by = "keys") =>
        $$"""{"t":{{t}},"n":{{n}},"type":"prompt","doc":"a.dwg","kind":"{{kind}}","seq":{{n}},"input":{{(input ? "true" : "false")}},{{(input ? $"\"by\":\"{by}\"," : "")}}"message":"{{msg}}","status":"OK","value":{{value}}}""";

    /// <summary>E1: the LISP asks a point, a distance and a text, then runs LINE with its own input and an entmake.</summary>
    static string[] E1(bool click) => new[]
    {
        click ? Click : "",
        click ? Start : Start.Replace("\"t\":1030", "\"t\":1000"),
        Ask(3, 1100, "point", "E1 point:", "[3,4,0]", true),
        Ask(4, 1200, "distance", "E1 distance:", "10", true),
        Ask(5, 1300, "string", "E1 text:", "\"abc\"", true),
        """{"t":1400,"n":6,"type":"cmd_start","doc":"a.dwg","command":"LINE","origin":"typed/other","script":false}""",
        Ask(7, 1410, "point", "Specify first point:", "[3,4,0]", false),
        Ask(8, 1420, "point", "Specify next point or [Undo]:", "[13,4,0]", false),
        Ask(9, 1430, "point", "Specify next point or [Undo]:", "[13,4,0]", false),
        """{"t":1440,"n":10,"type":"cmd_end","doc":"a.dwg","command":"LINE"}""",
        End,
    }.Where(l => l != "").ToArray();

    [Fact]
    public void E1_a_ribbon_LISP_that_asks_and_runs_commands_is_one_step_with_the_persons_answers()
    {
        var steps = Plan_(E1(true));
        var click = Assert.Single(steps);
        Assert.True(click.LispClick);
        Assert.False(click.ChainClick);   // answers to give: the macro is typed, then the answers
        Assert.Equal(new[] { "point", "distance", "string" }, click.Answers.Select(a => a.Kind));
        Assert.Equal("\u0003\u0003(C:SOMEFUNC)\n3,4\n10\nabc\n", Plan.InputText(click));   // LINE is not typed: the LISP runs it
        var doc = Assert.Single(Session(E1(true)).Steps);
        Assert.Equal("ribbon", doc.Kind);
        Assert.Equal(3, doc.Answers.Count);
    }

    [Fact]
    public void E2_the_same_LISP_typed_is_one_step_and_its_commands_are_not_typed_again()
    {
        var steps = Plan_(E1(false));
        var lisp = Assert.Single(steps);
        Assert.Equal("lisp", lisp.Kind);
        Assert.Equal(3, lisp.Answers.Count);
        Assert.Equal("(C:SOMEFUNC)\n3,4\n10\nabc\n", Plan.InputText(lisp));
        Assert.Single(Session(E1(false)).Steps);
    }

    [Fact]
    public void E3_the_usual_CUI_macro_that_loads_then_calls_is_one_step()
    {
        var click = """{"t":1000,"n":1,"type":"ribbon","id":"FN_BTN","text":"Run","itemType":"RibbonButton","macro":"^C^C(if (not c:foo) (load \"foo\"));foo;","tabId":"T","tab":"Home","panel":"Tools"}""";
        string[] lines =
        {
            click,
            """{"t":1030,"n":2,"type":"lisp_start","doc":"a.dwg","firstLine":"(if (not c:foo) (load \"foo\"))","startup":false,"script":false}""",
            """{"t":1060,"n":3,"type":"lisp_end","doc":"a.dwg"}""",
            """{"t":1100,"n":4,"type":"cmd_start","doc":"a.dwg","command":"FOO","origin":"ribbon","script":false}""",
            Ask(5, 1200, "point", "Pick:", "[1,1,0]", true),
            """{"t":1300,"n":6,"type":"cmd_end","doc":"a.dwg","command":"FOO"}""",
        };
        var step = Assert.Single(Plan_(lines));
        Assert.Equal("FOO", step.Command);
        Assert.Single(step.Answers);
        Assert.Single(Session(lines).Steps);
    }

    [Fact]
    public void E3b_the_macro_that_loads_then_calls_a_defun_runs_two_LISP_expressions_and_the_click_owns_both()
    {
        var click = """{"t":1000,"n":1,"type":"ribbon","id":"FN_BTN","text":"Run","itemType":"RibbonButton","macro":"^C^C(if (not c:foo) (load \"foo\"));foo;","tabId":"T","tab":"Home","panel":"Tools"}""";
        string[] lines =
        {
            click,
            """{"t":1030,"n":2,"type":"lisp_start","doc":"a.dwg","firstLine":"(if (not c:foo) (load \"foo\"))","startup":false,"script":false}""",
            """{"t":1060,"n":3,"type":"lisp_end","doc":"a.dwg"}""",
            """{"t":1090,"n":4,"type":"lisp_start","doc":"a.dwg","firstLine":"(C:FOO)","startup":false,"script":false}""",
            Ask(5, 1200, "point", "FOO point:", "[1,1,0]", true, "mouse"),
            """{"t":1210,"n":6,"type":"cmd_start","doc":"a.dwg","command":"CIRCLE","origin":"typed/other","script":false}""",
            Ask(7, 1215, "point", "Specify center point:", "[1,1,0]", false),
            Ask(8, 1216, "distance", "Specify radius:", "2", false),
            """{"t":1220,"n":9,"type":"cmd_end","doc":"a.dwg","command":"CIRCLE"}""",
            """{"t":1230,"n":10,"type":"lisp_end","doc":"a.dwg"}""",
        };
        var step = Assert.Single(Plan_(lines));
        Assert.Single(step.Answers);
        Assert.Single(Session(lines).Steps);
        // a typed (C:FOO) that is not what the macro names stays its own step
        var other = lines.Select(l => l.Replace("(C:FOO)", "(C:BAR)")).ToArray();
        Assert.Equal(2, Plan_(other).Count);
    }

    [Fact]
    public void E4_a_command_the_LISP_pauses_for_gives_the_persons_answer_and_not_the_LISPs_own()
    {
        string[] lines =
        {
            Click, Start,
            """{"t":1400,"n":6,"type":"cmd_start","doc":"a.dwg","command":"CIRCLE","origin":"typed/other","script":false}""",
            Ask(7, 1500, "point", "Specify center point for circle:", "[2,2,0]", true, "mouse"),
            Ask(8, 1600, "distance", "Specify radius of circle:", "5", false),
            """{"t":1700,"n":9,"type":"cmd_end","doc":"a.dwg","command":"CIRCLE"}""",
            End,
        };
        var click = Assert.Single(Plan_(lines));
        Assert.Equal("point", Assert.Single(click.Answers).Kind);
        Assert.Equal("\u0003\u0003(C:SOMEFUNC)\n2,2\n", Plan.InputText(click));
        Assert.Single(Assert.Single(Session(lines).Steps).Answers);
    }

    [Fact]
    public void E5_a_LISP_that_opens_a_dialog_keeps_the_click_and_the_dialog_step_as_a_command_does()
    {
        string[] lines =
        {
            Click, Start,
            """{"t":1400,"n":6,"type":"cmd_start","doc":"a.dwg","command":"STYLE","origin":"typed/other","script":false}""",
            """{"t":1500,"n":7,"type":"modal_enter","title":"AutoCAD - [a.dwg]"}""",
            """{"t":1510,"n":8,"type":"modal_title","title":"Text Style","windowClass":"#32770"}""",
            """{"t":1900,"n":9,"type":"dialog_values","for":8,"title":"Text Style","source":"win32","closedWith":"ok","fields":[],"read":1}""",
            """{"t":1910,"n":10,"type":"modal_leave"}""",
            """{"t":1920,"n":11,"type":"cmd_end","doc":"a.dwg","command":"STYLE"}""",
            End,
        };
        var steps = Plan_(lines);
        Assert.Equal(new[] { "ribbon", "dialog" }, steps.Select(s => s.Kind));
        Assert.True(steps[0].HadDialog);
        Assert.False(steps[0].ChainClick);   // typed, so the dialog step after it is filled in by hand
        Assert.Equal(new[] { "ribbon", "dialog" }, Session(lines).Steps.Select(s => s.Kind));
    }

    [Fact]
    public void A_LISP_inside_the_LISP_is_part_of_it()
    {
        string[] lines =
        {
            Click, Start,
            """{"t":1100,"n":3,"type":"lisp_start","doc":"a.dwg","firstLine":"(inner)","startup":false,"script":false}""",
            """{"t":1150,"n":4,"type":"lisp_end","doc":"a.dwg"}""",
            Ask(5, 1200, "point", "Pick:", "[1,1,0]", true),
            End,
        };
        var step = Assert.Single(Plan_(lines));
        Assert.Single(step.Answers);
        Assert.Single(Session(lines).Steps);
    }

    [Fact]
    public void A_command_after_the_LISP_ended_is_its_own_step_unless_the_macro_started_it()
    {
        string[] after = { Click, Start, End.Replace("\"t\":2000", "\"t\":1100"),
            """{"t":1300,"n":31,"type":"cmd_start","doc":"a.dwg","command":"LINE","origin":"typed/other","script":false}""",
            """{"t":1400,"n":32,"type":"cmd_end","doc":"a.dwg","command":"LINE"}""" };
        Assert.Equal(new[] { "ribbon", "command" }, Plan_(after).Select(s => s.Kind));
        Assert.Equal(new[] { "ribbon", "command" }, Session(after).Steps.Select(s => s.Kind));
    }

    [Fact]
    public void A_lone_nobody_flagged_LISP_run_keeps_a_recording_without_flags_as_it_was()
    {
        // a recording from before the `input` flag: every prompt is taken for a person's, as always
        string[] lines =
        {
            """{"t":1000,"n":1,"type":"lisp_start","firstLine":"(C:F)","startup":false}""",
            """{"t":1100,"n":2,"type":"prompt","kind":"point","message":"Pick:","status":"OK","value":[1,1,0]}""",
            """{"t":1200,"n":3,"type":"lisp_end"}""",
        };
        Assert.Single(Assert.Single(Plan_(lines)).Answers);
    }
}
