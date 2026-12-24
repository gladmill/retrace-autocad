namespace Retrace.Tests;

/// <summary>The parts of <c>Retrace.Testing</c> that need no AutoCAD: alert rules, the changes to a recording's steps, the verdict with a test's own checks.</summary>
public class RegressionTests
{
    static Step Ribbon(string id) => new() { Kind = "ribbon", ItemId = id };
    static Step Dialog(string title = "Parts") => new() { Kind = "dialog", DialogTitle = title };
    static Step Mark(string note) => new() { Kind = "mark", Note = note };
    static AlertInfo Alert(string text, string title = "Sample Message", params string[] buttons) => new(title, text, buttons.Length == 0 ? new[] { "OK" } : buttons);

    [Theory]
    [InlineData("Part 12 saved", "Part * saved", true)]
    [InlineData("part 12 SAVED", "Part * saved", true)]
    [InlineData("Part 12 not saved yet", "Part * saved", false)]
    [InlineData("A fatal error in X", "*error*", true)]
    [InlineData("abc", "a?c", true)]
    [InlineData("ac", "a?c", false)]
    [InlineData("", "*", true)]
    [InlineData("", "?", false)]
    [InlineData("aXbXc", "a*b*c", true)]
    [InlineData("a(b", "a(b", true)]
    public void Like_matches_the_whole_text(string text, string pattern, bool match) => Assert.Equal(match, AlertRules.Like(text, pattern));

    [Fact]
    public void Like_does_not_blow_up() => Assert.False(AlertRules.Like(new string('a', 5000), "*a*a*a*a*a*b"));

    [Fact]
    public void Alert_rules_fail_wins_then_the_first_added()
    {
        var rules = new AlertRules().Allow("*layer*", "Yes").Expect("*", "OK").Fail("*error*");
        Assert.Equal(AlertRuleKind.Fail, rules.Find(Alert("layer error"))!.Kind);
        Assert.Equal("Yes", rules.Find(Alert("Layer A exists"))!.Button);
        Assert.Equal(AlertRuleKind.Expect, rules.Find(Alert("something"))!.Kind);
        Assert.Null(new AlertRules().Find(Alert("something")));
    }

    [Fact]
    public void Alert_rules_look_at_the_title_and_ignore_line_breaks()
    {
        Assert.NotNull(new AlertRules().Allow("Sample Message").Find(Alert("x")));
        Assert.NotNull(new AlertRules().Allow("one two").Find(Alert("one\r\n  two")));
        Assert.True(AlertRules.SameText("one\r\ntwo ", "one two"));
        Assert.False(AlertRules.SameText("Part saved", "Part not found"));
    }

    [Fact]
    public void A_rule_needs_a_pattern_and_a_button()
    {
        Assert.Throws<ArgumentException>(() => new AlertRules().Allow(" "));
        Assert.Throws<ArgumentException>(() => new AlertRules().Expect("x", ""));
        Assert.Throws<ArgumentException>(() => AlertAction.Press(""));
        Assert.Null(AlertAction.Fail.Button);
    }

    [Fact]
    public void A_left_over_box_is_closed_without_agreeing_to_anything()
    {
        Assert.Equal(2, AlertRules.SafeToClose(new[] { "Yes", "No", "Cancel" }));
        Assert.Equal(1, AlertRules.SafeToClose(new[] { "Retry", "Close" }));
        Assert.Equal(0, AlertRules.SafeToClose(new[] { "OK" }));
        Assert.Equal(-1, AlertRules.SafeToClose(new[] { "Yes", "No" }));
        Assert.Equal(-1, AlertRules.SafeToClose(Array.Empty<string>()));
    }

    [Fact]
    public void Only_one_button_keeps_its_dialogs_and_the_checkpoints_after_them()
    {
        var steps = new List<Step> { Ribbon("A"), Ribbon("ADD_PART"), Dialog(), Dialog("Done"), Mark("after add"), Ribbon("B"), Mark("end") };
        Assert.Equal(steps.GetRange(1, 4), RegressionPlan.OnlyButton(steps, "add_part"));
    }

    [Fact]
    public void Only_one_button_must_be_there_exactly_once()
    {
        Assert.Contains("0 clicks", Assert.Throws<InvalidOperationException>(() => RegressionPlan.OnlyButton(new List<Step>(), "A")).Message);
        Assert.Contains("2 clicks", Assert.Throws<InvalidOperationException>(() => RegressionPlan.OnlyButton(new List<Step> { Ribbon("A"), Ribbon("A") }, "A")).Message);
    }

    [Fact]
    public void A_dialog_closed_unseen_gets_its_button()
    {
        var d = Dialog("Save changes?"); d.Values = new();
        var steps = new List<Step> { Ribbon("CLOSE"), d };
        RegressionPlan.CloseDialogWith(steps, "CLOSE", "Save changes?", "Save");
        Assert.Equal("Save", Assert.Single(d.Clicks).Button);
        Assert.True(DialogSegments.LastClickCloses(d));
        Assert.Throws<InvalidOperationException>(() => RegressionPlan.CloseDialogWith(steps, "CLOSE", "Save changes?", "Save"));   // now the recording says how
    }

