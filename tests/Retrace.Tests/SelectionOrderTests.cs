using Retrace.Core;

namespace Retrace.Tests;

/// <summary>The order of a segment as far as the recorded `state` selections go (<see cref="SelectionOrder"/>, which DialogAutoFiller asks at every Seek tick), the first look's bounds and the "missing" flag of a list view's resolve.</summary>
public class SelectionOrderTests
{
    static FieldChange Sel(string key, string kind, string value, string tab = "") => new(key, key, kind, "", value, tab);
    static FieldChange Change(string key, string kind, string after, string tab = "") => new(key, key, kind, "", after, tab);

    /// <summary>A dialog as the Seek tick sees it: pages (a selection is lookable only on the page showing), the live value of each selection, a recorded change that is applied only through <see cref="Seek"/>.</summary>
    sealed class FakeDialog
    {
        public string Page = "1";
        public Dictionary<string, string> Live = new();
        public Dictionary<string, string> PageOf = new();
        public List<string> Log = new();
        public Func<int, Action?>? AtTick;   // the dialog's own doing at a tick (sets its remembered selection a moment after it shows)
        public int TickNo;
        public bool ChangesApplied;
        public string? EditedRow;   // the row that was selected when the recorded edit was made

        public IEnumerable<int> Lookable(IReadOnlyList<FieldChange> sel) => Enumerable.Range(0, sel.Count).Where(i => PageOf.GetValueOrDefault(sel[i].Key, "") is "" || PageOf[sel[i].Key] == Page);

        /// <summary>One Seek tick: the first look through the driver, then the recorded change when the driver allows it (what DialogAutoFiller.Seek does).</summary>
        public void Seek(SelectionOrder order, IReadOnlyList<FieldChange> sel, Action changes, string switchTo = "")
        {
            TickNo++;
            AtTick?.Invoke(TickNo)?.Invoke();
            var now = order.LookNow(Lookable(sel));
            if (now.Count > 0)
            {
                var set = new HashSet<int>();
                foreach (var i in now)
                    if (DialogState.Decide(true, true, Live[sel[i].Key] == sel[i].After) == DialogState.PutBackKind.Set) { Live[sel[i].Key] = sel[i].After; Log.Add("put " + sel[i].Key + " tick " + TickNo); set.Add(i); }
                if (!order.Looked(now, set)) return;
            }
            if (!ChangesApplied) { if (switchTo.Length > 0) Page = switchTo; changes(); ChangesApplied = true; Log.Add("changes tick " + TickNo); }
        }
    }

    [Fact]
    public void The_changes_wait_for_the_first_look_and_its_read_back()
    {
        var sel = new List<FieldChange> { Sel("row", "list", "A2") };
        var d = new FakeDialog { Live = { ["row"] = "B3" } };
        var order = new SelectionOrder(sel, new List<FieldChange>());
        d.Seek(order, sel, () => d.EditedRow = d.Live["row"]);
        Assert.False(d.ChangesApplied);                         // something was set: the changes wait a tick
        d.Seek(order, sel, () => d.EditedRow = d.Live["row"]);  // read back: right, so the changes go now
        Assert.True(d.ChangesApplied);
        Assert.Equal("A2", d.EditedRow);                        // the edit was made in the selected row, not the remembered one
        Assert.Equal(new[] { "put row tick 1", "changes tick 2" }, d.Log);
    }

    [Fact]
    public void A_list_that_refills_a_moment_after_its_tree_was_set_is_looked_at_again()
    {
        // tree B and list "Shared" are in `state`; the dialog remembers tree A, whose list also has "Shared". The tree is set at tick 1; the list still shows A's rows
        // then (it refills at tick 2, to nothing selected). Judged at tick 1 alone the list would be "right" and never looked at again before the changes.
        var sel = new List<FieldChange> { Sel("tree", "tree", "B"), Sel("list", "list", "Shared") };
        var d = new FakeDialog { Live = { ["tree"] = "A", ["list"] = "Shared" } };
        d.AtTick = t => t == 2 ? () => d.Live["list"] = "" : null;
        var order = new SelectionOrder(sel, new List<FieldChange>());
        void Tick() => d.Seek(order, sel, () => d.EditedRow = d.Live["list"]);
        Tick();                                  // tree set; the list looks right but is not settled at a tick at which something was set
        Assert.False(d.ChangesApplied);
        Tick();                                  // the list has refilled: it is set now
        Assert.False(d.ChangesApplied);
        Tick();                                  // read back: both right
        Assert.True(d.ChangesApplied);
        Assert.Equal("Shared", d.EditedRow);
        Assert.Equal(new[] { "put tree tick 1", "put list tick 2", "changes tick 3" }, d.Log);
    }

