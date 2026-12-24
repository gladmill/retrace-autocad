using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Retrace.Core;

// NO AutoCAD references in this file (linked into the engine test project).

/// <summary>One block a step placed from a file or from the drawing: an entry of `inserts` on the end event of AutoCAD's own insert commands, or worked out from an older recording.</summary>
public sealed class InsertedBlock
{
    public string Block = "";
    /// <summary>The drawing that was inserted; null = the block was in the drawing already. When <see cref="Library"/> is true the block is one inside that file.</summary>
    public string? File;
    public bool Library;
    /// <summary>WCS.</summary>
    public double[] Position = { 0, 0, 0 };
    /// <summary>The scale as given to the command: the scale of the block reference without the factor AutoCAD adds for the units.</summary>
    public double[] Scale = { 1, 1, 1 };
    /// <summary>Radians, in the plane of the block reference.</summary>
    public double Rotation;
    /// <summary>The direction the block faces (WCS); null = the world Z axis.</summary>
    public double[]? Normal;
    /// <summary>The block was exploded as it was inserted: there is no block reference to compare with.</summary>
    public bool Exploded;
    public List<KeyValuePair<string, string>> Attributes = new();
    /// <summary>What an older recording does not say and the replay assumes (scale, rotation); null = everything is recorded.</summary>
    public string? Assumed;

    public Dictionary<string, object?> ToJson()
    {
        var d = new Dictionary<string, object?> { ["block"] = Block };
        if (File != null) d["file"] = File;
        if (Library) d["library"] = true;
        d["pos"] = Position; d["scale"] = Scale; d["rot"] = Rotation;
        if (Normal != null) d["normal"] = Normal;
        if (Exploded) d["exploded"] = true;
        if (Attributes.Count > 0) d["attrs"] = Attributes.Select(a => new[] { a.Key, a.Value }).ToArray();
        return d;
    }

    public static InsertedBlock? FromJson(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || Plan.Str(e, "block") is not { Length: > 0 } name) return null;
        if (Nums(e, "pos") is not { } pos) return null;
        var b = new InsertedBlock { Block = name, File = Plan.Str(e, "file"), Library = Plan.Bool(e, "library") == true, Exploded = Plan.Bool(e, "exploded") == true, Position = pos, Scale = Nums(e, "scale") ?? new double[] { 1, 1, 1 }, Normal = Nums(e, "normal") };
        if (e.TryGetProperty("rot", out var r) && r.ValueKind == JsonValueKind.Number) b.Rotation = r.GetDouble();
        if (e.TryGetProperty("attrs", out var at) && at.ValueKind == JsonValueKind.Array)
            foreach (var a in at.EnumerateArray())
                if (a.ValueKind == JsonValueKind.Array && a.GetArrayLength() == 2 && a[0].ValueKind == JsonValueKind.String && a[1].ValueKind == JsonValueKind.String)
                    b.Attributes.Add(new(a[0].GetString()!, a[1].GetString()!));
        return b;
    }

    static double[]? Nums(JsonElement e, string key)
    {
        if (!e.TryGetProperty(key, out var v) || v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 3) return null;
        var r = new double[3]; int i = 0;
        foreach (var x in v.EnumerateArray()) { if (x.ValueKind != JsonValueKind.Number) return null; r[i++] = x.GetDouble(); }
        return r;
    }
}

/// <summary>A save the replay does itself instead of AutoCAD's save dialog.</summary>
/// <param name="FileName">the name as recorded, no folder</param>
/// <param name="Format">the version for SAVEAS ("2018", "2013", ...); null = AutoCAD's default</param>
/// <param name="Path">the full path it was saved as when the test was recorded: a later step that uses that file means the one this run saved; null = not known</param>
/// <param name="Copy">the command (SAVE) wrote a copy: the drawing kept its own name</param>
public sealed record SaveFile(string FileName, string? Format, string? Path = null, bool Copy = false);

