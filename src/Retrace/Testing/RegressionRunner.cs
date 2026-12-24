using System.Windows.Input;
using Autodesk.Windows;
using Retrace.AutoCad;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Retrace.Testing;

/// <summary>Runs <see cref="RegressionTest"/>s one after the other, unattended, through the suite engine (RETRACESUITE): each in a drawing of its own that is closed without saving, with one summary at the end.
/// Call it on AutoCAD's main thread, from a command with <c>CommandFlags.Session</c> or from a ribbon button.</summary>
public static class RegressionRunner
{
    /// <summary>Starts the tests and returns at once. Says on the command line why when they cannot start.</summary>
    public static void Run(params RegressionTest[] tests)
    {
        if (!TryRun(tests, out var message)) Commands.Print("Regression test: " + message);
    }

    /// <summary>Starts the tests and returns at once; false with the reason when they cannot start (a recording or another run is active, no drawing is open, a recording file is missing).</summary>
    /// <param name="finished">called once with the summary, on the main thread, after its file is written. The drawing of the last test may still be open.</param>
    public static bool TryRun(IEnumerable<RegressionTest> tests, out string message, Action<SuiteResult>? finished = null)
    {
        var list = tests?.ToList() ?? throw new ArgumentNullException(nameof(tests));
        if (list.FirstOrDefault(t => t == null || !File.Exists(t.Recording)) is { } gone) { message = "Recording not found: " + gone.Recording; return false; }
        if (list.Any(t => t == null)) { message = "One of the tests is null."; return false; }
        if (list.FirstOrDefault(t => t.StartDrawing != null && !File.Exists(t.StartDrawing)) is { } noDwg) { message = "Drawing not found: " + noDwg.StartDrawing; return false; }
        return SuiteRun.Start(list.Select(t => t.Recording).ToList(), out message, list, finished);
    }

    public static bool IsRunning => SuiteRun.Current != null;

    /// <summary>Ends the run: the test that runs now is stopped and no other is started.</summary>
    public static void Stop() => SuiteRun.RequestStop();

    static readonly List<TestButton> Buttons = new();

    /// <summary>Adds a ribbon button that runs tests with one click and shows the summary in a message box. The tab and the panel are made when they are not there, and put back when AutoCAD rebuilds its ribbon.
    /// Call it once, from your add-in's <c>Initialize</c>.</summary>
    /// <param name="tests">asked at each click</param>
    public static void AddButton(string tabTitle, string panelTitle, string text, Func<IEnumerable<RegressionTest>> tests)
    {
        if (tests == null) throw new ArgumentNullException(nameof(tests));
        var b = new TestButton(tabTitle, panelTitle, text, tests);
        if (Buttons.Any(x => x.Id == b.Id)) return;
        Buttons.Add(b);
        if (Buttons.Count == 1) AcApp.Idle += OnIdle;
    }

    static DateTime _lookAt;
    static void OnIdle(object? s, EventArgs e)
    {
        if (DateTime.UtcNow < _lookAt) return;   // Idle comes many times a second
        _lookAt = DateTime.UtcNow.AddSeconds(1);
        Log.Safe("regression buttons", () =>
        {
            if (ComponentManager.Ribbon is not { } ribbon) return;
            foreach (var b in Buttons) b.Install(ribbon);
        });
    }

    sealed class TestButton : ICommand
    {
        readonly string _tab, _panel, _text;
        readonly Func<IEnumerable<RegressionTest>> _tests;
        public string Id { get; }

        public TestButton(string tab, string panel, string text, Func<IEnumerable<RegressionTest>> tests)
        {
            _tab = tab; _panel = panel; _text = text; _tests = tests;
            Id = $"Retrace.Test:{tab}:{panel}:{text}";   // starts with the plugin's own prefix: a click on it is no part of a recording
        }

        public void Install(RibbonControl ribbon)
        {
            var tab = ribbon.Tabs.FirstOrDefault(t => t.Title == _tab);
            if (tab == null) ribbon.Tabs.Add(tab = new RibbonTab { Id = "Retrace.TestTab:" + _tab, Title = _tab });
            var panel = tab.Panels.FirstOrDefault(p => p.Source?.Title == _panel);
            if (panel == null) tab.Panels.Add(panel = new RibbonPanel { Source = new RibbonPanelSource { Id = $"Retrace.TestPanel:{_tab}:{_panel}", Title = _panel } });
            if (panel.Source.Items.Any(i => i.Id == Id)) return;
            panel.Source.Items.Add(new RibbonButton { Id = Id, Text = _text, ShowText = true, Size = RibbonItemSize.Large, Orientation = System.Windows.Controls.Orientation.Vertical, CommandHandler = this });
        }

        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => Log.Safe("regression button", () =>
        {
            string message;
            try { if (TryRun(_tests(), out message, Show)) return; }
            catch (Exception ex) { Log.Error("regression button", ex); message = ex.Message; }
            Autodesk.AutoCAD.ApplicationServices.Application.ShowAlertDialog("Regression test not started: " + message);
        });

        static void Show(SuiteResult r)
        {
            var lines = r.Tests.Select(t => $"  {t.Name}: {t.Verdict}" + (t.Verdict == ReplayResult.Pass || t.Message.Length == 0 ? "" : "\n      " + t.Message));
            Autodesk.AutoCAD.ApplicationServices.Application.ShowAlertDialog($"Regression test: {r.Verdict}\n\n{string.Join("\n", lines)}" + (r.StopReason.Length > 0 ? "\n\nStopped: " + r.StopReason : ""));
        }
    }
}