    [Fact]
    public void A_selection_that_cannot_be_set_yet_is_looked_at_again_a_bounded_number_of_times()
    {
        // the filler passes a selection whose item is not there yet as "set" (looked at again): the driver gives it MaxReadBacks looks, then lets the changes go
        var sel = new List<FieldChange> { Sel("list", "list", "A2") };
        var order = new SelectionOrder(sel, new List<FieldChange>());
        for (int i = 1; i <= SelectionOrder.MaxReadBacks; i++)
        {
            Assert.Equal(new[] { 0 }, order.LookNow(new[] { 0 }));
            Assert.False(order.Looked(new[] { 0 }, new[] { 0 }));
        }
        Assert.Empty(order.LookNow(new[] { 0 }));
        Assert.True(order.FirstLookComplete(new[] { 0 }));
    }

    [Fact]
    public void A_selection_that_is_right_costs_no_tick()
    {
        var sel = new List<FieldChange> { Sel("row", "list", "A2") };
        var d = new FakeDialog { Live = { ["row"] = "A2" } };
        d.Seek(new SelectionOrder(sel, new List<FieldChange>()), sel, () => { });
        Assert.True(d.ChangesApplied);
        Assert.Equal(new[] { "changes tick 1" }, d.Log);
    }

    [Fact]
    public void A_dialog_that_sets_its_own_selection_after_it_shows_is_read_back_and_put_back_again()
    {
        var sel = new List<FieldChange> { Sel("row", "list", "A2") };
        var d = new FakeDialog { Live = { ["row"] = "B3" } };
        d.AtTick = t => t == 2 ? () => d.Live["row"] = "B1" : null;   // the dialog restores its remembered selection a moment later
        var order = new SelectionOrder(sel, new List<FieldChange>());
        for (int i = 0; i < 4 && !d.ChangesApplied; i++) d.Seek(order, sel, () => d.EditedRow = d.Live["row"]);
        Assert.Equal("A2", d.EditedRow);
        Assert.Equal(new[] { "put row tick 1", "put row tick 2", "changes tick 3" }, d.Log);
    }

    [Fact]
    public void A_selection_that_does_not_stay_is_read_back_a_bounded_number_of_times()
    {
        var sel = new List<FieldChange> { Sel("row", "list", "A2") };
        var d = new FakeDialog { Live = { ["row"] = "B3" } };
        d.AtTick = t => () => d.Live["row"] = "B3";   // undone at every tick
        var order = new SelectionOrder(sel, new List<FieldChange>());
        for (int i = 0; i < 10 && !d.ChangesApplied; i++) d.Seek(order, sel, () => { });
        Assert.True(d.ChangesApplied);                                    // the replay goes on; the look before the press decides
        Assert.Equal(SelectionOrder.MaxReadBacks, d.Log.Count(l => l.StartsWith("put")));
    }

    [Fact]
    public void A_selection_on_a_page_that_is_not_showing_is_looked_at_when_its_page_shows_before_the_values_there_are_applied()
    {
        // the dialog opens on page 1; the selection and the edit are on page 2; the recorded change switches to page 2 (the replay shows pages for recorded values only)
        var sel = new List<FieldChange> { Sel("row", "list", "A2", "Two") };
        var d = new FakeDialog { Page = "One", Live = { ["row"] = "B3" }, PageOf = { ["row"] = "Two" } };
        var order = new SelectionOrder(sel, new List<FieldChange>());
        d.Seek(order, sel, () => { });                                    // page One: the selection is not lookable, nothing is put back, nothing is shown for it
        Assert.Equal("B3", d.Live["row"]);
        d.ChangesApplied = false; d.Log.Clear();
        d.Page = "Two";                                                   // the replay shows page Two for the recorded value
        d.Seek(order, sel, () => d.EditedRow = d.Live["row"]);            // first look at once on the page now showing: put back
        d.Seek(order, sel, () => d.EditedRow = d.Live["row"]);
        Assert.Equal("A2", d.EditedRow);
    }