    [Fact]
    public void A_dialog_that_is_not_the_expected_one_is_refused()
    {
        Assert.Throws<InvalidOperationException>(() => RegressionPlan.CloseDialogWith(new List<Step> { Ribbon("C"), Dialog("Other") }, "C", "Save changes?", "Save"));
        Assert.Throws<InvalidOperationException>(() => RegressionPlan.CloseDialogWith(new List<Step> { Ribbon("C") }, "C", "Save changes?", "Save"));
        Assert.Throws<InvalidOperationException>(() => RegressionPlan.CloseDialogWith(new List<Step> { Ribbon("C"), Dialog("Save changes?"), Dialog("x") }, "C", "Save changes?", "Save"));
        var known = Dialog("Save changes?"); known.ClosedWith = "cancel";
        Assert.Throws<InvalidOperationException>(() => RegressionPlan.CloseDialogWith(new List<Step> { Ribbon("C"), known }, "C", "Save changes?", "Save"));
    }

    [Fact]
    public void Values_replace_the_recorded_ones_everywhere()
    {
        var nested = Dialog("Size"); nested.Values = new() { new FieldChange("label:Quantity", "Quantity:", "edit", "1", "3") };
        var d = Dialog(); d.Values = new() { new FieldChange("label:Name", "Name", "edit", "", "Bolt") };
        d.Clicks.Add(new DialogClick { Button = "Size...", Values = new() { new FieldChange("label:Quantity", "Quantity:", "edit", "0", "2") }, Nested = { nested } });
        RegressionPlan.SetValues(new[] { d }, new Dictionary<string, string> { ["quantity"] = "12" });
        Assert.Equal("12", d.Clicks[0].Values[0].After);
        Assert.Equal("12", nested.Values[0].After);
        Assert.Equal("Bolt", d.Values[0].After);
        Assert.Contains("Colour", Assert.Throws<InvalidOperationException>(() => RegressionPlan.SetValues(new[] { d }, new Dictionary<string, string> { ["Colour"] = "red" })).Message);
    }

    [Fact]
    public void Missing_checkpoints_are_named() =>
        Assert.Equal(new[] { "after save" }, RegressionPlan.MissingCheckpoints(new[] { Mark("After add ") }, new[] { "after add", "after save" }));

    [Fact]
    public void The_open_box_is_looked_for_in_the_next_dialogs_and_the_ones_they_open()
    {
        var nested = Dialog("Sure?"); var d = Dialog(); d.Clicks.Add(new DialogClick { Button = "Add", Nested = { nested } });
        var next = Dialog("Done");
        var steps = new[] { Ribbon("A"), d, next, Ribbon("B"), Dialog("Later") };
        Assert.Equal(new[] { d, nested, next }, RegressionPlan.DialogsAround(steps, 1));
        Assert.Empty(RegressionPlan.DialogsAround(steps, 3));
        Assert.Empty(RegressionPlan.DialogsAround(steps, 5));
    }

