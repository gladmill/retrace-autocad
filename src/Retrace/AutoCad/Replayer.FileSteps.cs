using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Retrace.Core;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Core.Application;

namespace Retrace.AutoCad;

/// <summary>What a run does itself instead of AutoCAD's own insert and save dialogs, how it selects the objects the test made, and the comparison of each step's result with the recording.</summary>
sealed partial class Replayer
{
    readonly ChangeTracker _changes = new();   // what the running step makes: which object of this run stands for which recorded one
    int _openStep = -1;                        // the step (0-based) whose result is still to be looked at
    Func<ChangeTracker.StepObjects?, string?>? _verify;   // the step's own check, once it has settled: null = right
    string? _stepNote; bool _stepUnverified;   // for the step's result line
    SelectionPlan? _selection;                 // how the selections of the running step are made
    readonly List<SelectionFacts> _selected = new();   // what AutoCAD reported as selected since the step began

    /// <summary>What the run knows of the handles of one drawing (each drawing counts its own).</summary>
    sealed class DrawingHandles
    {
        public readonly Dictionary<string, string> Now = new(StringComparer.OrdinalIgnoreCase);   // handle in the recording of an object the test made -> its handle in this run
        public readonly HashSet<string> Unknown = new(StringComparer.OrdinalIgnoreCase);          // handles in the recording of objects the test made that cannot be told apart in this run
        public long Seed;                                                                         // the first handle that was free when the run came to the drawing: an object below it was there
    }
    readonly List<(IntPtr Db, DrawingHandles Known)> _drawings = new();
    DrawingHandles _known = new();   // of the drawing the running step works in
    readonly Dictionary<string, DrawingHandles> _savedHandles = new(StringComparer.OrdinalIgnoreCase);   // of the drawings the run saved, by file
    object? _attreq;                 // ATTREQ before an insert of the run turned it off; null = nothing to put back

    /// <summary>The run goes by itself in a drawing of its own (RETRACERUN, a suite, a regression test): inserts and saves are done without AutoCAD's dialogs. A Tdoc run shows the dialogs, its pictures are about them (but no replay can click in the Blocks palette);
    /// RETRACEREPLAY and RETRACESTEP work in the person's own drawing.</summary>
    bool DoesFiles(Step s) => _interactive && _mode == ReplayMode.Auto && (_tdoc == null || s.FromBlocksPalette);

    bool Covered(Step s) => s.CoveredBy != null && DoesFiles(s);

    bool _dropSelected;
    DateTime _askedAt, _answeredAt;   // AutoCAD asked for objects; it got an answer (or a command or LISP started or ended)
    static readonly TimeSpan StuckAfter = TimeSpan.FromSeconds(10);

    /// <summary>The input of the step is used up and AutoCAD still asks for objects: a click that hit nothing began a window. True when the run ended for it.</summary>
    bool StuckSelecting()
    {
        if (_openStep < 0 || _openStep == _i || _mode == ReplayMode.Step || _selection is not { Expected.Count: > 0 } sel || _deferred != null || _dialog.Active || _modalDepth > 0) return false;
        var asked = _watch.At > _askedAt ? _watch.At : _askedAt;
        var now = DateTime.Now;
        if (asked <= _answeredAt || now - asked < StuckAfter) return false;
        if (SelectionPlan.Missing(sel.Expected, _selected) is not { } wrong) return false;
        var at = _openStep; _openStep = -1; _verify = null; _selection = null;
        // under SDI apart from the sends of the run: the end of the run drops those
        try { if (_sdi) SdiDocs.Cancel(_doc); else SendTracked("\u0003\u0003"); } catch (Exception ex) { Log.Error("cancel selection", ex); }
        FailStep(at, wrong + ": AutoCAD still asks for objects" + (sel.Notes.Count > 0 ? $" ({string.Join("; ", sel.Notes)})" : ""));
        return true;
    }

    /// <summary>The steps right after an insert or a save that only led to it: done with it. At once, not when AutoCAD is quiet: a dialog an add-in shows as the command ends is the next step.</summary>
    void PassCovered(Step done)
    {
        if (done.Inserts == null && done.Save == null) return;
        while (_i < _steps.Count && Covered(_steps[_i])) SkipCovered(_steps[_i]);
    }

    void SkipCovered(Step s)
    {
        _result.Steps.Add(new StepResult { Index = _i + 1, Kind = s.Kind, Title = s.Title, Message = "not shown: " + s.CoveredBy });
        _i++; _shown = false;
    }

