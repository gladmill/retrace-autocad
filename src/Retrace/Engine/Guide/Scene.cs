// A composed step picture as a list of things to draw, back to front. The layout (SceneLayout) decides every position here, without an imaging library; a renderer only draws:
// AutoCad/SceneRender (WPF, in the plugin) writes the PNG, SvgScene writes the same as SVG for checks on any machine.
using Retrace.Core;

namespace Retrace.Engine.Guide;

public readonly record struct RectD(double X, double Y, double W, double H)
{
    public double Right => X + W;
    public double Bottom => Y + H;
}

public abstract record SceneOp;

/// <summary>A part of a picture. <see cref="Fade"/>: 1 = as it is, 0.42 = older things pale towards the picture's background. <see cref="Fresh"/>: what is new keeps its place and is painted in the result colour.</summary>
public sealed record PictureOp(string File, PxRect Source, RectD Target, double Radius = 0, double Fade = 1, FreshPixels? Fresh = null, bool Border = false, double Opacity = 1) : SceneOp;

/// <summary>The pixels inside <see cref="Boxes"/> (picture pixels) that differ from <see cref="BeforeFile"/>, a picture of the same size and view; null = there is no such picture: everything in the boxes that is not background.</summary>
public sealed record FreshPixels(string? BeforeFile, IReadOnlyList<PxRect> Boxes, string Color = "3CE8F0");

/// <summary>The bubble: the label ("i2") white on the marker's colour, then the value in dark on white. X, Y: the left edge and the middle. <see cref="ValueWidth"/> 0 = no value; the renderer squeezes the text into it.</summary>
public sealed record BubbleOp(char Marker, string Label, string Value, double X, double Y, double LabelWidth, double ValueWidth, double Height) : SceneOp;
public sealed record BoxOp(char Marker, RectD Rect, bool Dashed = false) : SceneOp;
public sealed record RingOp(char Marker, double X, double Y, double Radius) : SceneOp;
/// <summary>The line from a ring to its bubble.</summary>
public sealed record LeaderOp(char Marker, double X1, double Y1, double X2, double Y2) : SceneOp;
/// <summary>The shape of a new or changed object, drawn over the picture in the result colour. Only the part inside <see cref="Clip"/> (the picture's place in the scene) shows. <see cref="BackgroundOf"/>: the picture file whose background decides between the two colours (the bright one cannot be read on a light drawing).</summary>
public sealed record StrokeOp(IReadOnlyList<(double X, double Y)> Points, RectD Clip, double Width = 3.5, string Color = "3CE8F0", string LightColor = "00767D", string? BackgroundOf = null) : SceneOp;
/// <summary>An arrow along the points (dashed: an object moved from the first to the last).</summary>
public sealed record ArrowOp(IReadOnlyList<(double X, double Y)> Points, string Color, bool Dashed = false) : SceneOp;
public sealed record TextOp(string Text, double X, double Y, double Size, double Width, string Color = "555555", bool Bold = false) : SceneOp;

/// <summary>One composed picture, in scene units (1 unit = 1 pixel of the PNG at scale 1).</summary>
public sealed record Scene(double Width, double Height, IReadOnlyList<SceneOp> Ops);

/// <summary>Draws a scene to a PNG file; returns its size in pixels. Set by the plugin at start-up (WPF). Null (tests, other machines): documents use the clean pictures and list the actions.</summary>
public static class SceneRenderer
{
    public static Func<Scene, string, (int Width, int Height)>? Render { get; set; }
}