    static System.Text.Json.JsonElement Ev(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement;

    [Fact]
    public void The_plan_keeps_the_tab_that_was_showing()
    {
        var step = Assert.Single(Plan.Build(new[] { Ev("""{"type":"ribbon","id":"ADD_PART","text":"Add part","tab":"Home","activeTab":"Parts"}""") }));
        Assert.Equal("Home", step.Tab);
        Assert.Equal("Parts", step.ActiveTab);
        Assert.Null(Assert.Single(Plan.Build(new[] { Ev("""{"type":"ribbon","id":"ADD_PART","tab":"Home","activeTab":"Retrace"}""") })).ActiveTab);
        Assert.Null(Assert.Single(Plan.Build(new[] { Ev("""{"type":"ribbon","id":"ADD_PART","tab":"Home"}""") })).ActiveTab);
    }

    [Fact]
    public void The_plan_keeps_the_texts_of_a_message_box()
    {
        var steps = Plan.Build(new[]
        {
            Ev("""{"t":1,"n":1,"type":"ribbon","id":"ADD_PART","tab":"Home"}"""),
            Ev("""{"t":100,"n":2,"type":"modal_enter","title":"Sample Message","windowClass":"#32770"}"""),
            Ev("""{"t":900,"n":3,"type":"dialog_values","for":2,"title":"Sample Message","source":"win32","closedWith":"ok","fields":[],"read":0,"statics":[{"id":1,"text":"Part saved"},{"id":2,"text":"2 left"}]}"""),
        });
        Assert.Equal("Part saved\n2 left", steps.Single(s => s.Kind == "dialog").Texts);
    }

    [Fact]
    public void A_tests_own_checks_decide_the_verdict()
    {
        var ok = new[] { new TestCheck { Name = "parts", Pass = true } };
        var bad = new[] { ok[0], new TestCheck { Name = "layer", Pass = false } };
        var none = Array.Empty<CheckpointResult>();
        Assert.Equal(ReplayResult.Pass, ReplayResult.ComputeVerdict(true, false, none, checks: ok));
        Assert.Equal(ReplayResult.Fail, ReplayResult.ComputeVerdict(true, false, none, checks: bad));
        Assert.Equal(ReplayResult.Fail, ReplayResult.ComputeVerdict(false, false, none, checks: bad));
        Assert.Equal(ReplayResult.Incomplete, ReplayResult.ComputeVerdict(false, false, none, checks: ok));
        Assert.Equal(ReplayResult.Incomplete, ReplayResult.ComputeVerdict(true, false, none, checks: Array.Empty<TestCheck>()));
        Assert.Equal(ReplayResult.Fail, ReplayResult.ComputeVerdict(true, false, new[] { new CheckpointResult { Pass = false } }, checks: ok));
    }

    [Fact]
    public void The_command_line_is_read_from_the_step_on()
    {
        const string all = "[replay 1/2] A\r\n; error: old\r\n[replay 2/2] B\r\nCommand:\r\n; error: divide by zero\r\nCommand:";
        var since = CommandLineText.Since(all, "[replay 2/");
        Assert.Equal("Command:\n; error: divide by zero\nCommand:", since);
        Assert.Equal("divide by zero", CommandLineText.LispError(since));
        Assert.Equal("no function definition: FOO", CommandLineText.LispError("x\nCommand: ; error: no function definition: FOO"));
        Assert.Null(CommandLineText.LispError("Command: it says ; error: x"));
        Assert.Null(CommandLineText.LispError(CommandLineText.Since("; error: old\n[replay 1/1] A\nfine", "[replay 1/")));
        Assert.Equal("a", CommandLineText.Since("a", "[replay 1/"));
        Assert.Equal("", CommandLineText.Since(null, "x"));
    }

    [Fact]
    public void A_box_is_the_recorded_one_by_its_text_or_by_a_rule_that_names_both()
    {
        var rules = new AlertRules().Allow("Part * saved").Allow("Layer * already exists");
        Step Rec(string? text) => new() { Kind = "dialog", DialogTitle = "Sample Message", Texts = text };
        bool Is(Step d, AlertInfo open) => rules.IsRecorded(d, open, rules.Find(open));
        Assert.True(Is(Rec("Part 1 saved"), Alert("Part 1 saved")));
        Assert.True(Is(Rec("Part 1 saved"), Alert("Part 2 saved")));
        Assert.False(Is(Rec("Part 1 saved"), Alert("Layer A already exists")));   // same title, another box
        Assert.False(Is(Rec("Part 1 saved"), Alert("Part 2 not found")));
        Assert.False(Is(Rec("Part 1 saved"), Alert("Part 1 saved", "Other title")));
        Assert.True(Is(Rec(null), Alert("anything")));
        var full = new string('x', 300);
        Assert.True(Is(Rec(full[..200]), new AlertInfo("Sample Message", full, new[] { "OK" }) { AsRecorded = full[..200] }));
    }

    [Fact]
    public void A_box_answered_by_a_rule_does_not_count_as_the_recorded_dialog()
    {
        var t0 = new DateTime(2026, 1, 1);
        var modal = new ModalState(); var wait = new DialogWait();
        wait.Begin(t0, dialogAlreadyOpen: false);
        modal.Entered(t0);
        if (modal.Observe(true, t0)) wait.ModalEntered();
        Assert.Equal(DialogWaitPhase.WaitingForPerson, wait.Phase);
        modal.NotADialog(); modal.Left(t0.AddSeconds(1)); wait.WaitAgain(t0.AddSeconds(20));
        Assert.Equal(0, modal.Counted);
        Assert.Equal(DialogWaitPhase.WaitingForOpen, wait.Phase);
        wait.Tick(t0.AddSeconds(40));   // the 30 s begin again
        Assert.Equal(DialogWaitPhase.WaitingForOpen, wait.Phase);
        modal.Entered(t0.AddSeconds(41));
        if (modal.Observe(true, t0.AddSeconds(41))) wait.ModalEntered();
        wait.ModalLeft(0);
        Assert.Equal(DialogWaitPhase.Done, wait.Phase);
        wait.WaitAgain(t0.AddSeconds(50));   // a box after the dialog changes nothing
        Assert.Equal(DialogWaitPhase.Done, wait.Phase);
    }

    [Fact]
    public void Two_tests_of_one_recording_are_both_listed()
    {
        var r = new SuiteResult();
        r.Tests.Add(SuiteTest.Skipped("a.jsonl", "x"));
        Assert.True(r.AddMissing(new[] { "a.jsonl", "a.jsonl", "b.jsonl" }, "a.jsonl", true));
        Assert.Equal(new[] { "a.jsonl", "a.jsonl", "b.jsonl" }, r.Tests.Select(t => t.Recording));
        Assert.Equal(ReplayResult.Incomplete, r.Tests[1].Verdict);
    }
}
