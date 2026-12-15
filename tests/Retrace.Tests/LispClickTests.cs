using System.Text.Json;
using Retrace.Core;
using Retrace.Engine.Recordings;
using Xunit;

namespace Retrace.Tests;

/// <summary>A LISP run that a ribbon click started is part of the click: one step, and the replay runs the LISP once (it clicks the button, or types the macro, never both). Synthetic recordings, generic names.</summary>
public class LispClickTests
{
    static List<JsonElement> Events(IEnumerable<string> lines) => lines.Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();
    static List<Step> Build(params string[] lines) => Plan.Build(Events(lines));

    static string Click(string? macro = "^C^C(C:SOMEFUNC)") =>
        $$"""{"t":7000,"n":49,"type":"ribbon","id":"FN_BTN","text":"Run it","itemType":"RibbonButton",{{(macro == null ? "" : $"\"macro\":\"{macro}\",")}}"tabId":"HOME_TAB","tab":"Home","panel":"Tools"}""";
    const string Noise = """{"t":7025,"n":50,"type":"prompt","doc":"Drawing1.dwg","kind":"selection","input":true,"by":"mouse","status":"None"}""";
    const string Start = """{"t":7030,"n":51,"type":"lisp_start","doc":"Drawing1.dwg","firstLine":"(C:SOMEFUNC)","startup":false,"script":false}""";
    const string End = """{"t":7090,"n":52,"type":"lisp_end","doc":"Drawing1.dwg"}""";

    [Fact]
    public void A_click_and_its_LISP_are_one_step_with_or_without_a_query_line_between()
    {
        foreach (var steps in new[] { Build(Click(), Start, End), Build(Click(), Noise, Start, End) })
        {
            var click = Assert.Single(steps);
            Assert.Equal("ribbon", click.Kind);
            Assert.Equal("(C:SOMEFUNC)", click.Lisp);
            Assert.True(click.LispClick);
            Assert.True(click.ChainClick);   // the replay clicks the button and lets its LISP run
            Assert.Equal("Click Home > Tools > Run it", click.Title);
            Assert.Equal(7090, click.EndT);
        }
    }

    [Fact]
    public void A_button_without_a_macro_types_the_LISP_form_when_the_click_cannot_be_made()
    {
        var click = Assert.Single(Build(Click(null), Noise, Start, End));
        Assert.True(click.ChainClick);
        Assert.Equal("(C:SOMEFUNC)\n", Plan.InputText(click));
    }

    [Fact]
    public void A_button_with_a_macro_types_the_macro_once()
    {
        var click = Assert.Single(Build(Click(), Start, End));
        Assert.Equal("\u0003\u0003(C:SOMEFUNC)\n", Plan.InputText(click));
    }

    [Fact]
    public void The_answers_given_inside_the_LISP_are_the_clicks_and_are_typed_after_the_macro()
    {
        var click = Assert.Single(Build(Click(), Noise, Start,
            """{"t":7050,"n":52,"type":"prompt","doc":"Drawing1.dwg","kind":"point","seq":1,"input":true,"by":"keys","message":"Pick a point:","status":"OK","value":[3,4,0]}""",
            """{"t":7090,"n":53,"type":"lisp_end","doc":"Drawing1.dwg"}"""));
        Assert.True(click.LispClick);
        Assert.False(click.ChainClick);   // typed, so the answers follow the form
        Assert.Equal("\u0003\u0003(C:SOMEFUNC)\n3,4\n", Plan.InputText(click));
    }

    [Fact]
    public void A_LISP_typed_at_the_command_line_stays_its_own_step()
    {
        var steps = Build(Start, End);
        var s = Assert.Single(steps);
        Assert.Equal("lisp", s.Kind);
        Assert.False(s.LispClick);
    }

    [Fact]
    public void A_LISP_that_starts_a_second_after_the_click_is_its_own_step()
    {
        var late = Start.Replace("\"t\":7030", "\"t\":8500");
        Assert.Equal(new[] { "ribbon", "lisp" }, Build(Click(), late, End.Replace("\"t\":7090", "\"t\":8600")).Select(s => s.Kind));
    }

    [Fact]
    public void A_LISP_after_another_step_is_its_own_step()
    {
        Assert.Equal(new[] { "ribbon", "tab", "lisp" }, Build(Click(), """{"t":7020,"n":50,"type":"tab","id":"OTHER_TAB","title":"Other"}""", Start, End).Select(s => s.Kind));
    }

    [Fact]
    public void A_button_that_starts_a_command_does_not_take_a_LISP_that_follows()
    {
        var steps = Build(Click("^C^C_LINE"), Start, End);
        Assert.Equal(new[] { "ribbon", "lisp" }, steps.Select(s => s.Kind));
        Assert.False(steps[0].LispClick);
    }

    [Fact]
    public void A_LISP_that_runs_commands_is_the_clicks_and_the_commands_are_no_steps()
    {
        var steps = Build(Click(), Start,
            """{"t":7040,"n":52,"type":"cmd_start","doc":"Drawing1.dwg","command":"UCS","origin":"typed/other"}""",
            """{"t":7050,"n":53,"type":"cmd_end","doc":"Drawing1.dwg","command":"UCS"}""", End);
        var click = Assert.Single(steps);
        Assert.True(click.LispClick);
        Assert.True(click.ChainClick);
    }

    [Fact]
    public void The_document_has_one_numbered_step_with_the_expression_in_its_details()
    {
        var s = new RecordingSession { Name = "t", File = "" };
        foreach (var root in Events(new[] { Click(), Noise, Start, End }))
            s.Events.Add(new RecordingEvent { T = root.GetProperty("t").GetInt64(), N = root.GetProperty("n").GetInt64(), Type = root.GetProperty("type").GetString()!, Raw = root });
        RecordingReader.BuildSteps(s);
        var step = Assert.Single(s.Steps);
        Assert.Equal("ribbon", step.Kind);
        Assert.True(step.LispClick);
        Assert.Equal("(C:SOMEFUNC)", step.Lisp);
        Assert.Empty(step.Answers);
    }
}
