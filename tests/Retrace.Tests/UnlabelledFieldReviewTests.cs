using System.Text.Json;
using Retrace.Core;
using Retrace.Engine.Recordings;

namespace Retrace.Tests;

/// <summary>The second round on fields told by place: the page is part of the identity, places scaled by the pages' sizes, an ambiguous place is no match, places only decide for a dialog that makes boxes again, the order with
/// partial data, what the filler counts as a box made or destroyed, a gone box is no change, steps.md of an old recording. Synthetic data only.</summary>
public class UnlabelledFieldReviewTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("retrace-test-unlabelled").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static FieldPlace P(int x, int y, int w = 40, int h = 12) => new(x, y, w, h);
    static FieldPlace PageP(int x, int y, int ax, int ay) => new(x, y, 40, 12, false, 200, 100, true, ax, ay);

    // ---- M1: two pages of one template ----------------------------------------------------------------------------------

    static List<DialogField> TwoPanes(string a, string b, long wa = 11, long wb = 12) =>
        DialogFieldsCore.BuildMapped(new List<RawControl>
        {
            new(1001, "#1001", "edit", a, Place: PageP(10, 10, 5, 5)),
            new(1001, "#1001", "edit", b, Place: PageP(10, 10, 215, 5)),
        }).Select((x, i) => x.Field with { Window = i == 0 ? wa : wb }).ToList();

    [Fact]
    public void Two_pages_of_one_template_are_two_identities_and_the_tracker_keeps_both_changes()
    {
        var t = new FieldTracker();
        t.Observe(TwoPanes("1", "2"));
        t.Observe(TwoPanes("5", "2"));
        t.Observe(TwoPanes("5", "7"));
        var ch = t.Changes();
        Assert.Equal(2, ch.Count);
        Assert.Contains(ch, c => c.Before == "1" && c.After == "5" && c.Place!.Value.AX == 5);
        Assert.Contains(ch, c => c.Before == "2" && c.After == "7" && c.Place!.Value.AX == 215);
        Assert.Equal(2, t.State(ch.Where(c => false).ToList()).Count);   // no duplicates in `state`
    }

    [Fact]
    public void Two_fields_with_one_identity_keep_the_count_identity_and_get_no_place()
    {
        // the same page place, no page told apart: a collision never merges two boxes
        var f = DialogFieldsCore.Build(new List<RawControl>
        {
            new(1001, "#1001", "edit", "1", Place: P(10, 10)), new(1001, "#1001", "edit", "2", Place: P(10, 10)),
        });
        Assert.All(f, x => Assert.Null(x.Place));
        Assert.Equal(new[] { "label:#1001#1", "label:#1001#2" }, f.Select(x => x.Key));
        var t = new FieldTracker();
        t.Observe(f);
        t.Observe(f.Select((x, i) => x with { Value = i == 0 ? "9" : "8", Window = i + 1 }).ToList());
        Assert.Equal(2, t.Changes().Count);
    }

    [Fact]
    public void The_matcher_takes_each_value_to_its_own_pane()
    {
        var rec = new[]
        {
            new FieldChange("label:#1001#2", "#1001", "edit", "2", "7", "", null, PageP(10, 10, 215, 5), 3),
            new FieldChange("label:#1001#1", "#1001", "edit", "1", "5", "", null, PageP(10, 10, 5, 5), 5),
        };
        var live = new List<LiveField>
        {
            new("label:#1001#1", "#1001", "edit", "", PageP(10, 10, 5, 5)), new("label:#1001#2", "#1001", "edit", "", PageP(10, 10, 215, 5)),
        };
        Assert.Equal(new[] { 1, 0 }, FillMatcher.Match(rec, live));
    }

    [Fact]
    public void Rows_are_counted_per_pane_in_the_words()
    {
        var a = new FieldChange("label:#1001#1", "#1001", "edit", "1", "5", "", null, PageP(10, 10, 5, 5));
        var b = new FieldChange("label:#1001#2", "#1001", "edit", "2", "7", "", null, PageP(10, 40, 215, 5));
        var named = FieldWords.Apply(new[] { a, b }, null);
        Assert.Equal("the field in row 1 of the 1st pane", named[0].Words);
        Assert.Equal("the field in row 1 of the 2nd pane", named[1].Words);   // its own pane's first row, not the second row of one page
    }

    [Fact]
    public void The_page_place_goes_into_json_and_comes_back()
    {
        var d = new Dictionary<string, object?>();
        FieldPlace.Write(d, PageP(10, 12, 215, 5));
        var json = JsonSerializer.Serialize(d);
        Assert.Equal("""{"place":[10,12,40,12],"page":[200,100],"pageAt":[215,5]}""", json);
        Assert.Equal(PageP(10, 12, 215, 5), FieldPlace.FromJson(JsonDocument.Parse(json).RootElement));
        Assert.Equal(P(1, 2, 3, 4), FieldPlace.FromJson(JsonDocument.Parse("""{"place":[1,2,3,4]}""").RootElement));   // an older recording: no page size, no page place
    }

    // ---- two live boxes within tolerance --------------------------------------------------------------------------------

    [Fact]
    public void Two_live_boxes_that_fit_equally_well_are_no_match()
    {
        var rec = new[] { new FieldChange("label:#203#2", "#203", "edit", "1", "2", "", null, P(60, 50)) };
        var live = new List<LiveField> { new("a", "#203", "edit", "", P(60, 50)), new("b", "#203", "edit", "", P(61, 50)) };
        Assert.Equal(-1, FillMatcher.Match(rec, live)[0]);
        var clear = new List<LiveField> { new("a", "#203", "edit", "", P(60, 50)), new("b", "#203", "edit", "", P(62, 52)) };
        Assert.Equal(0, FillMatcher.Match(rec, clear)[0]);   // 4 apart: clearly nearer
    }

    // ---- S3: scaled places ----------------------------------------------------------------------------------------------

    static FieldPlace Scaled(int x, int y, int pw, int ph, double s) => new((int)Math.Round(x * s), (int)Math.Round(y * s), (int)Math.Round(60 * s), (int)Math.Round(12 * s), false, (int)Math.Round(pw * s), (int)Math.Round(ph * s));

    [Fact]
    public void The_size_of_a_box_must_agree_too()
    {
        var rec = new[] { new FieldChange("label:#203#1", "#203", "edit", "", "v", "", null, new FieldPlace(10, 10, 40, 12)) };
        var live = new List<LiveField> { new("a", "#203", "edit", "", new FieldPlace(10, 10, 90, 12)) };
        Assert.Equal(-1, FillMatcher.Match(rec, live)[0]);
    }

    // ---- S4: places decide only for a dialog that makes boxes again -----------------------------------------------------

    [Fact]
    public void No_box_at_the_place_falls_back_to_the_count_when_nothing_was_made_again_and_never_when_something_was()
    {
        var rec = new[] { new FieldChange("tab:A|label:#203#2", "#203", "edit", "", "v", "A", null, P(60, 24)) };
        var live = new List<LiveField> { new("tab:A|label:#203#1", "#203", "edit", "A", P(60, 6)), new("tab:A|label:#203#2", "#203", "edit", "A", P(60, 60)) };   // the dialog was resized: the box moved
        var fell = new List<int>();
        Assert.Equal(1, FillMatcher.Match(rec, live, false, fell)[0]);   // 0.6.24: by count
        Assert.Equal(new[] { 0 }, fell);
        Assert.Equal(-1, FillMatcher.Match(rec, live, true)[0]);         // the recording saw boxes made or destroyed: never the n-th
    }

    [Fact]
    public void The_rebuilt_flag_is_read_from_the_events_of_the_step()
    {
        var steps = Plan.Build(new[]
        {
            """{"type":"modal_enter","n":1,"title":"Part"}""",
            """{"type":"dialog_click","for":1,"button":"Add","id":2,"index":1,"read":1,"fields":[]}""",
            """{"type":"dialog_values","for":1,"read":1,"closedWith":"ok","fields":[],"rebuilt":true}""",
        }.Select(l => JsonDocument.Parse(l).RootElement.Clone()));
        var d = steps.Single(s => s.Kind == "dialog");
        Assert.True(d.Rebuilt);
        Assert.All(DialogSegments.Of(d, true), g => Assert.True(g.Rebuilt));
        var plain = Plan.Build(new[] { """{"type":"modal_enter","n":1,"title":"Part"}""", """{"type":"dialog_values","for":1,"read":1,"closedWith":"ok","fields":[]}""" }.Select(l => JsonDocument.Parse(l).RootElement.Clone()));
        Assert.False(plain.Single(s => s.Kind == "dialog").Rebuilt);
    }

    [Fact]
    public void The_tracker_flags_a_box_made_again_or_destroyed_but_not_one_on_another_tab()
    {
        var alive = new HashSet<long> { 1, 2, 3 };
        var t = new FieldTracker { Alive = h => alive.Contains(h) };
        DialogField F(string key, string v, long w, int y) => new(key, "#203", "edit", v, "", null, P(10, y), w);
        t.Observe(new[] { F("label:#203#1", "a", 1, 10), F("label:#203#2", "b", 2, 30) });
        t.Observe(new[] { F("label:#203#1", "a", 1, 10) });   // the second is not in the read: its window is still there (another tab)
        Assert.False(t.Rebuilt);
        alive.Remove(2);
        t.Observe(new[] { F("label:#203#1", "a", 1, 10) });   // now it is gone
        Assert.True(t.Rebuilt);
        Assert.All(t.Changes(), c => Assert.True(c.Rebuilt));
        var t2 = new FieldTracker { Alive = h => true };
        t2.Observe(new[] { F("label:#203#1", "a", 1, 10) });
        t2.Observe(new[] { F("label:#203#1", "a", 9, 10) });   // made again
        Assert.True(t2.Rebuilt);
    }

    // ---- small 1: a change to a box that is gone is not written ----------------------------------------------------------

    // ---- small 2: state and changes are paired by identity -----------------------------------------------------------------

    [Fact]
    public void State_and_changes_are_one_box_by_identity_not_by_key()
    {
        var change = new FieldChange("label:#203#4", "#203", "edit", "1", "2", "", null, P(60, 50));
        var sameBoxOtherCount = new FieldChange("label:#203#5", "#203", "edit", "", "2", "", null, P(60, 50));
        var otherBoxSameKey = new FieldChange("label:#203#4", "#203", "edit", "", "9", "", null, P(130, 50));
        Assert.Equal(new[] { "label:#203#5" }, DialogState.Conflicts(new[] { sameBoxOtherCount, otherBoxSameKey }, new[] { change }));
        Assert.Single(DialogState.Others(new[] { sameBoxOtherCount, otherBoxSameKey }, new[] { change }));
    }

    // ---- S5: partial orders ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_value_without_an_order_keeps_its_place_among_its_neighbours()
    {
        FieldChange V(string key, int order) => new(key, key, "edit", "", "1", Order: order);
        var values = new[] { V("a", 9), V("b", 0), V("c", 2), V("d", 0), V("e", 5) };
        Assert.Equal(new[] { "c", "b", "e", "d", "a" }, FieldWords.Prepare(values, null).Select(v => v.Key));
        Assert.Equal(new[] { "a", "b" }, FieldWords.Prepare(new[] { V("a", 3), V("b", 0) }, null).Select(v => v.Key));
    }

    [Fact]
    public void ChangesWith_gives_the_order_of_a_value_that_changed_in_the_read_it_is_given()
    {
        var t = new FieldTracker();
        DialogField F(string v1, string v2) => new("label:#203#1", "#203", "edit", v1, "", null, P(10, 10), 1);
        t.Observe(new[] { F("a", "") });
        t.Observe(new[] { F("a", "") });
        var with = t.ChangesWith(new[] { F("b", "") });
        Assert.True(Assert.Single(with).Order > 0);
        Assert.Empty(t.Changes());
    }

    // ---- S6: what counts as a box made or destroyed ---------------------------------------------------------------------

    [Fact]
    public void Showing_or_hiding_controls_is_a_change_of_the_set_but_no_box_was_made_or_destroyed()
    {
        var s = new FillSettle();
        Func<long, bool> alive = _ => true;
        Assert.Equal(new FillSettle.Seen(false, false), s.Look(10, new long[] { 1, 2, 3 }, alive));
        var seen = s.Look(11, new long[] { 1, 2 }, alive);   // a panel was hidden: its windows are still there
        Assert.True(seen.SetChanged); Assert.False(seen.BoxesChanged);
        seen = s.Look(10, new long[] { 1, 2, 3 }, alive);    // and shown again: the same windows
        Assert.True(seen.SetChanged); Assert.False(seen.BoxesChanged);
        Assert.Equal(0, s.Boxes);
        Assert.False(s.SetAgain(0, false));
    }

    [Fact]
    public void A_made_or_destroyed_box_counts_and_allows_one_more_try_of_a_value_that_does_not_hold()
    {
        var s = new FillSettle();
        var gone = new HashSet<long>();
        Func<long, bool> alive = h => !gone.Contains(h);
        s.Look(10, new long[] { 1, 2, 3 }, alive);
        int atApply = s.Boxes;
        gone.Add(2);
        var seen = s.Look(12, new long[] { 1, 3, 4 }, alive);   // box 2 destroyed, box 4 made
        Assert.True(seen.BoxesChanged);
        Assert.True(s.SetAgain(atApply, false));
        Assert.False(s.SetAgain(atApply, true));
        Assert.False(s.SetAgain(s.Boxes, false));   // a value that went in after the change
    }

    [Fact]
    public void The_filler_showing_a_tab_is_no_change_of_the_dialog()
    {
        var s = new FillSettle();
        Func<long, bool> alive = _ => true;
        s.Look(10, new long[] { 1 }, alive);
        s.TabShown();
        var seen = s.Look(20, new long[] { 1, 5, 6 }, alive);   // the page's controls appear
        Assert.False(seen.SetChanged); Assert.False(seen.BoxesChanged);
        Assert.Equal(0, s.Boxes);
        Assert.Equal(0, s.Changes);
        Assert.False(s.Look(20, new long[] { 1, 5, 6 }, alive).BoxesChanged);   // the set stopped changing: the quiet is over
        Assert.True(s.Look(21, new long[] { 1, 5, 6, 7 }, alive).BoxesChanged);   // a box made after that is one
    }

    [Fact]
    public void The_read_back_waits_for_a_quiet_dialog_for_ten_ticks_at_most()
    {
        var s = new FillSettle();
        Assert.False(s.WaitForQuiet(false));
        for (int i = 0; i < DialogSettle.MaxSettleWaits; i++) Assert.True(s.WaitForQuiet(true));
        Assert.False(s.WaitForQuiet(true));
    }

    // ---- S7: steps.md ---------------------------------------------------------------------------------------------------

    const string Header = """{"type":"header","schema":1,"name":"t","started":"2026-11-06T10:00:00"}""";

    string Script(params string[] lines)
    {
        Directory.CreateDirectory(Path.Combine(_dir, "s"));
        var p = Path.Combine(_dir, "s", "recording.jsonl");
        File.WriteAllLines(p, new[] { Header }.Concat(lines));
        return ScriptWriter.Build(RecordingReader.Load(p), null, _dir, new List<string>());
    }

    static readonly string[] OldList =
    {
        """{"type":"cmd_start","n":2,"t":100,"command":"DRAWLISTS","origin":"typed/other"}""",
        """{"type":"modal_enter","n":3,"t":200,"title":"Lists"}""",
        """{"type":"dialog_pick","n":4,"t":300,"for":3,"kind":"list","label":"#1012","item":"Bolts","row":2}""",
        """{"type":"dialog_values","n":5,"t":400,"for":3,"read":2,"closedWith":"ok","fields":[{"key":"label:#1012#1","label":"#1012","kind":"list","before":"","after":"Bolts"}]}""",
        """{"type":"modal_leave","n":6,"t":500}""",
        """{"type":"cmd_end","n":7,"t":600,"command":"DRAWLISTS"}""",
    };

    [Fact]
    public void Steps_of_a_recording_without_places_keep_the_wording_they_always_had_and_the_pick_still_pairs()
    {
        var md = Script(OldList);
        Assert.DoesNotContain("without a label", md);
        Assert.DoesNotContain("#1012", md);
        Assert.True(md.Contains("Choose `Bolts` in the list"), md);
        Assert.Equal(1, md.Split('\n').Count(l => l.Contains("Bolts")));   // the pick and the value it explains are one line
    }

    [Fact]
    public void Steps_of_a_recording_with_places_use_the_words_beside_the_label_and_the_pick_still_pairs()
    {
        var withPlace = OldList.Select(l => l.Replace("\"after\":\"Bolts\"}", "\"after\":\"Bolts\",\"place\":[10,20,60,40]}")).ToArray();
        var md = Script(withPlace);
        Assert.DoesNotContain("#1012", md);
        Assert.True(md.Contains("Choose `Bolts` in **the list in row 1**"), md);
        var old = Script(OldList);
        Assert.Equal(old.Split('\n').Count(l => l.Contains("Bolts")), md.Split('\n').Count(l => l.Contains("Bolts")));   // the same lines: the pick is not told twice
    }
}