    void NoteSelection(PromptSelectionResult? r)
    {
        _answeredAt = DateTime.Now;
        try
        {
            if (r?.Status != PromptStatus.OK || r.Value == null || _selected.Count >= 1000) return;
            var ids = r.Value.GetObjectIds();
            _selected.Add(new(ids.Length, ids.Length <= 200 ? ids.Select(x => x.ObjectClass.DxfName).ToList() : null));
        }
        catch (Exception) { }   // an editor event: nothing may leave it
    }

    void BeginOfStep()
    {
        _askedAt = _answeredAt = DateTime.Now;
        _openStep = _i; _verify = null; _stepNote = null; _stepUnverified = false; _selection = null; _selected.Clear();
        Log.Safe("step result", () =>
        {
            var db = SdiDocs.DbId(_doc);
            var at = _drawings.FindIndex(d => SdiDocs.SameDb(d.Db, db));
            if (at < 0)
            {
                if (_sdi) _drawings.Clear();   // the drawing before is gone, and AutoCAD may use its address again
                var opened = _steps.Take(_i).LastOrDefault(x => x.Kind == "open")?.Drawing;
                if (opened == null || !_savedHandles.TryGetValue(opened, out var known)) known = new DrawingHandles { Seed = _doc.Database.Handseed.Value };
                at = _drawings.Count; _drawings.Add((db, known));
            }
            _known = _drawings[at].Known;
            _changes.Hook(_doc); _changes.Begin(_doc);
        });
    }

    /// <summary>The step that ran last has settled: its objects are linked with the recorded ones, and what it did is compared with the recording. False when it was not the same: the run ended.</summary>
    bool EndOfStep()
    {
        if (_openStep < 0 || _openStep == _i) return true;   // none, or it is still to be done (its picture is taken first, a person has to press Next, a palette is not ready)
        RestoreAttreq();
        var at = _openStep; _openStep = -1;
        ChangeTracker.StepObjects? made = null;
        Log.Safe("step objects", () => made = _changes.End(_doc));
        if (at < _steps.Count && _steps[at].Made is { } recorded)
        {
            foreach (var (was, now) in MadeObjects.Link(recorded, made?.Made ?? new(), _known.Unknown)) _known.Now[was] = now;
            Log.Info($"replay: step {at + 1} made {(made == null ? "nothing" : string.Join(", ", made.Made.Select(g => $"{g.Handles.Count} {g.Type}")))}; {_known.Now.Count} objects of the test known in this run, {_known.Unknown.Count} not");
        }
        string? wrong = null;
        if (_verify is { } verify) { _verify = null; wrong = verify(made); }
        if (wrong == null && _selection is { Expected.Count: > 0 } sel)
        {
            if (_selected.Count == 0) { _stepUnverified = true; AddNote($"AutoCAD did not report what was selected (expected {string.Join("; ", sel.Expected.Select(x => x.Words()))})"); }
            else wrong = SelectionPlan.Missing(sel.Expected, _selected);
        }
        var notes = _selection?.Notes.Where(n => n.IndexOf("by handle", StringComparison.Ordinal) < 0).ToList();   // the usual way is not worth a line
        if (notes is { Count: > 0 }) AddNote(string.Join("; ", notes));
        _selection = null;
        if (wrong != null && _mode == ReplayMode.Step) { AddNote(wrong); _stepUnverified = true; Say($"\n  WARNING: {wrong}\n"); wrong = null; }   // a person is looking and decides
        if (wrong != null) { FailStep(at, _stepNote == null ? wrong : $"{wrong} ({_stepNote})"); return false; }
        if (_stepNote != null && _result.Steps.LastOrDefault(x => x.Index == at + 1) is { } row)
        {
            row.Message = string.IsNullOrEmpty(row.Message) ? _stepNote : row.Message + "; " + _stepNote;
            if (_stepUnverified && row.Status == "ok") row.Status = StepResult.Unverified;
        }
        return true;
    }

    bool _startedSinceSend = true;   // a command or LISP started since the step's text was sent
    static readonly TimeSpan StartWait = TimeSpan.FromSeconds(15);

    /// <summary>The step's text was sent 2 s ago and nothing started. AutoCAD takes typed text when it is idle, which can be later (its window is not in front, it is still busy with the drawing). A step whose result is compared waits
    /// longer: compared too early, it would be a failure that is none.</summary>
    bool StartIsLate() => !_startedSinceSend && (_verify != null || _selection is { Expected.Count: > 0 }) && DateTime.Now - _sentAt < StartWait;

