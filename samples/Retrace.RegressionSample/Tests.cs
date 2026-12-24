using Autodesk.AutoCAD.Runtime;
using Autodesk.Windows;
using Retrace.Core;
using Retrace.Testing;

[assembly: ExtensionApplication(typeof(Retrace.RegressionSample.SampleApp))]

namespace Retrace.RegressionSample;

/// <summary>A test of one button of <see cref="BadUi"/>: it must draw one line.</summary>
class OneLine : RegressionTest
{
    internal static readonly string Folder = Path.Combine(Path.GetDirectoryName(typeof(OneLine).Assembly.Location)!, "recordings");
    readonly string _button;

    public OneLine(string button, Action<OneLine>? setUp = null) : base(Path.Combine(Folder, button))
    {
        _button = button;
        CompareDrawing = false;
        setUp?.Invoke(this);
    }

    public override string Name => _button + (RibbonClicks == RibbonClicks.Mouse ? " (mouse)" : "");
    protected override void Assert(RegressionContext c) => c.Equal(1, c.CountInModelSpace("LINE"), "lines drawn");
}

/// <summary>One recording, other values: what the add-in draws must follow the quantity, not the recording.</summary>
class Quantity : RegressionTest
{
    readonly int _n;
    public Quantity(int n) : base(Path.Combine(OneLine.Folder, "RSFORM")) { _n = n; OnlyButton = "RSFORM"; Values["Quantity"] = n.ToString(); }
    public override string Name => "Quantity " + _n;
    protected override void OnCheckpoint(RegressionContext c, string name) => c.Equal(_n, c.CountInModelSpace("LINE"), "lines at " + name);
}

/// <summary>Starts in a copy of a drawing that holds one circle.</summary>
class InADrawing : Quantity
{
    public const string File = @"C:\temp\retrace\start.dwg";
    public InADrawing() : base(2) => StartDrawing = File;
    public override string Name => "In a drawing";
    protected override void Arrange(RegressionContext c) => c.Equal(1, c.CountInModelSpace("CIRCLE"), "circles at the start");
}

/// <summary>Checks between the steps, a value of its own and a clean-up.</summary>
class Hooks : OneLine
{
    readonly List<string> _seen = new();
    public Hooks() : base("RSASK") { RequiredCheckpoints.Add("after ask"); }
    public override string Name => "Hooks";
    protected override void Arrange(RegressionContext c) { _seen.Clear(); c.Equal(0, c.CountInModelSpace(), "objects at the start"); }
    protected override void OnStep(RegressionContext c, StepInfo step) => _seen.Add(step.Kind);
    protected override void OnCheckpoint(RegressionContext c, string name) => c.Equal("after ask", name, "checkpoint");
    protected override void Assert(RegressionContext c) { base.Assert(c); c.Equal("ribbon,dialog,mark", string.Join(",", _seen), "steps heard of"); }
}

public class SampleApp : IExtensionApplication
{
    static readonly string[] Commands = { "RSBEHIND", "RSOFFSCREEN", "RSTHREAD", "RSTWICE", "RSASK", "RSVAR", "RSFORM", "RSNOTEASK", "RSASKTWICE", "RSLONG", "RSSLOW", "RSDIRECT", "RSLISPALERT", "RSLISPERROR", "RSNOTHING" };

