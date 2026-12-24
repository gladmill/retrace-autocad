namespace Retrace.Testing;

/// <summary>How a regression test does the recorded ribbon clicks. In every mode the button must be there and enabled: its macro is never typed in place of a button that is missing or does nothing.</summary>
public enum RibbonClicks
{
    /// <summary>The button's own handler is run, as a click runs it. When the recording has input that can only be typed with the command (an object pick), the macro is typed instead and the result says so.</summary>
    Run,
    /// <summary>As <see cref="Run"/>, but a click whose input cannot be given to the running command fails the test.</summary>
    RunOnly,
    /// <summary>The mouse goes to the button and clicks it: the button must be visible on the recorded tab. Needs an unlocked desktop. Input as in <see cref="RunOnly"/>.</summary>
    Mouse,
}

/// <summary>
/// One regression test: a recording that is replayed unattended in a drawing of its own, and code that checks what your add-in did. Use it as it is (<c>new RegressionTest(@"...\recording.jsonl")</c>) or derive from it
/// and override <see cref="Arrange"/>, <see cref="OnCheckpoint"/>, <see cref="Assert"/>. Run it with <see cref="RegressionRunner"/>. Every method is called on AutoCAD's main thread with the test's drawing locked.
/// An exception in one of them fails the test. An instance can be run again.
/// </summary>
public class RegressionTest
{
    /// <param name="recording">a <c>recording.jsonl</c>, or the test folder that holds it</param>
    public RegressionTest(string recording)
    {
        if (string.IsNullOrWhiteSpace(recording)) throw new ArgumentException("A recording is needed.", nameof(recording));
        Recording = Directory.Exists(recording) ? Path.Combine(recording, "recording.jsonl") : recording;
    }

    public string Recording { get; }

    /// <summary>The name in the summary. Default: the class name, or the test folder's name when the class is not derived from.</summary>
    public virtual string Name => GetType() != typeof(RegressionTest) ? GetType().Name : TestList.NameOf(Retrace.Engine.Recordings.TestFolders.NameOf(Recording));

    /// <summary>A drawing to start in; the test works in a temporary copy, never in the file. Null: a new drawing from the recording's template.</summary>
    public string? StartDrawing { get; set; }

    /// <summary>Run only this ribbon button of the recording (its id), with the dialogs and checkpoints right after it. The recorded drawing comparison is then off by default (<see cref="CompareDrawing"/>).</summary>
    public string? OnlyButton { get; set; }

    public RibbonClicks RibbonClicks { get; set; } = RibbonClicks.Run;

    /// <summary>Values that replace recorded dialog and palette values, by the field's label. The recorded drawing comparison is then off by default (<see cref="CompareDrawing"/>).</summary>
    public IDictionary<string, string> Values { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Compare the drawing with the recorded checkpoints and end state. Null (default): yes, unless <see cref="Values"/> or <see cref="OnlyButton"/> changes what the recording did. When off, only your own checks verify something.</summary>
    public bool? CompareDrawing { get; set; }

    /// <summary>How long one step may take. Null: the suite timeout of the Retrace settings.</summary>
    public TimeSpan? StepTimeout { get; set; }

    /// <summary>The message boxes this test knows. One that is neither here nor in the recording (with the same text) goes to <see cref="OnUnexpectedAlert"/>.</summary>
    public AlertRules Alerts { get; } = new();

    /// <summary>Checkpoint names your <see cref="OnCheckpoint"/> relies on. The test does not start when the recording lacks one.</summary>
    public IList<string> RequiredCheckpoints { get; } = new List<string>();

    /// <summary>System variables the test must leave as they were after <see cref="Arrange"/>. One that changed fails the test and is put back.</summary>
    public IList<string> UnchangedVariables { get; } = new List<string> { "CMDECHO", "CMDDIA", "FILEDIA", "ATTDIA", "EXPERT", "OSMODE" };

    /// <summary>Fail when a LISP routine is cancelled or its error shows on the command line as AutoLISP writes it, <c>; error: ...</c> (default true; an English AutoCAD). A routine with an <c>*error*</c> of its own writes what it likes: look at
    /// <see cref="RegressionContext.CommandLine"/> for it.</summary>
    public bool FailOnLispError { get; set; } = true;

    internal readonly List<(string ItemId, string Title, string Button)> Closers = new();

    /// <summary>Names the button for a dialog the recording has but whose closing press it does not (the one dialog after the click on <paramref name="itemId"/>). The test does not start when the recording differs.</summary>
    public void CloseDialogWith(string itemId, string dialogTitle, string button) => Closers.Add((itemId, dialogTitle, button));

    /// <summary>Before the first step: set up the drawing or your add-in.</summary>
    protected internal virtual void Arrange(RegressionContext context) { }
    /// <summary>After each step, once AutoCAD is quiet again.</summary>
    protected internal virtual void OnStep(RegressionContext context, StepInfo step) { }
    /// <summary>At each checkpoint of the recording, by its name.</summary>
    protected internal virtual void OnCheckpoint(RegressionContext context, string name) { }
    /// <summary>After the last step, when the test ran to its end.</summary>
    protected internal virtual void Assert(RegressionContext context) { }
    /// <summary>At the end, however the test ended. A dialog may still be open after a failure.</summary>
    protected internal virtual void Cleanup(RegressionContext context) { }
    /// <summary>A message box no rule and no recorded dialog names. Default: the test fails.</summary>
    protected internal virtual AlertAction OnUnexpectedAlert(RegressionContext context, AlertInfo alert) => AlertAction.Fail;

    internal bool Compares => CompareDrawing ?? (Values.Count == 0 && OnlyButton == null);

    /// <summary>The steps to run, or an exception with the reason the test cannot start.</summary>
    internal List<Step> StepsOf(List<Step> steps)
    {
        foreach (var c in Closers) RegressionPlan.CloseDialogWith(steps, c.ItemId, c.Title, c.Button);
        if (OnlyButton != null) steps = RegressionPlan.OnlyButton(steps, OnlyButton);
        RegressionPlan.SetValues(steps, Values);
        if (RegressionPlan.MissingCheckpoints(steps, RequiredCheckpoints) is { Count: > 0 } missing)
            throw new InvalidOperationException($"the recording has no checkpoint named \"{string.Join("\", \"", missing)}\"");
        return steps;
    }
}

/// <summary>A step of the recording that has run.</summary>
public sealed record StepInfo(int Index, string Kind, string Title);
