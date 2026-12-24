using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;

namespace Retrace.AutoCad;

/// <summary>What a step did to model space (`objects` of an end event, the `r` marks of its picture) and the extents of what an answer selected (the `e` marks). The database event handlers only note a handle and its ObjectId
/// (<see cref="Core.ChangeSet"/>: no object is opened there); the objects are read once, by <see cref="End"/> after the command ended and by <see cref="Boxes"/> from a timer. Every failure is logged and means "no marks", never an
/// exception into AutoCAD.</summary>
sealed class ChangeTracker
{
    /// <summary>What a step did to the current space: the counts, the boxes (with the shape of each curve) and which space it was (`space` of the end event: "paper" for a layout's paper space, else null = model space).</summary>
    public sealed record StepObjects(List<Core.ObjectChange> Summary, List<ShotService.ObjectBox> Boxes, int Total, string? Space)
    {
        /// <summary>The objects the step made that are there, by kind, in the order they were made (`made` of the end event).</summary>
        public List<Core.MadeGroup> Made { get; init; } = new();
    }

    /// <summary>The drawings that were inserted as blocks since <see cref="Begin"/> (their file names); read before <see cref="Begin"/> starts it over.</summary>
    public IReadOnlyList<string> InsertedFiles => _files;
    readonly List<string> _files = new();
    readonly List<ObjectId> _refs = new();   // block references that were made: apart from the limits of the rest (the contents of a big drawing count there)

    /// <summary>The block references made since <see cref="Begin"/> that are in the current space now, in the order they were made. Command or timer context; read before <see cref="Begin"/> starts it over.</summary>
    public List<ObjectId> NewBlocks(Document doc)
    {
        var res = new List<ObjectId>();
        if (_refs.Count == 0) return res;
        DocumentLock? dl = string.IsNullOrEmpty(doc.CommandInProgress) ? doc.LockDocument() : null;
        try
        {
            var (space, _) = CurrentSpace(doc.Database);
            using var tr = doc.Database.TransactionManager.StartOpenCloseTransaction();
            foreach (var id in _refs)
                if (id.IsValid && !id.IsErased && tr.GetObject(id, OpenMode.ForRead) is BlockReference br && br.BlockId == space) res.Add(id);
        }
        finally { dl?.Dispose(); }
        return res.OrderBy(x => x.Handle.Value).ToList();
    }
    void OnInsert(object? sender, BeginInsertEventArgs e)
    {
        try { if (_on && !Ignore() && Same(sender as Database, _db) && e.From?.Filename is { Length: > 0 } f && _files.Count < 100) _files.Add(f); }
        catch (Exception) { }   // a handler never throws into AutoCAD
    }

    /// <summary>The space the person works in: model space (also inside a floating viewport), or the paper space of the current layout (TILEMODE 0, CVPORT 1).</summary>
    static (ObjectId Id, string? Name) CurrentSpace(Database db)
    {
        try
        {
            bool paper = !db.TileMode && Convert.ToInt32(Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("CVPORT")) == 1;
            return paper ? (db.CurrentSpaceId, "paper") : (SymbolUtilityServices.GetBlockModelSpaceId(db), null);
        }
        catch (Exception) { return (SymbolUtilityServices.GetBlockModelSpaceId(db), null); }
    }

    readonly Core.ChangeSet _set = new();
    readonly Dictionary<long, ObjectId> _ids = new();
    Database? _db;
    bool _on;
    int _seen, _skipped;
    readonly Dictionary<Document, Database> _hooked = new();   // the database each document held when it was hooked (a drawing replaced inside the same document is another one)

    /// <summary>True while Retrace's own command runs: what it does to the drawing is not the person's.</summary>
    public Func<bool> Ignore { get; set; } = () => false;

    public void Hook(Document doc)
    {
        Database? db;
        try { db = doc.Database; } catch (Exception) { return; }
        if (db == null) return;
        if (_hooked.TryGetValue(doc, out var held))
        {
            if (Same(held, db)) return;
            Unhook(doc);   // the drawing in this document was replaced (SDI): the old one is let go without being touched when it is gone
        }
        db.ObjectAppended += OnAppended; db.ObjectModified += OnModified; db.ObjectErased += OnErased; db.BeginInsert += OnInsert;
        _hooked[doc] = db;
    }

    /// <summary>Lets the database this document was hooked with go: its own try, a database that is already disposed is not touched.</summary>
    public void Unhook(Document doc)
    {
        if (!_hooked.Remove(doc, out var db)) return;
        try
        {
            if (!db.IsDisposed) { db.ObjectAppended -= OnAppended; db.ObjectModified -= OnModified; db.ObjectErased -= OnErased; db.BeginInsert -= OnInsert; }
        }
        catch (Exception) { }
        try { if (Same(_db, db)) Stop(); } catch (Exception) { }
    }