    void AddNote(string note) => _stepNote = _stepNote == null ? note : _stepNote + "; " + note;

    // ---- selections --------------------------------------------------------------------------

    SelectionPlan NewSelectionPlan(Step s) => _selection = new SelectionPlan
    {
        Lisp = s.Kind == "lisp" || s.LispClick || s.Lisp != null,
        Resolve = ResolveHandle,
        FromStart = h => _known.Now.ContainsKey(h) || (!_known.Unknown.Contains(h) && long.TryParse(h, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var v) && v < _known.Seed),
        Near = NearClicks,
    };

    string? ResolveHandle(string handle, string? dxf)
    {
        if (_known.Now.TryGetValue(handle, out var now)) return HandleExists(now, dxf) ? now : null;
        return !_known.Unknown.Contains(handle) && HandleExists(handle, dxf) ? handle : null;
    }

    /// <summary>Whether every one of the objects reaches into the area of the clicks (points of the current UCS), with a little room for the pickbox. Null = cannot tell.</summary>
    bool? NearClicks(IReadOnlyList<string> handles, IReadOnlyList<double[]> clicks)
    {
        try
        {
            var ucs = _doc.Editor.CurrentUserCoordinateSystem;
            var area = new Extents3d();
            foreach (var c in clicks) area.AddPoint(new Point3d(c[0], c[1], c.Length > 2 ? c[2] : 0).TransformBy(ucs));
            var room = 0.02 * Math.Max(area.MinPoint.DistanceTo(area.MaxPoint), Convert.ToDouble(AcApp.GetSystemVariable("VIEWSIZE")));
            using var tr = _doc.Database.TransactionManager.StartOpenCloseTransaction();
            foreach (var h in handles)
            {
                if (!HandleIds.TryGet(_doc.Database, h, out var id) || tr.GetObject(id, OpenMode.ForRead) is not Entity e) return null;
                Extents3d x; try { x = e.GeometricExtents; } catch (Exception) { return null; }
                if (x.MinPoint.X > area.MaxPoint.X + room || x.MaxPoint.X < area.MinPoint.X - room || x.MinPoint.Y > area.MaxPoint.Y + room || x.MaxPoint.Y < area.MinPoint.Y - room) return false;
            }
            return true;
        }
        catch (Exception ex) { Log.Info("replay: the clicks were not compared with the objects: " + ex.Message); return null; }
    }

    /// <summary>The step's text is built: when a selection of it cannot be made the run stops before the step (false). Objects that must be selected before a LISP routine starts are put in front of the text.</summary>
    bool SelectionsPossible(ref string? text)
    {
        if (_selection is not { } sel) return true;
        foreach (var n in sel.Notes) Log.Info($"replay: step {_i + 1}: {n}");
        if (sel.Problem is { } problem && _mode != ReplayMode.Step) { _selection = null; _deferred = null; FailStep(_i, problem); return false; }
        if (sel.Previous is { Count: > 0 } before && !string.IsNullOrEmpty(text))
        {
            text = SelectionPlan.PreviousForm(before) + text;
            _dropSelected = true;   // SELECT reports the same selection: only what the routine itself gets counts
        }
        return true;
    }

    // ---- inserts and saves -------------------------------------------------------------------

    /// <summary>An insert or a save the run does itself: true = the step was sent, false = the run ended in it, null = an ordinary step.</summary>
    bool? RunFileStep(Step s)
    {
        if (!DoesFiles(s)) return null;
        bool unnamed = s.Save == null && s.Kind is "command" or "ribbon" && string.Equals(s.Command, "QSAVE", StringComparison.OrdinalIgnoreCase) && !s.HadDialog && !s.ChainClick && Convert.ToInt32(AcApp.GetSystemVariable("DWGTITLED")) == 0;
        // a regression test is about the button too: it has to be there
        if (_test != null && s.Kind == "ribbon" && (s.Inserts != null || s.Save != null || unnamed) && FindButton(s, out _) is { } noButton) { FailStep(_i, noButton); return false; }
        if (s.Inserts is { Count: > 0 } blocks) return RunInsert(s, blocks);
        if (s.Save is { } save) return RunSave(s, save);
        // the drawing had a name when the test was recorded and has none here: QSAVE would ask for one
        if (unnamed) return RunSave(s, new SaveFile(FileNameFor(_testName) + ".dwg", null));
        return null;
    }

