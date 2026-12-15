using System.Text.Json;
using Retrace.Core;
using Retrace.Engine.Recordings;
using Xunit;

namespace Retrace.Tests;

/// <summary>Selection results that nobody asked for (a program read the selection): lines as a 0.6.26 recording has them, with neutral names. They are no step and no answer; the Enter that ends a real selection stays.</summary>
public class SelectionNoiseTests
{
    static List<JsonElement> Events(params string[] lines) => lines.Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
    static List<Step> Build(params string[] lines) => Plan.Build(Events(lines));

    const string QueryAfterClick = """{"t":7025,"n":50,"type":"prompt","doc":"Drawing1.dwg","kind":"selection","input":true,"by":"mouse","status":"None"}""";

    /// <summary>The shape of the recording the problem came from: a query after a tab, then OPEN with six queries while the drawing's start-up LISP runs, then a command.</summary>
    static string[] OpenRecording() => new[]
    {
        """{"t":6020,"n":1,"type":"tab","id":"HOME_TAB","title":"Home"}""",
        """{"t":6051,"n":2,"type":"prompt","kind":"selection","input":true,"by":"mouse","status":"None"}""",
        """{"t":6100,"n":3,"type":"cmd_start","doc":"Drawing1.dwg","command":"OPEN","origin":"typed/other"}""",
        """{"t":6200,"n":4,"type":"prompt","doc":"Drawing1.dwg","kind":"selection","input":false,"status":"None"}""",
        """{"t":6202,"n":5,"type":"prompt","doc":"Drawing1.dwg","kind":"selection","input":false,"status":"None"}""",
        """{"t":6205,"n":6,"type":"prompt","doc":"Drawing1.dwg","kind":"selection","input":false,"status":"None"}""",
        """{"t":6207,"n":7,"type":"prompt","doc":"Drawing1.dwg","kind":"selection","input":false,"status":"None"}""",
        """{"t":6209,"n":8,"type":"prompt","doc":"Drawing1.dwg","kind":"selection","input":false,"status":"None"}""",
        """{"t":6211,"n":9,"type":"prompt","doc":"Drawing1.dwg","kind":"selection","input":false,"status":"None"}""",
        """{"t":6300,"n":10,"type":"cmd_end","doc":"Drawing1.dwg","command":"OPEN"}""",
        """{"t":9000,"n":11,"type":"cmd_start","doc":"a.dwg","command":"CIRCLE","origin":"typed/other"}""",
        """{"t":9100,"n":12,"type":"prompt","doc":"a.dwg","kind":"point","seq":1,"input":true,"by":"keys","message":"Specify center point:","status":"OK","value":[1,1,0]}""",
        """{"t":9200,"n":13,"type":"cmd_end","doc":"a.dwg","command":"CIRCLE"}""",
    };

    [Fact]
    public void The_queries_of_an_open_are_found_and_no_other_line()
    {
        var found = SelectionNoise.Find(Events(OpenRecording()));
        Assert.Equal(new[] { 1, 3, 4, 5, 6, 7, 8 }, found.OrderBy(x => x).ToArray());
    }

    [Fact]
    public void An_open_with_queries_has_no_answers_so_no_Enter_is_typed_after_it()
    {
        var steps = Build(OpenRecording());
        var open = steps.Single(s => s.Command == "OPEN");
        Assert.Empty(open.Answers);
        Assert.Equal("_OPEN\n", Plan.InputText(open));
        Assert.DoesNotContain(steps.SelectMany(s => s.Answers), a => a.Kind == "selection");
    }

    [Fact]
    public void A_click_stays_the_input_of_the_prompt_that_follows_a_query_after_it()
    {
        var steps = Build(
            """{"t":7000,"n":49,"type":"ribbon","id":"DRAW_BTN","text":"Draw","itemType":"RibbonButton","macro":"^C^C_CIRCLE","tabId":"HOME_TAB","tab":"Home","panel":"Draw"}""",
            QueryAfterClick,
            """{"t":7030,"n":51,"type":"cmd_start","doc":"Drawing1.dwg","command":"CIRCLE","origin":"ribbon"}""",
            """{"t":7040,"n":52,"type":"prompt","kind":"point","seq":1,"input":true,"by":"mouse","message":"Specify center point:","status":"OK","value":[2,2,0]}""",
            """{"t":7100,"n":53,"type":"cmd_end","doc":"Drawing1.dwg","command":"CIRCLE"}""");
        Assert.DoesNotContain(steps.SelectMany(s => s.Answers), a => a.Kind == "selection");
        Assert.Contains(steps.SelectMany(s => s.Answers), a => a.Kind == "point" && a.Input == true);
    }

