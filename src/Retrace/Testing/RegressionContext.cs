using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Retrace.Testing;

/// <summary>What a <see cref="RegressionTest"/> gets: the drawing the test is in now, and the checks. A failed check does not end the test; it makes its verdict FAIL.</summary>
public sealed class RegressionContext
{
    readonly Func<Document> _document;
    readonly Action<TestCheck> _add;
    readonly Func<string> _commandLine;
    internal RegressionContext(Func<Document> document, Action<TestCheck> add, Func<string> commandLine) { _document = document; _add = add; _commandLine = commandLine; }

    /// <summary>The drawing the test works in now (a recording can open another one).</summary>
    public Document Document => _document();
    public Database Database => Document.Database;

    /// <summary>Checks that two values are equal.</summary>
    public bool Equal<T>(T expected, T actual, string what) =>
        EqualityComparer<T>.Default.Equals(expected, actual) ? Add(what, true) : Add(what, false, $"expected {Text(expected)}, got {Text(actual)}");

    /// <summary>Checks that two numbers differ by at most <paramref name="tolerance"/>.</summary>
    public bool Near(double expected, double actual, double tolerance, string what) =>
        Math.Abs(expected - actual) <= tolerance ? Add(what, true) : Add(what, false, FormattableString.Invariant($"expected {expected} (+/- {tolerance}), got {actual}"));

    public bool True(bool condition, string what) => Add(what, condition, condition ? null : "is not so");

    /// <summary>Fails the test; it goes on.</summary>
    public void Fail(string message) => Add(message, false);

    /// <summary>Ends the test after this method. Without a failed check its verdict is INCOMPLETE.</summary>
    public void Stop(string reason) => StopReason ??= string.IsNullOrWhiteSpace(reason) ? "stopped by the test" : reason;
    internal string? StopReason { get; private set; }

    /// <summary>Reads the drawing in a transaction of its own.</summary>
    public T Read<T>(Func<Transaction, T> read)
    {
        using var tr = Database.TransactionManager.StartOpenCloseTransaction();
        var r = read(tr);
        tr.Commit();
        return r;
    }

    /// <summary>The number of objects in model space, of the DXF type <paramref name="dxfName"/> (<c>LINE</c>, <c>INSERT</c>) when given.</summary>
    public int CountInModelSpace(string? dxfName = null) => Read(tr =>
        ((BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(Database), OpenMode.ForRead)).Cast<ObjectId>()
            .Count(id => dxfName == null || string.Equals(id.ObjectClass.DxfName, dxfName, StringComparison.OrdinalIgnoreCase)));

    /// <summary>What the command line shows since the last step began (at most its last 200 lines): for a program that reports its problems there and nowhere else.</summary>
    public string CommandLine => _commandLine();

    /// <summary>A system variable.</summary>
    public object? Variable(string name) => AcApp.GetSystemVariable(name);

    bool Add(string what, bool pass, string? message = null) { _add(new TestCheck { Name = what, Pass = pass, Message = message }); return pass; }
    static string Text<T>(T v) => v == null ? "nothing" : v is string s ? $"\"{s}\"" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "";
}