/// <summary>AutoCAD's own insert and save dialogs are not replayed: the replay inserts the recorded file at the recorded place, and saves under the recorded name into a folder of its own. This finds the steps that are
/// such an insert or save (<see cref="Step.Inserts"/>, <see cref="Step.Save"/>) and the steps around them that only led to it (<see cref="Step.CoveredBy"/>: the dialogs, the values in the Blocks palette, the INSERT that
/// opened it). Only AutoCAD's commands: a dialog of an add-in is part of what the test tests and is filled in as before.</summary>
public static class FileSteps
{
    static readonly HashSet<string> InsertCommands = new(StringComparer.OrdinalIgnoreCase) { "-INSERT", "INSERT", "CLASSICINSERT", "DROPGEOM", "EXECUTETOOL" };
    static readonly HashSet<string> SaveCommands = new(StringComparer.OrdinalIgnoreCase) { "QSAVE", "SAVEAS", "SAVE" };
    static readonly HashSet<string> PaletteOpeners = new(StringComparer.OrdinalIgnoreCase) { "INSERT", "BLOCKSPALETTE" };

    public static bool IsInsertCommand(string? command) => command != null && InsertCommands.Contains(command);
    public static bool IsSaveCommand(string? command) => command != null && SaveCommands.Contains(command);

    /// <summary>The control id of the file name box in AutoCAD's file dialogs (every language).</summary>
    public const string FileNameKey = "id:13006";
    const string FileTypeKey = "id:13002";

    /// <summary>What the raw events say about one outermost command.</summary>
    sealed class Run { public string Command = ""; public long Start, End = -1; public double[]? LastPoint; public bool OtherInput, NamedByPerson, Named, Ended; public string? Saved; public int NewOther; public List<InsertedBlock> Inserts = new(); public List<string> Files = new(); public int? NewBlocks; public bool MadeAny; }

