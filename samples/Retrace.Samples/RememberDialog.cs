using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace Retrace.Samples
{
    /// <summary>
    /// DRAWREMEMBER: a dialog that REMEMBERS what was selected the last time it was open (a static): a tree <b>Catalog</b> (Group A, Group B), a list view <b>Items</b>
    /// that refills when the tree selection changes (both groups hold an item named Shared), a details text box <b>Rename</b> that shows the selected row's name and renames the row
    /// when <b>Add</b> is pressed, a text box <b>Note</b>, a combo <b>Mode</b> (Careful hides the list box <b>Extras</b>), a check box <b>Lock list</b> (disables the list), and two buttons:
    /// <b>Add</b> acts on the selected list row (a small dialog titled "Added &lt;item&gt;", one TEXT per press) and <b>Mark</b> acts on the selected group only. A replay that presses Add
    /// with another row remembered adds another item, so a checkpoint tells. For the recording of the whole state of a dialog (`state` of `dialog_click`).
    /// DRAWREMEMBERDROP removes an item from the data (default A2) and DRAWREMEMBERRESET restores the data and forgets everything the dialog remembers.
    /// </summary>
    public class RememberDialog : Form
    {
        /// <summary>The selection the dialog remembers between openings: the group and the item.</summary>
        internal static string RememberedGroup = "", RememberedItem = "", RememberedExtra = "";
        /// <summary>The text box, the combo and the check box are remembered too (what an edit, a combo or a disabled list that differs at replay needs).</summary>
        internal static string RememberedNote = "";
        internal static int RememberedMode = 0;
        internal static bool RememberedLock = false;
        /// <summary>When above 0 the dialog, the first time its tree is changed by a program (not by the mouse or keyboard), puts its remembered selection back this many ms later (some dialogs undo what a program sets: a timer, a
        /// posted message). DRAWREMEMBERDELAY sets it.</summary>
        internal static int RestoreDelayMs = 0;
        /// <summary>The data: items per group. DRAWREMEMBERDROP removes one.</summary>
        internal static readonly Dictionary<string, List<string>> Data = Fresh();

        internal static Dictionary<string, List<string>> Fresh() => new()
        {
            ["Group A"] = new List<string> { "A1", "A2", "A3", "Shared", "Dup", "Dup" },
            ["Group B"] = new List<string> { "B1", "B2", "B3", "Shared" },
        };

        private readonly TreeView tree = new() { Name = "groupTree", AccessibleName = "Catalog", HideSelection = false };
        private readonly ListView list = new() { Name = "itemList", AccessibleName = "Items", View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
        private readonly TextBox noteBox = new() { Name = "noteBox", AccessibleName = "Note" };
        private readonly TextBox renameBox = new() { Name = "renameBox", AccessibleName = "Rename" };
        private readonly ComboBox modeBox = new() { Name = "modeBox", AccessibleName = "Mode", DropDownStyle = ComboBoxStyle.DropDownList };
        private readonly CheckBox lockBox = new() { Name = "lockBox", Text = "Lock list", AutoSize = true };
        private readonly RadioButton unitsMetric = new() { Name = "unitsMetric", Text = "Metric", AutoSize = true, Checked = true };
        private readonly RadioButton unitsImperial = new() { Name = "unitsImperial", Text = "Imperial", AutoSize = true };
        private readonly Label extraLabel = new() { Name = "extraLabel", Text = "Extras:", AutoSize = true };
        private readonly ListBox extraList = new() { Name = "extraList", AccessibleName = "Extras" };
        private readonly Button addButton = new() { Name = "addButton", Text = "&Add" };
        private readonly Button markButton = new() { Name = "markButton", Text = "&Mark" };
        private readonly Button okButton = new() { Name = "okButton", Text = "OK" };
        private readonly Button cancelButton = new() { Name = "cancelButton", Text = "Cancel", DialogResult = DialogResult.Cancel };
        private readonly List<string> added = new();

        /// <summary>The TEXTs the presses of Add and Mark asked for, in order.</summary>
        public IReadOnlyList<string> Added => added;

        public RememberDialog()
        {
            Text = "Remember dialog";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(380, 364);
            AcceptButton = okButton; CancelButton = cancelButton;
            Controls.Add(new Label { Name = "treeLabel", Text = "Catalog:", AutoSize = true, Location = new Point(16, 12) });
            tree.Location = new Point(16, 32); tree.Size = new Size(160, 144);
            Controls.Add(new Label { Name = "listLabel", Text = "Items:", AutoSize = true, Location = new Point(196, 12) });
            list.Location = new Point(196, 32); list.Size = new Size(168, 144);
            list.Columns.Add("Item", 140);
            Controls.Add(new Label { Name = "noteLabel", Text = "Note:", AutoSize = true, Location = new Point(16, 192) });
            noteBox.Location = new Point(70, 188); noteBox.Size = new Size(110, 23);
            Controls.Add(new Label { Name = "modeLabel", Text = "Mode:", AutoSize = true, Location = new Point(196, 192) });
            modeBox.Location = new Point(250, 188); modeBox.Size = new Size(114, 23);
            modeBox.Items.AddRange(new object[] { "Fast", "Careful" });
            Controls.Add(new Label { Name = "renameLabel", Text = "Rename:", AutoSize = true, Location = new Point(16, 224) });
            renameBox.Location = new Point(70, 220); renameBox.Size = new Size(110, 23);
            lockBox.Location = new Point(196, 222);
            unitsMetric.Location = new Point(196, 256); unitsImperial.Location = new Point(196, 280);   // a radio group (Units), for the Step-mode guide's radio line
            extraLabel.Location = new Point(16, 256);
            extraList.Location = new Point(70, 254); extraList.Size = new Size(110, 48);
            extraList.Items.AddRange(new object[] { "X1", "X2", "X3" });
            addButton.Location = new Point(16, 320); addButton.Size = new Size(75, 27);
            markButton.Location = new Point(97, 320); markButton.Size = new Size(75, 27);
            okButton.Location = new Point(208, 320); okButton.Size = new Size(75, 27);
            cancelButton.Location = new Point(289, 320); cancelButton.Size = new Size(75, 27);
            Controls.AddRange(new Control[] { tree, list, noteBox, modeBox, renameBox, lockBox, unitsMetric, unitsImperial, extraLabel, extraList, addButton, markButton, okButton, cancelButton });

            modeBox.SelectedIndex = RememberedMode;
            noteBox.Text = RememberedNote;
            lockBox.Checked = RememberedLock;
            list.Enabled = !RememberedLock;
            ShowExtras();
            modeBox.SelectedIndexChanged += (_, _) => ShowExtras();       // Careful hides the Extras list before any press
            lockBox.CheckedChanged += (_, _) => list.Enabled = !lockBox.Checked;
            FormClosing += (_, _) => { RememberedNote = noteBox.Text; RememberedMode = modeBox.SelectedIndex; RememberedLock = lockBox.Checked; };

            foreach (var group in Data.Keys) tree.Nodes.Add(group);
            tree.AfterSelect += (_, e) => { RememberedGroup = e.Node?.Text ?? ""; FillList(); };
            list.SelectedIndexChanged += (_, _) => { if (list.SelectedItems.Count > 0) { RememberedItem = list.SelectedItems[0].Text; renameBox.Text = RememberedItem; } };
            extraList.SelectedIndexChanged += (_, _) => { if (extraList.SelectedItem != null) RememberedExtra = (string)extraList.SelectedItem; };
            addButton.Click += (_, _) => AddSelected();
            markButton.Click += (_, _) => { if (tree.SelectedNode != null) added.Add("Marked " + tree.SelectedNode.Text); };
            okButton.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };

            // what the dialog remembers from the last time: the group, and the item in it. Put back once the window exists (a list view ignores a selection made before its handle is created), and read
            // before the tree takes the focus and selects its first node by itself
            var rememberedGroup = RememberedGroup;
            var rememberedItem = RememberedItem;
            var rememberedExtra = RememberedExtra;
            Action restore = () =>
            {
                if (rememberedExtra.Length > 0) extraList.SelectedItem = rememberedExtra;
                var node = rememberedGroup.Length > 0 ? tree.Nodes.Cast<TreeNode>().FirstOrDefault(n => n.Text == rememberedGroup) : null;
                if (node == null) return;
                tree.SelectedNode = node;
                foreach (ListViewItem row in list.Items) if (row.Text == rememberedItem) { row.Selected = true; row.Focused = true; row.EnsureVisible(); }
            };
            bool shown = false, armed = RestoreDelayMs > 0;
            Shown += (_, _) => { restore(); shown = true; };
            tree.AfterSelect += (_, e) =>
            {
                if (!armed || !shown || e.Action != TreeViewAction.Unknown) return;
                armed = false;   // once: the first selection a program makes is undone a moment later
                var timer = new System.Windows.Forms.Timer { Interval = RestoreDelayMs };
                timer.Tick += (__, ___) => { timer.Stop(); timer.Dispose(); restore(); try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "remember-tabs.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " the dialog undid the selection of a program and restored its remembered one\n"); } catch { /* a sample's log */ } };
                timer.Start();
            };
        }

        private void ShowExtras() => extraLabel.Visible = extraList.Visible = modeBox.SelectedIndex == 0;

        private void FillList()
        {
            var before = list.SelectedItems.Count > 0 ? list.SelectedItems[0].Text : "";
            list.BeginUpdate();
            list.Items.Clear();
            if (tree.SelectedNode != null && Data.TryGetValue(tree.SelectedNode.Text, out var items))
                foreach (var name in items) list.Items.Add(name);
            list.EndUpdate();
            // a refill keeps the selected row when the new list has an item with that text (both groups have "Shared")
            foreach (ListViewItem row in list.Items) if (before.Length > 0 && row.Text == before) { row.Selected = true; break; }
        }

        /// <summary>Add: acts on the selected list row; a changed Rename text renames that row first. A small dialog says which item it was.</summary>
        private void AddSelected()
        {
            if (list.SelectedItems.Count == 0 || tree.SelectedNode == null) return;
            var row = list.SelectedItems[0];
            var newName = renameBox.Text.Trim();
            if (newName.Length > 0 && newName != row.Text && Data.TryGetValue(tree.SelectedNode.Text, out var items))
            {
                var at = items.IndexOf(row.Text);
                if (at >= 0) items[at] = newName;
                row.Text = newName;
                RememberedItem = newName;
            }
            added.Add("Added " + tree.SelectedNode.Text + "/" + row.Text);
            MessageBox.Show(this, row.Text + " was added.", "Added " + row.Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    /// <summary>DRAWREMEMBERTABS: a dialog with a tab control: page Main has a list box Pick (A, B, C), page More a list box Extras (X1, X2, X3); both remember their selection. <b>Add</b> acts on Pick.</summary>
    public class RememberTabsDialog : Form
    {
        internal static string RememberedPick = "", RememberedMore = "";
        private readonly ListBox pick = new() { Name = "pickList", AccessibleName = "Pick" };
        private readonly ListBox more = new() { Name = "moreList", AccessibleName = "More items" };
        private readonly Button addButton = new() { Name = "addButton", Text = "&Add" };
        private readonly Button okButton = new() { Name = "okButton", Text = "OK" };
        private readonly Button cancelButton = new() { Name = "cancelButton", Text = "Cancel", DialogResult = DialogResult.Cancel };
        public string Added { get; private set; } = "";

        public RememberTabsDialog()
        {
            Text = "Remember tabs";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(300, 230);
            AcceptButton = okButton; CancelButton = cancelButton;
            var tabs = new TabControl { Name = "tabs", Location = new Point(12, 12), Size = new Size(276, 150) };
            var main = new TabPage("Main") { Name = "mainPage" };
            var extra = new TabPage("More") { Name = "morePage" };
            pick.Location = new Point(12, 12); pick.Size = new Size(120, 80); pick.Items.AddRange(new object[] { "A", "B", "C" });
            more.Location = new Point(12, 12); more.Size = new Size(120, 80); more.Items.AddRange(new object[] { "X1", "X2", "X3" });
            main.Controls.Add(pick); extra.Controls.Add(more);
            tabs.TabPages.Add(main); tabs.TabPages.Add(extra);
            addButton.Location = new Point(12, 180); addButton.Size = new Size(75, 27);
            okButton.Location = new Point(132, 180); okButton.Size = new Size(75, 27);
            cancelButton.Location = new Point(213, 180); cancelButton.Size = new Size(75, 27);
            Controls.AddRange(new Control[] { tabs, addButton, okButton, cancelButton });
            if (RememberedPick.Length > 0) pick.SelectedItem = RememberedPick;
            if (RememberedMore.Length > 0) more.SelectedItem = RememberedMore;
            pick.SelectedIndexChanged += (_, _) => { if (pick.SelectedItem != null) RememberedPick = (string)pick.SelectedItem; };
            more.SelectedIndexChanged += (_, _) => { if (more.SelectedItem != null) RememberedMore = (string)more.SelectedItem; };
            tabs.SelectedIndexChanged += (_, _) => Log("tab shown: " + tabs.SelectedTab?.Text);
            addButton.Click += (_, _) => { if (pick.SelectedItem != null) Added = "Picked " + pick.SelectedItem + " " + (more.SelectedItem ?? "-"); };
            okButton.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
        }

        /// <summary>The tab switches of this dialog, appended to a file (what a replay that must not switch pages leaves out).</summary>
        private static void Log(string line)
        {
            try { File.AppendAllText(Path.Combine(Path.GetTempPath(), "remember-tabs.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + "\n"); } catch { /* a sample's log */ }
        }
    }

    /// <summary>DRAWREMEMBERPAGES: a tab control that REMEMBERS its page. Page Overview holds a title box; page Details holds a list view of rows and a Rename box that shows the selected row's name. <b>Add</b> (outside the tabs)
    /// renames the selected row when the box was changed and asks for a TEXT "Renamed &lt;row&gt;". The remembered row is the one on page Details.</summary>
    public class RememberPagesDialog : Form
    {
        internal static int RememberedPage = 0;
        internal static string RememberedRow = "";
        internal static List<string> Rows = FreshRows();
        internal static List<string> FreshRows() => new() { "R1", "R2", "R3" };

        private readonly TabControl tabs = new() { Name = "pageTabs" };
        private readonly TextBox titleBox = new() { Name = "titleBox", AccessibleName = "Title" };
        private readonly ListView list = new() { Name = "rowList", AccessibleName = "Rows", View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
        private readonly TextBox renameBox = new() { Name = "pageRename", AccessibleName = "Row name" };
        private readonly Button addButton = new() { Name = "addButton", Text = "&Add" };
        private readonly Button okButton = new() { Name = "okButton", Text = "OK" };
        private readonly Button cancelButton = new() { Name = "cancelButton", Text = "Cancel", DialogResult = DialogResult.Cancel };
        public string Added { get; private set; } = "";

        public RememberPagesDialog()
        {
            Text = "Remember pages";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(320, 270);
            AcceptButton = okButton; CancelButton = cancelButton;
            tabs.Location = new Point(12, 12); tabs.Size = new Size(296, 200);
            var one = new TabPage("Overview") { Name = "overviewPage" };
            var two = new TabPage("Details") { Name = "detailsPage" };
            one.Controls.Add(new Label { Name = "titleLabel", Text = "Title:", AutoSize = true, Location = new Point(12, 16) });
            titleBox.Location = new Point(70, 12); titleBox.Size = new Size(150, 23); one.Controls.Add(titleBox);
            two.Controls.Add(new Label { Name = "rowsLabel", Text = "Rows:", AutoSize = true, Location = new Point(12, 8) });
            list.Location = new Point(12, 28); list.Size = new Size(160, 100); list.Columns.Add("Row", 130); two.Controls.Add(list);
            two.Controls.Add(new Label { Name = "nameLabel", Text = "Row name:", AutoSize = true, Location = new Point(12, 140) });
            renameBox.Location = new Point(80, 136); renameBox.Size = new Size(120, 23); two.Controls.Add(renameBox);
            tabs.TabPages.Add(one); tabs.TabPages.Add(two);
            addButton.Location = new Point(12, 226); addButton.Size = new Size(75, 27);
            okButton.Location = new Point(152, 226); okButton.Size = new Size(75, 27);
            cancelButton.Location = new Point(233, 226); cancelButton.Size = new Size(75, 27);
            Controls.AddRange(new Control[] { tabs, addButton, okButton, cancelButton });
            Fill();
            tabs.SelectedIndex = RememberedPage;
            tabs.SelectedIndexChanged += (_, _) => RememberedPage = tabs.SelectedIndex;
            list.SelectedIndexChanged += (_, _) => { if (list.SelectedItems.Count > 0) { RememberedRow = list.SelectedItems[0].Text; renameBox.Text = RememberedRow; } };
            addButton.Click += (_, _) => AddRow();
            okButton.Click += (_, _) => { DialogResult = DialogResult.OK; Close(); };
            var row = RememberedRow;
            Shown += (_, _) => { foreach (ListViewItem r in list.Items) if (r.Text == row) { r.Selected = true; r.Focused = true; } };
        }

        private void Fill() { list.Items.Clear(); foreach (var r in Rows) list.Items.Add(r); }

        private void AddRow()
        {
            if (list.SelectedItems.Count == 0) return;
            var row = list.SelectedItems[0];
            var name = renameBox.Text.Trim();
            var old = row.Text;
            if (name.Length > 0 && name != row.Text) { var at = Rows.IndexOf(row.Text); if (at >= 0) Rows[at] = name; row.Text = name; RememberedRow = name; }
            Added = "Renamed " + old + " to " + row.Text;
        }
    }

    public class RememberCommands
    {
        [CommandMethod("DRAWREMEMBER")]
        public void DrawRemember()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            using var dialog = new RememberDialog();
            if (Application.ShowModalDialog(dialog) != DialogResult.OK) return;
            if (dialog.Added.Count == 0) { doc.Editor.WriteMessage("\nNothing added."); return; }
            Draw(doc, dialog.Added);
            doc.Editor.WriteMessage("\n" + dialog.Added.Count + " item(s): " + string.Join(", ", dialog.Added));
        }

        [CommandMethod("DRAWREMEMBERTABS")]
        public void DrawRememberTabs()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            using var dialog = new RememberTabsDialog();
            if (Application.ShowModalDialog(dialog) != DialogResult.OK) return;
            if (dialog.Added.Length == 0) { doc.Editor.WriteMessage("\nNothing added."); return; }
            Draw(doc, new[] { dialog.Added });
            doc.Editor.WriteMessage("\n" + dialog.Added);
        }

        private static void Draw(Autodesk.AutoCAD.ApplicationServices.Document doc, IReadOnlyList<string> texts)
        {
            using (doc.LockDocument())
            using (var tr = doc.Database.TransactionManager.StartTransaction())
            {
                var blockTable = (BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead);
                var modelSpace = (BlockTableRecord)tr.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                for (int i = 0; i < texts.Count; i++)
                {
                    var text = new DBText { TextString = texts[i], Position = new Point3d(0, -i * 5, 0), Height = 2.5 };
                    modelSpace.AppendEntity(text);
                    tr.AddNewlyCreatedDBObject(text, true);
                }
                tr.Commit();
            }
        }

        /// <summary>Removes an item from the data (the name is asked for; Enter = A2): the dialog no longer has it.</summary>
        [CommandMethod("DRAWREMEMBERDROP")]
        public void Drop()
        {
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;
            var answer = ed.GetString(new Autodesk.AutoCAD.EditorInput.PromptStringOptions("\nItem to remove <A2>: ") { AllowSpaces = false });
            var name = answer.Status == Autodesk.AutoCAD.EditorInput.PromptStatus.OK && answer.StringResult.Trim().Length > 0 ? answer.StringResult.Trim() : "A2";
            foreach (var items in RememberDialog.Data.Values) items.Remove(name);
            ed.WriteMessage("\nRemoved " + name + " from the data.");
        }

        /// <summary>Removes the LAST row with a name (Enter = Dup): two rows with the same text, the second gone.</summary>
        [CommandMethod("DRAWREMEMBERDROPLAST")]
        public void DropLast()
        {
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;
            var answer = ed.GetString(new Autodesk.AutoCAD.EditorInput.PromptStringOptions("\nLast row to remove <Dup>: ") { AllowSpaces = false });
            var name = answer.Status == Autodesk.AutoCAD.EditorInput.PromptStatus.OK && answer.StringResult.Trim().Length > 0 ? answer.StringResult.Trim() : "Dup";
            foreach (var items in RememberDialog.Data.Values) { var at = items.LastIndexOf(name); if (at >= 0) items.RemoveAt(at); }
            ed.WriteMessage("\nRemoved the last " + name + " from the data.");
        }

        /// <summary>Sets the delay (ms) after which the dialog puts its remembered selection back (0 = at once).</summary>
        [CommandMethod("DRAWREMEMBERDELAY")]
        public void Delay()
        {
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;
            var answer = ed.GetInteger(new Autodesk.AutoCAD.EditorInput.PromptIntegerOptions("\nDelay in ms <0>: ") { AllowNone = true, LowerLimit = 0, UpperLimit = 5000 });
            RememberDialog.RestoreDelayMs = answer.Status == Autodesk.AutoCAD.EditorInput.PromptStatus.OK ? answer.Value : 0;
            ed.WriteMessage("\nThe dialog restores its selection " + RememberDialog.RestoreDelayMs + " ms after it shows.");
        }

        [CommandMethod("DRAWREMEMBERPAGES")]
        public void DrawRememberPages()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            using var dialog = new RememberPagesDialog();
            if (Application.ShowModalDialog(dialog) != DialogResult.OK) return;
            if (dialog.Added.Length == 0) { doc.Editor.WriteMessage("\nNothing added."); return; }
            Draw(doc, new[] { dialog.Added });
            doc.Editor.WriteMessage("\n" + dialog.Added);
        }

        /// <summary>Restores the data and forgets everything the dialogs remember.</summary>
        [CommandMethod("DRAWREMEMBERRESET")]
        public void Reset()
        {
            RememberDialog.Data.Clear();
            foreach (var kv in RememberDialog.Fresh()) RememberDialog.Data[kv.Key] = kv.Value;
            RememberDialog.RememberedGroup = ""; RememberDialog.RememberedItem = ""; RememberDialog.RememberedExtra = "";
            RememberDialog.RememberedNote = ""; RememberDialog.RememberedMode = 0; RememberDialog.RememberedLock = false;
            RememberTabsDialog.RememberedPick = ""; RememberTabsDialog.RememberedMore = "";
            RememberPagesDialog.RememberedPage = 0; RememberPagesDialog.RememberedRow = ""; RememberPagesDialog.Rows = RememberPagesDialog.FreshRows(); RememberDialog.RestoreDelayMs = 0;
            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nData restored, selections forgotten.");
        }
    }
}
