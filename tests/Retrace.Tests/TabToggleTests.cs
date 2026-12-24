using Retrace.Core;

namespace Retrace.Tests;

public class TabToggleTests
{
    // ---- the wanted state of the tab ----

    [Fact]
    public void A_new_state_wants_the_tab_shown()
    {
        var s = new RetraceTabState();
        Assert.False(s.WantHidden);
        Assert.False(s.UserHidden);
        Assert.False(s.AutoHidden);
    }

    [Fact]
    public void Toggle_hides_then_shows_and_always_activates_the_tab_it_shows()
    {
        var s = new RetraceTabState();
        var a = s.UserToggle(showingNow: true);
        Assert.Equal(TabChange.Hide, a.Change);
        Assert.True(s.WantHidden && s.UserHidden);
        var b = s.UserToggle(showingNow: false);
        Assert.Equal(new TabMove(TabChange.Show, true), b);
        Assert.False(s.WantHidden);
    }

    [Theory]
    [InlineData(true, TabChange.Show)]
    [InlineData(false, TabChange.Hide)]
    public void UserSet_says_what_the_ribbon_does(bool show, TabChange expected)
    {
        var s = new RetraceTabState();
        Assert.Equal(expected, s.UserSet(show).Change);
        Assert.Equal(!show, s.WantHidden);
    }

    // ---- the recording ----

    [Fact]
    public void Recording_start_with_the_setting_on_hides_the_tab_and_stop_shows_it_again()
    {
        var s = new RetraceTabState();
        var hide = s.RecordingStarted(settingOn: true, tabShowing: true, wasActive: true);
        Assert.Equal(new TabMove(TabChange.Hide, true), hide);
        Assert.True(s.WantHidden && s.AutoHidden && !s.UserHidden);
        var show = s.RecordingStopped();
        Assert.Equal(new TabMove(TabChange.Show, true), show);
        Assert.False(s.WantHidden);
    }

    [Fact]
    public void The_tab_is_active_again_after_the_stop_only_when_it_was_active_at_the_start()
    {
        var s = new RetraceTabState();
        Assert.Equal(new TabMove(TabChange.Hide, false), s.RecordingStarted(true, true, wasActive: false));
        Assert.Equal(new TabMove(TabChange.Show, false), s.RecordingStopped());
    }

    [Fact]
    public void Setting_off_changes_nothing_at_start_or_stop()
    {
        var s = new RetraceTabState();
        Assert.Equal(TabMove.None, s.RecordingStarted(false, true, true));
        Assert.False(s.WantHidden);
        Assert.Equal(TabMove.None, s.RecordingStopped());
    }

    [Fact]
    public void A_tab_the_person_hid_before_the_recording_stays_hidden_after_the_stop()
    {
        var s = new RetraceTabState();
        s.UserSet(false);
        Assert.Equal(TabMove.None, s.RecordingStarted(true, tabShowing: false, wasActive: false));
        Assert.True(s.UserHidden && !s.AutoHidden);
        Assert.Equal(TabMove.None, s.RecordingStopped());
        Assert.True(s.WantHidden);
    }

    [Fact]
    public void A_tab_hidden_by_the_user_state_is_not_hidden_again_even_if_the_ribbon_still_shows_it()
    {
        var s = new RetraceTabState();
        s.UserSet(false);
        Assert.Equal(TabMove.None, s.RecordingStarted(true, tabShowing: true, wasActive: false));
        Assert.Equal(TabMove.None, s.RecordingStopped());
        Assert.True(s.UserHidden);
    }

    [Fact]
    public void A_tab_already_hidden_by_the_ribbon_menu_is_left_alone()
    {
        var s = new RetraceTabState();
        Assert.Equal(TabMove.None, s.RecordingStarted(true, tabShowing: false, wasActive: false));
        Assert.False(s.AutoHidden);
        Assert.Equal(TabMove.None, s.RecordingStopped());
        Assert.False(s.WantHidden);
    }

    [Fact]
    public void Showing_the_tab_with_the_button_during_the_recording_stays_shown_after_the_stop()
    {
        var s = new RetraceTabState();
        s.RecordingStarted(true, true, true);
        var shown = s.UserSet(true);
        Assert.Equal(TabChange.Show, shown.Change);
        Assert.False(s.WantHidden);
        Assert.Equal(TabMove.None, s.RecordingStopped());
        Assert.False(s.WantHidden);
    }

