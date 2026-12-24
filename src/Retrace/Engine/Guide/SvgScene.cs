// A scene as an SVG file, for looking at layouts on any machine (pictures by file link). The product draws scenes with the WPF renderer; this one is only for checks.
using System.Globalization;
using System.Net;
using System.Text;
using Retrace.Core;

namespace Retrace.Engine.Guide;

public static class SvgScene
{
    static string N(double d) => Math.Round(d, 2).ToString("0.##", CultureInfo.InvariantCulture);
    static string Esc(string s) => WebUtility.HtmlEncode(s);

    public static void Write(Scene scene, string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, Render(scene), new UTF8Encoding(false));
    }

    static string Href(string file) => "file://" + file.Replace('\\', '/').Replace(" ", "%20");

    public static string Render(Scene scene)
    {
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"0 0 {N(scene.Width)} {N(scene.Height)}\" width=\"{N(scene.Width * 2)}\" height=\"{N(scene.Height * 2)}\" font-family=\"Arial, Helvetica, sans-serif\">");
        sb.Append("<defs>");
        sb.Append("<filter id=\"cy\" color-interpolation-filters=\"sRGB\"><feColorMatrix type=\"matrix\" values=\"0 0 0 0 0.235  0 0 0 0 0.91  0 0 0 0 0.94  0.9 0.9 0.9 0 -0.55\"/></filter>");
        sb.Append("<marker id=\"ah\" viewBox=\"0 0 10 10\" refX=\"8\" refY=\"5\" markerWidth=\"5\" markerHeight=\"5\" orient=\"auto\"><path d=\"M0 0L10 5L0 10z\" fill=\"#1D2126\"/></marker>");
        sb.Append("<marker id=\"aw\" viewBox=\"0 0 10 10\" refX=\"8\" refY=\"5\" markerWidth=\"4.5\" markerHeight=\"4.5\" orient=\"auto\"><path d=\"M0 0L10 5L0 10z\" fill=\"#3CE8F0\"/></marker>");
        int clip = 0;
        var body = new StringBuilder();
        foreach (var op in scene.Ops)
        {
            switch (op)
            {
                case PictureOp p:
                {
                    var id = "k" + clip++;
                    var t = p.Target;
                    sb.Append($"<clipPath id=\"{id}\"><rect x=\"{N(t.X)}\" y=\"{N(t.Y)}\" width=\"{N(t.W)}\" height=\"{N(t.H)}\" rx=\"{N(p.Radius)}\"/></clipPath>");
                    string Image(string extra = "") => ImageAt(p, extra);
                    body.Append($"<g clip-path=\"url(#{id})\" opacity=\"{N(p.Opacity)}\">").Append(Image());
                    if (p.Fade < 1) body.Append($"<rect x=\"{N(t.X)}\" y=\"{N(t.Y)}\" width=\"{N(t.W)}\" height=\"{N(t.H)}\" fill=\"#212830\" opacity=\"{N(1 - p.Fade)}\"/>");
                    if (p.Fresh != null)
                    {
                        double sx = t.W / p.Source.Width, sy = t.H / p.Source.Height;
                        foreach (var b in p.Fresh.Boxes)
                        {
                            var cid = "k" + clip++;
                            sb.Append($"<clipPath id=\"{cid}\"><rect x=\"{N(t.X + (b.Left - p.Source.Left) * sx)}\" y=\"{N(t.Y + (b.Top - p.Source.Top) * sy)}\" width=\"{N(b.Width * sx)}\" height=\"{N(b.Height * sy)}\"/></clipPath>");
                            body.Append($"<g clip-path=\"url(#{cid})\"><g filter=\"url(#cy)\">").Append(Image()).Append("</g></g>");
                        }
                    }
                    if (p.Border) body.Append($"<rect x=\"{N(t.X)}\" y=\"{N(t.Y)}\" width=\"{N(t.W)}\" height=\"{N(t.H)}\" fill=\"none\" stroke=\"#1D2126\" stroke-width=\"3\" rx=\"{N(p.Radius)}\"/>");
                    body.Append("</g>");
                    break;
                }
                case BoxOp b:
                {
                    var c = "#" + Markers.Color(b.Marker);
                    var d = b.Dashed ? " stroke-dasharray=\"10 6\"" : "";
                    body.Append($"<rect x=\"{N(b.Rect.X)}\" y=\"{N(b.Rect.Y)}\" width=\"{N(b.Rect.W)}\" height=\"{N(b.Rect.H)}\" rx=\"5\" fill=\"none\" stroke=\"#fff\" stroke-width=\"7\"{d}/>");
                    body.Append($"<rect x=\"{N(b.Rect.X)}\" y=\"{N(b.Rect.Y)}\" width=\"{N(b.Rect.W)}\" height=\"{N(b.Rect.H)}\" rx=\"5\" fill=\"none\" stroke=\"{c}\" stroke-width=\"4\"{d}/>");
                    break;
                }
                case RingOp r:
                {
                    var c = "#" + Markers.Color(r.Marker);
                    body.Append($"<circle cx=\"{N(r.X)}\" cy=\"{N(r.Y)}\" r=\"{N(r.Radius)}\" fill=\"none\" stroke=\"#fff\" stroke-width=\"7\"/><circle cx=\"{N(r.X)}\" cy=\"{N(r.Y)}\" r=\"{N(r.Radius)}\" fill=\"none\" stroke=\"{c}\" stroke-width=\"4\"/>");
                    break;
                }
                case LeaderOp l:
                {
                    var c = "#" + Markers.Color(l.Marker);
                    body.Append($"<line x1=\"{N(l.X1)}\" y1=\"{N(l.Y1)}\" x2=\"{N(l.X2)}\" y2=\"{N(l.Y2)}\" stroke=\"#fff\" stroke-width=\"7\"/><line x1=\"{N(l.X1)}\" y1=\"{N(l.Y1)}\" x2=\"{N(l.X2)}\" y2=\"{N(l.Y2)}\" stroke=\"{c}\" stroke-width=\"4\"/>");
                    break;
                }
                case StrokeOp s:
                {
                    var id = "k" + body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    body.Append($"<clipPath id=\"{id}\"><rect x=\"{N(s.Clip.X)}\" y=\"{N(s.Clip.Y)}\" width=\"{N(s.Clip.W)}\" height=\"{N(s.Clip.H)}\"/></clipPath><g clip-path=\"url(#{id})\"><polyline points=\"{string.Join(" ", s.Points.Select(p => N(p.X) + "," + N(p.Y)))}\" fill=\"none\" stroke=\"#{s.LightColor}\" stroke-width=\"{N(s.Width + 3)}\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/><polyline points=\"{string.Join(" ", s.Points.Select(p => N(p.X) + "," + N(p.Y)))}\" fill=\"none\" stroke=\"#{s.Color}\" stroke-width=\"{N(s.Width)}\" stroke-linejoin=\"round\" stroke-linecap=\"round\"/></g>");
                    break;
                }
                case ArrowOp a:
                {
                    var pts = string.Join(" ", a.Points.Select(p => N(p.X) + "," + N(p.Y)));
                    var cyan = a.Color.Equals("3CE8F0", StringComparison.OrdinalIgnoreCase);
                    body.Append($"<polyline points=\"{pts}\" fill=\"none\" stroke=\"#{a.Color}\" stroke-width=\"5\"{(a.Dashed ? " stroke-dasharray=\"12 8\"" : "")} marker-end=\"url(#{(cyan ? "aw" : "ah")})\"/>");
                    break;
                }
                case BubbleOp b:
                {
                    var c = "#" + Markers.Color(b.Marker);
                    double h = b.Height, w = b.LabelWidth + b.ValueWidth, y = b.Y - h / 2;
                    body.Append($"<g transform=\"translate({N(b.X)},{N(y)})\"><rect width=\"{N(w)}\" height=\"{N(h)}\" rx=\"{N(h / 2)}\" fill=\"#fff\" stroke=\"{c}\" stroke-width=\"3\"/><rect width=\"{N(b.LabelWidth)}\" height=\"{N(h)}\" rx=\"{N(h / 2)}\" fill=\"{c}\"/>");
                    body.Append($"<text x=\"{N(b.LabelWidth / 2)}\" y=\"{N(h * 0.72)}\" font-size=\"{N(h * 0.66)}\" font-weight=\"800\" fill=\"#fff\" text-anchor=\"middle\">{Esc(b.Label)}</text>");
                    if (b.ValueWidth > 0 && b.Value.Length > 0)
                        body.Append($"<text x=\"{N(b.LabelWidth + 7)}\" y=\"{N(h * 0.72)}\" font-size=\"{N(h * 0.625)}\" font-weight=\"700\" fill=\"#1D2126\" textLength=\"{N(Math.Max(1, b.ValueWidth - 20))}\" lengthAdjust=\"spacingAndGlyphs\">{Esc(b.Value)}</text>");
                    body.Append("</g>");
                    break;
                }
                case TextOp t:
                    body.Append($"<text x=\"{N(t.X)}\" y=\"{N(t.Y)}\" font-size=\"{N(t.Size)}\" fill=\"#{t.Color}\"{(t.Bold ? " font-weight=\"700\"" : "")}{(t.Width > 0 ? $" textLength=\"{N(t.Width)}\" lengthAdjust=\"spacingAndGlyphs\"" : "")}>{Esc(t.Text)}</text>");
                    break;
            }
        }
        sb.Append("</defs>");
        sb.Append($"<rect width=\"{N(scene.Width)}\" height=\"{N(scene.Height)}\" fill=\"#fff\"/>");
        sb.Append(body).Append("</svg>");
        return sb.ToString();
    }

    /// <summary>The source part of the picture, placed in the target: a nested svg with a viewBox.</summary>
    static string ImageAt(PictureOp p, string extra)
    {
        var t = p.Target;
        var (w, h) = GuideBuilder.PngSize(p.File);
        if (w == 0) { w = p.Source.Right; h = p.Source.Bottom; }
        return $"<svg x=\"{N(t.X)}\" y=\"{N(t.Y)}\" width=\"{N(t.W)}\" height=\"{N(t.H)}\" viewBox=\"{p.Source.Left} {p.Source.Top} {p.Source.Width} {p.Source.Height}\" preserveAspectRatio=\"none\"><image href=\"{Href(p.File)}\" width=\"{w}\" height=\"{h}\"/></svg>";
    }
}
