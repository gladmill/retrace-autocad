using Retrace.Engine.Recordings;
using Retrace.Engine;
using System.Diagnostics;
using Retrace.Ui;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Retrace.AutoCad;

// Ribbon-driven commands: RETRACERUN, RETRACESTEP, RETRACEDOCS, RETRACEGUIDE, RETRACESETTINGS, RETRACEFOLDER, RETRACESTEPS.
// Rules kept from testing: no Editor/Document access inside prompt handlers; digests only in command or idle/timer context;
// nothing here leaves a prompt or dialog open in an unattended path (RETRACEREPLAY shows no alert).
public sealed partial class Commands
{
    sealed class PendingTest
    {
        public required Document Doc;
        public required List<Step> Steps;
        public required string Path;
        public required DrawingDigest? Initial;
        public List<System.Text.Json.JsonElement>? Events;   // the recording's events, for the basic check's expected counts
        public DateTime Created = DateTime.UtcNow;
        public bool Single;            // the document mode this test was started in (read once)
        public string? TemplateNote;   // where the test drawing's template came from; printed when the test starts
        public List<SdiDocs.DiscardRecord> Discards = new();   // setting sdiDiscardChanges: the drawings whose unsaved changes were discarded for this test (their notes go into the result; put back when the test does not start)
        public string? ExpectedPath;  // SDI: the copy RETRACERUN opened (null: the drawing was added, SDI is off)
        public DateTime? QuietSince;  // since when the new drawing has been the active one with nothing running (null: it is not quiet now)
        public readonly List<string> StartupUnknown = new();   // SDI: commands AutoCAD reported as unknown while the drawing started up (before the replay began)
        public DateTime LastActivity;  // SDI: when a command or LISP last started or ended in the drawing (recorded by handlers; the quiet time counts from here)
        public bool DialogSeen;       // SDI: a dialog was open at some point while the test waited to begin
        public Action? Unwatch;       // takes the handler that fills StartupUnknown off the drawing again
        public TdocCapture? Tdoc;   // set by a Tdoc run (RETRACETDOC) for the test it sent here
        public SuiteHook? Suite;    // set by a suite run (RETRACESUITE) for the test it sent here
        public EvidenceCapture? Evidence;   // set when the test was started for evidence (RETRACEEVIDENCE: Run with evidence, -RETRACEEVIDENCE)
    }

    PendingTest? _pending;
    /// <summary>A test's drawing is open and the test waits to begin (under SDI at least <see cref="SdiGuard.StartSettle"/>): no other test, suite or training run starts meanwhile.</summary>
    internal static bool TestPending => Instance._pending != null;
    internal const string TestPendingText = "A test is about to start: wait until it runs.";
    bool _testIdleHooked;

    void ShutdownCommands()
    {
        if (_testIdleHooked) { AcApp.Idle -= OnTestIdle; _testIdleHooked = false; }
        _pending?.Unwatch?.Invoke();
        _pending = null;
        TdocRun.Abort();
        SuiteRun.Abort();
        CloseTdoc();
        CloseEvidence();
        CloseOpenTest();
        CloseCheckpoints();
        CloseMap();
        EngineJobs.Cancel();
    }

    static bool FileDialogsOn() => Ask.FileDialogsOn();

    // ---- session picking ------------------------------------------------------------------------------------------