    /// <summary>Called once by <see cref="Plan.Build"/> when the steps are complete.</summary>
    public static void Apply(List<Step> steps, IReadOnlyList<JsonElement> events)
    {
        List<Run>? runs = null;
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            // a command started by a button of a palette or the status bar runs when the replay presses that button: its dialogs are filled in there
            if (s.Kind is not ("command" or "ribbon") || s.ChainClick || s.LispClick || !(IsSaveCommand(s.Command) || IsInsertCommand(s.Command))) continue;
            runs ??= Runs(events);
            var run = runs.FirstOrDefault(r => r.Start >= s.T && string.Equals(r.Command, s.Command, StringComparison.OrdinalIgnoreCase) && (i + 1 >= steps.Count || NextOwn(steps, i) is not { } n || r.Start < n.T || ReferenceEquals(n, s)));
            if (run == null || (!run.Ended && !IsSaveCommand(s.Command))) continue;
            if (IsSaveCommand(s.Command)) ApplySave(steps, i, run); else ApplyInsert(steps, i, run);
        }
    }

    /// <summary>The next step that is not a dialog of step <paramref name="i"/>.</summary>
    static Step? NextOwn(List<Step> steps, int i)
    {
        for (int k = i + 1; k < steps.Count; k++) if (steps[k].Kind != "dialog") return steps[k];
        return null;
    }

    static List<Run> Runs(IReadOnlyList<JsonElement> events)
    {
        var res = new List<Run>();
        Run? cur = null; int depth = 0, lisp = 0;
        foreach (var e in events)
        {
            switch (Plan.Str(e, "type"))
            {
                case "lisp_start": lisp++; break;
                case "lisp_end" or "lisp_cancel": if (lisp > 0) lisp--; break;
                case "cmd_start":
                    if (depth++ == 0) { cur = lisp == 0 ? new Run { Command = Plan.Str(e, "command") ?? "", Start = Plan.Num(e, "t") } : null; if (cur != null) res.Add(cur); }
                    break;
                case "cmd_end" or "cmd_cancel" or "cmd_fail":
                    if (depth > 0) depth--;
                    if (depth > 0 || cur == null) break;
                    cur.End = Plan.Num(e, "t"); cur.Ended = Plan.Str(e, "type") == "cmd_end"; cur.Saved = Plan.Str(e, "saved");
                    if (e.TryGetProperty("inserts", out var ins) && ins.ValueKind == JsonValueKind.Array)
                        foreach (var x in ins.EnumerateArray()) if (InsertedBlock.FromJson(x) is { } b) cur.Inserts.Add(b);
                    if (e.TryGetProperty("files", out var fs) && fs.ValueKind == JsonValueKind.Array)
                        foreach (var x in fs.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) cur.Files.Add(x.GetString()!);
                    if (e.TryGetProperty("objects", out var ob) && ob.ValueKind == JsonValueKind.Array)
                    {
                        cur.NewBlocks = 0;
                        foreach (var o in ob.EnumerateArray())
                            if (Plan.Str(o, "what") == "new") { cur.MadeAny = true; if (Plan.Str(o, "type") == "INSERT") cur.NewBlocks += (int)Plan.Num(o, "count"); else if (Plan.Str(o, "type") is not ("ATTRIB" or "SEQEND")) cur.NewOther++; }   // the attributes of the reference are objects too
                    }
                    cur = null;
                    break;
                case "prompt" when cur != null:
                {
                    var kind = Plan.Str(e, "kind"); var status = Plan.Str(e, "status");
                    if (kind == "point" && status == "OK" && e.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Array && v.GetArrayLength() >= 2)
                    {
                        var p = v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number ? x.GetDouble() : double.NaN).ToArray();
                        if (!p.Any(double.IsNaN)) cur.LastPoint = new[] { p[0], p[1], p.Length > 2 ? p[2] : 0 };
                    }
                    else if (kind == "string" && cur.LastPoint == null && Plan.Bool(e, "input") != true) cur.Named = true;   // a macro gave the name
                    else if (Plan.Bool(e, "input") == true && Plan.Str(e, "keyword") != "~")
                    {
                        if (kind is "string" or "keyword" && cur.LastPoint == null && !cur.NamedByPerson) cur.NamedByPerson = true;
                        else cur.OtherInput = true;
                    }
                    break;
                }
            }
        }
        return res;
    }

    static void ApplyInsert(List<Step> steps, int i, Run run)
    {
        var s = steps[i];
        var after = new List<Step>();
        (string File, string Name, bool Library)? chosen = null; bool opener = false; string? panel = null;
        // a dialog that opened after the command's end is somebody else's. The values of the Blocks palette can come while the command runs
        for (int k = i + 1; k < steps.Count && steps[k].T <= run.End; k++)
        {
            var n = steps[k];
            if (n.Kind == "palette" && n.Command == null && PaletteChoice(n) is { } c) { chosen ??= c; panel = n.Panel; }
            else if (n.Kind != "dialog") break;
            after.Add(n);
        }
        var dialogs = after.Where(x => x.Kind == "dialog").ToList();
        // the steps before it that only chose the file
        var before = new List<Step>();
        for (int k = i - 1; k >= 0; k--)
        {
            var p = steps[k];
            if (p.Kind == "palette" && p.Command == null && PaletteChoice(p) is { } c && (chosen == null || p.Panel == panel)) { chosen ??= c; panel = p.Panel; before.Add(p); }
            else if (p.Kind == "palette" && p.Command == null && panel != null && p.Panel == panel) before.Add(p);   // clicks in the same palette
            else if (p.Kind == "dialog" && FileNameOf(p) != null && !(k > 0 && NotOpener(steps, k))) before.Add(p);
            else if ((before.Count > 0 || panel != null) && p.Kind is "command" or "ribbon" && PaletteOpeners.Contains(p.Command ?? "") && p.Inserts == null && p.CoveredBy == null) { before.Add(p); opener = true; break; }
            else break;
        }
        if (chosen == null && !opener) before.Clear();   // a file dialog of something else
        // typed with its name at the command line and no dialog: the replay types it, as always
        if (after.Count == 0 && before.Count == 0 && (run.NamedByPerson || run.Named || s.Kind == "ribbon")) return;

        var list = run.Inserts;
        // a block of a library file, or a drawing the palette loaded from a copy: the palette says which file was chosen
        if (chosen is { } pick && IsFullPath(pick.File))
            foreach (var b in list) if (string.Equals(b.Block, pick.Name, StringComparison.OrdinalIgnoreCase)) { b.File = pick.File; b.Library = pick.Library; }
        // the Recent and Favorites blocks are loaded from copies AutoCAD keeps: better than nothing when the palette did not say which file was chosen
        if (list.Count == 1 && list[0].File == null && run.Files.Count > 0 && run.NewOther == 0 && run.Files[^1].IndexOf(@"\RecentBlocks\", StringComparison.OrdinalIgnoreCase) >= 0) list[0].File = run.Files[^1];
        // a drawing was loaded and what was placed is not a reference to it: it was exploded, and the references are blocks inside it
        if (list.Count > 0 && (run.NewOther > 0 || (run.Files.Count > 0 && chosen == null && list.All(b => b.File == null)))) list = new();
        if (list.Count == 0)
        {
            // a recording from before `inserts`: the file of the dialog (or of the Blocks palette) and the last point; anything else the person gave is not understood here
            if (run.LastPoint == null || run.OtherInput || (run.NewOther == 0 && (run.NewBlocks > 1 || (run.NewBlocks == 0 && !run.MadeAny)))) return;
            var file = chosen ?? (dialogs.Select(DeepFileName).FirstOrDefault(f => f != null) is { } f0 ? (f0, Path.GetFileNameWithoutExtension(Slash(f0)), false) : null);
            if (run.Files.Count > 0 && !(file is { } known && IsFullPath(known.File))) file = (run.Files[^1], Path.GetFileNameWithoutExtension(Slash(run.Files[^1])), false);
            if (file is not { } from || !IsFullPath(from.File)) return;
            var made = new InsertedBlock { Block = from.Name, File = from.File, Library = from.Library, Position = run.LastPoint, Assumed = "scale 1 and rotation 0 (the recording does not say)" };
            if (dialogs.Count > 0 && !ClassicValues(dialogs[0], made)) return;
            if (run.NewOther > 0) made.Exploded = true;
            list = new List<InsertedBlock> { made };
        }
        s.Inserts = list;
        var what = "the block is inserted without it";
        s.FromBlocksPalette = chosen != null;
        foreach (var x in after.Concat(before)) { x.CoveredBy = what; x.FromBlocksPalette = chosen != null; }
    }

    /// <summary>The dialog at <paramref name="k"/> belongs to a command that is no way of choosing a block (a dialog of another command stays that command's).</summary>
    static bool NotOpener(List<Step> steps, int k)
    {
        for (int j = k - 1; j >= 0; j--)
            if (steps[j].Kind != "dialog") return steps[j].Kind != "palette" && !PaletteOpeners.Contains(steps[j].Command ?? "") && steps[j].HadDialog;
        return false;
    }

    static readonly Regex Url = Rx.Create(@"(?:^|,\s*)URL=(?<u>.+?),\s*Name=(?<n>.*?),\s*Is\w+=", RegexOptions.CultureInvariant);

    /// <summary>The block chosen in AutoCAD's Blocks palette: the value of its list names the file and the block (`*` in front of the name: the drawing itself).</summary>
    static (string File, string Name, bool Library)? PaletteChoice(Step p)
    {
        foreach (var v in p.Values ?? new List<FieldChange>())
        {
            var m = Url.Match(v.After ?? "");
            if (!m.Success) continue;
            var file = m.Groups["u"].Value; var name = m.Groups["n"].Value;
            if (!name.StartsWith("*", StringComparison.Ordinal)) return (file, name, true);
            return (file, Path.GetFileNameWithoutExtension(Slash(name.Substring(1))), false);
        }
        return null;
    }

    static string Slash(string path) => path.Replace('\\', '/');
    static bool IsFullPath(string f) => f.StartsWith(@"\\", StringComparison.Ordinal) || (f.Length > 3 && f[1] == ':' && f[2] is '\\' or '/');

    static string? Field(Step d, string key)
    {
        var c = d.Values?.LastOrDefault(v => v.Key == key) ?? d.FieldState.LastOrDefault(v => v.Key == key);
        return string.IsNullOrWhiteSpace(c?.After) ? null : c!.After!.Trim().Trim('"');
    }

    static string? FileNameOf(Step d) => d.ClosedWith is "cancel" ? null : Field(d, FileNameKey);

    /// <summary>The file name of the dialog or of the newest file dialog opened from it (Browse...).</summary>
    static string? DeepFileName(Step d)
    {
        foreach (var c in Enumerable.Reverse(d.Clicks)) foreach (var n in Enumerable.Reverse(c.Nested)) if (DeepFileName(n) is { } f) return f;
        return FileNameOf(d);
    }

    /// <summary>The scale, the angle and Explode of the classic Insert dialog (control ids: every language), read from its values as it closed. False when the person gave them on the screen or they cannot be read: an older recording
    /// does not say enough then. A dialog without them (the file dialog of `-INSERT ~`) changes nothing.</summary>
    static bool ClassicValues(Step d, InsertedBlock b)
    {
        if (Field(d, "id:1117") is not { } x) return !(d.Values ?? new()).Any(v => v.Key is not (FileNameKey or FileTypeKey) && v.Kind is not ("list" or "listview"));
        if (Field(d, "id:1115") == "on" || Field(d, "id:1123") == "on") return false;
        bool uniform = Field(d, "id:1127") == "on";
        if (Number(x) is not { } sx || Number(uniform ? x : Field(d, "id:1119")) is not { } sy || Number(uniform ? x : Field(d, "id:1121")) is not { } sz || Number(Field(d, "id:1125")) is not { } angle) return false;
        b.Scale = new[] { sx, sy, sz }; b.Rotation = angle * Math.PI / 180; b.Exploded = Field(d, "id:1126") == "on"; b.Assumed = null;
        return true;
    }

    static double? Number(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    static readonly Regex Year = Rx.Create(@"\b(2018|2013|2010|2007|2004|2000|R14)\b", RegexOptions.CultureInvariant);

    static void ApplySave(List<Step> steps, int i, Run run)
    {
        var s = steps[i];
        var dialogs = new List<Step>();
        for (int k = i + 1; k < steps.Count && steps[k].Kind == "dialog" && (run.End < 0 || steps[k].T <= run.End); k++) dialogs.Add(steps[k]);
        if (dialogs.Count == 0 || Field(dialogs[0], FileNameKey) is not { } file) return;
        if (dialogs[0].ClosedWith == "cancel")
        {
            s.CoveredBy = "its dialog was cancelled: nothing was saved";
            foreach (var d in dialogs) d.CoveredBy = "cancelled: nothing was saved";
            return;
        }
        if (dialogs[0].ClosedWith is not ("ok" or "click") || !run.Ended) return;
        var name = Path.GetFileName(Slash(file));
        var ext = Path.GetExtension(name);
        if (name.Length == 0) return;
        if (!ext.Equals(".dwg", StringComparison.OrdinalIgnoreCase))
        {
            if (ext.Equals(".dxf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dwt", StringComparison.OrdinalIgnoreCase) || ext.Equals(".dws", StringComparison.OrdinalIgnoreCase)) return;   // another kind of file: its dialog is replayed as before
            name += ".dwg";
        }
        var type = Field(dialogs[0], FileTypeKey);
        if (type != null && !type.Contains("dwg", StringComparison.OrdinalIgnoreCase)) return;
        // SAVE in a drawing that has a name writes a copy and stays in the drawing
        bool copy = run.Saved != null && !string.Equals(Path.GetFileName(Slash(run.Saved)), name, StringComparison.OrdinalIgnoreCase);
        s.Save = new SaveFile(name, type != null && Year.Match(type) is { Success: true } y ? y.Value : null,
            run.Saved != null && !copy ? run.Saved : IsFullPath(file) ? (ext.Length == 0 || !file.EndsWith(name, StringComparison.OrdinalIgnoreCase) ? file + ".dwg" : file) : null, copy);
        foreach (var d in dialogs) d.CoveredBy = "the drawing is saved without it";
    }

    // ---- what the replay types ---------------------------------------------------------------

    /// <summary>A LISP string literal.</summary>
    public static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    static string N(double d) => d.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>The LISP form that inserts <paramref name="blocks"/>: AutoCAD's own `-INSERT`, with ATTREQ off (the values of attributes are written after it) and the place given last, without object snap.
    /// A block that is in the drawing already is redefined from the file: `name=path` does that without a question. <paramref name="place"/>: the insertion point and the angle in degrees in the current UCS.</summary>
    public static string InsertForm(IReadOnlyList<InsertedBlock> blocks, Func<InsertedBlock, (double[] Point, double Degrees)> place)
    {
        var sb = new StringBuilder("((lambda (/ a) (setq a (getvar \"ATTREQ\")) (setvar \"ATTREQ\" 0) ");
        foreach (var b in blocks)
        {
            var (p, deg) = place(b);
            var star = b.Exploded ? "*" : "";
            bool fromFile = b.File != null && !b.Library;
            // `*name` explodes; a file is given as `name=path`, which `*` does not take: the file is then named alone
            var name = b.Exploded && fromFile ? star + b.File!.Replace('\\', '/') : star + (fromFile ? b.Block + "=" + b.File!.Replace('\\', '/') : b.Block);
            sb.Append("(command \"_.-INSERT\" ").Append(Quote(name));
            var at = " \"_non\" \"" + string.Join(",", p.Select(N)) + "\"";
            // the prompts of `*name` have no options: the point, the scale, the angle
            if (b.Exploded) { sb.Append(at).Append(' ').Append(N(b.Scale[0])).Append(" \"<<").Append(N(deg)).Append("\") "); continue; }
            // one factor when all are the same: a block that may only be scaled uniformly has no X, Y and Z
            if (b.Scale[0] == b.Scale[1] && b.Scale[1] == b.Scale[2]) sb.Append(" \"_S\" ").Append(N(b.Scale[0]));
            else sb.Append(" \"_X\" ").Append(N(b.Scale[0])).Append(" \"_Y\" ").Append(N(b.Scale[1])).Append(" \"_Z\" ").Append(N(b.Scale[2]));
            sb.Append(" \"_R\" \"<<").Append(N(deg)).Append('"').Append(at).Append(") ");
        }
        return sb.Append("(setvar \"ATTREQ\" a) (princ)))\n").ToString();
    }

    /// <summary>The LISP form that saves the drawing under <paramref name="path"/> (a file that is not there yet).</summary>
    public static string SaveForm(string path, string? format, bool copy = false) => copy ? $"(command \"_.SAVE\" {Quote(path.Replace('\\', '/'))})\n" : $"(command \"_.SAVEAS\" {Quote(format ?? "")} {Quote(path.Replace('\\', '/'))})\n";

    /// <summary>What is wrong with a block that was inserted, compared with the recording; null when it is right. Distances are compared with a tolerance that grows with the coordinates.</summary>
    public static string? Difference(InsertedBlock want, double[] pos, double[] scale, double rotation)
    {
        double size = Math.Max(1, want.Position.Max(Math.Abs));
        var d = Math.Sqrt(want.Position.Zip(pos, (a, b) => (a - b) * (a - b)).Sum());
        if (d > 1e-6 * size) return $"{want.Block} is at {Pt(pos)}, expected {Pt(want.Position)}";
        for (int k = 0; k < 3; k++) if (Math.Abs(want.Scale[k] - scale[k]) > 1e-6 * Math.Max(1, Math.Abs(want.Scale[k]))) return $"{want.Block} has the scale {Pt(scale)}, expected {Pt(want.Scale)}";
        var turn = Math.IEEERemainder(want.Rotation - rotation, 2 * Math.PI);
        if (Math.Abs(turn) > 1e-6) return $"{want.Block} is turned {Deg(rotation)} degrees, expected {Deg(want.Rotation)}";
        return null;
    }

    static string Pt(double[] p) => string.Join(", ", p.Select(x => Math.Round(x, 4).ToString(CultureInfo.InvariantCulture)));
    static string Deg(double r) => Math.Round(r * 180 / Math.PI, 3).ToString(CultureInfo.InvariantCulture);
}
