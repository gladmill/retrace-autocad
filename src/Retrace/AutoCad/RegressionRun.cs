using Autodesk.AutoCAD.ApplicationServices;
using Retrace.Testing;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Retrace.AutoCad;

/// <summary>One run of a <see cref="RegressionTest"/>: its state, and the calls into its code. The <see cref="Replayer"/> drives it (Replayer.Regression.cs). UI thread only.</summary>
sealed class RegressionRun
{
    /// <summary>More boxes than this in one test: something shows them in a loop.</summary>
    public const int MaxAlerts = 50;

    public RegressionTest Test { get; }
    public List<TestCheck> Checks { get; } = new();
    readonly HashSet<AlertRule> _met = new();
    readonly Dictionary<string, object?> _variables = new(StringComparer.OrdinalIgnoreCase);
    RegressionContext? _context;
    Func<Document>? _document;

    // the message box that is open (Replayer.TickAlert)
    public HashSet<IntPtr> BoxesBefore = new();
    public IntPtr Box, Recorded, Pressed;
    public int RecordedAt;
    public DateTime BoxAt, PressedAt;
    public string PressedButton = "";
    public bool PressedTwice;
    public int Alerts;

    public bool Arranged, Ended;
    public int StepsTold;
    public bool LispCancelled;
    /// <summary>What the command line shows since the last step began.</summary>
    public string CommandLine = "";

    public RegressionRun(RegressionTest test) => Test = test;

    public void Begin(Func<Document> document) { _document = document; _context = new RegressionContext(document, Checks.Add, () => CommandLine); }

    public string? StopReason => _context?.StopReason;

    /// <summary>Calls the test's code with the drawing locked; an exception is a failed check.</summary>
    public void Call(string what, Action<RegressionContext> code)
    {
        if (_context == null) return;
        DocumentLock? hold = null;
        try { hold = _document!().LockDocument(); } catch (Exception ex) { Log.Info($"regression test: the drawing could not be locked for {what} ({ex.Message})"); }
        try { code(_context); }
        catch (Exception ex) { Log.Error("regression test " + what, ex); Fail($"{what} threw {ex.GetType().Name}", ex.Message); }
        finally { try { hold?.Dispose(); } catch (Exception ex) { Log.Info("regression test: unlock: " + ex.Message); } }
    }

    public TestCheck Fail(string name, string? message = null)
    {
        var c = new TestCheck { Name = name, Pass = false, Message = message };
        Checks.Add(c);
        return c;
    }

    public void Met(AlertRule rule) => _met.Add(rule);

    public void Arrange()
    {
        Arranged = true;
        Call("Arrange", Test.Arrange);
        foreach (var v in Test.UnchangedVariables)
            try { _variables[v] = AcApp.GetSystemVariable(v); }
            catch (Exception) { Fail($"system variable {v}", "AutoCAD does not know it"); }
    }

    /// <summary>Every step ran: the last checks, before anything is put back.</summary>
    public void CheckEnd()
    {
        Call("Assert", Test.Assert);
        foreach (var r in Test.Alerts.All.Where(r => r.Kind == AlertRuleKind.Expect))
            if (_met.Contains(r)) Checks.Add(new TestCheck { Name = $"message box \"{r.Pattern}\"", Pass = true });
            else Fail($"message box \"{r.Pattern}\"", "did not come up");
    }

    /// <summary>The test is over: the system variables and the test's own clean-up. Not <paramref name="completed"/>: a routine may have been stopped before it could put its variables back, so they are only set, not checked.</summary>
    public void End(bool completed)
    {
        if (Ended) return;
        Ended = true;
        foreach (var v in _variables)
            try
            {
                var now = AcApp.GetSystemVariable(v.Key);
                if (Equals(now, v.Value)) continue;
                if (completed) Fail($"system variable {v.Key}", $"was {v.Value}, the test left it at {now}");
                AcApp.SetSystemVariable(v.Key, v.Value);
            }
            catch (Exception ex) { Log.Info($"regression test: {v.Key} not checked or put back ({ex.Message})"); }
        if (Arranged) Call("Cleanup", Test.Cleanup);
    }
}