    [Fact]
    public void Hiding_the_tab_again_with_the_button_during_the_recording_keeps_it_hidden_after_the_stop()
    {
        var s = new RetraceTabState();
        s.RecordingStarted(true, true, true);
        s.UserSet(true);
        s.UserSet(false);
        Assert.Equal(TabMove.None, s.RecordingStopped());
        Assert.True(s.WantHidden && s.UserHidden);
    }

    [Fact]
    public void Hiding_by_the_button_during_the_recording_after_the_automatic_hide_is_the_persons_choice()
    {
        var s = new RetraceTabState();
        s.RecordingStarted(true, true, true);
        s.UserSet(false);
        Assert.False(s.AutoHidden);
        Assert.Equal(TabMove.None, s.RecordingStopped());
        Assert.True(s.WantHidden);
    }

    [Fact]
    public void RETRACERIBBON_shows_the_tab_during_the_recording_and_the_stop_leaves_it()
    {
        var s = new RetraceTabState();
        s.RecordingStarted(true, true, false);
        s.UserSet(true);   // what RETRACERIBBON does
        Assert.False(s.WantHidden);
        Assert.Equal(TabMove.None, s.RecordingStopped());
    }

    [Fact]
    public void A_second_stop_does_nothing()
    {
        var s = new RetraceTabState();
        s.RecordingStarted(true, true, true);
        Assert.Equal(TabChange.Show, s.RecordingStopped().Change);
        Assert.Equal(TabMove.None, s.RecordingStopped());
    }

    [Fact]
    public void A_tab_built_during_the_recording_is_built_hidden_and_after_it_shown()
    {
        var s = new RetraceTabState();
        s.RecordingStarted(true, true, true);
        Assert.True(s.WantHidden);      // a rebuilt ribbon: the tab is built hidden, not popped back
        s.RecordingStopped();
        Assert.False(s.WantHidden);
    }

    [Fact]
    public void A_new_recording_after_a_stop_hides_again_and_forgets_the_old_active_flag()
    {
        var s = new RetraceTabState();
        s.RecordingStarted(true, true, true);
        s.RecordingStopped();
        Assert.Equal(new TabMove(TabChange.Hide, false), s.RecordingStarted(true, true, false));
        Assert.Equal(new TabMove(TabChange.Show, false), s.RecordingStopped());
    }

    // ---- the live tab (AutoCAD's own Show Tabs menu) ----

    [Fact]
    public void Toggle_goes_by_the_tab_as_shown_now_not_by_the_saved_state()
    {
        var s = new RetraceTabState();   // wants it shown
        Assert.Equal(TabChange.Show, s.UserToggle(showingNow: false).Change);   // hidden in Show Tabs: the click shows it
        Assert.False(s.WantHidden);
        s.UserSet(false);                                                       // saved: hidden
        Assert.Equal(TabChange.Hide, s.UserToggle(showingNow: true).Change);    // shown in Show Tabs: the click hides it
        Assert.True(s.WantHidden);
    }

    [Fact]
    public void A_tab_hidden_in_the_show_tabs_menu_is_wanted_hidden_so_a_rebuild_does_not_show_it()
    {
        var s = new RetraceTabState();
        Assert.True(s.SyncLive(showingNow: false));
        Assert.True(s.UserHidden && s.WantHidden);
        Assert.False(s.SyncLive(showingNow: false));   // nothing more to learn
    }

    [Fact]
    public void A_tab_shown_in_the_show_tabs_menu_is_wanted_shown_so_a_rebuild_does_not_hide_it()
    {
        var s = new RetraceTabState();
        s.UserSet(false);
        Assert.True(s.SyncLive(showingNow: true));
        Assert.False(s.WantHidden);
        Assert.False(s.SyncLive(showingNow: true));
    }

    [Fact]
    public void A_tab_shown_by_the_person_during_the_recording_stays_shown_after_the_stop()
    {
        var s = new RetraceTabState();
        s.RecordingStarted(true, true, true);
        Assert.False(s.SyncLive(showingNow: false));   // the recording's own hide agrees with the live tab: nothing to take over
        Assert.True(s.AutoHidden);
        Assert.True(s.SyncLive(showingNow: true));     // shown in Show Tabs while the recording runs: the person's choice
        Assert.False(s.AutoHidden || s.WantHidden);
        Assert.Equal(TabMove.None, s.RecordingStopped());
    }