    /// <summary>File dialog starting in the tests folder; with FILEDIA=0 a command-line prompt ('last' = newest); with promptStyle "ui"
    /// the prompt window, as RETRACEREPLAY asks (<see cref="AskSession"/>).</summary>
    static string? PickSession(Editor ed)
    {
        var dir = RetraceSettings.Load().Tests;
        Directory.CreateDirectory(dir);
        if (Ask.InWindow()) return AskSession(ed, offerLast: true);
        if (!FileDialogsOn() || Ask.ScriptKnown())   // FILEDIA 0, or a script: the command-line path prompt (a script's next line answers it)
        {
            var r = Ask.String(ed, "\nRecording ('last' = newest): ");
            if (r.Status != PromptStatus.OK) return null;
            var s = r.StringResult.Trim().Trim('"');
            if (s.Equals("last", StringComparison.OrdinalIgnoreCase)) return TestFolders.Newest(dir, Recorder.Instance.Writer?.Path);
            return s.Length == 0 ? null : s;
        }
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose recording.jsonl in a test folder", Filter = "Retrace recordings (*.jsonl)|*.jsonl", InitialDirectory = dir };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    // ---- RETRACERUN / step through -------------------------------------------------------------------------------

    public void Test()
    {
        var ed = Ed; if (ed == null) return;
        var evidenceFor = TakeEvidenceWanted();   // taken and cleared first: every way out of this method leaves no evidence request behind
        var restartMark = _restart; _restart = null;   // the same for the mark of a restart (StartAfterComCall): it never outlives one RETRACERUN
        try
        {
            // a suite or Tdoc run owns RETRACERUN while it runs: only the run's own typed RETRACERUN (it expects one) may start a test
            if (TestQueue.Active != null && !TestQueue.Expecting) { ed.WriteMessage("\nA test suite or training run is active: RETRACERUN is refused until it is done (RETRACESUITE / RETRACETDOC end it).\n"); return; }
            // a Tdoc run that sent this RETRACERUN skips its test at once instead of waiting out its 90 s watchdog
            if (Replayer.Current != null) { ed.WriteMessage("\nA replay is already running.\n"); TestQueue.StartFailed("a replay was already running"); return; }
            if (Recorder.Instance.IsRecording) { ed.WriteMessage("\nStop the recording first (RETRACESTOP): a test opens a new drawing and replays into it.\n"); TestQueue.StartFailed("a recording was running"); return; }
            // a test whose drawing is open and that waits to begin (under SDI at least SdiGuard.StartSettle): a second one would replace its drawing and it would never run, with nothing said
            if (_pending != null) { ed.WriteMessage("\nA test is about to start: RETRACERUN is refused until it runs.\n"); TestQueue.StartFailed("a test was about to start"); return; }
            var expected = TestQueue.TakeExpected();
            var queued = expected == null ? TakeQueuedTest() : null;
            var path = expected ?? queued ?? PickSession(ed);   // a Tdoc run names its test; the "Open test" window queues its recording; else ask
            if (path == null || !File.Exists(path)) { ed.WriteMessage("\nNo recording chosen; test cancelled.\n"); TestQueue.StartFailed("the recording was not found"); return; }
            // SDI, and this command runs inside another program's COM call (an Automation client's SendCommand) that has not returned: see StartAfterComCall.
            // Also a test the Retrace window or -RETRACEEVIDENCE queued, when that was itself asked for inside such a call. Not the restart StartAfterComCall made,
            // unless another call is being answered just now and the restart is still young (then once more).
            var restart = RestartFor(restartMark, queued);
            if (SdiGuard.StartsAfterComCall(SdiDocs.IsSingleNow(), Native.InIncomingComCall(), namedByRun: expected != null, restartAge: restart == null ? null : DateTime.UtcNow - restart.Since))
            {
                StartAfterComCall(path, evidence: evidenceFor != null || restart?.Evidence == true, since: restart?.Since ?? DateTime.UtcNow);
                ed.WriteMessage("\nRETRACERUN: started through another program's COM call; the test starts when that call has returned.\n");
                return;
            }
            var events = Plan.ReadEvents(path);
            var steps = Plan.Build(events).Where(s => s.Kind != "tab").ToList();
            var initial = Plan.InitialState(events);
            var regression = SuiteRun.TestFor(path);
            if (regression != null) steps = regression.StepsOf(steps);   // throws with the reason when the recording does not have what the test asks for

            // this command runs with CommandFlags.Session, which is what allows adding and activating a document
            var dm = AcApp.DocumentManager;
            // the document mode, read once for this run (a suite or Tdoc run that started this test reads it once for all of them)
            var single = SuiteRun.Current?.Single ?? TdocRun.Current?.Single ?? SdiDocs.IsSingleNow();
            var recordedTemplate = TemplateChoice.FromHeader(events);
            var discards = new List<SdiDocs.DiscardRecord>();
            var (doc, copyPath, templateNote) = regression?.StartDrawing is { } start ? OpenStartDrawing(ed, single, start, SuiteRun.HookFor(path)!, discards) : NewTestDocument(ed, single, recordedTemplate, initial, discards);
            if (doc == null) return;
            dm.MdiActiveDocument = doc;
            _pending = new PendingTest { TemplateNote = templateNote, Doc = doc, Steps = steps, Path = path, Initial = initial, Events = events, Tdoc = TdocRun.CaptureFor(path, steps), Suite = SuiteRun.HookFor(path), Evidence = MakeEvidence(evidenceFor, queued, path, steps), ExpectedPath = copyPath, Single = single, Discards = discards };
            if (!_testIdleHooked) { AcApp.Idle += OnTestIdle; _testIdleHooked = true; }
            // From here on the test is pending and OnTestIdle owns it: nothing below may throw into the catch (it would report a failed start while the test still starts).
            if (single) { try { KeepIdleComing(_pending); } catch (Exception ex) { Log.Error("RETRACERUN: keep-alive timer", ex); } WatchStartup(_pending); }
            // the new drawing is active now: the old one's editor rejects messages (eNotApplicable)
            try { doc.Editor.WriteMessage($"\nRETRACERUN: new drawing opened; the test starts when it is ready ({steps.Count} steps, Auto).\n"); } catch (Exception) { }
        }
        catch (Exception ex)
        {
            Log.Error("RETRACERUN", ex);
            try { (AcApp.DocumentManager.MdiActiveDocument?.Editor ?? ed).WriteMessage($"\nRETRACERUN failed: {ex.Message}\n"); } catch { }
            TestQueue.StartFailed(ex.Message);   // no-op unless a Tdoc run is waiting for this test
        }
    }

    /// <summary>The test <see cref="StartAfterComCall"/> is starting again: its recording, whether it is an evidence run, and when it was first asked for.</summary>
    sealed class Restart { public required string Path; public bool Evidence; public DateTime Since; }
    static Restart? _restart;

    /// <summary>For <see cref="Test"/>: the restart mark it took at its top, if the test that was queued is the one the mark was made for.</summary>
    static Restart? RestartFor(Restart? mark, string? queued)
        => mark != null && queued != null && string.Equals(mark.Path, queued, StringComparison.OrdinalIgnoreCase) ? mark : null;

    /// <summary>Under SDI, a test that another program started with a COM call (<c>SendCommand("RETRACERUN ...")</c>) is not begun inside that call. The drawing the test opens
    /// replaces the open one; while the caller's call has not returned, AutoCAD puts off that drawing's own start-up (menu LISP, <c>S::STARTUP</c>), so the replay began first and
    /// the start-up then ran in the middle of it with its first command word lost (seen with 0.6.22: a start-up routine's command ended as "unknown command" at step 0, with no
    /// step run; started from the Retrace window or by keys the same test passed). So the recording that was chosen is kept, the command ends, and once the call has returned the
    /// test is started the way the Retrace window starts it (<see cref="RunRecording"/>: the recording is queued and RETRACERUN is typed), which opens the drawing outside any
    /// caller's call. The restart is marked (<see cref="_restart"/>) so that only it, and not every queued test, is let through. With SDI = 0, and for every start that is not
    /// inside such a call, nothing changes.</summary>
    void StartAfterComCall(string recording, bool evidence, DateTime since)
    {
        Log.Info("RETRACERUN: SDI is on and the command was started through a COM call of another program: the test starts when that call has returned");
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => Log.Safe("RETRACERUN after the COM call", () =>
        {
            if (ViewRestorer.IsShutdown) { timer.Stop(); return; }
            // Not while the call is still being answered, and not while something runs in the active drawing or a dialog is open: typed then, the restart's RETRACERUN
            // would be taken as the answer to that prompt and the test would never start, with nothing said (seen in AutoCAD 2026: a command typed right after the call
            // returned sat at its prompt when the restart came).
            var inCall = Native.InIncomingComCall();
            var active = AcApp.DocumentManager.MdiActiveDocument;
            if (inCall || active == null || !SdiDocs.IsIdle(active))
            {
                if (DateTime.UtcNow - since < SdiGuard.ComCallWait) return;
                timer.Stop();
                var secs = (int)SdiGuard.ComCallWait.TotalSeconds;
                var late = inCall
                    ? $"RETRACERUN: {secs} s after the test was asked for through a COM call, a COM call of another program was still being answered; test not started."
                    : $"RETRACERUN: {secs} s after the test was asked for through a COM call, AutoCAD was still not idle (a command at its prompt, a dialog, or no drawing); test not started.";
                Log.Info(late); Print(late);
                return;
            }
            timer.Stop();
            Log.Info("RETRACERUN: the COM call has returned; starting the test the way the Retrace window does");
            var mark = new Restart { Path = recording, Evidence = evidence, Since = since };
            _restart = mark;
            // refused, or the typed RETRACERUN never ran (RunRecording's send failed): the mark goes with it
            if (!RunRecording(recording, why => { if (ReferenceEquals(_restart, mark)) _restart = null; Log.Info("RETRACERUN: " + why); Print("RETRACERUN: " + why); }, evidence, byUser: false) && ReferenceEquals(_restart, mark)) _restart = null;
        });
        timer.Start();
    }

    /// <summary>The drawing a test replays into. Normally a new drawing beside the others (<c>DocumentCollection.Add</c>). With the single document interface
    /// (SDI = 1) <c>Add</c> is not available ("Method not available in SDI mode") and opening a drawing replaces the one that is open: then a copy of the
    /// template is opened instead, after checking that nothing with unsaved changes would be replaced (<see cref="SdiGuard"/>). Null when the test must not
    /// start; the reason is printed and given to a waiting suite or Tdoc run.</summary>
    internal static (Document? Doc, string? CopyPath, string? TemplateNote) NewTestDocument(Editor ed, bool single, string? recordedTemplate, DrawingDigest? initial, List<SdiDocs.DiscardRecord>? discards = null)
    {
        var dm = AcApp.DocumentManager;
        if (single && SdiDocs.PrepareForOpen(true, allowDiscard: true, discards: discards) is { } refusal)
        {
            ed.WriteMessage("\n" + refusal + "\n");
            TestQueue.StartFailed(refusal);
            return (null, null, null);
        }
        try
        {
        var chosen = ChooseTemplate(recordedTemplate, initial, out var acadDwt);   // FindTemplate once per test
        // acad.dwt chosen = the old lookup exactly (under SDI 0 it may be "": Add("") then makes the drawing from AutoCAD's own default, which differs from the acad.dwt file in the profile, e.g. its text style fonts)
        var template = chosen is { Template.Source: TemplateChoice.Default } || chosen == null ? acadDwt : chosen.Template.Path;
        var note = chosen is { } c ? TemplateChoice.Describe(c, recordedTemplate) : null;
        if (!single) return (dm.Add(template), null, note);
        var copy = SdiDocs.NewTemplateCopy(template);   // a template is a drawing file: its copy opens as a plain drawing
        Log.Info($"RETRACERUN: SDI is on: opening a copy of the template ({copy}) instead of adding a drawing");
        return (SdiDocs.Open(copy, true), copy, note);
        }
        catch (Exception)
        {
            SdiDocs.RestoreDiscards(discards);   // setting sdiDiscardChanges: the test does not start, so the changes that were set aside are the drawing's again (only while it is still the same database)
            throw;
        }
    }

    /// <summary>A regression test's own start drawing: a temp copy of it, opened as <see cref="NewTestDocument"/> opens a template's.</summary>
    static (Document? Doc, string? CopyPath, string? TemplateNote) OpenStartDrawing(Editor ed, bool single, string drawing, SuiteHook hook, List<SdiDocs.DiscardRecord> discards)
    {
        if (single && SdiDocs.PrepareForOpen(true, allowDiscard: true, discards: discards) is { } refusal)
        {
            ed.WriteMessage("\n" + refusal + "\n");
            TestQueue.StartFailed(refusal);
            return (null, null, null);
        }
        try
        {
            var copy = single ? SdiDocs.TempCopyOf(drawing) : hook.CopyOf(drawing);
            return (SdiDocs.Open(copy, single), copy, null);
        }
        catch (Exception) { SdiDocs.RestoreDiscards(discards); throw; }
    }

    /// <summary>The system variable SDI (0 = several drawings, 1 = one, 2 = one because an application needs it); 0 when it cannot be read.</summary>
    internal static int SdiValue()
    {
        try { return Convert.ToInt32(AcApp.GetSystemVariable("SDI")); }
        catch (Exception) { return 0; }
    }

    /// <summary>The template a test's drawing starts from. The header's template, the QNEW template of this profile and acad.dwt are candidates; the one whose layers best match the recording's
    /// start state wins (<see cref="TemplateChoice.Pick"/>; the layers are read from the files with a side database). <paramref name="acadDwt"/> is what <see cref="FindTemplate"/> found
    /// (called once). Null when no candidate exists (the old lookup then decides).</summary>
    internal static TemplateChoice.Picked? ChooseTemplate(string? recorded, DrawingDigest? initial, out string acadDwt)
    {
        try { acadDwt = FindTemplate(); } catch (Exception) { acadDwt = ""; }
        // FindTemplate stays "" under SDI 0 when FindFile finds nothing (seen on the VM); acad.dwt must still be a candidate, or a QNEW template would always win
        var acadCandidate = acadDwt;
        if (string.IsNullOrEmpty(acadCandidate))
        {
            try
            {
                var local = Convert.ToString(AcApp.GetSystemVariable("LOCALROOTPREFIX")) ?? "";
                var f = local.Length == 0 ? "" : Path.Combine(local, "Template", "acad.dwt");
                if (f.Length > 0 && File.Exists(f)) acadCandidate = f;
            }
            catch (Exception) { }
        }
        var candidates = TemplateChoice.Candidates(recorded, QnewTemplate(), acadCandidate, ExistsQuickly);
        return TemplateChoice.Pick(candidates, initial?.Layers, TemplateLayers.Read);
    }

    /// <summary>File.Exists, but a UNC path (a server that is down can block for a long time) is asked on a pool thread and given 2 s.</summary>
    static bool ExistsQuickly(string path)
    {
        try
        {
            if (!TemplateChoice.IsUnc(path)) return File.Exists(path);
            var t = Task.Run(() => File.Exists(path));
            return t.Wait(TimeSpan.FromSeconds(2)) && t.Result;
        }
        catch (Exception) { return false; }
    }

    /// <summary>The QNEW template setting (Options > Files > Template Settings > Default Template File Name for QNEW), or null when it is empty or cannot be read.</summary>
    internal static string? QnewTemplate()
    {
        try { var t = ((dynamic)Autodesk.AutoCAD.ApplicationServices.Application.AcadApplication).Preferences.Files.QNewTemplateFile as string; return string.IsNullOrWhiteSpace(t) ? null : t; }
        catch (Exception) { return null; }
    }

    static string _lastTemplate = "";

    internal static string FindTemplate()
    {
        try { var f = HostApplicationServices.Current.FindFile("acad.dwt", HostApplicationServices.WorkingDatabase, FindFileHint.Default); if (!string.IsNullOrEmpty(f)) return _lastTemplate = f; }
        catch (Exception) { /* the next ways */ }
        if (!SdiDocs.IsSingleNow()) return "";   // SDI = 0: as before; the ways below are for SDI, which needs a file to open (a template found there is not the one Add("") would use)
        if (_lastTemplate.Length > 0 && File.Exists(_lastTemplate)) return _lastTemplate;
        // FindFile found nothing (seen with the drawing a test opened itself under SDI): the Template folder of the user's local profile
        try
        {
            var local = Convert.ToString(AcApp.GetSystemVariable("LOCALROOTPREFIX")) ?? "";
            var f = local.Length == 0 ? "" : Path.Combine(local, "Template", "acad.dwt");
            if (f.Length > 0 && File.Exists(f)) return _lastTemplate = f;
        }
        catch (Exception) { }
        return "";
    }

    /// <summary>Under SDI, from the moment the test's drawing is open until the replay begins, the drawing runs its own start-up (menu LISP, <c>S::STARTUP</c>). When another
    /// program calls AutoCAD at that moment, AutoCAD can lose the first word of a command that start-up runs and report the rest as an unknown command (seen in AutoCAD 2026,
    /// also with no test running). Retrace cannot prevent that; the names are kept (the handler only records them) and the test's result says so (<see cref="SdiGuard.StartupNote"/>).</summary>
    static void WatchStartup(PendingTest p)
    {
        try
        {
            var doc = p.Doc;
            UnknownCommandEventHandler h = (_, e) => { try { p.LastActivity = DateTime.UtcNow; if (p.StartupUnknown.Count < 5) p.StartupUnknown.Add(e.GlobalCommandName ?? ""); } catch (Exception) { } };
            // a command or LISP of the start-up that begins and ends between two Idle callbacks is never seen running there: these record that it happened, and when
            CommandEventHandler c = (_, _) => p.LastActivity = DateTime.UtcNow;
            LispWillStartEventHandler ls = (_, _) => p.LastActivity = DateTime.UtcNow;
            EventHandler le = (_, _) => p.LastActivity = DateTime.UtcNow;
            doc.UnknownCommand += h;
            doc.CommandWillStart += c; doc.CommandEnded += c; doc.CommandCancelled += c; doc.CommandFailed += c;
            doc.LispWillStart += ls; doc.LispEnded += le; doc.LispCancelled += le;
            p.Unwatch = () =>
            {
                try
                {
                    doc.UnknownCommand -= h;
                    doc.CommandWillStart -= c; doc.CommandEnded -= c; doc.CommandCancelled -= c; doc.CommandFailed -= c;
                    doc.LispWillStart -= ls; doc.LispEnded -= le; doc.LispCancelled -= le;
                }
                catch (Exception) { }
                p.Unwatch = null;
            };
        }
        catch (Exception ex) { Log.Error("RETRACERUN: watching the drawing's start-up", ex); }
    }

    /// <summary>AutoCAD raises <c>Idle</c> only after it has handled a message; while a pending test waits out <see cref="SdiGuard.StartSettle"/> with nobody touching the
    /// mouse, nothing would raise it again. A timer that does nothing but tick brings it back. It ticks rarely on purpose (a little over the settle time): AutoCAD runs a
    /// drawing's start-up as idle-time work, and a tick every 200 ms kept it from ever getting there (seen in AutoCAD 2026: the start-up then ran only after the replay had
    /// begun and the timer had stopped).</summary>
    void KeepIdleComing(PendingTest p)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = SdiGuard.StartSettle + TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => { if (!ReferenceEquals(_pending, p) || ViewRestorer.IsShutdown) timer.Stop(); };   // its own test only: two of these ticking out of phase would be the fast tick again
        timer.Start();
    }