    public void UnhookAll()
    {
        foreach (var d in _hooked.Keys.ToList()) { try { Unhook(d); } catch (Exception) { } }
        _hooked.Clear();
        Stop();
    }

    /// <summary>An outermost command or LISP run starts in <paramref name="doc"/>: the events from now on are its.</summary>
    public void Begin(Document? doc)
    {
        _set.Clear(); _ids.Clear(); _final = new(); _files.Clear(); _refs.Clear();
        try { _db = doc?.Database; } catch (Exception) { _db = null; }
        _on = _db != null;
    }

    public void Stop() { _on = false; _db = null; _set.Clear(); _ids.Clear(); _final = new(); }

    /// <summary>0 untouched, 1 changed, 2 erased, since <see cref="Begin"/> (<see cref="Core.ChangeSet.State"/>). UI thread.</summary>
    public int State(long handle) => _on ? _set.StateOf(handle) : _final.TryGetValue(handle, out var st) ? st : 0;

    /// <summary>What the step that just ended did to each object it touched: pictures of that step are taken after it ended, and an object erased by it is not in them.</summary>
    Dictionary<long, int> _final = new();

    // ---- the handlers: a handle and an id, nothing else ----------------------------------------------------------------------
    void Note(object? sender, DBObject? o, int what, bool erased = true)
    {
        _seen++;
        if (!_on || o == null || !Same(sender as Database, _db)) { if (_on) _skipped++; return; }
        try
        {
            if (Ignore()) return;
            var id = o.ObjectId;
            long h = id.Handle.Value;
            if (_ids.Count < Core.ChangeSet.MaxTracked) _ids.TryAdd(h, id);
            switch (what)
            {
                case 0: _set.Appended(h); if (o is BlockReference && _refs.Count < 200000) _refs.Add(id); break;
                case 1: _set.Modified(h); break;
                default: _set.Erased(h, erased); break;
            }
        }
        catch (Exception) { }   // a handler never throws into AutoCAD
    }

    /// <summary>The same drawing: the managed wrappers of one Database are not always the same object, the native pointer is.</summary>
    static bool Same(Database? a, Database? b)
    {
        try { return a != null && b != null && (ReferenceEquals(a, b) || (!a.IsDisposed && !b.IsDisposed && a.UnmanagedObject == b.UnmanagedObject)); }
        catch (Exception) { return false; }
    }

    void OnAppended(object? s, ObjectEventArgs e) => Note(s, e.DBObject, 0);
    void OnModified(object? s, ObjectEventArgs e) => Note(s, e.DBObject, 1);
    void OnErased(object? s, ObjectErasedEventArgs e) => Note(s, e.DBObject, 2, e.Erased);

    /// <summary>What the step added up to: the counts by type and layer, and the boxes of the objects that are still there. Null when it did nothing to model space or is too big to follow. Call it once, after the command ended
    /// (command or timer context; takes a document lock unless a command holds one); the tracking is over afterwards.</summary>
    public StepObjects? End(Document? doc)
    {
        if (!_on) { Log.Info("step objects: tracking was not on at the end"); return null; }
        _on = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try { _final = _set.States(); } catch (Exception) { _final = new(); }
        try
        {
            Log.Info($"step objects: {_set.Tracked} objects touched, {_ids.Count} ids, overflow {_set.Overflow}; handlers saw {_seen} events, {_skipped} of another database");
            if (doc == null || !Same(doc.Database, _db)) { Log.Info("step objects: the document is not the one the step started in"); return null; }
            if (_set.Overflow) { Log.Info($"step objects: more than {Core.ChangeSet.MaxTracked} objects touched, no list and no marks"); return null; }
            var list = _set.Resolve();
            if (list.Count == 0) return null;
            if (list.Count > 4 * Core.ChangeSet.MaxBoxed) { Log.Info($"step objects: {list.Count} objects changed, more than {4 * Core.ChangeSet.MaxBoxed}: no list and no marks"); return null; }
            bool boxes = list.Count <= Core.ChangeSet.MaxBoxed;
            var rows = new List<(string What, string Type, string Layer)>();
            var res = new List<ShotService.ObjectBox>();
            var made = new List<(string, long)>();
            string? spaceName = null;
            DocumentLock? dl = string.IsNullOrEmpty(doc.CommandInProgress) ? doc.LockDocument() : null;
            try
            {
                var db = doc.Database;
                var (ms, space) = CurrentSpace(db);
                spaceName = space;
                using var tr = db.TransactionManager.StartOpenCloseTransaction();
                foreach (var (h, what) in list)
                {
                    try
                    {
                        if (!_ids.TryGetValue(h, out var id) || id.IsNull) continue;
                        if (tr.GetObject(id, OpenMode.ForRead, true) is not Entity ent || ent.BlockId != ms) continue;
                        rows.Add((what, id.ObjectClass.DxfName, ent.Layer));
                        if (what == "new") made.Add((id.ObjectClass.DxfName, h));
                        if (boxes && what != "erased" && ExtentsOf(ent) is { } x)
                        {
                            var (kind, chain) = CurveSampler.Of(ent, list.Count > 200 ? CurveSampler.Coarse : Core.ArcSamples.Full);
                            res.Add(new ShotService.ObjectBox(h, x.Min, x.Max, what, kind == CurveSampler.Kind.Path ? chain : null, kind == CurveSampler.Kind.Ink));
                        }
                    }
                    catch (Exception ex) { Log.Info($"step objects: {h:X} left out: {ex.GetType().Name} {ex.Message}"); }   // undone, gone, or an object that has no extents
                }
            }
            finally { dl?.Dispose(); }
            Log.Info($"step objects: {list.Count} resolved, {rows.Count} are model space entities, {res.Count} boxes, read in {clock.ElapsedMilliseconds} ms");
            if (rows.Count == 0) return null;
            return new StepObjects(Core.ChangeSet.Summarize(rows), res, rows.Count(r => r.What != "erased"), spaceName) { Made = Core.MadeObjects.Group(made) };
        }
        catch (Exception ex) { Log.Error("step objects", ex); return null; }
        finally { _set.Clear(); _ids.Clear(); }
    }

