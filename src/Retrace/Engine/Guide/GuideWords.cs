// The words of the assembly-guide documents: plain names for objects, short sentences for selections, the caption. Plain text, no markdown, never the product's name.
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Retrace.Engine.Emit;
using Retrace.Engine.Recordings;

namespace Retrace.Engine.Guide;

public static class GuideWords
{
    /// <summary>A DXF name in plain words, singular: LWPOLYLINE "polyline", INSERT "block reference", MTEXT "multiline text"; a name with no plain word stays as it is.</summary>
    public static string ObjectName(string? dxf)
    {
        var d = (dxf ?? "").Trim();
        if (d.Length == 0) return "object";
        switch (d.ToUpperInvariant())
        {
            case "LINE": return "line";
            case "CIRCLE": return "circle";
            case "ARC": return "arc";
            case "ELLIPSE": return "ellipse";
            case "SPLINE": return "spline";
            case "POINT": return "point";
            case "LWPOLYLINE": case "POLYLINE": case "POLYLINE2D": case "POLYLINE3D": case "2DPOLYLINE": case "3DPOLYLINE": return "polyline";
            case "INSERT": return "block reference";
            case "TEXT": return "text";
            case "MTEXT": return "multiline text";
            case "HATCH": return "hatch";
            case "SOLID": return "solid";
            case "3DSOLID": return "3D solid";
            case "3DFACE": return "3D face";
            case "REGION": return "region";
            case "VIEWPORT": return "viewport";
            case "LEADER": return "leader";
            case "MLEADER": case "MULTILEADER": return "multileader";
            case "MLINE": return "multiline";
            case "XLINE": return "construction line";
            case "RAY": return "ray";
            case "ATTDEF": return "attribute definition";
            case "ATTRIB": return "attribute";
            case "IMAGE": return "image";
            case "WIPEOUT": return "wipeout";
            case "TABLE": return "table";
            case "OLE2FRAME": return "OLE object";
            case "DIMENSION": return "dimension";
        }
        var u = d.ToUpperInvariant();
        if (u.StartsWith("DIM", StringComparison.Ordinal) || u.EndsWith("DIMENSION", StringComparison.Ordinal)) return "dimension";
        return d;
    }

    /// <summary>"3 polylines", "1 polyline": the count and the plain name in the right number.</summary>
    public static string Counted(int n, string? dxf) => $"{n.ToString(CultureInfo.InvariantCulture)} {(n == 1 ? ObjectName(dxf) : Plural(ObjectName(dxf)))}";

    public static string Plural(string name)
    {
        if (name.EndsWith("ch", StringComparison.Ordinal) || name.EndsWith("sh", StringComparison.Ordinal) || name.EndsWith("x", StringComparison.Ordinal) || name.EndsWith("s", StringComparison.Ordinal)) return name + "es";
        if (name.EndsWith("se", StringComparison.Ordinal)) return name + "s";
        return name + "s";
    }

