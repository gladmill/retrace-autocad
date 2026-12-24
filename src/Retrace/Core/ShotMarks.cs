namespace Retrace.Core;

// NO AutoCAD, WPF or System.Drawing references in this file (linked into the engine test project).
// What a picture shows, stored beside it: the picture itself is saved clean, the marks are drawn when a document is written (Engine/Guide).

/// <summary>The markers of the test documents. The letter is what a reader sees in the bubble.</summary>
public static class Markers
{
    /// <summary>Click a control; type or choose a value (or only press Enter / Esc); pick a point in the drawing; select an object that is there; what the step made or changed.</summary>
    public const char Click = 'c', Input = 'i', Point = 'p', Entity = 'e', Result = 'r';
    /// <summary>All of them, in the order of the legend.</summary>
    public const string All = "ciper";

    /// <summary>The bubble's colour, "RRGGBB".</summary>
    public static string Color(char k) => k switch { Click => "0B62C4", Input => "C24A00", Point => "0C7A43", Entity => "8A2BB0", _ => "00767D" };
    /// <summary>The line of the legend.</summary>
    public static string Legend(char k) => k switch
    {
        Click => "Click a control", Input => "Type or choose this value", Point => "Pick this point", Entity => "Select this object", _ => "What the step made or changed",
    };
    /// <summary>Only known letters, each once, in the order of <see cref="All"/>.</summary>
    public static string Clean(string? s) => string.Concat(All.Where(k => (s ?? "").Contains(k)));
}

/// <summary>One mark of a `shot` event (`marks`). All coordinates are pixels of the picture as saved.</summary>
/// <param name="Kind">one of <see cref="Markers"/></param>
/// <param name="Box">the control, the field or the object; null for a point</param>
/// <param name="At">the picked spot; null for the others</param>
/// <param name="For">the event (`n`) of the click, answer or dialog the mark belongs to; null = the event the picture is of</param>
/// <param name="Key">input: the field's key as in `dialog_values`, to tell the fields of one dialog apart</param>
/// <param name="What">result: "new", "changed" or "opened" (a palette that opened: a box to look at, not a change of the drawing, no handle); entity: "erased" when the object is gone in this picture (draw the box on an earlier picture of the same view); null otherwise</param>
/// <param name="Handle">entity / result: the object's handle, so a changed object can be found in the picture where it was selected</param>
/// <param name="Path">result: the shape of a line, polyline, arc, circle, ellipse or spline as a chain of picture pixels (`path`), so it can be drawn bright without a picture from before. Points may lie outside the picture (the reader clips)</param>
/// <param name="Ink">result: `ink`, true for a text, point, block or dimension without <paramref name="Path"/>: what is drawn inside <paramref name="Box"/> is the object's</param>
public sealed record ShotMark(char Kind, PxRect? Box = null, (int X, int Y)? At = null, long? For = null, string? Key = null, string? What = null, string? Handle = null,
    IReadOnlyList<(int X, int Y)>? Path = null, bool Ink = false);

/// <summary>What a `shot` event says beyond its file (additive fields; an older recording has none of them).</summary>
/// <param name="Width">size of the saved picture (`size`)</param>
/// <param name="Area">the drawing area in the picture (`area`): the active viewport without ribbon, palettes, command line and status bar; null when the picture does not show it</param>
/// <param name="View">`view`: two pictures with the same value (and size and area) show the model at the same place and scale, so a position in one is the same position in the other. Null = not known, never comparable</param>
public sealed record ShotInfo(int Width, int Height, IReadOnlyList<ShotMark> Marks, PxRect? Area = null, string? View = null);

/// <summary>`objects` of a `cmd_end` / `cmd_cancel` / `lisp_end` event: what the step did to model space, counted by type and layer.</summary>
/// <param name="What">"new", "changed" or "erased"</param>
/// <param name="Type">the DXF name (LWPOLYLINE)</param>
public sealed record ObjectChange(string What, string Type, string Layer, int Count);
