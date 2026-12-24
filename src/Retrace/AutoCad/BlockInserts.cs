using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Retrace.Core;

namespace Retrace.AutoCad;

/// <summary>What AutoCAD's insert command placed: read when it was recorded, and checked when a replay placed it (<see cref="FileSteps"/>).</summary>
static class BlockInserts
{
    static double[] A(Point3d p) => new[] { p.X, p.Y, p.Z };

    static string NameOf(Transaction tr, BlockReference br)
    {
        var id = br.IsDynamicBlock ? br.DynamicBlockTableRecord : br.BlockTableRecord;
        return ((BlockTableRecord)tr.GetObject(id, OpenMode.ForRead)).Name;
    }

    /// <summary>The scale that was given to the command: without the factor AutoCAD adds for the units of the block.</summary>
    static double[] ScaleOf(BlockReference br)
    {
        double f = 1;
        try { f = br.UnitFactor; } catch (Exception) { }
        if (!(Math.Abs(f) > 1e-12)) f = 1;
        return new[] { br.ScaleFactors.X / f, br.ScaleFactors.Y / f, br.ScaleFactors.Z / f };
    }

    /// <param name="files">the drawings the command loaded, in order</param>
    public static List<InsertedBlock> Read(Document doc, IReadOnlyList<ObjectId> blocks, IReadOnlyList<string> files)
    {
        var res = new List<InsertedBlock>();
        using var tr = doc.Database.TransactionManager.StartOpenCloseTransaction();
        foreach (var id in blocks.OrderBy(x => x.Handle.Value))
        {
            if (tr.GetObject(id, OpenMode.ForRead) is not BlockReference br) continue;
            var name = NameOf(tr, br);
            var b = new InsertedBlock { Block = name, Position = A(br.Position), Scale = ScaleOf(br), Rotation = br.Rotation };
            if (!br.Normal.IsEqualTo(Vector3d.ZAxis)) b.Normal = new[] { br.Normal.X, br.Normal.Y, br.Normal.Z };
            // the file with the block's name; another one that was loaded holds this block (it was exploded), or is the library the palette read
            b.File = files.LastOrDefault(f => string.Equals(Path.GetFileNameWithoutExtension(f), name, StringComparison.OrdinalIgnoreCase));
            foreach (ObjectId aid in br.AttributeCollection)
                if (tr.GetObject(aid, OpenMode.ForRead) is AttributeReference { IsConstant: false } at) b.Attributes.Add(new(at.Tag, at.TextString));
            res.Add(b);
        }
        return res;
    }

    /// <summary>The insertion point and the angle (degrees) in the current UCS.</summary>
    public static (double[] Point, double Degrees) Place(Document doc, InsertedBlock b)
    {
        var toUcs = doc.Editor.CurrentUserCoordinateSystem.Inverse();
        var n = b.Normal is { } v ? new Vector3d(v[0], v[1], v[2]) : Vector3d.ZAxis;
        var dir = new Vector3d(Math.Cos(b.Rotation), Math.Sin(b.Rotation), 0).TransformBy(Matrix3d.PlaneToWorld(n)).TransformBy(toUcs);
        var p = new Point3d(b.Position[0], b.Position[1], b.Position[2]).TransformBy(toUcs);
        return (A(p), Math.Atan2(dir.Y, dir.X) * 180 / Math.PI);
    }

    public static bool Has(Document doc, string block)
    {
        using var tr = doc.Database.TransactionManager.StartOpenCloseTransaction();
        return ((BlockTable)tr.GetObject(doc.Database.BlockTableId, OpenMode.ForRead)).Has(block);
    }

    /// <summary>Copies the definition of a block out of a library drawing; null when done, else why not. Command or timer context.</summary>
    public static string? Import(Document doc, string file, string block)
    {
        using var _ = doc.LockDocument();
        using var lib = new Database(false, true);
        lib.ReadDwgFile(file, FileOpenMode.OpenForReadAndAllShare, true, "");
        lib.CloseInput(true);
        ObjectId id;
        using (var tr = lib.TransactionManager.StartOpenCloseTransaction())
        {
            var bt = (BlockTable)tr.GetObject(lib.BlockTableId, OpenMode.ForRead);
            if (!bt.Has(block)) return $"{Path.GetFileName(file)} has no block {block}";
            id = bt[block];
        }
        doc.Database.WblockCloneObjects(new ObjectIdCollection { id }, doc.Database.BlockTableId, new IdMapping(), DuplicateRecordCloning.Ignore, false);   // what the drawing has stays: its layers and styles, and a block of that name, as when the block is dragged from the palette
        return null;
    }

    /// <summary>Writes the recorded attribute values into the blocks the replay placed (<paramref name="made"/>, in the order they were made) and compares each with the recording; null when all are right. Timer context.</summary>
    public static string? Finish(Document doc, IReadOnlyList<InsertedBlock> want, IReadOnlyList<ObjectId> made)
    {
        var refs = want.Where(b => !b.Exploded).ToList();
        if (made.Count < refs.Count) return made.Count == 0 ? $"{refs[0].Block} was not inserted" : $"{made.Count} of {refs.Count} blocks were inserted";
        using var _ = doc.LockDocument();
        using var tr = doc.Database.TransactionManager.StartTransaction();
        var ids = made.OrderBy(x => x.Handle.Value).ToList();
        for (int i = 0; i < refs.Count; i++)
        {
            var b = refs[i];
            if (tr.GetObject(ids[i], OpenMode.ForRead) is not BlockReference br) return $"{b.Block} was not inserted";
            var name = NameOf(tr, br);
            if (!string.Equals(name, b.Block, StringComparison.OrdinalIgnoreCase)) return $"the block {name} was inserted, expected {b.Block}";
            if (FileSteps.Difference(b, A(br.Position), ScaleOf(br), br.Rotation) is { } why) return why;
            var values = b.Attributes.ToList();
            foreach (ObjectId aid in br.AttributeCollection)
            {
                if (tr.GetObject(aid, OpenMode.ForRead) is not AttributeReference { IsConstant: false } at) continue;
                var k = values.FindIndex(x => string.Equals(x.Key, at.Tag, StringComparison.OrdinalIgnoreCase));
                if (k < 0) continue;
                var value = values[k].Value; values.RemoveAt(k);   // two attributes may have one tag: in order
                if (at.TextString == value) continue;
                tr.GetObject(aid, OpenMode.ForWrite);
                at.TextString = value;
                at.AdjustAlignment(doc.Database);
            }
        }
        tr.Commit();
        return null;
    }
}