    [Fact]
    public void A_tab_that_agrees_with_its_state_changes_nothing()
    {
        var s = new RetraceTabState();
        Assert.False(s.SyncLive(showingNow: true));
        Assert.False(s.WantHidden);
    }

    // ---- start and end of a recording, seen from Idle ----

    const bool Ready = true, Not = false;

    [Fact]
    public void A_start_stays_pending_until_it_is_taken()
    {
        var e = new RecordingEdge();
        e.Observe(false, 0);
        Assert.Equal(RecordingEdge.Edge.None, e.Pending);
        e.Observe(true, 1);
        Assert.Equal(RecordingEdge.Edge.Started, e.Pending);
        e.Observe(true, 1);   // seen again, nothing new: still the same pending start
        Assert.Equal(RecordingEdge.Edge.Started, e.Pending);
        Assert.Equal(RecordingEdge.Edge.Started, e.TakeIfReady(Ready, Ready, Not, Ready, Not));
        Assert.Equal(RecordingEdge.Edge.None, e.Pending);
        e.Observe(true, 1);
        Assert.Equal(RecordingEdge.Edge.None, e.Pending);
    }

    [Fact]
    public void A_start_waits_for_the_ribbon_and_the_tab_and_is_not_lost()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1);
        Assert.Equal(RecordingEdge.Edge.None, e.TakeIfReady(ribbonThere: false, tabThere: false, captureRunning: false, ribbonSettled: true, autoHidden: false));
        Assert.Equal(RecordingEdge.Edge.None, e.TakeIfReady(true, tabThere: false, false, true, false));   // the ribbon is there, the tab is not built yet (autostart at the first Idle)
        Assert.Equal(RecordingEdge.Edge.Started, e.Pending);
        Assert.Equal(RecordingEdge.Edge.Started, e.TakeIfReady(true, true, false, true, false));
    }

    [Fact]
    public void Nothing_is_done_during_a_ribbon_capture()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1);
        Assert.Equal(RecordingEdge.Edge.None, e.TakeIfReady(true, true, captureRunning: true, true, false));
        Assert.Equal(RecordingEdge.Edge.Started, e.Pending);
        Assert.Equal(RecordingEdge.Edge.Started, e.TakeIfReady(true, true, false, true, false));
    }

    [Fact]
    public void An_end_with_nothing_hidden_is_finished_at_once_even_without_a_ribbon()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1); e.TakeIfReady(true, true, false, true, false);
        e.Observe(false, 1);
        Assert.Equal(RecordingEdge.Edge.Ended, e.TakeIfReady(false, false, false, false, autoHidden: false));
        Assert.Equal(RecordingEdge.Edge.None, e.Pending);
    }

    [Fact]
    public void An_end_that_must_show_the_tab_waits_for_the_ribbon_and_for_quiet_when_the_tab_has_to_be_built()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1); e.TakeIfReady(true, true, false, true, false);
        e.Observe(false, 1);
        Assert.Equal(RecordingEdge.Edge.None, e.TakeIfReady(false, false, false, true, autoHidden: true));            // no ribbon
        Assert.Equal(RecordingEdge.Edge.None, e.TakeIfReady(true, tabThere: false, false, ribbonSettled: false, true)); // the tab is missing and AutoCAD is still changing the ribbon
        Assert.Equal(RecordingEdge.Edge.Ended, e.Pending);
        Assert.Equal(RecordingEdge.Edge.Ended, e.TakeIfReady(true, false, false, true, true));                         // quiet: it is built shown
        Assert.Equal(RecordingEdge.Edge.None, e.Pending);
    }

    [Fact]
    public void An_end_with_the_tab_there_does_not_wait_for_quiet()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1); e.TakeIfReady(true, true, false, true, false);
        e.Observe(false, 1);
        Assert.Equal(RecordingEdge.Edge.Ended, e.TakeIfReady(true, true, false, ribbonSettled: false, autoHidden: true));
    }

    [Fact]
    public void A_recording_that_stopped_before_its_start_was_taken_leaves_only_an_end_that_has_nothing_to_do()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1);
        e.Observe(false, 1);
        Assert.Equal(RecordingEdge.Edge.Ended, e.Pending);
        Assert.Equal(RecordingEdge.Edge.Ended, e.TakeIfReady(false, false, false, false, autoHidden: false));   // the start never hid anything: no ribbon needed
    }

    [Fact]
    public void An_end_stays_pending_and_a_new_start_after_it_replaces_it()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1); e.Done();
        e.Observe(false, 1);
        Assert.Equal(RecordingEdge.Edge.Ended, e.Pending);
        e.Observe(true, 2);
        Assert.Equal(RecordingEdge.Edge.Started, e.Pending);
    }

    [Fact]
    public void A_recording_that_replaces_a_running_one_is_an_end_and_a_start()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1); e.Done();
        e.Observe(true, 1);
        Assert.Equal(RecordingEdge.Edge.None, e.Pending);
        e.Observe(true, 2);   // RETRACERECORD while recording: IsRecording stayed true, the start counter moved
        Assert.Equal(RecordingEdge.Edge.Restarted, e.Pending);
        Assert.Equal(RecordingEdge.Edge.None, e.TakeIfReady(true, tabThere: false, false, true, true));   // the start part needs the tab
        Assert.Equal(RecordingEdge.Edge.Restarted, e.TakeIfReady(true, true, false, true, true));
        e.Observe(true, 2);
        Assert.Equal(RecordingEdge.Edge.None, e.Pending);
    }

    [Fact]
    public void A_replacement_seen_before_the_first_start_was_taken_is_still_one_start()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1);
        e.Observe(true, 2);
        Assert.Equal(RecordingEdge.Edge.Started, e.Pending);
    }

    [Fact]
    public void The_second_recording_hides_the_tab_again_and_has_its_own_was_active()
    {
        var s = new RetraceTabState();
        Assert.Equal(new TabMove(TabChange.Hide, true), s.RecordingStarted(true, true, wasActive: true));      // first recording, started on the Retrace tab
        Assert.Equal(new TabMove(TabChange.Show, true), s.RecordingStopped());                                  // the replacement ends it: shown and active again
        Assert.Equal(new TabMove(TabChange.Hide, false), s.RecordingStarted(true, true, wasActive: false));    // the second one, started from another tab
        Assert.Equal(new TabMove(TabChange.Show, false), s.RecordingStopped());
    }

    [Fact]
    public void A_person_who_shows_the_tab_while_the_second_recording_is_replacing_the_first_keeps_it_shown()
    {
        var s = new RetraceTabState();
        s.RecordingStarted(true, true, true);
        s.UserSet(true);                                  // shown by the button during the first recording
        Assert.Equal(TabMove.None, s.RecordingStopped());   // the replacement's end part: nothing to undo
        Assert.Equal(TabChange.Hide, s.RecordingStarted(true, true, true).Change);   // the second recording hides it again
        Assert.Equal(TabChange.Show, s.RecordingStopped().Change);
    }

    [Fact]
    public void A_start_still_waiting_when_the_person_chooses_is_finished_without_a_hide()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1);
        e.PersonChose();   // RETRACERIBBON, RETRACETAB Show or the button while the tab was missing
        Assert.Equal(RecordingEdge.Edge.None, e.Pending);
        Assert.Equal(RecordingEdge.Edge.None, e.TakeIfReady(true, true, false, true, false));
    }

    [Fact]
    public void A_restart_still_waiting_when_the_person_chooses_is_finished_without_a_hide()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1); e.Done();
        e.Observe(true, 2);
        e.PersonChose();
        Assert.Equal(RecordingEdge.Edge.None, e.Pending);
    }

    [Fact]
    public void A_choice_of_the_person_leaves_an_end_alone()
    {
        var e = new RecordingEdge();
        e.Observe(true, 1); e.Done();
        e.Observe(false, 1);
        e.PersonChose();
        Assert.Equal(RecordingEdge.Edge.Ended, e.Pending);
    }

    // ---- the re-add back-off ----

    [Fact]
    public void The_first_add_is_never_held_back() => Assert.Equal(QatGuard.Gate.Allowed, new QatGuard().TryAdd(again: false));

    [Fact]
    public void A_toolbar_that_drops_the_button_every_time_gets_five_re_adds_then_a_pause_that_doubles()
    {
        var g = new QatGuard();
        for (var i = 0; i < QatGuard.Streak; i++) Assert.Equal(QatGuard.Gate.Allowed, g.TryAdd(true));
        Assert.Equal(QatGuard.Gate.JustPaused, g.TryAdd(true));   // one log line here
        var first = 0; while (g.TryAdd(true) == QatGuard.Gate.Paused) first++;
        for (var i = 1; i < QatGuard.Streak; i++) Assert.Equal(QatGuard.Gate.Allowed, g.TryAdd(true));
        Assert.Equal(QatGuard.Gate.JustPaused, g.TryAdd(true));
        var second = 0; while (g.TryAdd(true) == QatGuard.Gate.Paused) second++;
        Assert.True(second > first, $"{second} should be longer than {first}");
    }

    [Fact]
    public void The_log_lines_and_adds_of_a_toolbar_that_always_drops_the_button_are_bounded()
    {
        var g = new QatGuard();
        var lines = 0; var adds = 0;
        for (var i = 0; i < 1000; i++)
            switch (g.TryAdd(true)) { case QatGuard.Gate.Allowed: adds++; break; case QatGuard.Gate.JustPaused: lines++; break; }
        Assert.InRange(lines, 1, 30);
        Assert.InRange(adds, 5, 400);
    }

    [Fact]
    public void A_check_that_finds_the_button_ends_the_pause_and_the_streak()
    {
        var g = new QatGuard();
        for (var i = 0; i < QatGuard.Streak; i++) Assert.Equal(QatGuard.Gate.Allowed, g.TryAdd(true));
        Assert.Equal(QatGuard.Gate.JustPaused, g.TryAdd(true));
        Assert.Equal(QatGuard.Gate.Paused, g.TryAdd(true));
        g.Ok();
        Assert.Equal(QatGuard.Gate.Allowed, g.TryAdd(true));
        for (var i = 1; i < QatGuard.Streak; i++) Assert.Equal(QatGuard.Gate.Allowed, g.TryAdd(true));
        Assert.Equal(QatGuard.Gate.JustPaused, g.TryAdd(true));
    }

    // ---- the Quick Access Toolbar ----

    [Theory]
    [InlineData(0, QatAction.Add)]
    [InlineData(1, QatAction.None)]
    [InlineData(2, QatAction.RemoveExtras)]
    [InlineData(5, QatAction.RemoveExtras)]
    public void The_toolbar_holds_exactly_one_button(int count, QatAction expected) => Assert.Equal(expected, QatRules.Decide(count));

    [Fact]
    public void The_button_id_starts_with_the_plugins_prefix_so_a_recording_never_sees_a_click_on_it()
    {
        Assert.True(Retrace.Engine.Recordings.OwnCommands.IsOwnCommand(QatRules.ButtonId));
        Assert.True(Plan.IsOwnRibbon(QatRules.ButtonId, null));
    }

    [Fact]
    public void The_state_line_says_what_the_tab_is_now()
    {
        Assert.Equal("The Retrace tab is shown.", QatRules.StateLine(true));
        Assert.Contains("RETRACETAB", QatRules.StateLine(false));
    }

    [Theory]
    [InlineData("", "Toggle")]
    [InlineData(null, "Toggle")]
    [InlineData("s", "Show")]
    [InlineData("SHOW", "Show")]
    [InlineData("h", "Hide")]
    [InlineData(" hide ", "Hide")]
    [InlineData("T", "Toggle")]
    [InlineData("x", null)]
    [InlineData("showing", null)]
    public void The_answer_of_the_command_line_form(string? answer, string? expected) => Assert.Equal(expected, QatRules.Keyword(answer));

    // ---- the setting ----

    [Fact]
    public void The_setting_is_on_by_default_and_round_trips()
    {
        Assert.True(new RetraceSettings().HideTabWhileRecording);
        var off = System.Text.Json.JsonSerializer.Deserialize<RetraceSettings>("{\"hideTabWhileRecording\":false}")!;
        Assert.False(off.HideTabWhileRecording);
        var none = System.Text.Json.JsonSerializer.Deserialize<RetraceSettings>("{}")!;
        Assert.True(none.HideTabWhileRecording);
    }

    [Fact]
    public void The_recording_header_holds_the_setting_and_an_older_recording_without_it_reads_as_before()
    {
        var snap = SettingsHeader.Snapshot(new RetraceSettings { HideTabWhileRecording = false });
        Assert.Equal(false, snap["hideTabWhileRecording"]);
        Assert.Equal(true, SettingsHeader.Snapshot(new RetraceSettings())["hideTabWhileRecording"]);
    }

    // ---- the checkpoint button ----

    [Fact]
    public void Four_buttons_are_looked_after_each_with_its_own_id_and_its_own_lines()
    {
        Assert.Equal(new[] { QatRules.ButtonId, QatRules.RecordButtonId, QatRules.StopButtonId, QatRules.MarkButtonId }, QatRules.Buttons.Select(b => b.Id).ToArray());
        var first = QatRules.Buttons[0];
        Assert.Equal(QatRules.AddedAtStart, first.AddedAtStart);   // the lines of the show/hide button are unchanged
        Assert.Equal(QatRules.AddedAgain, first.AddedAgain);
        Assert.Equal(QatRules.AddedAfterRebuild, first.AddedAfterRebuild);
        Assert.Equal(QatRules.RemovedExtras(2), first.RemovedExtras(2));
        Assert.Equal(QatGuard.PausedLine, first.PausedLine);
        var mark = QatRules.Buttons[3];
        Assert.Equal("quick access: Retrace checkpoint button added (start)", mark.AddedAtStart);
        Assert.Contains("checkpoint", mark.AddedAgain);
        Assert.Contains("checkpoint", mark.PausedLine);
        Assert.Equal("quick access: removed 1 extra Retrace checkpoint button (one is enough)", mark.RemovedExtras(1));
    }

    [Theory]
    [InlineData(true, false, false, RecordClickAction.Run)]
    [InlineData(true, false, true, RecordClickAction.PrintAlreadyRecording)]   // never replaces the recording that runs
    [InlineData(false, false, true, RecordClickAction.Run)]
    [InlineData(false, false, false, RecordClickAction.PrintNotRecording)]
    [InlineData(true, true, false, RecordClickAction.Nothing)]                 // a replay runs
    [InlineData(true, true, true, RecordClickAction.Nothing)]
    [InlineData(false, true, false, RecordClickAction.Nothing)]
    [InlineData(false, true, true, RecordClickAction.Run)]                     // a replay that is being recorded: Stop stops the recording
    public void What_a_click_on_the_start_or_stop_button_does(bool start, bool replay, bool recording, RecordClickAction expected) =>
        Assert.Equal(expected, RecordClick.Decide(start, replay, recording));

    [Fact]
    public void The_checkpoint_button_is_own_to_the_plugin()
    {
        foreach (var b in QatRules.Buttons) Assert.True(Plan.IsOwnRibbon(b.Id, null));
        Assert.True(Retrace.Engine.Recordings.OwnCommands.IsOwnCommand(QatRules.MarkButtonId));
        Assert.True(Plan.IsOwnRibbon(QatRules.MarkButtonId, null));   // the recorder returns on the id alone before it looks anything up: this is the same test
    }

    [Theory]
    [InlineData("", 0)]                                    // an empty toolbar: at the end
    [InlineData("A,B", 2)]                                 // other items only: at the end
    [InlineData("A,T,B", 2)]                               // directly after the show/hide button
    [InlineData("T", 1)]
    public void The_checkpoint_button_goes_directly_after_the_show_hide_button(string toolbar, int expected) =>
        Assert.Equal(expected, QatRules.InsertIndex(Ids(toolbar), QatRules.MarkButtonId));

    [Theory]
    [InlineData("", 0)]
    [InlineData("A,B", 2)]
    [InlineData("A,M,B", 1)]                               // directly before the checkpoint button
    [InlineData("M", 0)]
    public void The_show_hide_button_goes_directly_before_the_checkpoint_button_when_that_one_is_there(string toolbar, int expected) =>
        Assert.Equal(expected, QatRules.InsertIndex(Ids(toolbar), QatRules.ButtonId));

    [Fact]
    public void Re_adding_whatever_is_missing_always_ends_with_all_next_to_each_other_in_order()
    {
        foreach (var start in new[] { "A,B", "A,T,B", "A,M,B", "A,S,B", "R", "T", "M", "" })
            foreach (var drop in new[] { "", "T", "R", "S", "M", "TM", "RS", "TS", "RM", "TRS", "RSM", "TRSM" })
            {
                var items = Ids(start);
                Fill(items);
                foreach (var d in drop) items.Remove(Ids(d.ToString())[0]);
                Fill(items);
                var t = items.IndexOf(QatRules.ButtonId);
                Assert.True(t >= 0);
                Assert.Equal(QatRules.Buttons.Select(b => b.Id), items.Skip(t).Take(4));
                Assert.Equal(4, items.Count(i => QatRules.Buttons.Any(b => b.Id == i)));
            }
    }

    static void Fill(List<string?> items)
    {
        foreach (var def in QatRules.Buttons)
            if (!items.Contains(def.Id)) items.Insert(QatRules.InsertIndex(items, def.Id), def.Id);
    }

    [Fact]
    public void Each_button_has_its_own_guard_so_one_that_keeps_dropping_does_not_pause_the_other()
    {
        var guards = new QatGuards();
        Assert.Same(guards.For(QatRules.ButtonId), guards.For(QatRules.ButtonId));
        Assert.NotSame(guards.For(QatRules.ButtonId), guards.For(QatRules.MarkButtonId));
        var toggle = guards.For(QatRules.ButtonId);
        for (var i = 0; i < QatGuard.Streak; i++) Assert.Equal(QatGuard.Gate.Allowed, toggle.TryAdd(true));
        Assert.Equal(QatGuard.Gate.JustPaused, toggle.TryAdd(true));
        Assert.Equal(QatGuard.Gate.Allowed, guards.For(QatRules.MarkButtonId).TryAdd(true));
    }

    [Theory]
    [InlineData("T,X,T,M", 2)]     // the copy next to the checkpoint button stays
    [InlineData("T,T,X", 0)]       // no other Retrace button: the first
    [InlineData("X,T,T,M", 2)]
    [InlineData("T,M,X,T", 0)]
    [InlineData("X,Y", -1)]
    public void The_extra_copy_that_stays_is_the_one_next_to_the_other_button(string toolbar, int expected) =>
        Assert.Equal(expected, QatRules.PickToKeep(Ids(toolbar), QatRules.ButtonId));

    [Fact]
    public void Doubled_buttons_are_cut_back_to_one_row()
    {
        var items = Ids("R,S,X,T,R,S,M");
        foreach (var def in QatRules.Buttons)
            while (items.Count(i => i == def.Id) > 1)
            {
                var keep = QatRules.PickToKeep(items, def.Id);
                items = items.Where((id, i) => id != def.Id || i == keep).ToList();
            }
        Assert.Equal(Ids("X,T,R,S,M"), items);
    }

    [Fact]
    public void The_checkpoint_button_extras_keep_the_copy_next_to_the_show_hide_button() =>
        Assert.Equal(3, QatRules.PickToKeep(Ids("M,X,T,M"), QatRules.MarkButtonId));

    [Theory]
    [InlineData(true, true, false, MarkClickAction.Nothing)]               // a replay runs: nothing
    [InlineData(true, false, false, MarkClickAction.Nothing)]
    [InlineData(true, true, true, MarkClickAction.Nothing)]
    [InlineData(false, false, false, MarkClickAction.PrintNotRecording)]   // no recording: the line
    [InlineData(false, false, true, MarkClickAction.PrintNotRecording)]
    [InlineData(false, true, true, MarkClickAction.Nothing)]               // the shortcut's checkpoint is pending: it stands
    [InlineData(false, true, false, MarkClickAction.Take)]
    public void What_a_click_on_the_checkpoint_button_does(bool replay, bool recording, bool pending, MarkClickAction expected) =>
        Assert.Equal(expected, MarkClick.Decide(replay, recording, pending));

    [Fact]
    public void Two_buttons_failing_with_the_same_message_log_once_each_and_a_recovery_makes_a_failure_news_again()
    {
        var g = new QatGuards();
        var logged = new List<string>();
        void Fail(string id, string msg) { if (g.Failures(id).IsNew(msg)) logged.Add(id); }
        for (var check = 0; check < 5; check++) { Fail("A", "boom"); Fail("B", "boom"); }
        Assert.Equal(new[] { "A", "B" }, logged);               // not once per check: each button has its own memory
        g.Failures("A").IsNew(null);                           // A's iteration worked
        Fail("A", "boom"); Fail("B", "boom");
        Assert.Equal(new[] { "A", "B", "A" }, logged);          // A is news again, B (still failing) is not
    }

    static List<string?> Ids(string toolbar) => toolbar.Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(x => x == "T" ? QatRules.ButtonId : x == "M" ? QatRules.MarkButtonId : x == "R" ? QatRules.RecordButtonId : x == "S" ? QatRules.StopButtonId : x).Cast<string?>().ToList();
}