    /// <summary>Starts the replay once the new document is the active one and AutoCAD is quiet (idle callback: reading the drawing is allowed here).</summary>
    void OnTestIdle(object? s, EventArgs e)
    {
        var p = _pending;
        try
        {
            if (p == null) { AcApp.Idle -= OnTestIdle; _testIdleHooked = false; return; }
            if (DateTime.UtcNow - p.Created > TimeSpan.FromSeconds(60))
            {
                AcApp.Idle -= OnTestIdle; _testIdleHooked = false; _pending = null; p?.Unwatch?.Invoke();
                SdiDocs.RestoreDiscards(p.Discards);
                SdiDocs.AbandonCopy(p.ExpectedPath, p.Tdoc != null || p.Suite != null);
                var why = p.DialogSeen ? "a dialog was open and the new drawing did not become quiet within 60 s" : "the new drawing did not become active within 60 s";
                Print($"RETRACERUN: {why}; test not started.");
                if (p.Tdoc != null || p.Suite != null) TestQueue.StartFailed(why);
                return;
            }
            var doc = AcApp.DocumentManager.MdiActiveDocument;
            if (doc == null || !ReferenceEquals(doc, p.Doc) || !string.IsNullOrEmpty(doc.CommandInProgress) || !doc.Editor.IsQuiescent) { p.QuietSince = null; return; }
            // SDI: the drawing that was just opened runs its own start-up (menu LISP, S::STARTUP) a moment after it looks quiet for the first time (seen in AutoCAD 2026: the
            // replay had begun, then the start-up ran). The test begins once the drawing has stayed quiet for SdiGuard.StartSettle; a start-up that runs commands breaks the quiet.
            // Time with a dialog open does not count: AutoCAD does no idle-time work behind it, so the start-up would still be ahead when it closes.
            if (p.Single && SdiDocs.IsModalOpen()) { p.QuietSince = null; p.DialogSeen = true; return; }
            p.QuietSince ??= DateTime.UtcNow;
            // quiet since this callback first saw it so, or since the last command or LISP the handlers recorded (WatchStartup), whichever is later
            var quietSince = p.LastActivity > p.QuietSince.Value ? p.LastActivity : p.QuietSince.Value;
            if (!SdiGuard.Settled(p.Single, DateTime.UtcNow - quietSince)) return;
            if (p.ExpectedPath != null && !SdiGuard.Own.SamePath(doc.Name, p.ExpectedPath))
            {
                // the drawing that is open is not the copy that was opened: the test must not run in it
                AcApp.Idle -= OnTestIdle; _testIdleHooked = false; _pending = null; p?.Unwatch?.Invoke();
                SdiDocs.RestoreDiscards(p.Discards);
                SdiDocs.AbandonCopy(p.ExpectedPath, p.Tdoc != null || p.Suite != null);
                var wrong = $"ERROR: the test drawing is not the one open: expected {Path.GetFileName(p.ExpectedPath)}, {Path.GetFileName(doc.Name)} is open.";
                Print("RETRACERUN: " + wrong);
                if (p.Tdoc != null || p.Suite != null) TestQueue.StartFailed(wrong);
                return;
            }
            AcApp.Idle -= OnTestIdle; _testIdleHooked = false; _pending = null; p?.Unwatch?.Invoke();
            // a Tdoc run shows no verdict box between its tests and hears when the test is over
            var tdoc = p.Tdoc; var suite = p.Suite;
            var evidence = p.Evidence;
            var startNotes = new List<string>();
            startNotes.AddRange(p.Discards.Select(d => d.Note));   // setting sdiDiscardChanges: said on the command line when it happened; kept in the result's message, the verdict is unchanged
            if (SdiGuard.StartupNote(p.StartupUnknown) is { } lost) { startNotes.Add(lost); Log.Info("RETRACERUN: " + lost); Print("RETRACERUN: " + lost); }
            Action<ReplayResult>? finished = evidence != null ? r => EvidenceCapture.Finished(evidence, r) : tdoc != null ? r => TdocRun.Finished(tdoc, r) : suite != null ? r => SuiteRun.Finished(suite, p.Path, r) : null;
            if (!Replayer.Start(p.Steps, ReplayMode.Auto, p.Path, p.Initial, out var msg, alert: tdoc == null && suite == null && evidence == null, interactive: true, tdoc: tdoc, finished: finished, suite: suite, single: p.Single, ownStart: p.Suite?.Test?.Test.StartDrawing == null, events: p.Events, evidence: evidence, startNotes: startNotes))
            {
                SdiDocs.RestoreDiscards(p.Discards);
                SdiDocs.AbandonCopy(p.ExpectedPath, p.Tdoc != null || p.Suite != null);
                Print("RETRACERUN: " + msg);
                if (tdoc != null || suite != null) TestQueue.StartFailed(msg);
            }
            else
            {
                if (p.TemplateNote != null) { Log.Info("RETRACERUN: test drawing from " + p.TemplateNote); Print("RETRACERUN: test drawing from " + p.TemplateNote); }
                Print("RETRACERUN: " + msg);
            }
        }
        catch (Exception ex)
        {
            Log.Error("RETRACERUN idle", ex);
            AcApp.Idle -= OnTestIdle; _testIdleHooked = false; _pending = null; p?.Unwatch?.Invoke();
            SdiDocs.RestoreDiscards(p?.Discards);
            SdiDocs.AbandonCopy(p?.ExpectedPath, p?.Tdoc != null || p?.Suite != null);
            Print("RETRACERUN failed: " + ex.Message);
            if (p?.Tdoc != null || p?.Suite != null) TestQueue.StartFailed(ex.Message);
        }
    }