    bool RunInsert(Step s, List<InsertedBlock> blocks)
    {
        foreach (var b in blocks)
        {
            if (b.File == null)
            {
                if (BlockInserts.Has(_doc, b.Block)) continue;
                FailStep(_i, $"the drawing has no block {b.Block}, and the recording does not say which file it came from");
                return false;
            }
            if (!File.Exists(b.File)) { FailStep(_i, $"the drawing to insert is not there: {b.File}"); return false; }
            if (!b.Library) continue;
            string? why;
            try { why = BlockInserts.Import(_doc, b.File, b.Block); } catch (Exception ex) { Log.Error("block library", ex); why = $"{b.File} could not be read ({ex.Message})"; }
            if (why != null) { FailStep(_i, why); return false; }
        }
        AddNote("inserted without the dialog: " + string.Join(", ", blocks.Select(b => b.File == null ? b.Block : b.Library ? $"{b.Block} of {b.File}" : b.File)));
        if (blocks.FirstOrDefault(b => b.Assumed != null) is { } guess) { AddNote("assumed " + guess.Assumed); _stepUnverified = true; }
        var exploded = blocks.FirstOrDefault(b => b.Exploded);
        if (exploded != null) { AddNote($"{exploded.Block} was exploded: its place is not compared"); _stepUnverified = true; }
        _verify = made =>
        {
            try
            {
                if (exploded != null && made == null && _changes.InsertedFiles.Count == 0) return $"{exploded.Block} was not inserted";
                return exploded != null ? null : BlockInserts.Finish(_doc, blocks, _changes.NewBlocks(_doc));
            }
            catch (Exception ex) { Log.Error("insert check", ex); _stepUnverified = true; AddNote("the inserted block could not be read: " + ex.Message); return null; }
        };
        _deferred = null;
        _attreq ??= AcApp.GetSystemVariable("ATTREQ");
        SendForm(FileSteps.InsertForm(blocks, b => BlockInserts.Place(_doc, b)));
        return true;
    }

    bool RunSave(Step s, SaveFile save)
    {
        var dir = Path.Combine(Path.GetTempPath(), "retrace-saves", DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff", System.Globalization.CultureInfo.InvariantCulture));
        var path = Path.Combine(SdiDocs.LongPath(Directory.CreateDirectory(dir).FullName), save.FileName);
        AddNote("saved without the dialog as " + path);
        if (_sdi && !save.Copy) SdiGuard.Own.Created(path);   // the test's drawing goes on under this name
        _verify = _ =>
        {
            if (!File.Exists(path)) return "the drawing was not saved";
            if (_sdi && !save.Copy) SdiDocs.Record(path);
            _savedHandles[path] = _known;   // opened again, its objects are the ones of this drawing
            // a later step that uses the file means the one saved now, not the one left from the recording
            if (save.Path is { } was)
                foreach (var later in _steps.Skip(_i))
                {
                    if (string.Equals(later.Drawing, was, StringComparison.OrdinalIgnoreCase)) later.Drawing = path;
                    foreach (var b in later.Inserts ?? new()) if (string.Equals(b.File, was, StringComparison.OrdinalIgnoreCase)) b.File = path;
                }
            return null;
        };
        _deferred = null;
        SendForm(FileSteps.SaveForm(path, save.Format, save.Copy));
        return true;
    }

    /// <summary>The form puts ATTREQ back itself; when it was cut short (an error, a cancel), this does.</summary>
    void RestoreAttreq()
    {
        if (_attreq is not { } was) return;
        _attreq = null;
        try { if (!Equals(AcApp.GetSystemVariable("ATTREQ"), was)) AcApp.SetSystemVariable("ATTREQ", was); }
        catch (Exception ex) { Log.Error("ATTREQ", ex); }
    }

    static string FileNameFor(string name)
    {
        var s = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();
        return s.Length == 0 ? "Drawing" : s;
    }

    /// <summary>A LISP form of Retrace's own: nothing of the step itself is typed, clicked or waited for.</summary>
    void SendForm(string form)
    {
        _clicked = null; _chainStep = null; _clickDelivery = null; _clickDeliveryStep = null; _clickUnsafe = null;
        _startedSinceSend = false;
        SendTracked(form);
        _pendingStart = true; _sentAt = DateTime.Now;
    }
}
