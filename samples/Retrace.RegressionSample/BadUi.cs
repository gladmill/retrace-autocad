using System.Runtime.InteropServices;
using System.Windows.Input;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using Autodesk.Windows;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Retrace.RegressionSample;

/// <summary>Commands with the message box habits that make a user interface hard to test. Each draws one line when it is done.</summary>
public class BadUi
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr owner, string text, string title, uint type);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string? cls, string title);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    static int _parts;

    /// <summary>A message box with no owner that ends up behind AutoCAD's window.</summary>
    [CommandMethod("RSBEHIND")]
    public void Behind() { MoveSoon("Parts behind", 1, 0, 0, 0x0001 | 0x0002 | 0x0010); MessageBoxW(IntPtr.Zero, $"Part {++_parts} saved", "Parts behind", 0); Draw(); }

    /// <summary>A message box that opens off the screen.</summary>
    [CommandMethod("RSOFFSCREEN")]
    public void OffScreen() { MoveSoon("Parts off screen", 0, -4000, -4000, 0x0001 | 0x0004 | 0x0010); MessageBoxW(IntPtr.Zero, "Nobody can see this", "Parts off screen", 0); Draw(); }

    static void MoveSoon(string title, int after, int x, int y, uint flags) => Task.Run(async () =>
    {
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(25);
            if (FindWindowW("#32770", title) is var h && h != IntPtr.Zero) { SetWindowPos(h, after, x, y, 0, 0, flags); return; }
        }
    });

    /// <summary>A message box shown by another thread; the command is over before it is answered.</summary>
    [CommandMethod("RSTHREAD")]
    public void OtherThread() { new Thread(() => MessageBoxW(IntPtr.Zero, "Index updated", "Parts index", 0)) { IsBackground = true }.Start(); Draw(); }

    /// <summary>Two alerts, one right after the other, with the same title.</summary>
    [CommandMethod("RSTWICE")]
    public void Twice() { Application.ShowAlertDialog("Part 1 saved"); Application.ShowAlertDialog("Part 2 not found"); Draw(); }

    [CommandMethod("RSASK")]
    public void Ask() { if (System.Windows.Forms.MessageBox.Show("Overwrite the part?", "Parts", System.Windows.Forms.MessageBoxButtons.YesNoCancel) == System.Windows.Forms.DialogResult.Yes) Draw(); }

    /// <summary>A note that is not always there, before the question.</summary>
    [CommandMethod("RSNOTEASK")]
    public void NoteThenAsk() { Application.ShowAlertDialog("Layer A already exists"); Ask(); }

    /// <summary>Asks the same question twice.</summary>
    [CommandMethod("RSASKTWICE")]
    public void AskTwice() { Ask(); Ask(); }

    /// <summary>A long text whose end says what matters.</summary>
    [CommandMethod("RSLONG")]
    public void Long() { Application.ShowAlertDialog("Import finished. " + string.Concat(Enumerable.Repeat("All parts were read. ", 20)) + "One error: file locked"); Draw(); }

    /// <summary>A form with one field: draws as many lines as it says.</summary>
    [CommandMethod("RSFORM")]
    public void Form()
    {
        using var form = new System.Windows.Forms.Form { Text = "Add parts", ClientSize = new System.Drawing.Size(260, 90), StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen, FormBorderStyle = System.Windows.Forms.FormBorderStyle.FixedDialog };
        var label = new System.Windows.Forms.Label { Text = "Quantity:", Left = 12, Top = 15, Width = 70 };
        var quantity = new System.Windows.Forms.TextBox { Name = "quantity", Text = "1", Left = 90, Top = 12, Width = 60 };
        var ok = new System.Windows.Forms.Button { Text = "OK", Left = 90, Top = 50, DialogResult = System.Windows.Forms.DialogResult.OK };
        var cancel = new System.Windows.Forms.Button { Text = "Cancel", Left = 172, Top = 50, DialogResult = System.Windows.Forms.DialogResult.Cancel };
        form.Controls.AddRange(new System.Windows.Forms.Control[] { label, quantity, ok, cancel });
        form.AcceptButton = ok; form.CancelButton = cancel;
        if (Application.ShowModalDialog(form) != System.Windows.Forms.DialogResult.OK) return;
        for (var i = 0; i < int.Parse(quantity.Text); i++) Draw();
    }

    /// <summary>Leaves a system variable changed.</summary>
    [CommandMethod("RSVAR")]
    public void Variable() { Application.SetSystemVariable("OSMODE", (short)((short)Application.GetSystemVariable("OSMODE") ^ 1)); Draw(); }

    internal static void Draw()
    {
        var doc = Application.DocumentManager.MdiActiveDocument;
        using var hold = doc.LockDocument();
        using var tr = doc.Database.TransactionManager.StartTransaction();
        var space = (BlockTableRecord)tr.GetObject(SymbolUtilityServices.GetBlockModelSpaceId(doc.Database), OpenMode.ForWrite);
        var line = new Line(Point3d.Origin, new Point3d(10, 0, 0));
        space.AppendEntity(line);
        tr.AddNewlyCreatedDBObject(line, true);
        tr.Commit();
    }
}

/// <summary>Runs the command named in the button's id; <c>RSDIRECT</c> has no command: its handler shows the box itself.</summary>
sealed class BadUiHandler : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter)
    {
        if (parameter is not RibbonButton b) return;
        var doc = Application.DocumentManager.MdiActiveDocument;
        switch (b.Id)
        {
            case "RSDIRECT":
                System.Windows.Forms.MessageBox.Show("Done without a command", "Parts");
                BadUi.Draw();
                break;
            case "RSLISPALERT": doc.SendStringToExecute("(progn (alert \"Layer A already exists\") (command \"_.LINE\" \"0,0\" \"10,0\" \"\") (princ)) ", true, false, false); break;
            case "RSLISPERROR": doc.SendStringToExecute("(progn (command \"_.LINE\" \"0,0\" \"10,0\" \"\") (/ 1 0)) ", true, false, false); break;
            case "RSNOTHING": break;
            case "RSSLOW": Thread.Sleep(3500); doc.SendStringToExecute("\x1B\x1B_RSASK ", true, false, false); break;   // works for a while before its command starts
            default: doc.SendStringToExecute("\x1B\x1B_" + b.Id + " ", true, false, false); break;
        }
    }
}