    [Fact]
    public void The_Enter_that_ends_a_real_selection_stays_after_corners_and_after_a_selection_with_objects()
    {
        var found = SelectionNoise.Find(Events(
            """{"t":10,"n":1,"type":"cmd_start","doc":"a.dwg","command":"ERASE","origin":"typed/other"}""",
            """{"t":30,"n":3,"type":"prompt","kind":"point","seq":16,"input":true,"by":"keys","message":"Select objects:","status":"OK","value":[-1,5,0]}""",
            """{"t":40,"n":4,"type":"prompt","kind":"corner","seq":17,"input":true,"by":"keys","message":"Specify opposite corner:","status":"OK","value":[30,30,0]}""",
            """{"t":41,"n":5,"type":"prompt","kind":"selection","input":false,"status":"OK","value":{"count":1,"handles":["7E"],"dxf":["LINE"],"method":"Unavailable"}}""",
            """{"t":50,"n":6,"type":"prompt","kind":"selection","input":false,"status":"Error"}""",
            """{"t":60,"n":7,"type":"cmd_end","doc":"a.dwg","command":"ERASE"}"""));
        Assert.Empty(found);
    }

    [Fact]
    public void An_Enter_pressed_at_an_empty_selection_prompt_stays()
    {
        var steps = Build(
            """{"t":10,"n":1,"type":"cmd_start","doc":"a.dwg","command":"TRIM","origin":"typed/other"}""",
            """{"t":20,"n":2,"type":"prompt","kind":"selection","input":true,"by":"keys","status":"Error"}""",
            """{"t":30,"n":3,"type":"cmd_end","doc":"a.dwg","command":"TRIM"}""");
        Assert.Single(steps.Single().Answers);
        Assert.Equal("_TRIM\n\n", Plan.InputText(steps.Single()));
    }

    [Fact]
    public void A_click_on_the_user_interface_that_a_query_took_is_a_query_but_a_right_click_at_a_prompt_is_an_Enter()
    {
        // the handler's query 20 ms after a ribbon click: the line before it is that click
        var ribbon = Build(
            """{"t":10,"n":1,"type":"ribbon","id":"B","text":"Run","itemType":"RibbonButton","macro":"^C^C_QRYCMD","tabId":"T","tab":"T","panel":"P"}""",
            """{"t":30,"n":2,"type":"prompt","kind":"selection","input":true,"by":"mouse","status":"None"}""",
            """{"t":40,"n":3,"type":"cmd_start","doc":"a.dwg","command":"QRYCMD","origin":"ribbon"}""",
            """{"t":60,"n":4,"type":"cmd_end","doc":"a.dwg","command":"QRYCMD"}""");
        Assert.Empty(ribbon.SelectMany(s => s.Answers));
        // a right-click that ended "Select objects or <select all>" in TRIM: the pick that follows is typed at the next prompt, so the Enter must stay
        var trim = Build(
            """{"t":10,"n":1,"type":"cmd_start","doc":"a.dwg","command":"TRIM","origin":"typed/other"}""",
            """{"t":900,"n":2,"type":"prompt","kind":"selection","input":true,"by":"mouse","status":"None"}""",
            """{"t":1500,"n":3,"type":"prompt","kind":"entity","seq":4,"input":true,"by":"mouse","message":"Select object to trim:","status":"OK","value":{"handle":"7E","dxf":"LINE","pick":[1,1,0]}}""",
            """{"t":1600,"n":4,"type":"cmd_end","doc":"a.dwg","command":"TRIM"}""");
        Assert.Equal(2, trim.Single().Answers.Count);
        Assert.StartsWith("_TRIM\n\n", Plan.InputText(trim.Single()));
        // ERASE ended by a right-click with nothing picked
        var erase = Build(
            """{"t":10,"n":1,"type":"cmd_start","doc":"a.dwg","command":"ERASE","origin":"typed/other"}""",
            """{"t":900,"n":2,"type":"prompt","kind":"selection","input":true,"by":"mouse","status":"Error"}""",
            """{"t":950,"n":3,"type":"cmd_end","doc":"a.dwg","command":"ERASE"}""");
        Assert.Single(erase.Single().Answers);
        Assert.Equal("_ERASE\n\n", Plan.InputText(erase.Single()));
    }