    /// <summary>The extents (WCS) of the objects of <paramref name="ids"/> that are model space entities (a selection's), at most <see cref="Core.ChangeSet.MaxBoxed"/> read. Timer or command context. Total = how many there are.</summary>
    public static (List<ShotService.ObjectBox> Boxes, int Total) Boxes(Document? doc, IReadOnlyList<ObjectId> ids)
    {
        var res = new List<ShotService.ObjectBox>();
        if (doc == null || ids.Count == 0) return (res, 0);
        if (ids.Count > Core.ChangeSet.MaxBoxed) { Log.Info($"selection of {ids.Count} objects: no marks (more than {Core.ChangeSet.MaxBoxed})"); return (res, ids.Count); }
        try
        {
            DocumentLock? dl = string.IsNullOrEmpty(doc.CommandInProgress) ? doc.LockDocument() : null;
            try
            {
                var db = doc.Database;
                var (ms, _) = CurrentSpace(db);
                using var tr = db.TransactionManager.StartOpenCloseTransaction();
                foreach (var id in ids)
                {
                    try
                    {
                        if (id.IsNull || tr.GetObject(id, OpenMode.ForRead, true) is not Entity ent || ent.BlockId != ms) continue;   // an erased object (the answer to ERASE) is read as it was
                        if (ExtentsOf(ent) is { } x) res.Add(new ShotService.ObjectBox(id.Handle.Value, x.Min, x.Max));
                    }
                    catch (Exception) { }
                }
            }
            finally { dl?.Dispose(); }
        }
        catch (Exception ex) { Log.Error("selection extents", ex); }
        return (res, ids.Count);
    }

    /// <summary>How far a point symbol reaches from its point now, in drawing units (<see cref="Core.MarkPlacement.PointReach"/>); null when the variables cannot be read.</summary>
    static double? PointReachNow()
    {
        try
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            return Core.MarkPlacement.PointReach(Convert.ToInt32(Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("PDMODE"), inv),
                Convert.ToDouble(Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("PDSIZE"), inv), Convert.ToDouble(Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("VIEWSIZE"), inv));
        }
        catch (Exception) { return null; }
    }

    static (double[] Min, double[] Max)? ExtentsOf(Entity ent)
    {
        try
        {
            var e = ent.GeometricExtents;
            var min = new[] { e.MinPoint.X, e.MinPoint.Y, e.MinPoint.Z }; var max = new[] { e.MaxPoint.X, e.MaxPoint.Y, e.MaxPoint.Z };
            if (ent is DBPoint && PointReachNow() is double reach && reach > 0)   // a point object is drawn as a symbol (PDMODE, PDSIZE), not as the point it is
            {
                min[0] -= reach; min[1] -= reach; max[0] += reach; max[1] += reach;
            }
            return min.Concat(max).All(v => double.IsFinite(v) && Math.Abs(v) < 1e12) ? (min, max) : null;
        }
        catch (Exception) { return null; }   // no extents (a ray, an empty text)
    }
}