    /// <summary>Every one of these passes.</summary>
    static IEnumerable<RegressionTest> Good()
    {
        yield return new OneLine("RSBEHIND", t => t.Alerts.Expect("Part * saved"));
        yield return new OneLine("RSBEHIND", t => { t.Alerts.Expect("Part * saved"); t.RibbonClicks = RibbonClicks.Mouse; });
        yield return new OneLine("RSOFFSCREEN", t => t.Alerts.Expect("Nobody*"));
        yield return new OneLine("RSTHREAD", t => t.Alerts.Expect("Index updated"));
        yield return new OneLine("RSTWICE", t => t.Alerts.Expect("Part 1 saved").Expect("*not found"));
        yield return new OneLine("RSDIRECT", t => t.Alerts.Expect("Done*"));
        yield return new OneLine("RSLISPALERT", t => t.Alerts.Allow("Layer * already exists"));
        yield return new OneLine("RSASK");
        yield return new OneLine("RSNOTEASK", t => t.Alerts.Allow("Layer * already exists"));                         // a box before the dialog of the recording
        yield return new OneLine("RSTWICEREC", t => t.Alerts.Allow("Part 1 saved"));                                   // the same, both with the same title
        yield return new OneLine("RSSLOW");
        yield return new Hooks();
        yield return new Quantity(1);
        yield return new Quantity(5);
        if (File.Exists(InADrawing.File)) yield return new InADrawing();
        yield return new RegressionTest(Path.Combine(OneLine.Folder, "Recorded"));                                     // a recording compared with its checkpoint; no code
        yield return new RegressionTest(Path.Combine(OneLine.Folder, "Recorded")) { RibbonClicks = RibbonClicks.Mouse };
    }

    /// <summary>Every one of these must FAIL, for the reason in the comment.</summary>
    static IEnumerable<RegressionTest> Bad()
    {
        yield return new OneLine("RSBEHIND");                                                    // a box nobody expected
        yield return new OneLine("RSTWICE", t => t.Alerts.Expect("Part 1 saved"));               // the second box is another one
        yield return new OneLine("RSASK", t => t.Alerts.Fail("*overwrite*"));                    // a recorded box the test must not see
        yield return new OneLine("RSASKOTHER");                                                  // the recorded box has another text
        yield return new OneLine("RSVAR");                                                       // OSMODE left changed
        yield return new OneLine("RSLISPERROR");                                                 // a LISP error
        yield return new OneLine("RSASKTWICE");                                                  // the recorded question comes a second time
        yield return new OneLine("RSLONG", t => t.Alerts.Allow("Import finished*").Fail("*error*")); // the end of a long text
        yield return new OneLine("RSNOTHING");                                                   // the button does nothing
        yield return new OneLine("RSGONE");                                                      // the button is gone
        yield return new OneLine("RSASK", t => t.Values["Colour"] = "red");                      // NOT-RUN: the recording fills in no such field
        yield return new OneLine("RSASK", t => t.Alerts.Expect("never shown"));                  // an expected box that did not come
    }

    public void Initialize()
    {
        RegressionRunner.AddButton("Bad UI", "Tests", "Run tests", Good);
        RegressionRunner.AddButton("Bad UI", "Tests", "Run failing tests", Bad);
        Autodesk.AutoCAD.ApplicationServices.Core.Application.Idle += AddButtons;
    }

    public void Terminate() { }

    static void AddButtons(object? s, EventArgs e)
    {
        // stays hooked: AutoCAD rebuilds its ribbon a while after it starts, and then every tab an add-in made is gone
        if (ComponentManager.Ribbon?.Tabs.FirstOrDefault(t => t.Title == "Bad UI") is not { } tab || tab.Panels.Any(p => p.Source.Id == "RS_PANEL")) return;
        var panel = new RibbonPanelSource { Id = "RS_PANEL", Title = "Commands" };
        foreach (var c in Commands) panel.Items.Add(new RibbonButton { Id = c, Text = c, ShowText = true, CommandHandler = new BadUiHandler() });
        tab.Panels.Add(new RibbonPanel { Source = panel });
    }

    /// <summary>The same without a click, for a script: no message box at the end.</summary>
    [CommandMethod("RSTEST", CommandFlags.Session)] public static void RunGood() => RegressionRunner.Run(Good().ToArray());
    [CommandMethod("RSTESTBAD", CommandFlags.Session)] public static void RunBad() => RegressionRunner.Run(Bad().ToArray());
}