    [Fact]
    public void A_mouse_claimed_line_after_a_ui_click_that_is_too_old_stays()
    {
        var found = SelectionNoise.Find(Events(
            """{"t":10,"n":1,"type":"ribbon","id":"B","text":"Run","itemType":"RibbonButton","tabId":"T","tab":"T","panel":"P"}""",
            """{"t":900,"n":2,"type":"prompt","kind":"selection","input":true,"by":"mouse","status":"None"}"""));
        Assert.Empty(found);
    }

    [Fact]
    public void The_recorders_decision_tells_a_query_from_a_persons_result()
    {
        // a query: empty, no message, nothing between its two events, not after a selection
        Assert.False(SelectionNoise.IsPersons(new SelectionNoise.Facts(true, false, false, 20, false)));
        // the same result with a person's input in between (a key, the right button, a menu pick): real
        Assert.True(SelectionNoise.IsPersons(new SelectionNoise.Facts(true, false, true, 20, false)));
        // an add-in's prompt with its own message, answered at once: real (M1)
        Assert.True(SelectionNoise.IsPersons(new SelectionNoise.Facts(true, true, false, 20, false)));
        // a prompt that waited: real; one that did not wait is not
        Assert.True(SelectionNoise.IsPersons(new SelectionNoise.Facts(true, false, false, SelectionNoise.WaitedMs, false)));
        Assert.False(SelectionNoise.IsPersons(new SelectionNoise.Facts(true, false, false, SelectionNoise.WaitedMs - 1, false)));
        // the end of a selection a person made, and any result with objects
        Assert.True(SelectionNoise.IsPersons(new SelectionNoise.Facts(true, false, false, 5, true)));
        Assert.True(SelectionNoise.IsPersons(new SelectionNoise.Facts(false, false, false, 5, false)));
    }

    [Fact]
    public void A_point_at_a_remove_objects_prompt_is_selection_activity()
    {
        Assert.True(SelectionNoise.IsSelectionActivity("point", "OK", "Remove objects:", false));
        Assert.True(SelectionNoise.IsSelectionActivity("point", "None", "Select objects:", false));
    }

    [Fact]
    public void A_result_with_a_message_or_objects_is_never_a_query()
    {
        Assert.Empty(SelectionNoise.Find(Events(
            """{"t":1,"n":1,"type":"prompt","kind":"selection","seq":3,"input":true,"by":"keys","message":"Select objects:","status":"None"}""",
            """{"t":2,"n":2,"type":"prompt","kind":"selection","input":false,"status":"OK","value":{"count":1,"handles":["7E"],"dxf":["LINE"],"method":"Unavailable"}}""",
            """{"t":3,"n":3,"type":"prompt","kind":"selection","input":false,"status":"Keyword","keyword":"Previous"}""")));
    }

    [Fact]
    public void The_recording_session_steps_have_no_answer_from_a_query()
    {
        var s = new RecordingSession { Name = "t", File = "" };
        foreach (var root in Events(OpenRecording()))
            s.Events.Add(new RecordingEvent { T = root.GetProperty("t").GetInt64(), N = root.GetProperty("n").GetInt64(), Type = root.GetProperty("type").GetString()!, Raw = root });
        RecordingReader.BuildSteps(s);
        Assert.DoesNotContain(s.Steps.SelectMany(x => x.Answers), a => a.Kind == "selection");
    }

    [Fact]
    public void A_ribbon_LISP_click_with_a_query_between_makes_the_same_steps_as_without_it()
    {
        var click = """{"t":7000,"n":49,"type":"ribbon","id":"FN_BTN","text":"Run","itemType":"RibbonButton","macro":"^C^C(C:SOMEFUNC)","tabId":"HOME_TAB","tab":"Home","panel":"Tools"}""";
        var start = """{"t":7030,"n":51,"type":"lisp_start","doc":"Drawing1.dwg","firstLine":"(C:SOMEFUNC)","startup":false,"script":false}""";
        var end = """{"t":7090,"n":52,"type":"lisp_end","doc":"Drawing1.dwg"}""";
        var without = Build(click, start, end).Select(s => s.Kind).ToArray();
        var with = Build(click, QueryAfterClick, start, end).Select(s => s.Kind).ToArray();
        Assert.Equal(without, with);
    }
}