    public void Step()
    {
        var ed = Ed; if (ed == null) return;
        try
        {
            var path = PickSession(ed);
            if (path == null || !File.Exists(path)) { ed.WriteMessage("\nNo recording chosen.\n"); return; }
            var events = Plan.ReadEvents(path);
            var steps = Plan.Build(events);
            if (Recorder.Instance.IsRecording) ed.WriteMessage("\nNote: a recording is running; the replayed actions will be recorded too.\n");
            if (!Replayer.Start(steps, ReplayMode.Step, path, Plan.InitialState(events), out var msg, events: events)) ed.WriteMessage($"\n{msg}\n");
            else ed.WriteMessage($"\n{msg} Use the Retrace replay panel.\n");
        }
        catch (Exception ex) { Log.Error("RETRACESTEP", ex); ed.WriteMessage($"\nRETRACESTEP failed: {ex.Message}\n"); }
    }

    // ---- settings -------------------------------------------------------------------------------------------------

    public void Settings(bool commandLine)
    {
        var ed = Ed; if (ed == null) return;
        try
        {
            RetraceSettings.EnsureHome();
            var s = RetraceSettings.Load();
            if ((commandLine || !FileDialogsOn()) && s.UnreadableNotice() is { } unreadable) ed.WriteMessage("\n" + unreadable + "\n");
            if (commandLine || !FileDialogsOn())
            {
                using var cl = Ask.CommandLineOnly();   // -RETRACESETTINGS is the command-line form
                ed.WriteMessage("\nRetrace settings (" + s.FilePath + ")\n" + Describe(s));
                var n = s.Clone();
                var src = AskPath(ed, "Source folder (code to document)", s.Source, "");
                if (src == null) return;
                var docs = AskPath(ed, "Docs folder", s.Docs, s.DefaultDocs); if (docs == null) return;
                var tests = AskPath(ed, "Tests folder", s.Tests, s.DefaultTests); if (tests == null) return;
                var cap = AskPath(ed, "Captures folder (DCL captures)", s.Captures, s.DefaultCaptures); if (cap == null) return;
                var edt = AskPath(ed, "Editor for \"Open in editor\" (program path)", s.Editor, RetraceSettings.DefaultEditor(), Ask.Of.File); if (edt == null) return;
                n.SourceFolder = src == "." ? "" : src;
                n.DocsFolder = RetraceSettings.Normalize(docs, s.DefaultDocs);
                n.TestsFolder = RetraceSettings.Normalize(tests, s.DefaultTests);
                n.CapturesFolder = RetraceSettings.Normalize(cap, s.DefaultCaptures);
                n.EditorPath = RetraceSettings.Normalize(edt, RetraceSettings.DefaultEditor());
                var shots = Ask.Keywords(ed, new PromptKeywordOptions($"\nScreenshots while recording [Yes/No] <{(s.Screenshots ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (shots.Status == PromptStatus.Cancel) return;
                n.Screenshots = shots.Status == PromptStatus.OK ? shots.StringResult == "Yes" : s.Screenshots;
                var dv = Ask.Keywords(ed, new PromptKeywordOptions($"\nRecord changed dialog values [Yes/No] <{(s.DialogValues ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (dv.Status == PromptStatus.Cancel) return;
                n.DialogValues = dv.Status == PromptStatus.OK ? dv.StringResult == "Yes" : s.DialogValues;
                var af = Ask.Keywords(ed, new PromptKeywordOptions($"\nRETRACERUN fills dialogs itself [Yes/No] <{(s.AutoFillDialogs ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (af.Status == PromptStatus.Cancel) return;
                n.AutoFillDialogs = af.Status == PromptStatus.OK ? af.StringResult == "Yes" : s.AutoFillDialogs;
                var rc = Ask.Keywords(ed, new PromptKeywordOptions($"\nShow the checkpoints to rename after Stop [Yes/No] <{(s.ReviewCheckpoints ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (rc.Status == PromptStatus.Cancel) return;
                n.ReviewCheckpoints = rc.Status == PromptStatus.OK ? rc.StringResult == "Yes" : s.ReviewCheckpoints;
                var su = Ask.Keywords(ed, new PromptKeywordOptions($"\nRun test opens hidden palettes while it drives them [Yes/No] <{(s.ShowDrivenUi ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (su.Status == PromptStatus.Cancel) return;
                n.ShowDrivenUi = su.Status == PromptStatus.OK ? su.StringResult == "Yes" : s.ShowDrivenUi;
                var xd = Ask.Keywords(ed, new PromptKeywordOptions($"\nAlso write a Word file (steps.docx, exportDocx) [Yes/No] <{(s.ExportDocx ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (xd.Status == PromptStatus.Cancel) return;
                n.ExportDocx = xd.Status == PromptStatus.OK ? xd.StringResult == "Yes" : s.ExportDocx;
                var xx = Ask.Keywords(ed, new PromptKeywordOptions($"\nAlso write an Excel file (steps.xlsx) [Yes/No] <{(s.ExportXlsx ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (xx.Status == PromptStatus.Cancel) return;
                n.ExportXlsx = xx.Status == PromptStatus.OK ? xx.StringResult == "Yes" : s.ExportXlsx;
                var tp = Ask.String(ed, $"\nRibbon tab position: afterHome, first, last or after:<tab id or title> <{RibbonTabPosition.Normalize(s.RibbonTabPosition)}> (Enter keeps, . resets): ");
                if (tp.Status == PromptStatus.Cancel) return;
                var tpv = (tp.StringResult ?? "").Trim();
                if (tpv.Length > 0) n.RibbonTabPosition = tpv == "." || tpv.Equals("default", StringComparison.OrdinalIgnoreCase) ? "" : RibbonTabPosition.Normalize(tpv);
                var ck = Ask.String(ed, $"\nCheckpoint shortcut, e.g. Ctrl+Shift+K or F8, None = off <{(KeyChord.IsOff(s.CheckpointKey) ? "None" : s.CheckpointKey)}> (Enter keeps, . resets): ");
                if (ck.Status == PromptStatus.Cancel) return;
                var ckv = (ck.StringResult ?? "").Trim();
                if (ckv.Length > 0)
                {
                    if (ckv == "." || ckv.Equals("default", StringComparison.OrdinalIgnoreCase)) n.CheckpointKey = KeyChord.Default;
                    else if (KeyChord.IsOff(ckv)) n.CheckpointKey = "None";
                    else if (KeyChord.TryParse(ckv, out var chord, out var ckErr)) n.CheckpointKey = chord.Format();
                    else { ed.WriteMessage($"\nCheckpoint shortcut not changed: {ckErr}\n"); }
                }
                var ps = Ask.Keywords(ed, new PromptKeywordOptions($"\nRetrace asks for names, files and folders in [Window/CommandLine] <{(s.UiPrompts ? "Window" : "CommandLine")}>: ", "Window CommandLine") { AllowNone = true });
                if (ps.Status == PromptStatus.Cancel) return;
                if (ps.Status == PromptStatus.OK) n.PromptStyle = ps.StringResult == "Window" ? PromptStyles.Ui : PromptStyles.CommandLine;
                // last, so scripts written for the questions before it keep working
                var lc = Ask.Keywords(ed, new PromptKeywordOptions($"\nDocs also cover the CUIX files AutoCAD has loaded [Yes/No] <{(s.LoadedCustomization ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (lc.Status == PromptStatus.Cancel) return;
                n.LoadedCustomization = lc.Status == PromptStatus.OK ? lc.StringResult == "Yes" : s.LoadedCustomization;
                var cr = Ask.Keywords(ed, new PromptKeywordOptions($"\nBuild Docs captures every ribbon tab first [Yes/No] <{(s.CaptureRibbon ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (cr.Status == PromptStatus.Cancel) return;
                n.CaptureRibbon = cr.Status == PromptStatus.OK ? cr.StringResult == "Yes" : s.CaptureRibbon;
                var aw = Ask.Keywords(ed, new PromptKeywordOptions($"\nThe capture also visits the other workspaces [Yes/No] <{(s.CaptureAllWorkspaces ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (aw.Status == PromptStatus.Cancel) return;
                n.CaptureAllWorkspaces = aw.Status == PromptStatus.OK ? aw.StringResult == "Yes" : s.CaptureAllWorkspaces;
                var tf = Ask.Keywords(ed, new PromptKeywordOptions($"\nTdoc brings the UI to the front before each picture [Yes/No] <{(s.TdocBringToFront ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (tf.Status == PromptStatus.Cancel) return;
                n.TdocBringToFront = tf.Status == PromptStatus.OK ? tf.StringResult == "Yes" : s.TdocBringToFront;
                var ta = Ask.Keywords(ed, new PromptKeywordOptions($"\nTdoc draws green numbered boxes where the user gives input [Yes/No] <{(s.TdocAnnotate ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (ta.Status == PromptStatus.Cancel) return;
                n.TdocAnnotate = ta.Status == PromptStatus.OK ? ta.StringResult == "Yes" : s.TdocAnnotate;
                var td = Ask.String(ed, $"\nTdoc pause before each picture in milliseconds, 0 to {RetraceSettings.MaxTdocStepDelayMs} <{s.TdocStepDelayMs}> (Enter keeps): ");
                if (td.Status == PromptStatus.Cancel) return;
                var tdv = (td.StringResult ?? "").Trim();
                if (tdv.Length > 0)
                {
                    if (int.TryParse(tdv, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var ms)) n.TdocStepDelayMs = ms;
                    else ed.WriteMessage($"\nTdoc pause not changed: \"{tdv}\" is not a number.\n");
                }
                var st = Ask.String(ed, $"\nSuite step timeout in seconds, {RetraceSettings.MinSuiteTimeoutSeconds} to {RetraceSettings.MaxSuiteTimeoutSeconds} <{s.SuiteStepTimeoutSeconds}> (Enter keeps): ");
                if (st.Status == PromptStatus.Cancel) return;
                var stv = (st.StringResult ?? "").Trim();
                if (stv.Length > 0)
                {
                    if (int.TryParse(stv, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var secs)) n.SuiteStepTimeoutSeconds = secs;
                    else ed.WriteMessage($"\nSuite step timeout not changed: \"{stv}\" is not a number.\n");
                }
                // last, so scripts written for the questions before them keep working
                var cm = Ask.Keywords(ed, new PromptKeywordOptions($"\nCheckpoints verify the model-space entities (checkModelSpace) [Yes/No] <{(s.CheckModelSpace ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (cm.Status == PromptStatus.Cancel) return;
                n.CheckModelSpace = cm.Status == PromptStatus.OK ? cm.StringResult == "Yes" : s.CheckModelSpace;
                var bc = Ask.Keywords(ed, new PromptKeywordOptions($"\nBasic check at the end of the test (basicCheck) [Yes/No] <{(s.BasicCheck ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (bc.Status == PromptStatus.Cancel) return;
                n.BasicCheck = bc.Status == PromptStatus.OK ? bc.StringResult == "Yes" : s.BasicCheck;
                var bi = Ask.String(ed, $"\nBasic check counts: {string.Join(", ", BasicCheckRules.AllItems)} <{string.Join(",", s.EffectiveBasicCheckItems())}> (comma list, Enter keeps, . resets): ");
                if (bi.Status == PromptStatus.Cancel) return;
                var biv = (bi.StringResult ?? "").Trim();
                if (biv == "." || biv.Equals("default", StringComparison.OrdinalIgnoreCase)) n.BasicCheckItems = new(BasicCheckRules.AllItems);
                else if (biv.Length > 0)
                {
                    var chosen = BasicCheckRules.Clean(biv.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries));
                    if (chosen.Count > 0) n.BasicCheckItems = chosen;
                    else ed.WriteMessage($"\nBasic check counts not changed: \"{biv}\" names none of {string.Join(", ", BasicCheckRules.AllItems)}.\n");
                }
                var ar = Ask.Keywords(ed, new PromptKeywordOptions($"\nDraw a green arrow at each click of a replay and in Tdoc pictures (showClickArrows) [Yes/No] <{(s.ShowClickArrows ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (ar.Status == PromptStatus.Cancel) return;
                n.ShowClickArrows = ar.Status == PromptStatus.OK ? ar.StringResult == "Yes" : s.ShowClickArrows;
                // the two questions that were here (testDocArrows, drawingClickArrows) keep their places, so a script answering the later ones still lines up
                var mk = Ask.String(ed, $"\nMarkers drawn on the pictures of the test document (markers): letters of {Markers.All} (c click, i input, p point, e object, r result), or none <{(s.PictureMarkers.Length == 0 ? "none" : s.PictureMarkers)}> (Enter keeps). The pictures are saved clean: change this later and write the document again: ");
                if (mk.Status == PromptStatus.Cancel) return;
                var mkt = (mk.StringResult ?? "").Trim();
                if (mkt.Length > 0)
                {
                    var letters = mkt.Replace(",", "").Replace(" ", "").ToLowerInvariant();
                    if (letters == "none") n.PictureMarkers = "";
                    else if (letters.Length > 0 && letters.All(c => Markers.All.IndexOf(c) >= 0)) n.PictureMarkers = letters;
                    else ed.WriteMessage($"\nMarkers not changed: \"{mkt}\" is not made of the letters {Markers.All} (or none).\n");
                }
                var ov = Ask.Keywords(ed, new PromptKeywordOptions($"\nThe test document starts with an overview page (overviewPage) [Yes/No] <{(s.OverviewPage ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (ov.Status == PromptStatus.Cancel) return;
                n.OverviewPage = ov.Status == PromptStatus.OK ? ov.StringResult == "Yes" : s.OverviewPage;
                var sm = Ask.String(ed, $"\nPictures of the test and training documents (screenshotMode): smart or classic <{s.ScreenshotMode}>: ");
                if (sm.Status == PromptStatus.Cancel) return;
                var smt = (sm.StringResult ?? "").Trim();
                if (smt.Length > 0)
                {
                    var smv = ScreenshotModes.Normalize(smt, out var smKnown);
                    if (!smKnown) ed.WriteMessage($"\nScreenshot mode not changed: \"{smt}\" is not classic or smart.\n");
                    else n.ScreenshotMode = smv;
                }
                var pz = Ask.String(ed, $"\nAfter a test, set the model-space view (postTestZoom): none, extents, lastEntity or lastEntity:40 (a share of the drawing extents: {PostTestZoomModes.AllowedPercentsText} %) <{s.PostTestZoom}>: ");
                if (pz.Status == PromptStatus.Cancel) return;
                var pzt = (pz.StringResult ?? "").Trim();
                if (pzt.Length > 0)
                {
                    var pzv = PostTestZoomModes.Normalize(pzt, out var pzKnown);
                    if (!pzKnown) ed.WriteMessage($"\nPost-test zoom not changed: \"{pzt}\" is not none, extents, lastEntity or lastEntity:NN; NN is {PostTestZoomModes.AllowedPercentsText}.\n");
                    else n.PostTestZoom = pzv;
                }
                var rz = Ask.String(ed, $"\nWhile a test runs or is recorded, set the model-space view after each command that creates objects (recordZoom): none, extents, lastEntity or lastEntity:40 (a share of the drawing extents: {PostTestZoomModes.AllowedPercentsText} %) <{s.RecordZoom}>: ");
                if (rz.Status == PromptStatus.Cancel) return;
                var rzt = (rz.StringResult ?? "").Trim();
                if (rzt.Length > 0)
                {
                    var rzv = RecordZoomRules.Normalize(rzt);
                    if (!PostTestZoomModes.IsKnown(rzt)) ed.WriteMessage($"\nTest record execution not changed: \"{rzt}\" is not none, extents, lastEntity or lastEntity:NN; NN is {PostTestZoomModes.AllowedPercentsText}.\n");
                    else n.RecordZoom = rzv;
                }
                var rs = Ask.String(ed, $"\nWhen a recording starts from the Retrace tab, switch the ribbon to (recordStartTab): home, last or stay <{Retrace.Core.RecordStartTab.Normalize(s.RecordStartTab)}>: ");
                if (rs.Status == PromptStatus.Cancel) return;
                var rst = (rs.StringResult ?? "").Trim();
                if (rst.Length > 0)
                {
                    if (!Retrace.Core.RecordStartTab.IsKnown(rst)) ed.WriteMessage($"\nRecord start tab not changed: \"{rst}\" is not home, last or stay.\n");
                    else n.RecordStartTab = rst;
                }
                var sd = Ask.Keywords(ed, new PromptKeywordOptions($"\nUnder SDI, throw away the unsaved changes of the open drawing when a test starts (sdiDiscardChanges; unsaved work is lost) [Yes/No] <{(s.SdiDiscardChanges ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (sd.Status == PromptStatus.Cancel) return;
                n.SdiDiscardChanges = sd.Status == PromptStatus.OK ? sd.StringResult == "Yes" : s.SdiDiscardChanges;
                var ht = Ask.Keywords(ed, new PromptKeywordOptions($"\nHide the Retrace tab while a recording runs (hideTabWhileRecording) [Yes/No] <{(s.HideTabWhileRecording ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (ht.Status == PromptStatus.Cancel) return;
                n.HideTabWhileRecording = ht.Status == PromptStatus.OK ? ht.StringResult == "Yes" : s.HideTabWhileRecording;
                var ap = Ask.Keywords(ed, new PromptKeywordOptions($"\nUnder each picture of the test document, also show every picture of the step (allPictures) [Yes/No] <{(s.AllPictures ? "Yes" : "No")}>: ", "Yes No") { AllowNone = true });
                if (ap.Status == PromptStatus.Cancel) return;
                n.AllPictures = ap.Status == PromptStatus.OK ? ap.StringResult == "Yes" : s.AllPictures;
                SaveAndReport(ed, n);
                return;
            }
            var w = new SettingsWindow(s);
            AcApp.ShowModalWindow(AcApp.MainWindow.Handle, w, false);   // not persisted: WindowPlacement centres it on AutoCAD every time
            if (w.Saved) SaveAndReport(ed, w.Result);
            else ed.WriteMessage("\nSettings unchanged.\n");
        }
        catch (Exception ex) { Log.Error("RETRACESETTINGS", ex); ed.WriteMessage($"\nRETRACESETTINGS failed: {ex.Message}\n"); }
    }

    static void SaveAndReport(Editor ed, RetraceSettings n)
    {
        if (n.UnreadableNotice() is { } unreadable) ed.WriteMessage("\n" + unreadable + "\n");
        if (!n.Save(out var err)) { ed.WriteMessage($"\nCould not save settings: {err}\n"); return; }
        n.EnsureFolders();
        RibbonInstaller.ApplyPosition(n.RibbonTabPosition);
        CheckpointKey.Reload();
        RibbonInstaller.ShowCheckpointKey();
        ed.WriteMessage("\nSettings saved.\n" + Describe(n));
    }

    /// <summary>Enter keeps the current value; '.' or 'default' resets to the default (for the source folder: clears it).</summary>
    static string? AskPath(Editor ed, string label, string current, string dflt, Ask.Of kind = Ask.Of.Folder)
    {
        var r = Ask.String(ed, $"\n{label} <{(current.Length == 0 ? "not set" : current)}> (Enter keeps, . resets): ", kind,
            "path:" + new string(label.TakeWhile(c => c != '(').ToArray()).Trim().ToLowerInvariant(),   // recent places of this question only
            kind == Ask.Of.File ? "Programs (*.exe;*.cmd;*.bat)|*.exe;*.cmd;*.bat|All files (*.*)|*.*" : null, initial: current);
        if (r.Status == PromptStatus.Cancel) return null;
        var t = (r.StringResult ?? "").Trim().Trim('"');
        if (t.Length == 0) return current;
        if (t == "." || t.Equals("default", StringComparison.OrdinalIgnoreCase)) return dflt.Length == 0 ? "." : dflt;
        return t;
    }

    static string Describe(RetraceSettings s)
    {
        static string Mark(string p) => p.Length == 0 ? "(not set)" : Directory.Exists(p) || File.Exists(p) ? "exists" : "missing (created on use)";
        return $"  Source folder    : {(s.Source.Length == 0 ? "(not set; RETRACEDOCS asks)" : s.Source)}  [{Mark(s.Source)}]\n" +
               $"  Docs folder      : {s.Docs}  [{Mark(s.Docs)}]\n" +
               $"  Tests folder     : {s.Tests}  [{Mark(s.Tests)}]\n" +
               $"  Captures folder  : {s.Captures}  [{Mark(s.Captures)}]\n" +
               $"  Editor           : {s.Editor}{(string.IsNullOrWhiteSpace(s.EditorPath) ? " (default)" : "")}\n" +
               $"  Screenshots      : {(s.Screenshots ? "on" : "off")} (while recording)\n" +
               $"  Dialog values    : {(s.DialogValues ? "on" : "off")} (changed fields of dialogs, while recording)\n" +
               $"  Fill dialogs     : {(s.AutoFillDialogs ? "on" : "off")} (RETRACERUN fills a dialog with the recorded values and closes it)\n" +
               $"  Review checks    : {(s.ReviewCheckpoints ? "on" : "off")} (after Stop, the checkpoints window opens to rename them)\n" +
               $"  Show driven UI   : {(s.ShowDrivenUi ? "on" : "off")} (Run test opens a rolled-up or auto-hidden palette while it drives it)\n" +
               $"  Word export      : {(s.ExportDocx ? "on" : "off")} (steps.docx next to steps.md)\n" +
               $"  Excel export     : {(s.ExportXlsx ? "on" : "off")} (steps.xlsx next to steps.md)\n" +
               $"  Ribbon tab       : {RibbonTabPosition.Normalize(s.RibbonTabPosition)} (afterHome, first, last, after:<tab id or title>)\n" +
               $"  Record start tab : {Retrace.Core.RecordStartTab.Normalize(s.RecordStartTab)} (home, last, stay: the ribbon tab shown once a recording has started from the Retrace tab)\n" +
               $"  Hide tab (rec)   : {(s.HideTabWhileRecording ? "on (the Retrace tab is hidden while a recording runs and shown again when it stops)" : "off")}\n" +
               $"  Capture ribbon   : {(s.CaptureRibbon ? "on (Build Docs captures every ribbon tab first: pictures, not wireframes)" : "off (the last captures, else wireframes)")}\n" +
               $"  All workspaces   : {(s.CaptureAllWorkspaces ? "on (the capture also visits the other workspaces; unsaved workspace changes are lost)" : "off")}\n" +
               $"  Loaded CUIX      : {(s.LoadedCustomization ? "documented too (the main .cuix, partials, enterprise file AutoCAD has loaded)" : "not documented")}\n" +
               $"  Prompts          : {(s.UiPrompts ? "window (on top, Browse and recent places; scripts, LISP and FILEDIA 0 use the command line)" : "command line")}\n" +
               $"  Tdoc front       : {(s.TdocBringToFront ? "on" : "off")} (RETRACETDOC brings AutoCAD, the dialog or the palette to the front before each picture)\n" +
               $"  SDI discard      : {(s.SdiDiscardChanges ? "on (a test started under SDI throws away the unsaved changes of the open drawing)" : "off (a test refuses to start over a drawing with unsaved changes)")}\n" +
               $"  Click arrows     : {(s.ShowClickArrows ? "on" : "off")} (a green arrow at each click of a replay, and in Tdoc pictures)\n" +
               $"  Markers          : {(s.PictureMarkers.Length == 0 ? "none" : s.PictureMarkers)} (letters of {Markers.All} drawn on the pictures of the test document when it is written: c click, i input, p point, e object, r result; the pictures themselves are saved clean)\n" +
               $"  Overview page    : {(s.OverviewPage ? "on" : "off")} (the test document starts with an overview page)\n" +
               $"  All pictures     : {(s.AllPictures ? "on" : "off")} (every picture of a step under its composed picture)\n" +
               $"  Screenshot mode  : {s.ScreenshotMode} (smart, the default: zoom on what was clicked, 1:1 crops; classic: one picture of the whole AutoCAD window per step; in the test and training documents)\n" +
               $"  Post-test zoom   : {s.PostTestZoom} (none, extents, lastEntity, lastEntity:NN with NN % of the drawing extents: the model-space view after a replayed test's last step, before the end-of-test pictures)\n" +
               $"  Record zoom      : {s.RecordZoom} (none, extents, lastEntity, lastEntity:NN with NN % of the drawing extents: the model-space view after each command that creates objects, while recording and replaying)\n" +
               $"  Tdoc boxes       : {(s.TdocAnnotate ? "on" : "off")} (green numbered boxes on the pictures where the user gives input)\n" +
               $"  Tdoc pause       : {s.TdocStepDelayMs} ms (before each picture, so the screen has repainted)\n" +
               $"  Suite timeout    : {s.SuiteStepTimeoutSeconds} s (RETRACESUITE cancels a step that runs longer and records the test as ERROR)\n" +
               $"  Status board     : {(s.StatusBoard ? "on" : "off")} (Retrace writes what it is doing to retrace-<acad pid>.json in the AutoCAD status board folder; set in the Settings window or settings.json)\n" +
               $"  Model-space check: {(s.CheckModelSpace ? "on" : "off (checkpoints skip the entity counts and the geometry hash)")}\n" +
               $"  Basic check      : {(s.BasicCheck ? "on (" + string.Join(", ", s.EffectiveBasicCheckItems()) + ")" : "off")} (counts at the end of the test against the end of the recording)\n" +
               $"  Checkpoint key   : {(s.CheckpointChord(out var warn) is { } kc ? kc.Format() : "off")} (while recording; Ctrl+Shift+K, F8, None = off){(warn.Length > 0 ? "\n  WARNING: " + warn : "")}\n";
    }

    // ---- docs and guide --------------------------------------------------------------------------------------------

    /// <summary>RETRACEDOCS: the engine builds the docs (guide, reference, test plans, recordings) in the background.</summary>
    public void BuildDocs()
    {
        var ed = Ed; if (ed == null) return;
        try
        {
            var s = RetraceSettings.Load();
            if (!Directory.Exists(s.Source))
            {
                var picked = AskSourceFolder(ed, s.Source);
                if (picked == null) { ed.WriteMessage("\nRETRACEDOCS: no source folder; cancelled.\n"); return; }
                s.SourceFolder = picked;
                if (s.UnreadableNotice() is { } unreadable) ed.WriteMessage("\nRETRACEDOCS: " + unreadable + "\n");
                s.Save(out _);
            }
            if (!Directory.Exists(s.Source)) { ed.WriteMessage($"\nRETRACEDOCS: source folder not found: {s.Source}\n"); return; }
            s.EnsureFolders();
            var loaded = s.LoadedCustomization ? LoadedCustomization() : [];   // read now, in the command (COM)
            // the ribbon as AutoCAD draws it, so the docs show pictures, not wireframes: every tab is shown in turn first (a few minutes
            // for AutoCAD Electrical's ~70 tabs), then the engine builds in the background
            if (s.CaptureRibbon)
            {
                if (RibbonCapture.Running) { ed.WriteMessage("\nRETRACEDOCS: a ribbon capture is running; run it again when that is done.\n"); return; }
                if (Recorder.Instance.IsRecording)
                    ed.WriteMessage("\nRETRACEDOCS: a test is being recorded, so the ribbon is not captured now (its tab changes would be recorded); the last captures are used.\n");
                else
                {
                    var spaces = s.CaptureAllWorkspaces ? OtherWorkspaces(ed) : [];
                    var why = RibbonCapture.StartForDocs(s.Captures, ed, msg => { Print("RETRACEDOCS: " + msg); StartDocsBuild(s, loaded); }, out var tabs, spaces);
                    if (why == null)
                    {
                        var secs = tabs * 1.1 + spaces.Count * 30;
                        ed.WriteMessage($"\nRETRACEDOCS: capturing the {tabs} ribbon tabs{(spaces.Count > 0 ? $", then those of {spaces.Count} more workspace(s)" : "")} first " +
                                        $"(about {Math.Max(1, (int)Math.Ceiling(secs / 60))} min; leave AutoCAD as it is), then building the docs.\n");
                        return;
                    }
                    ed.WriteMessage($"\nRETRACEDOCS: the ribbon is not captured ({why}); the last captures are used.\n");
                }
            }
            StartDocsBuild(s, loaded);
        }
        catch (Exception ex) { Log.Error("RETRACEDOCS", ex); ed.WriteMessage($"\nRETRACEDOCS failed: {ex.Message}\n"); }
    }

    /// <summary>The workspaces of the main and enterprise customization files (their WorkspaceRoot only), for the ribbon capture to switch
    /// through. Empty, with a message, when WSAUTOSAVE is on: switching would save the temporary state into the user's customization file.</summary>
    static List<string> OtherWorkspaces(Editor ed)
    {
        try
        {
            if (Convert.ToInt32(AcApp.GetSystemVariable("WSAUTOSAVE")) != 0)
            {
                ed.WriteMessage("\nRETRACEDOCS: WSAUTOSAVE is on, so the other workspaces are not visited (switching would save into your customization file).\n");
                return [];
            }
        }
        catch (Exception ex) { Log.Error("WSAUTOSAVE", ex); return []; }
        var names = new List<string>();
        foreach (var f in LoadedCustomization())   // menu groups' files whatever loadedCustomization says: only their workspace names are read
            try { names.AddRange(Retrace.Engine.Scan.Cuix.CuixReader.WorkspaceNames(f)); }
            catch (Exception ex) { Log.Info($"workspaces of {f}: {ex.Message}"); }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Queues the docs build (engine, background thread) and says so.</summary>
    void StartDocsBuild(RetraceSettings s, IReadOnlyList<string> loaded)
    {
        var disp = Dispatcher.CurrentDispatcher;
        var index = s.GuideIndex;
        var wait = EngineJobs.IsRunning;
        if (!EngineJobs.BuildDocs(s, r => disp.BeginInvoke(() => GuideDone(r, index)), out var runErr, loaded)) { Print($"RETRACEDOCS: {runErr}"); return; }
        if (loaded.Count > 0) Print($"RETRACEDOCS: also documenting the {loaded.Count} customization file(s) AutoCAD has loaded: {string.Join(", ", loaded.Select(Path.GetFileName))}");
        Print($"RETRACEDOCS: {(wait ? "another Retrace job is running; the docs are queued and built right after it" : "building the docs")} from {s.Source}\n  into {s.Docs}\n  AutoCAD stays usable; a message appears here when it is done.");
    }

    /// <summary>The customization files AutoCAD has loaded: each menu group's file (the main .cuix and its partials, read over COM) and the
    /// enterprise file (ENTERPRISEMENU), as full paths that exist. A name without a folder is looked up on AutoCAD's support path. One menu
    /// group that cannot be read is logged and skipped. UI thread (COM).</summary>
    static List<string> LoadedCustomization()
    {
        var found = new List<string>();
        var db = AcApp.DocumentManager.MdiActiveDocument?.Database;
        void Add(string? p)
        {
            p = p?.Trim();
            if (string.IsNullOrEmpty(p) || p == ".") return;   // ENTERPRISEMENU "." = none
            // a menu group's file name may come without its extension, or without its folder
            foreach (var c in new[] { p, p + ".cuix", p + ".cui" })
            {
                if (!c.EndsWith(".cuix", StringComparison.OrdinalIgnoreCase) && !c.EndsWith(".cui", StringComparison.OrdinalIgnoreCase)) continue;
                var full = Path.IsPathRooted(c) ? c : Find(c);
                if (full == null || !File.Exists(full)) continue;
                if (!found.Contains(full, StringComparer.OrdinalIgnoreCase)) found.Add(full);
                return;
            }
        }
        string? Find(string name)
        {
            try { return db == null ? null : HostApplicationServices.Current.FindFile(name, db, FindFileHint.Default); }
            catch (Exception) { return null; }   // not on the support path
        }
        try
        {
            foreach (dynamic g in ((dynamic)Autodesk.AutoCAD.ApplicationServices.Application.AcadApplication).MenuGroups)
            {
                try { Add((string?)g.MenuFileName); }
                catch (Exception ex) { Log.Error("loaded customization: a menu group", ex); }
            }
        }
        catch (Exception ex) { Log.Error("loaded customization: menu groups", ex); }
        try { Add(AcApp.GetSystemVariable("ENTERPRISEMENU") as string); }
        catch (Exception ex) { Log.Error("loaded customization: ENTERPRISEMENU", ex); }
        return found;
    }

    static string? AskSourceFolder(Editor ed, string current)
    {
        if (Ask.InWindow())
        {
            var a = Ask.String(ed, "\nFolder with the code, CUIX and DCL files to document: ", Ask.Of.Folder, "folder", initial: Directory.Exists(current) ? current : "");
            var p = a.Status == PromptStatus.OK ? a.StringResult.Trim().Trim('"') : "";
            return p.Length == 0 ? null : p;
        }
        if (FileDialogsOn())
        {
            var d = new Microsoft.Win32.OpenFolderDialog { Title = "Folder with the code, CUIX and DCL files to document" };
            if (Directory.Exists(current)) d.InitialDirectory = current;
            return d.ShowDialog() == true ? d.FolderName : null;
        }
        var r = ed.GetString(new PromptStringOptions("\nFolder with the code, CUIX and DCL files to document: ") { AllowSpaces = true });
        var t = r.Status == PromptStatus.OK ? r.StringResult.Trim().Trim('"') : "";
        return t.Length == 0 ? null : t;
    }

    /// <summary>Runs on the UI thread (dispatcher), outside any command: prints, and offers to open the guide.</summary>
    void GuideDone(EngineResult r, string index)
    {
        try
        {
            if (r.Success)
            {
                // No "open it now?" box: it popped up unasked, could sit hidden behind AutoCAD, and a box still open at exit kept acad.exe running.
                Print("RETRACEDOCS: done.\n" + string.Join("\n", r.Messages.TakeLast(4).Concat(r.Warnings.Take(10).Select(w => "warning: " + w)).Select(l => "  " + l)) + $"\n  Guide: {index}\n  Open it with RETRACEGUIDE.");
            }
            else if (r.Cancelled) Print("RETRACEDOCS: cancelled.");
            else Print($"RETRACEDOCS FAILED: {r.Error}");
        }
        catch (Exception ex) { Log.Error("GuideDone", ex); }
    }

    /// <summary>RETRACEGUIDE: the guide palette inside AutoCAD (reads and edits the guide).</summary>
    public void Guide()
    {
        var ed = Ed;
        try
        {
            // the Guide palette is the normal way; shell-open the guide only if the palette cannot be shown (e.g. no WebView2 runtime)
            try { GuidePalette.Show(); return; }
            catch (Exception ex) { Log.Error("guide palette", ex); }
            var s = RetraceSettings.Load();
            var index = s.GuideIndex;
            if (File.Exists(index)) { OpenPath(index, Path.GetDirectoryName(index)!); ed?.WriteMessage($"\nOpening {index}\n"); }
            else
            {
                ed?.WriteMessage($"\nNo guide yet at {index}. Run RETRACEDOCS first.\n");
                if (Directory.Exists(s.Docs)) OpenFolderPath(s.Docs);
            }
        }
        catch (Exception ex) { Log.Error("RETRACEGUIDE", ex); ed?.WriteMessage($"\nRETRACEGUIDE failed: {ex.Message}\n"); }
    }

    // ---- steps (steps.md next to the recording) ---------------------------------------------------------------

    /// <summary>Runs the engine in the background (EngineJobs.WriteSteps). Never throws; the session is kept whatever happens.
    /// openWhenDone: show the script when it is written (RETRACESTEPS for a session without one).</summary>
    void BuildScript(string sessionPath, bool openWhenDone, bool reviewWhenDone = false)
    {
        try
        {
            var s = RetraceSettings.Load();
            bool docx = s.ExportDocx, xlsx = s.ExportXlsx;
            var md = TestFolders.ScriptPath(sessionPath);
            var disp = Dispatcher.CurrentDispatcher;
            var wait = EngineJobs.IsRunning;
            if (!EngineJobs.WriteSteps(sessionPath, docx, xlsx, r => disp.BeginInvoke(() => ScriptDone(r, sessionPath, md, openWhenDone, reviewWhenDone)), out var runErr, s.GuideOptions()))
            { Print($"Steps not written: {runErr} Run RETRACESTEPS in a moment."); return; }
            Print(wait ? "Another Retrace job is running; the steps are queued and written right after it..." : "Writing the steps in the background...");
        }
        catch (Exception ex) { Log.Error("BuildScript", ex); Print("Steps not written: " + ex.Message); }
    }

    void ScriptDone(EngineResult r, string sessionPath, string md, bool openWhenDone, bool reviewWhenDone = false)
    {
        try
        {
            if (r.Script != null && File.Exists(r.Script))
            {
                Print("Steps: " + r.Script);
                if (r.Docx != null) Print("  Word:  " + r.Docx);
                if (r.Xlsx != null) Print("  Excel: " + r.Xlsx);
                foreach (var w in r.Warnings) Print("  warning: " + w);
                if (!r.Success) Print($"  Word / Excel export failed: {r.Error}");
                if (openWhenDone) OpenScriptFile(r.Script);
                if (reviewWhenDone) ReviewAfterStop(sessionPath);
            }
            else if (r.Cancelled) Print("Steps cancelled. The recording is kept: " + sessionPath);
            else Print($"Steps FAILED: {r.Error}. The recording is kept: {sessionPath}");
        }
        catch (Exception ex) { Log.Error("ScriptDone", ex); }
    }

    /// <summary>RETRACESTEPS: the steps of the newest test; written first if they do not exist yet.</summary>
    public void OpenScript()
    {
        var ed = Ed;
        try
        {
            var dir = RetraceSettings.Load().Tests;
            var newest = TestFolders.Newest(dir);
            if (newest == null) { ed?.WriteMessage($"\nNo tests yet in {dir}.\n"); return; }
            var md = TestFolders.ScriptPath(newest);
            if (File.Exists(md)) OpenScriptFile(md);
            else BuildScript(newest, openWhenDone: true);
        }
        catch (Exception ex) { Log.Error("RETRACESTEPS", ex); ed?.WriteMessage($"\nRETRACESTEPS failed: {ex.Message}\n"); }
    }

    /// <summary>The script viewer (a window with the page and its pictures); the default app for .md if it cannot be shown.</summary>
    void OpenScriptFile(string md)
    {
        try
        {
            if (ScriptViewer.Open(md)) { Print("Opened " + md); return; }
        }
        catch (Exception ex) { Log.Error("script viewer", ex); }
        OpenPath(md, Path.GetDirectoryName(md)!);
    }

    /// <summary>-RETRACETAB: asks Show / Hide / Toggle on the command line (the form for scripts and automation: never a window) and prints what the tab is now.</summary>
    public void TabCommandLine()
    {
        var ed = Ed; if (ed == null) return;
        try
        {
            var k = new PromptKeywordOptions("\nRetrace tab [Show/Hide/Toggle] <Toggle>: ", "Show Hide Toggle") { AllowNone = true };
            k.Keywords.Default = "Toggle";
            var r = ed.GetKeywords(k);
            if (r.Status != PromptStatus.OK && r.Status != PromptStatus.None) return;
            var how = QatRules.Keyword(r.Status == PromptStatus.OK ? r.StringResult : "") ?? "Toggle";
            Print(RibbonInstaller.SetTab(how, "-RETRACETAB " + how));
        }
        catch (Exception ex) { Log.Error("-RETRACETAB", ex); ed.WriteMessage($"\n-RETRACETAB failed: {ex.Message}\n"); }
    }

    /// <summary>RETRACEFOLDER [Root/Tests/Captures/Docs]: opens one of Retrace's folders in Explorer (asks when the keyword was not typed, in the style the setting
    /// promptStyle says). <paramref name="commandLine"/>: -RETRACEFOLDER, the form the ribbon's Tests, Captures and Docs buttons type with their keyword; it always reads the keyword
    /// from the command line, because a window would never read the keyword the macro typed (it would stay in the input and run as an unknown command).</summary>
    public void Folder(bool commandLine = false)
    {
        var ed = Ed; if (ed == null) return;
        using var cl = commandLine ? Ask.CommandLineOnly() : null;
        try
        {
            var k = new PromptKeywordOptions("\nFolder to open [Root/Tests/Captures/Docs] <Tests>: ", "Root Tests Captures Docs") { AllowNone = true };
            k.Keywords.Default = "Tests";
            var kr = Ask.Keywords(ed, k);
            if (kr.Status != PromptStatus.OK && kr.Status != PromptStatus.None) return;
            OpenFolder(kr.Status == PromptStatus.OK ? kr.StringResult : "Tests");
        }
        catch (Exception ex) { Log.Error("RETRACEFOLDER", ex); ed.WriteMessage($"\nRETRACEFOLDER failed: {ex.Message}\n"); }
    }

    /// <summary>Opens a folder by keyword: Root, Tests, Captures or Docs (the effective folders from the settings).</summary>
    public void OpenFolder(string which)
    {
        var ed = Ed;
        try
        {
            var s = RetraceSettings.Load();
            var dir = which switch
            {
                "Root" => s.RootDir,
                "Captures" => s.Captures,
                "Docs" => s.Docs,
                _ => s.Tests,
            };
            Directory.CreateDirectory(dir);
            OpenFolderPath(dir);
            ed?.WriteMessage($"\n{dir}\n");
        }
        catch (Exception ex) { Log.Error("open folder", ex); ed?.WriteMessage($"\nCould not open the folder: {ex.Message}\n"); }
    }

    /// <summary>Default app for the file; if that fails or nothing is associated, the folder in Explorer.</summary>
    static void OpenPath(string file, string folder)
    {
        try { Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error("shell execute " + file, ex); OpenFolderPath(folder); }
    }

    static void OpenFolderPath(string dir) => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"") { UseShellExecute = true });
}