    /// <summary>"Select the text", "Select 3 lines", "Select 3 objects (2 lines, 1 circle)", "Select all objects".</summary>
    public static string Selection(JsonElement? value)
    {
        if (value is not { ValueKind: JsonValueKind.Object } v) return "Select the objects";
        int n = v.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var ci) ? ci : 0;
        var method = v.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        var types = v.TryGetProperty("dxf", out var d) && d.ValueKind == JsonValueKind.Array
            ? d.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).GroupBy(x => x.ToUpperInvariant()).Select(g => (Dxf: g.Key, N: g.Count())).OrderByDescending(g => g.N).ThenBy(g => g.Dxf, StringComparer.Ordinal).ToList()
            : new List<(string Dxf, int N)>();
        if (string.Equals(method, "All", StringComparison.OrdinalIgnoreCase)) return n > 0 ? $"Select all {n} objects" : "Select all objects";
        if (string.Equals(method, "Previous", StringComparison.OrdinalIgnoreCase)) return "Select the previous selection";
        if (string.Equals(method, "Last", StringComparison.OrdinalIgnoreCase)) return "Select the last object";
        if (n <= 0) n = types.Sum(t => t.N);
        if (n <= 0) return "Select the objects";
        if (types.Count == 0) return n == 1 ? "Select the object" : $"Select {n} objects";
        if (n == 1) return "Select the " + ObjectName(types[0].Dxf);
        // the names are grouped by plain name ("polyline" covers LWPOLYLINE and POLYLINE)
        var byName = types.GroupBy(t => ObjectName(t.Dxf)).Select(g => (Name: g.Key, N: g.Sum(t => t.N))).OrderByDescending(g => g.N).ThenBy(g => g.Name, StringComparer.Ordinal).ToList();
        if (byName.Count == 1) return $"Select {n} {Plural(byName[0].Name)}";
        var shown = byName.Take(4).Select(g => $"{g.N} {(g.N == 1 ? g.Name : Plural(g.Name))}");
        return $"Select {n} objects ({string.Join(", ", shown)}{(byName.Count > 4 ? ", ..." : "")})";
    }

    /// <summary>The subject of a prompt for a sentence ("Label text <PLATE-A>:" -> "Label text"); null when nothing is left.</summary>
    public static string? Subject(string? message)
    {
        var s = StepWording.PromptSubject(message);
        return s == null ? null : Plain(s);
    }

    /// <summary>First letter small, unless the word is an acronym ("DRAWGRID", "X") or has a capital inside.</summary>
    public static string Lower(string s)
    {
        if (s.Length == 0) return s;
        var word = s.Split(' ')[0];
        if (word.Length > 1 && word.Skip(1).Any(char.IsUpper)) return s;
        return char.ToLowerInvariant(s[0]) + s[1..];
    }

    public static string Upper(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    /// <summary>Markdown markup and escapes removed: "**OK**" -> "OK", "`x`" -> "x", "\_" -> "_".</summary>
    public static string Plain(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = Regex.Replace(s, @"\\([\\*`\[\]<_|])", "$1", RegexOptions.None, TimeSpan.FromSeconds(2));
        return Regex.Replace(t.Replace("**", "").Replace("`", ""), @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(2)).Trim();
    }

    /// <summary>A control's label in plain words: no accelerator ampersand, no colon or dots at the end.</summary>
    public static string Label(string? label) => Regex.Replace(Plain((label ?? "").Replace("&", "")), @"[:\.…\s]+$", "", RegexOptions.None, TimeSpan.FromSeconds(2));

    public static string Num2(double d) => Math.Round(d, 2, MidpointRounding.AwayFromZero).ToString("0.00", CultureInfo.InvariantCulture);

    /// <summary>"two points", "3 points": the count for a sentence.</summary>
    public static string PointsCount(int n) => n switch { 1 => "a point", 2 => "two points", 3 => "three points", _ => n.ToString(CultureInfo.InvariantCulture) + " points" };

    /// <summary>"Rectangle, DRAWGRID, Circle and 2 more": at most three names, then how many more.</summary>
    public static string JoinNames(IReadOnlyList<string> names)
    {
        var d = names.Where(n => !string.IsNullOrWhiteSpace(n)).Aggregate(new List<string>(), (l, n) => { if (!l.Contains(n)) l.Add(n); return l; });
        if (d.Count <= 3) return string.Join(", ", d);
        return string.Join(", ", d.Take(3)) + $" and {d.Count - 3} more";
    }

    /// <summary>"12 points, 1 polyline and 1 text in the drawing" / "The drawing is empty".</summary>
    public static string StateSentence(RecordingState st)
    {
        if (st.ByType.Count == 0) return "The drawing is empty";
        var parts = st.ByType.GroupBy(t => ObjectName(t.Key)).Select(g => (Name: g.Key, N: g.Sum(t => t.Value))).OrderByDescending(g => g.N).ThenBy(g => g.Name, StringComparer.Ordinal).Select(g => $"{g.N} {(g.N == 1 ? g.Name : Plural(g.Name))}").ToList();
        var list = parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];
        return list + " in the drawing";
    }

    /// <summary>The verb for what a command does to what it changes ("moved"); "changed" when the command has none.</summary>
    public static string ChangedVerb(string? command) => (command ?? "").TrimStart('-', '_', '\'').ToUpperInvariant() switch
    {
        "MOVE" or "M" => "moved", "ROTATE" or "RO" => "rotated", "SCALE" or "SC" => "scaled", "MIRROR" or "MI" => "mirrored", "STRETCH" or "S" => "stretched",
        "TRIM" or "TR" => "trimmed", "EXTEND" or "EX" => "extended", "FILLET" or "F" => "filleted", "CHAMFER" or "CHA" => "chamfered", "ERASE" or "E" => "erased",
        _ => "changed",
    };

    static readonly HashSet<string> BuiltIn = new(StringComparer.OrdinalIgnoreCase)
    {
        "LINE","PLINE","CIRCLE","ARC","ELLIPSE","SPLINE","POINT","RECTANG","RECTANGLE","POLYGON","XLINE","RAY","MLINE","HATCH","GRADIENT","BOUNDARY","REGION","DONUT","SOLID","WIPEOUT","REVCLOUD","TEXT","MTEXT","DTEXT","STYLE","DDEDIT","TEXTEDIT","SPELL","FIND",
        "MOVE","COPY","ROTATE","SCALE","MIRROR","STRETCH","TRIM","EXTEND","FILLET","CHAMFER","OFFSET","ARRAY","ARRAYRECT","ARRAYPOLAR","ARRAYPATH","ERASE","EXPLODE","JOIN","BREAK","LENGTHEN","ALIGN","PEDIT","SPLINEDIT","OOPS","UNDO","REDO","U","MATCHPROP","CHANGE","CHPROP","PROPERTIES","PROPS","PURGE","OVERKILL",
        "DIM","DIMLINEAR","DIMALIGNED","DIMANGULAR","DIMRADIUS","DIMDIAMETER","DIMCONTINUE","DIMBASELINE","DIMSTYLE","DIMEDIT","MLEADER","LEADER","QLEADER","MLEADERSTYLE","TABLE","TABLESTYLE",
        "BLOCK","BBLOCK","WBLOCK","INSERT","ATTDEF","ATTEDIT","BATTMAN","BEDIT","BCLOSE","XREF","XATTACH","XCLIP","IMAGE","IMAGEATTACH","PDFATTACH","OLE","GROUP","UNGROUP",
        "LAYER","LAYERP","LAYMCUR","LAYISO","LAYUNISO","LAYOFF","LAYON","LAYFRZ","LAYTHW","LAYLCK","LAYULK","LAYDEL","LAYMRG","LAYWALK","LAYERSTATE","LINETYPE","LTSCALE","LWEIGHT","COLOR","PLOTSTYLE","UNITS","LIMITS","OPTIONS","SETVAR","DDPTYPE","PTYPE","DRAWORDER","LIST","ID","DIST","AREA","MEASURE","DIVIDE","QSELECT","SELECT","FILTER","QUICKCALC","CAL",
        "ZOOM","PAN","REGEN","REGENALL","VIEW","VPOINT","PLAN","DVIEW","3DORBIT","ORBIT","NAVSWHEEL","VSCURRENT","VISUALSTYLES","UCS","UCSICON","VPORTS","LAYOUT","MVIEW","MSPACE","PSPACE","PAGESETUP","PLOT","PREVIEW","PUBLISH","EXPORT","IMPORT","SAVE","SAVEAS","QSAVE","OPEN","NEW","QNEW","CLOSE","CLOSEALL","QUIT","EXIT","AUDIT","RECOVER","WBLOCK","DWGPROPS","INSERTOBJ","DATAEXTRACTION",
        "OSNAP","DSETTINGS","DRAFTINGSETTINGS","GRID","SNAP","ORTHO","POLAR","OTRACK","DYN","QP","TOOLPALETTES","DESIGNCENTER","SHEETSET","MARKUP","CUI","CUILOAD","CUIUNLOAD","MENULOAD","APPLOAD","NETLOAD","VLISP","VLIDE","LOAD","RUN","SCRIPT","DELAY","REDRAW","REDRAWALL","CLEANSCREENON","CLEANSCREENOFF","HELP","TIME","STATUS","BASE","ATTSYNC","SCALELISTEDIT","CTB","STB","CONVERTCTB",
        "BOX","SPHERE","CYLINDER","CONE","WEDGE","TORUS","PYRAMID","EXTRUDE","REVOLVE","SWEEP","LOFT","PRESSPULL","UNION","SUBTRACT","INTERSECT","SLICE","THICKEN","3DMOVE","3DROTATE","3DALIGN","SOLIDEDIT","MESH","SURFACE","FLATSHOT","SECTIONPLANE","HIDE","SHADEMODE","RENDER",
    };

    /// <summary>True for a command that AutoCAD does not ship (a person's or a vendor's command): the test needs it loaded. A leading `-`, `_` or `'` is ignored.</summary>
    public static bool IsCustomCommand(string? command)
    {
        var c = (command ?? "").Trim().TrimStart('-', '_', '\'', '.');
        if (c.Length == 0) return false;
        return !BuiltIn.Contains(c) && !Retrace.Engine.Recordings.OwnCommands.IsOwnCommand(c);
    }

    /// <summary>"AutoCAD 2026" from the header's release number (25.1 = 2026, 25.0 = 2025, 24.3 = 2024); the number itself when unknown.</summary>
    public static string Release(string? product, string? version)
    {
        var p = string.IsNullOrWhiteSpace(product) ? "AutoCAD" : product.Trim();
        if (string.IsNullOrWhiteSpace(version)) return p;
        var parts = version.Trim().Split('.');
        if (parts.Length >= 2 && int.TryParse(parts[0], out var major) && int.TryParse(parts[1], out var minor))
        {
            if (major == 25 && minor >= 1) return p + " 2026";
            if (major == 25) return p + " 2025";
            if (major == 24) return p + (minor >= 3 ? " 2024" : " 2023");
            if (major == 23) return p + (minor >= 1 ? " 2022" : " 2021");
        }
        return p + " " + version.Trim();
    }
}
