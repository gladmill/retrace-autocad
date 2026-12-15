using System.Text.Json;
using Retrace.Core;
using Retrace.Engine.Recordings;
using Xunit;

namespace Retrace.Tests;

/// <summary>Follow-up to the ribbon-LISP step: a button whose macro is the bare command name of a `c:` function, a LISP run whose `lisp_end` never came, and a transparent command typed at a LISP's prompt. The plan, the document
/// and the live count must agree in each case. Synthetic recordings, generic names.</summary>
public class LispFollowupTests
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

    /// <summary>The live count: events fed to a StepTally the way the recorder feeds it, with the recorder's own depths that follow the real start and end events (it cannot look ahead).</summary>
    static int Live(params string[] lines)
    {
        var tally = new StepTally();
        int cmd = 0, lisp = 0;
        foreach (var e in Events(lines))
        {
            var type = Plan.Str(e, "type")!;
            tally.Note(type, Plan.Str(e, "origin"), cmd, lisp, Plan.Str(e, "path"), Plan.Str(e, "id"), null, null, Plan.Num(e, "t"), Plan.Str(e, "command"), Plan.Bool(e, "input"), Plan.Bool(e, "script"), Plan.Str(e, "macro"), Plan.Str(e, "firstLine"));
            switch (type)
            {
                case "cmd_start": cmd++; break;
                case "cmd_end" or "cmd_cancel" or "cmd_fail": if (cmd > 0) cmd--; break;
                case "lisp_start": lisp++; break;
                case "lisp_end" or "lisp_cancel": if (lisp > 0) lisp--; break;
            }
        }
        return tally.Count;
    }

    /// <summary>Plan and document only: a run that never ends is bounded by looking ahead, which the live count cannot do.</summary>
    static void AgreeOffline(int steps, params string[] lines)
    {
        Assert.Equal(steps, Plan_(lines).Count);
        Assert.Equal(steps, Session(lines).Steps.Count);
    }

    static void Agree(int steps, params string[] lines)
    {
        Assert.Equal(steps, Plan_(lines).Count);
        Assert.Equal(steps, Session(lines).Steps.Count);
        Assert.Equal(steps, Live(lines));
    }

    static string Click(string? macro, long t = 1000, int n = 1, string id = "FN_BTN") => macro == null
        ? $$"""{"t":{{t}},"n":{{n}},"type":"ribbon","id":"{{id}}","text":"Run","itemType":"RibbonButton","tabId":"T","tab":"Home","panel":"Tools"}"""
        : $$"""{"t":{{t}},"n":{{n}},"type":"ribbon","id":"{{id}}","text":"Run","itemType":"RibbonButton","macro":{{JsonSerializer.Serialize(macro)}},"tabId":"T","tab":"Home","panel":"Tools"}""";
    static string LS(long t, string firstLine, int n = 2) => $$"""{"t":{{t}},"n":{{n}},"type":"lisp_start","doc":"a.dwg","firstLine":{{JsonSerializer.Serialize(firstLine)}},"startup":false,"script":false}""";
    static string LE(long t, int n = 30) => $$"""{"t":{{t}},"n":{{n}},"type":"lisp_end","doc":"a.dwg"}""";
    static string CS(long t, string c, int n, string origin = "typed/other", int? active = null) =>
        $$"""{"t":{{t}},"n":{{n}},"type":"cmd_start","doc":"a.dwg","command":"{{c}}","origin":"{{origin}}","script":false{{(active is { } a ? $",\"active\":{a}" : "")}}}""";
    static string CE(long t, string c, int n) => $$"""{"t":{{t}},"n":{{n}},"type":"cmd_end","doc":"a.dwg","command":"{{c}}"}""";
    static string Ask(int n, long t, string kind, string msg, string value, bool input, string by = "mouse") =>
        $$"""{"t":{{t}},"n":{{n}},"type":"prompt","doc":"a.dwg","kind":"{{kind}}","seq":{{n}},"input":{{(input ? "true" : "false")}},{{(input ? $"\"by\":\"{by}\"," : "")}}"message":"{{msg}}","status":"OK","value":{{value}}}""";

    /// <summary>What the function does: asks a point, runs LINE with its own input. `active` 33 = command + LISP.</summary>
    static string[] Body(long t0, int? active = null) => new[]
    {
        Ask(3, t0 + 100, "point", "FOO point:", "[3,4,0]", true),
        CS(t0 + 400, "LINE", 6, active: active),
        Ask(7, t0 + 410, "point", "Specify first point:", "[3,4,0]", false),
        Ask(8, t0 + 420, "point", "Specify next point:", "[13,4,0]", false),
        CE(t0 + 440, "LINE", 10),
    };

    // ---- 1: the button whose macro is the command name of the function ------------------------------------------------------

    [Theory]
    [InlineData("^C^CFOO")]
    [InlineData("^C^C_FOO")]
    [InlineData("^C^Cfoo")]
    [InlineData("^C^C.FOO")]
    [InlineData("^C^CFOO 5")]
    [InlineData("^C^CFOO;")]
    [InlineData("*^C^CFOO")]
    public void A_button_that_names_the_function_owns_its_LISP_in_the_plan_the_document_and_the_count(string macro)
    {
        var lines = new[] { Click(macro), LS(1030, "(C:FOO)") }.Concat(Body(1000)).Append(LE(2000)).ToArray();
        var click = Assert.Single(Plan_(lines));
        Assert.True(click.LispClick);
        Assert.Equal("point", Assert.Single(click.Answers).Kind);
        // the replay types the macro once, then the answer: the LISP runs once
        var text = Plan.InputText(click)!;
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(text, "(?i)foo").Count);
        Assert.DoesNotContain("(C:FOO)", text);
        Agree(1, lines);
        Assert.True(Assert.Single(Session(lines).Steps).LispClick);
    }

    [Fact]
    public void A_button_that_asks_nothing_is_clicked_by_the_replay_and_types_nothing()
    {
        var lines = new[] { Click("^C^CFOO"), LS(1030, "(C:FOO)"), LE(1500) };
        var click = Assert.Single(Plan_(lines));
        Assert.True(click.ChainClick);
        Agree(1, lines);
    }

    [Theory]
    [InlineData("^C^C_BAR")]       // another command: the LISP that runs after it is another matter
    [InlineData("^C^CFOOBAR")]     // a name that only contains the function's
    [InlineData("^C^C_LINE;FOO2")]
    public void A_macro_that_names_another_command_does_not_own_the_LISP(string macro)
    {
        var lines = new[] { Click(macro), LS(1030, "(C:FOO)") }.Concat(Body(1000)).Append(LE(2000)).ToArray();
        Agree(2, lines);
        Assert.False(Plan_(lines)[0].LispClick);
    }

    [Fact]
    public void A_macro_of_several_commands_with_the_function_among_them_owns_its_LISP()
    {
        var lines = new[] { Click("^C^CFOO;_REGEN"), LS(1030, "(C:FOO)") }.Concat(Body(1000)).Append(LE(2000)).ToArray();
        Assert.True(Assert.Single(Plan_(lines).Where(s => s.Kind == "ribbon")).LispClick);
        Assert.Equal(Plan_(lines).Count, Session(lines).Steps.Count);
    }

    [Fact]
    public void The_live_count_refuses_a_LISP_the_macro_does_not_start_like_the_plan_does()
    {
        // a typed LISP a second after a click on a button that runs another command: the plan makes it a step of its own, and so must the count
        var lines = new[] { Click("^C^C_BAR"), LS(1030, "(C:OTHER)"), LE(1100) };
        Agree(2, lines);
    }

    // ---- 2: a LISP run that never ends ---------------------------------------------------------------------------------------

    static string[] NeverEnds(string nextCommand) => new[] { LS(1000, "(c:foo)", 1) }.Concat(Body(1000)).Concat(new[]
    {
        nextCommand, Ask(41, 61000, "point", "Specify center point for circle:", "[1,1,0]", true), Ask(42, 62000, "distance", "Specify radius:", "5", true), CE(62100, "CIRCLE", 43),
    }).ToArray();

    [Fact]
    public void A_command_typed_after_a_run_that_never_ended_is_a_step_when_the_recorder_says_no_LISP_runs_it()
    {
        // new recorder: LINE (run by the LISP) has the LISP bit, CIRCLE (typed) has not. A short gap is no matter: the field decides.
        var lines = new[] { LS(1000, "(c:foo)", 1) }.Concat(Body(1000, active: 33)).Concat(new[]
        {
            CS(1600, "CIRCLE", 40, active: 1), Ask(41, 1700, "point", "Specify center point for circle:", "[1,1,0]", true), Ask(42, 1800, "distance", "Specify radius:", "5", true), CE(1900, "CIRCLE", 43),
        }).ToArray();
        AgreeOffline(2, lines);
        var steps = Plan_(lines);
        Assert.Equal(new[] { "lisp", "command" }, steps.Select(s => s.Kind));
        Assert.Equal(2, steps[1].Answers.Count);
        Assert.Equal("point", Assert.Single(steps[0].Answers).Kind);
        Assert.Equal(new[] { "lisp", "command" }, Session(lines).Steps.Select(s => s.Kind));
    }

    [Fact]
    public void The_command_the_LISP_runs_stays_the_LISPs_when_the_recorder_says_a_LISP_runs_it()
    {
        var lines = new[] { Click("^C^C(C:FOO)", 1000), LS(1030, "(C:FOO)") }.Concat(Body(1000, active: 33)).Append(LE(2000)).ToArray();
        Agree(1, lines);
    }

    [Fact]
    public void Without_the_field_a_start_after_a_long_quiet_gap_is_the_persons()
    {
        var lines = NeverEnds(CS(60000, "CIRCLE", 40));
        AgreeOffline(2, lines);
        Assert.Equal(new[] { "lisp", "command" }, Plan_(lines).Select(s => s.Kind));
        // a start soon after the LISP's last event nests: what the rule cannot tell (stated in LispRuns)
        var soon = new[] { LS(1000, "(c:foo)", 1) }.Concat(Body(1000)).Concat(new[] { CS(2000, "CIRCLE", 40), CE(2100, "CIRCLE", 43) }).ToArray();
        Assert.Single(Plan_(soon));
    }

    [Fact]
    public void A_long_wait_at_the_LISPs_own_prompt_does_not_end_the_run()
    {
        // the E1 shape: the person takes a minute at the LISP's point prompt, the LISP then runs LINE at once
        var lines = new[] { Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"),
            Ask(3, 61000, "point", "FOO point:", "[3,4,0]", true), CS(61300, "LINE", 6), Ask(7, 61310, "point", "Specify first point:", "[3,4,0]", false), CE(61400, "LINE", 10), LE(61500) };
        Agree(1, lines);
        Assert.Single(Assert.Single(Plan_(lines)).Answers);
    }

    [Fact]
    public void A_second_ribbon_LISP_click_while_the_first_never_ended_is_a_step_of_its_own()
    {
        var lines = new[] { Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"), Ask(3, 1100, "point", "A:", "[1,1,0]", true),
            Click("^C^C(C:BAR)", 5000, 9, "B2"), LS(5030, "(C:BAR)", 10), Ask(11, 5100, "point", "B:", "[2,2,0]", true), LE(5200, 12) };
        Agree(2, lines);
        var steps = Plan_(lines);
        Assert.Equal("A:", Assert.Single(steps[0].Answers).Message);
        Assert.Equal("B:", Assert.Single(steps[1].Answers).Message);
        Assert.Equal(2, Session(lines).Steps.Count);
    }

    // ---- 2b: a click, a drawing switch or a long wait INSIDE a run that does end never closes it ---------------------------

    /// <summary>The LISP asks a point; <paramref name="between"/> happens while it waits; the person's point; the LISP's own LINE (input false); the end (or not).</summary>
    static string[] Inside(string between, int? active, bool ends = true, long gap = 300) => new[]
    {
        Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"), between,
        Ask(5, 1100 + gap, "point", "FOO point:", "[3,4,0]", true),
        CS(1200 + gap, "LINE", 6, active: active),
        Ask(7, 1210 + gap, "point", "Specify first point:", "[3,4,0]", false), Ask(8, 1220 + gap, "point", "Specify next point:", "[13,4,0]", false), CE(1230 + gap, "LINE", 10),
    }.Concat(ends ? new[] { LE(1300 + gap, 11) } : new string[0]).Where(l => l != "").ToArray();

    public static IEnumerable<object[]> Betweens() => new[]
    {
        """{"t":1050,"n":3,"type":"ribbon","id":"ZEXT","text":"Zoom Extents","itemType":"RibbonButton","macro":"'_zoom _e","tabId":"T","tab":"Home","panel":"View"}""",
        """{"t":1050,"n":3,"type":"ribbon","id":"LCOMBO","text":"Layer","itemType":"RibbonCombo","tabId":"T","tab":"Home","panel":"Layers"}""",
        """{"t":1050,"n":3,"type":"palette_click","palette":"P","set":"S","button":"Go"}""",
        """{"t":1050,"n":3,"type":"native_click","palette":"P","set":"S","control":"tree","action":"click","path":["A"]}""",
        """{"t":1050,"n":3,"type":"native_select","palette":"P","set":"S","control":"combo","value":"X"}""",
        """{"t":1050,"n":3,"type":"doc_active","doc":"b.dwg"}""",
        """{"t":1050,"n":3,"type":"doc_closing","doc":"a.dwg"}""",
    }.SelectMany(b => new[] { new object[] { b, null! }, new object[] { b, 33 } });

    [Theory]
    [MemberData(nameof(Betweens))]
    public void A_click_or_a_drawing_switch_inside_a_run_that_ends_never_closes_it(string between, int? active)
    {
        var lines = Inside(between, active);
        var steps = Plan_(lines);
        var lispStep = steps.First(x => x.Kind == "ribbon" && x.LispClick);
        Assert.Equal("FOO point:", Assert.Single(lispStep.Answers).Message);   // the person's point is the LISP's answer
        Assert.DoesNotContain(steps, x => x.Kind == "command");                // the LISP's own LINE is not typed again
        Assert.DoesNotContain("LINE", Plan.InputText(lispStep) ?? "");
        // the document agrees: no command step, the answer on the click that started the LISP
        var doc = Session(lines).Steps;
        Assert.DoesNotContain(doc, x => x.Kind == "command");
        Assert.Single(doc.First(x => x.Kind == "ribbon" && x.LispClick).Answers);
        Assert.Equal(steps.Count, doc.Count);
        Assert.Equal(steps.Count, Live(lines));   // the live count follows the real start and end events and agrees
        // only a ribbon click that is not view-only gets a note on the LISP step (the plan and the document agree); a view click, a palette click and a drawing switch get none
        var docLisp = doc.First(x => x.Kind == "ribbon" && x.LispClick);
        if (between.Contains("LCOMBO"))
        {
            Assert.Equal(new[] { "Home > Layers > Layer" }, lispStep.ClickedBetween);
            Assert.Equal(new[] { "Home > Layers > Layer" }, docLisp.ClickedBetween);
        }
        else { Assert.Empty(lispStep.ClickedBetween); Assert.Empty(docLisp.ClickedBetween); }
        Assert.Null(Plan.Problem(lispStep));   // the note changes no verdict: the replay still runs the step
    }

    // ---- 2c: a click between a LISP's answers is replayed after them: say so when it is not view-only ----------------------

    const string ZoomClick = """{"t":1250,"n":4,"type":"ribbon","id":"ZEXT","text":"Zoom Extents","itemType":"RibbonButton","macro":"'_zoom _e","tabId":"T","tab":"Home","panel":"View"}""";
    const string ComboClick = """{"t":1250,"n":4,"type":"ribbon","id":"LCOMBO","text":"Layer","itemType":"RibbonCombo","tabId":"T","tab":"Home","panel":"Layers"}""";
    const string LayerButton = """{"t":1250,"n":4,"type":"ribbon","id":"LAYB","text":"Make Current","itemType":"RibbonButton","macro":"^C^C_-layer;s;0;;","tabId":"T","tab":"Home","panel":"Layers"}""";

    /// <summary>The LISP asks A1, <paramref name="between"/> happens (when not empty), the person answers A2, the LISP runs its own LINE, the end. `after` puts the click after the last answer instead.</summary>
    static string[] TwoAnswers(string between, bool after = false)
    {
        var tail = new[] { CS(1500, "LINE", 8, active: 33), Ask(9, 1510, "point", "Specify first point:", "[3,4,0]", false), Ask(10, 1520, "point", "Specify next point:", "[13,4,0]", false), CE(1530, "LINE", 11), LE(1600, 12) };
        var a1 = Ask(2, 1100, "point", "A1:", "[1,1,0]", true);
        var a2 = Ask(3, 1400, "point", "A2:", "[3,3,0]", true);
        var seq = after ? new[] { Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)", 1), a1, a2, between } : new[] { Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)", 1), a1, between, a2 };
        return seq.Concat(tail).Where(l => l != "").ToArray();
    }

    static string DocText(RecordingSession s, int n) => Retrace.Engine.Emit.StepWording.Render(s.Steps[n - 1], n, new Retrace.Engine.Emit.WordingContext());

    [Fact]
    public void A_non_view_click_between_two_answers_is_noted_on_the_LISP_step_in_the_plan_the_document_and_the_replay()
    {
        var lines = TwoAnswers(ComboClick);
        var steps = Plan_(lines);
        Assert.Equal(2, steps.Count);   // the order is unchanged: the LISP step, then the click
        Assert.Equal(2, steps[0].Answers.Count);
        Assert.Equal("Home > Layers > Layer", Assert.Single(steps[0].ClickedBetween));
        Assert.Empty(steps[1].ClickedBetween);
        var note = Plan.ClickedBetweenNote(steps[0]);   // what the replay writes into the step's result
        Assert.Equal("During this step the person also clicked \"Home > Layers > Layer\" between the answers; a replay does that click after this step, so a result that depends on it may differ.", note);
        Assert.Null(Plan.ClickedBetweenNote(steps[1]));
        Assert.Null(Plan.Problem(steps[0]));   // still replayed, only noted
        var session = Session(lines);
        var doc = session.Steps;
        Assert.Equal(2, doc.Count);
        Assert.Equal("Home > Layers > Layer", Assert.Single(doc[0].ClickedBetween));
        Assert.Contains("During this step the person also clicked `Home > Layers > Layer` between the answers; a replay does that click after this step, so a result that depends on it may differ.", DocText(session, 1), StringComparison.Ordinal);
        Assert.DoesNotContain("between the answers", DocText(session, 2), StringComparison.Ordinal);
        Assert.Equal(steps.Count, Live(lines));
    }

    [Fact]
    public void A_ribbon_button_with_a_non_view_macro_between_the_answers_is_noted_too_and_a_view_button_is_not()
    {
        var layer = Plan_(TwoAnswers(LayerButton));
        Assert.Equal("Home > Layers > Make Current", Assert.Single(layer[0].ClickedBetween));
        Assert.Equal("Home > Layers > Make Current", Assert.Single(Session(TwoAnswers(LayerButton)).Steps[0].ClickedBetween));
        var view = Plan_(TwoAnswers(ZoomClick));
        Assert.Empty(view[0].ClickedBetween);
        Assert.Empty(Session(TwoAnswers(ZoomClick)).Steps[0].ClickedBetween);
        Assert.Null(Plan.ClickedBetweenNote(view[0]));
        Assert.DoesNotContain("between the answers", DocText(Session(TwoAnswers(ZoomClick)), 1), StringComparison.Ordinal);
    }

    [Fact]
    public void A_click_after_the_LISPs_last_answer_is_not_noted()
    {
        var lines = TwoAnswers(ComboClick, after: true);
        var steps = Plan_(lines);
        Assert.Equal(2, steps[0].Answers.Count);
        Assert.Empty(steps[0].ClickedBetween);
        Assert.Empty(Session(lines).Steps[0].ClickedBetween);
        Assert.Null(Plan.ClickedBetweenNote(steps[0]));
    }

    [Fact]
    public void Without_a_click_there_is_no_note_and_view_only_macros_are_told_from_the_others()
    {
        Assert.Empty(Plan_(TwoAnswers(""))[0].ClickedBetween);
        Assert.True(LispRuns.IsViewOnlyClick("'_zoom _e"));
        Assert.True(LispRuns.IsViewOnlyClick("^C^C_pan"));
        Assert.True(LispRuns.IsViewOnlyClick("^C^C_zoom _e;_regen"));
        Assert.False(LispRuns.IsViewOnlyClick(null));                 // a combo or a built-in button: not known, so not view-only
        Assert.False(LispRuns.IsViewOnlyClick("^C^C_-layer;s;0;;"));
        Assert.False(LispRuns.IsViewOnlyClick("^C^C_zoom _e;_line"));
        Assert.False(LispRuns.IsViewOnlyClick("^C^C(C:FOO)"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(33)]
    public void A_long_wait_before_the_LISPs_first_command_does_not_split_a_run_that_ends(int? active)
    {
        // the LISP computes for 40 s, then runs LINE; its end is in the recording: one step, LINE not typed (an old recording and a new one)
        var lines = Inside("", active, gap: 40000);
        Agree(1, lines);
        var click = Assert.Single(Plan_(lines));
        Assert.DoesNotContain("LINE", Plan.InputText(click) ?? "");
        Assert.Single(click.Answers);
    }

    [Fact]
    public void The_same_clicks_in_a_run_that_never_ends_close_it_where_nothing_says_a_LISP_still_runs()
    {
        // no end in the recording, and the next command says no LISP runs it (active 1): the click closes the run
        var tail = new[] { Click("^C^C_CIRCLE", 5000, 20, "B2"), CS(5010, "CIRCLE", 21, "ribbon", 1), Ask(22, 5100, "point", "center:", "[1,1,0]", true), Ask(23, 5200, "distance", "radius:", "2", true), CE(5300, "CIRCLE", 24) };
        var lines = new[] { Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"), Ask(3, 1100, "point", "FOO point:", "[3,4,0]", true) }.Concat(tail).ToArray();
        var steps = Plan_(lines);
        Assert.Equal(2, steps.Count);
        Assert.Single(steps[0].Answers);
        Assert.Equal(2, steps[1].Answers.Count);
        Assert.Equal(2, Session(lines).Steps.Count);
    }

    [Fact]
    public void A_palette_click_and_a_document_change_close_a_run_that_never_ends()
    {
        string[] Run(string between) => new[] { Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"), Ask(3, 1100, "point", "A:", "[1,1,0]", true), between, Ask(5, 1300, "point", "B:", "[2,2,0]", true) };
        var pal = Plan_(Run("""{"t":1200,"n":4,"type":"palette_click","palette":"P","set":"S","button":"Go"}"""));
        Assert.Single(pal.First(s => s.Kind == "ribbon").Answers);
        var doc = Plan_(Run("""{"t":1200,"n":4,"type":"doc_active","doc":"b.dwg"}"""));
        Assert.Single(doc.First(s => s.Kind == "ribbon").Answers);
        // a drawing the LISP opened: the run goes on in it
        var opened = new[] { Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"), """{"t":1100,"n":3,"type":"doc_created","doc":"b.dwg","path":"C:\\x\\b.dwg"}""", """{"t":1110,"n":4,"type":"doc_active","doc":"b.dwg"}""", Ask(5, 1300, "point", "B:", "[2,2,0]", true) };
        Assert.Single(Plan_(opened).First(s => s.Kind == "ribbon").Answers);
        // a tab click never closes it
        var tab = Plan_(Run("""{"t":1200,"n":4,"type":"tab","id":"OTHER","title":"Other"}"""));
        Assert.Equal(2, tab.First(s => s.Kind == "ribbon").Answers.Count);
    }

    [Fact]
    public void After_a_click_a_command_that_carries_the_LISP_bit_says_the_run_goes_on_even_without_an_end()
    {
        // never ended, but the next command is run by a LISP (active 33): the ribbon click inside did not close it
        var lines = Inside("""{"t":1050,"n":3,"type":"ribbon","id":"ZEXT","text":"Zoom Extents","itemType":"RibbonButton","tabId":"T","tab":"Home","panel":"View"}""", 33, ends: false);
        Assert.DoesNotContain(Plan_(lines), x => x.Kind == "command");
    }

    // ---- 3: a transparent command typed at a LISP's prompt ----------------------------------------------------------------

    static string[] Zoomed(int? zoomActive) => new[]
    {
        Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"),
        CS(1100, "ZOOM", 3, active: zoomActive),
        Ask(4, 1200, "point", "Specify corner of window:", "[0,0,0]", true), Ask(5, 1300, "corner", "Specify opposite corner:", "[9,9,0]", true), CE(1310, "ZOOM", 6),
        Ask(7, 1500, "point", "FOO point:", "[3,4,0]", true), LE(2000),
    };

    [Fact]
    public void A_transparent_command_the_person_typed_at_the_LISPs_prompt_is_left_out_with_a_note()
    {
        var lines = Zoomed(35);   // command + transparent + LISP
        Agree(1, lines);
        var click = Assert.Single(Plan_(lines));
        var answer = Assert.Single(click.Answers);
        Assert.Equal("FOO point:", answer.Message);   // the zoom corners are not the LISP's answers
        Assert.Equal(new[] { "ZOOM" }, click.TransparentCommands);
        Assert.Equal("\u0003\u0003(C:FOO)\n3,4\n", Plan.InputText(click));
        var doc = Assert.Single(Session(lines).Steps);
        Assert.Single(doc.Answers);
        Assert.Equal(new[] { "ZOOM" }, doc.TransparentCommands);
        Assert.Contains("transparent command was typed (`ZOOM`)", Retrace.Engine.Emit.StepWording.Render(doc, 1, new Retrace.Engine.Emit.WordingContext()), StringComparison.Ordinal);
    }

    [Fact]
    public void A_recording_without_the_field_keeps_the_answers_as_it_always_did()
    {
        // nothing says the command was transparent: cannot be told from a command the LISP runs with a pause (E4)
        var click = Assert.Single(Plan_(Zoomed(null)));
        Assert.Equal(3, click.Answers.Count);
        Assert.Empty(click.TransparentCommands);
    }

    [Fact]
    public void A_transparent_command_does_not_end_the_run_even_though_it_is_no_LISP_command()
    {
        var click = Assert.Single(Plan_(Zoomed(3)));   // 3 = command + transparent, no LISP bit
        Assert.Single(click.Answers);
    }

    [Fact]
    public void A_command_the_LISP_pauses_for_still_gives_the_persons_answer()
    {
        // E4: (command "CIRCLE" pause 5): the LISP bit is set, the command is not transparent
        var lines = new[] { Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"), CS(1400, "CIRCLE", 6, active: 33), Ask(7, 1500, "point", "Specify center point for circle:", "[2,2,0]", true), Ask(8, 1600, "distance", "radius:", "5", false), CE(1700, "CIRCLE", 9), LE(1800) };
        var click = Assert.Single(Plan_(lines));
        Assert.Equal("point", Assert.Single(click.Answers).Kind);
        Assert.Empty(click.TransparentCommands);
    }

    [Fact]
    public void A_transparent_command_that_is_not_a_view_command_stops_the_replay_for_a_person()
    {
        var lines = new[]
        {
            Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"),
            CS(1100, "-LAYER", 3, active: 35), Ask(4, 1200, "keyword", "Enter an option [?/Make/Set]:", "\"Set\"", true, "keys"), Ask(5, 1250, "string", "Enter layer name:", "\"WALLS\"", true, "keys"), CE(1310, "-LAYER", 6),
            Ask(7, 1500, "point", "FOO point:", "[3,4,0]", true), LE(2000),
        };
        var click = Assert.Single(Plan_(lines));
        Assert.Single(click.Answers);                     // the layer answers are not the LISP's
        Assert.Empty(click.TransparentCommands);          // not a view command: not "left out"
        Assert.Equal(new[] { "-LAYER" }, click.TransparentOther);
        var problem = Plan.Problem(click);
        Assert.NotNull(problem);
        Assert.Contains("'-LAYER", problem);
        var doc = Assert.Single(Session(lines).Steps);
        Assert.Single(doc.Answers);
        Assert.Equal(new[] { "-LAYER" }, doc.TransparentOther);
        var text = Retrace.Engine.Emit.StepWording.Render(doc, 1, new Retrace.Engine.Emit.WordingContext())!;
        Assert.Contains("the person typed the transparent command `'-LAYER`", text);
        Assert.DoesNotContain("only changes the view", text);
    }

    [Theory]
    [InlineData("ZOOM", true)]
    [InlineData("-VIEW", true)]
    [InlineData("3DORBIT", true)]
    [InlineData("REGEN", true)]
    [InlineData("NAVSWHEEL", true)]
    [InlineData("SETVAR", false)]
    [InlineData("OSNAP", false)]
    [InlineData("COLOR", false)]
    [InlineData("CAL", false)]
    [InlineData("-LAYER", false)]
    public void Only_commands_that_change_the_view_may_be_left_out(string command, bool view) => Assert.Equal(view, LispRuns.IsViewCommand(command));

    [Fact]
    public void A_transparent_command_that_never_ended_does_not_swallow_what_follows_the_run()
    {
        var lines = new[]
        {
            Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"),
            CS(1100, "ZOOM", 3, active: 35), Ask(4, 1200, "point", "Specify corner of window:", "[0,0,0]", true),   // no cmd_end
            LE(2000),
            CS(3000, "CIRCLE", 20, active: 1), Ask(21, 3100, "point", "center:", "[1,1,0]", true), Ask(22, 3200, "distance", "radius:", "2", true), CE(3300, "CIRCLE", 23),
        };
        var steps = Plan_(lines);
        Assert.Equal(new[] { "ribbon", "command" }, steps.Select(x => x.Kind));
        Assert.Equal(2, steps[1].Answers.Count);
        Assert.Equal(new[] { "ribbon", "command" }, Session(lines).Steps.Select(x => x.Kind));
    }

    [Theory]
    [InlineData("^C^C_-INSERT FOO \\")]   // the name is an argument
    [InlineData("^C^C_REGEN;FOO")]          // a later command, no LISP expression before it
    public void A_name_among_a_macros_arguments_or_after_another_command_is_not_the_macros_call(string macro)
    {
        Assert.False(Plan.MacroNamesFunction(macro, "(C:FOO)"));
        Assert.False(Plan.IsLispMacro(macro, "(C:FOO)"));
    }

    [Theory]
    [InlineData("^C^C(load \"foo\");foo;")]
    [InlineData("^C^C_foo")]
    public void The_load_then_call_form_and_the_first_command_name_the_function(string macro) => Assert.True(Plan.MacroNamesFunction(macro, "(C:FOO)"));

    [Fact]
    public void A_transparent_command_a_ribbon_click_started_while_the_LISP_waits_is_that_clicks_not_a_typed_one()
    {
        var lines = new[]
        {
            Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"),
            """{"t":1050,"n":3,"type":"ribbon","id":"ZEXT","text":"Zoom Extents","itemType":"RibbonButton","macro":"'_zoom _e","tabId":"T","tab":"Home","panel":"View"}""",
            CS(1080, "ZOOM", 4, "ribbon", 34), CE(1100, "ZOOM", 5),
            Ask(6, 1500, "point", "FOO point:", "[3,4,0]", true), LE(2000),
        };
        var steps = Plan_(lines);
        Assert.Equal(2, steps.Count);
        Assert.Single(steps[0].Answers);
        Assert.All(steps, x => { Assert.Empty(x.TransparentCommands); Assert.Empty(x.TransparentOther); });
        Assert.Null(Plan.Problem(steps[0]));
        var doc = Session(lines).Steps;
        Assert.Equal(2, doc.Count);
        Assert.All(doc, x => { Assert.Empty(x.TransparentCommands); Assert.Empty(x.TransparentOther); });
    }

    [Fact]
    public void A_script_export_names_the_LISP_of_a_click_that_opened_a_dialog()
    {
        var lines = new[] { Click("^C^C(C:FOO)"), LS(1030, "(C:FOO)"), CS(1400, "STYLE", 6, active: 33),
            """{"t":1500,"n":7,"type":"modal_enter","title":"AutoCAD - [a.dwg]"}""", """{"t":1510,"n":8,"type":"modal_title","title":"Text Style","windowClass":"#32770"}""",
            """{"t":1900,"n":9,"type":"dialog_values","for":8,"title":"Text Style","source":"win32","closedWith":"ok","fields":[],"read":1}""", """{"t":1910,"n":10,"type":"modal_leave"}""", CE(1920, "STYLE", 11), LE(2000) };
        var text = ScriptExport.Build(Plan_(lines), "t");
        Assert.Contains("the LISP (C:FOO) opened a dialog", text);
        Assert.DoesNotContain(" opened a dialog; run it by hand (use -", text);
    }
}
