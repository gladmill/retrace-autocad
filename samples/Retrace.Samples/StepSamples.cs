using System.Drawing;
using System.Windows.Forms;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Autodesk.AutoCAD.Runtime;

namespace Retrace.Samples
{
    /// <summary>DRAWSTEPTABS: two tab pages (Lines, Text) that each have a text box and a button with the same text, <b>Add</b>, to test that the Step-mode checklist tells the buttons apart.</summary>
    public class StepTabsDialog : Form
    {
        readonly Label status = new() { Name = "statusLabel", Text = "Nothing added", AutoSize = true, Location = new Point(16, 176) };

        public StepTabsDialog()
        {
            Text = "Step tabs";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(320, 250);
            var ok = new Button { Name = "okButton", Text = "OK", Location = new Point(152, 210), Size = new Size(75, 27), DialogResult = DialogResult.OK };
            var cancel = new Button { Name = "cancelButton", Text = "Cancel", Location = new Point(233, 210), Size = new Size(75, 27), DialogResult = DialogResult.Cancel };
            AcceptButton = ok; CancelButton = cancel;
            var tabs = new TabControl { Name = "stepPages", Location = new Point(12, 12), Size = new Size(296, 150) };
            foreach (var page in new[] { "Lines", "Text" })
            {
                var p = new TabPage(page) { Name = page.ToLowerInvariant() + "Page" };
                p.Controls.Add(new Label { Name = page + "Label", Text = page + " name:", AutoSize = true, Location = new Point(12, 22) });
                p.Controls.Add(new TextBox { Name = page + "Box", AccessibleName = page + " name", Location = new Point(100, 18), Size = new Size(150, 23) });
                var add = new Button { Name = page + "Add", Text = "Add", Location = new Point(100, 60), Size = new Size(75, 27) };
                var which = page;
                add.Click += (_, _) => status.Text = "Added to " + which;
                p.Controls.Add(add);
                tabs.TabPages.Add(p);
            }
            var apply = new Button { Name = "applyButton", Text = "Apply", Location = new Point(12, 210), Size = new Size(75, 27) };   // outside the tabs: recorded and read with the tab that is showing
            apply.Click += (_, _) => status.Text = "Applied";
            Controls.AddRange(new Control[] { tabs, status, apply, ok, cancel });
        }
    }

    /// <summary>DRAWSTEPMANY: a dialog with 26 text boxes in two columns and a <b>Go</b> button: one recorded press holds so many values that the Step-mode checklist is longer than the replay window's maximum.</summary>
    public class StepManyDialog : Form
    {
        public StepManyDialog()
        {
            Text = "Many fields";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(420, 430);
            for (int i = 1; i <= 26; i++)
            {
                int col = (i - 1) / 13, row = (i - 1) % 13;
                var x = 12 + col * 205;
                var y = 12 + row * 28;
                Controls.Add(new Label { Name = "rowLabel" + i, Text = "Row " + i + ":", AutoSize = true, Location = new Point(x, y + 4) });
                Controls.Add(new TextBox { Name = "rowBox" + i, AccessibleName = "Row " + i, Location = new Point(x + 60, y), Size = new Size(120, 23) });
            }
            var go = new Button { Name = "goButton", Text = "Go", Location = new Point(12, 392), Size = new Size(75, 27) };
            var ok = new Button { Name = "okButton", Text = "OK", Location = new Point(252, 392), Size = new Size(75, 27), DialogResult = DialogResult.OK };
            var cancel = new Button { Name = "cancelButton", Text = "Cancel", Location = new Point(333, 392), Size = new Size(75, 27), DialogResult = DialogResult.Cancel };
            AcceptButton = ok; CancelButton = cancel;
            Controls.AddRange(new Control[] { go, ok, cancel });
        }
    }

    /// <summary>DRAWSTEPPICK: a dialog with a text box and a <b>Pick point &lt;</b> button that hides the dialog, asks for a point in the drawing (<c>GetPoint</c>) and shows the dialog again: a dialog that is hidden, not closed, while its command waits at a prompt.</summary>
    public class StepPickDialog : Form
    {
        readonly Label status = new() { Name = "pickStatus", Text = "No point", AutoSize = true, Location = new Point(16, 56) };

        public StepPickDialog()
        {
            Text = "Pick dialog";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(300, 150);
            var ok = new Button { Name = "okButton", Text = "OK", Location = new Point(132, 110), Size = new Size(75, 27), DialogResult = DialogResult.OK };
            var cancel = new Button { Name = "cancelButton", Text = "Cancel", Location = new Point(213, 110), Size = new Size(75, 27), DialogResult = DialogResult.Cancel };
            AcceptButton = ok; CancelButton = cancel;
            var pick = new Button { Name = "pickButton", Text = "Pick point <", Location = new Point(16, 16), Size = new Size(110, 27) };
            pick.Click += (_, _) =>
            {
                var ed = Application.DocumentManager.MdiActiveDocument.Editor;
                Hide();
                try
                {
                    var r = ed.GetPoint(new Autodesk.AutoCAD.EditorInput.PromptPointOptions("\nPick a point: "));
                    status.Text = r.Status == Autodesk.AutoCAD.EditorInput.PromptStatus.OK ? $"Point {r.Value.X:0.##},{r.Value.Y:0.##}" : "No point";
                }
                finally { Show(); }
            };
            Controls.AddRange(new Control[] { pick, status, ok, cancel });
        }
    }

    public class StepSampleCommands
    {
        [CommandMethod("DRAWSTEPPICK")]
        public void StepPick() { using var d = new StepPickDialog(); Application.ShowModalDialog(d); }

        [CommandMethod("DRAWSTEPTABS")]
        public void StepTabs() { using var d = new StepTabsDialog(); Application.ShowModalDialog(d); }

        [CommandMethod("DRAWSTEPMANY")]
        public void StepMany() { using var d = new StepManyDialog(); Application.ShowModalDialog(d); }
    }
}