    [Fact]
    public void Nothing_is_looked_at_for_a_control_that_is_not_there()
    {
        var order = new SelectionOrder(new List<FieldChange> { Sel("row", "list", "A2") }, new List<FieldChange>());
        Assert.Empty(order.LookNow(Array.Empty<int>()));
        Assert.True(order.FirstLookComplete(Array.Empty<int>()));
    }

    [Fact]
    public void With_a_recorded_tree_change_the_lists_are_not_looked_at_before_the_changes()
    {
        var tree = Sel("t", "tree", "B");
        var listView = Sel("lv", "listview", "Shared");
        var box = Sel("lb", "list", "X");
        var changes = new List<FieldChange> { Change("t", "tree", "A") };
        var sel = new List<FieldChange> { listView, box };
        var order = new SelectionOrder(sel, changes);
        Assert.Empty(order.LookNow(new[] { 0, 1 }));                                      // both lists wait for the press
        Assert.Equal(new[] { 0 }, new SelectionOrder(new List<FieldChange> { listView }, new List<FieldChange>()).LookNow(new[] { 0 }));   // no tree change: looked at first
        // a list view change ranks before a list box
        Assert.False(DialogState.FirstLookAllowed(box, new List<FieldChange> { Change("lv2", "listview", "A") }));
        Assert.True(DialogState.FirstLookAllowed(listView, new List<FieldChange> { Change("lb2", "list", "A") }));
        Assert.True(DialogState.FirstLookAllowed(tree, changes));
        Assert.True(DialogState.FirstLookAllowed(listView, new List<FieldChange> { Change("e", "edit", "x") }));
    }

    [Fact]
    public void A_key_in_both_the_changes_and_state_is_found_and_the_change_wins()
    {
        var state = new List<FieldChange> { Sel("k", "tree", "A"), Sel("o", "tree", "B") };
        var changes = new List<FieldChange> { Change("k", "tree", "C") };
        Assert.Equal(new[] { "k" }, DialogState.Conflicts(state, changes));
        Assert.Equal(new[] { "o" }, DialogState.Selections(state, changes).Select(c => c.Key));
    }

    // ---- an item that is missing by occurrence or a blank row is "missing", not a failure to set it ------------------------------

    [Fact]
    public void A_list_view_item_missing_by_text_occurrence_or_blank_row_says_so_without_words()
    {
        var texts = new[] { "A", "B", "A" };
        Assert.Equal(-1, ListViewRows.Resolve(texts, "Z", 1, -1, out _, out var noText));
        Assert.True(noText);
        Assert.Equal(-1, ListViewRows.Resolve(new[] { "A", "B" }, "A", 2, -1, out var why, out var fewer));   // "only 1 row ..., the recording used the 2nd"
        Assert.True(fewer); Assert.NotNull(why);
        Assert.Equal(-1, ListViewRows.Resolve(texts, "", 1, 5, out _, out var noBlank));
        Assert.True(noBlank);
        Assert.Equal(2, ListViewRows.Resolve(texts, "A", 2, -1, out _, out var found));
        Assert.False(found);
        // the plan of a selection: missing = an item is not there; a blank item with no row (written by hand) is another failure
        Assert.Null(ListSelection.Plan(new[] { "A" }, new[] { new ListItem("A", 1, 2) }, out _, null, out var m1));
        Assert.True(m1);
        Assert.Null(ListSelection.Plan(new[] { "A" }, new[] { new ListItem("", -1, 1) }, out _, null, out var m2));
        Assert.False(m2);
        Assert.NotNull(ListSelection.Plan(new[] { "A", "A" }, new[] { new ListItem("A", 1, 2) }, out _, null, out var m3));
        Assert.False(m3);
    }
}
