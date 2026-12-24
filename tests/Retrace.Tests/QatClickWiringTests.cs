using System.Text.RegularExpressions;

namespace Retrace.Tests;

/// <summary>A click on one of Retrace's own Quick Access buttons answers no prompt of a running command. The recorder cannot run here (AutoCad/ is not part of this assembly), so this reads the source: every button handler
/// and the Idle that takes the checkpoint must disown the newest input, and the method must do nothing when no recording runs.</summary>
public class QatClickWiringTests
{
    static string Source(string file) => File.ReadAllText(Path.Combine(LayerRulesTests.SourceRoot(), "AutoCad", file));

    static string Body(string text, string anchor)
    {
        var i = text.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(i >= 0, anchor + " not found");
        return text.Substring(i, Math.Min(600, text.Length - i));
    }

    [Fact]
    public void All_own_buttons_disown_the_click_before_doing_their_work()
    {
        var h = Source("RibbonCommandHandler.cs");
        Assert.Matches(new Regex(@"Recorder\.Instance\.DisownInput\(\);[^\n]*\s*RibbonInstaller\.MarkClicked\(\)"), Body(h, "class MarkQatHandler"));
        Assert.Matches(new Regex(@"Recorder\.Instance\.DisownInput\(\);[^\n]*\s*switch \(RecordClick\.Decide\("), Body(h, "class RecordQatHandler"));
        Assert.Matches(new Regex(@"Recorder\.Instance\.DisownInput\(\);[^\n]*\s*RibbonInstaller\.ToggleFromButton\(\)"), Body(h, "class TabToggleHandler"));
    }

    /// <summary>A toolbar click leaves the keyboard with the button: the command typed next was lost and its Enter pressed the button again (a second checkpoint).</summary>
    [Theory]
    [InlineData("class MarkQatHandler", "MarkClicked()")]
    [InlineData("class RecordQatHandler", "switch (RecordClick.Decide(")]
    [InlineData("class TabToggleHandler", "ToggleFromButton()")]
    public void All_own_buttons_give_the_keyboard_back_to_the_drawing(string handler, string work)
    {
        var s = Source("RibbonCommandHandler.cs");
        int i = s.IndexOf(handler, StringComparison.Ordinal), end = s.IndexOf("catch", i, StringComparison.Ordinal);
        var body = s[i..end];
        Assert.True(body.IndexOf("QatFocus.ToDrawing();", StringComparison.Ordinal) > body.IndexOf(work, StringComparison.Ordinal) && body.Contains(work));
    }

    [Fact]
    public void The_idle_that_takes_the_checkpoint_disowns_again_just_before_it()
    {
        var r = Source("RibbonInstaller.cs");
        Assert.Matches(new Regex(@"Recorder\.Instance\.DisownInput\(\);\s*Commands\.Instance\.MarkFromKey\(null\)"), r);
    }

    [Fact]
    public void Disowning_does_nothing_when_not_recording_and_never_throws()
    {
        var body = Body(Source("Recorder.cs"), "public void DisownInput()");
        Assert.Contains("if (_w != null) _claimedTick = _inputTick", body);
        Assert.Contains("catch", body);
    }
}
