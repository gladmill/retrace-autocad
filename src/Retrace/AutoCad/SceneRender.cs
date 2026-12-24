using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Retrace.Engine.Guide;

namespace Retrace.AutoCad;

// NO AutoCAD types in this file: tools/scene-harness compiles it on its own (WPF only), so a scene can be drawn and looked at on any Windows machine.

/// <summary>Draws a composed step picture (<see cref="Scene"/>) to a PNG with WPF: <see cref="DrawingVisual"/> and <see cref="RenderTargetBitmap"/>, no window.
/// Every call runs on a private STA thread of its own, so it is safe from any thread and never touches AutoCAD's dispatcher. All bitmaps are frozen.
/// The drawing rules are those of the approved mock-up: a white outline under every coloured line, a pill bubble (coloured label, white value), older things
/// faded towards the picture's own background, what is new painted in the highlight colour and one pixel thicker.</summary>
public static class SceneRender
{
    /// <summary>Pixels of the PNG per scene unit: sharp when printed.</summary>
    public const double Scale = 2;
    /// <summary>The largest side of the PNG in pixels (WPF render targets fail far above this); a larger scene is drawn at a lower scale.</summary>
    const int MaxSide = 8000;

    static readonly Color Ink = Color.FromRgb(0x1D, 0x21, 0x26);
    static readonly FontFamily Font = new("Segoe UI, Arial, Segoe UI Symbol");

    /// <summary>Draws <paramref name="scene"/> into <paramref name="file"/> (PNG) and returns its size in pixels. An op that cannot be drawn (missing picture, crop outside it, zero size) is skipped;
    /// throws only when the scene has no size, nothing could be drawn or the file could not be saved.</summary>
    public static (int Width, int Height) Render(Scene scene, string file)
    {
        (int, int) size = default;
        Exception? failure = null;
        var t = new Thread(() =>
        {
            try { size = RenderCore(scene, file); }
            catch (Exception ex) { failure = ex; }
        }) { IsBackground = true, Name = "Retrace scene render" };
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (failure != null) throw new InvalidOperationException("The picture could not be drawn: " + failure.Message, failure);
        return size;
    }

    static (int, int) RenderCore(Scene scene, string file)
    {
        if (!(scene.Width >= 1) || !(scene.Height >= 1) || double.IsInfinity(scene.Width) || double.IsInfinity(scene.Height)) throw new ArgumentException("the scene has no size");
        if (scene.Ops == null || scene.Ops.Count == 0) throw new ArgumentException("the scene has nothing in it");
        double k = Math.Min(Scale, MaxSide / Math.Max(scene.Width, scene.Height));
        int pw = Math.Max(1, (int)Math.Round(scene.Width * k)), ph = Math.Max(1, (int)Math.Round(scene.Height * k));

        var cache = new Dictionary<string, Pixels?>(StringComparer.OrdinalIgnoreCase);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.Fant);
        RenderOptions.SetEdgeMode(visual, EdgeMode.Unspecified);
        int drawn = 0;
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(k, k));
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, scene.Width, scene.Height));
            foreach (var op in scene.Ops)
            {
                try { if (Draw(dc, op, cache)) drawn++; }
                catch (Exception) { /* one op never stops the picture */ }
            }
            dc.Pop();
        }
        if (drawn == 0) throw new InvalidOperationException("none of the " + scene.Ops.Count + " things could be drawn");

        var rtb = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        // opaque 24-bit: smaller than the premultiplied 32-bit the render target gives
        var flat = new FormatConvertedBitmap(rtb, PixelFormats.Bgr24, null, 0);
        flat.Freeze();
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(flat));
        var dir = Path.GetDirectoryName(Path.GetFullPath(file));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = file + ".tmp";
        try
        {
            using (var fs = File.Create(tmp)) enc.Save(fs);
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { } }
        return (pw, ph);
    }

    // ---- the ops ------------------------------------------------------------------------------------------------------

    static bool Draw(DrawingContext dc, SceneOp op, Dictionary<string, Pixels?> cache)
    {
        switch (op)
        {
            case PictureOp p: return DrawPicture(dc, p, cache);
            case BubbleOp b: DrawBubble(dc, b); return true;
            case BoxOp b: DrawBox(dc, b); return true;
            case RingOp r: DrawRing(dc, r); return true;
            case LeaderOp l: DrawLeader(dc, l); return true;
            case ArrowOp a: return DrawArrow(dc, a);
            case StrokeOp s: return DrawStroke(dc, s, cache);
            case TextOp t: return DrawText(dc, t);
            default: return false;
        }
    }

    static Color Hex(string? rgb, Color fallback)
    {
        var s = (rgb ?? "").Trim().TrimStart('#');
        if (s.Length == 6 && int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
        return fallback;
    }

    static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
    static Pen MakePen(Color c, double w, bool dashed = false, PenLineCap cap = PenLineCap.Flat)
    {
        var p = new Pen(Solid(c), w) { StartLineCap = cap, EndLineCap = cap, LineJoin = PenLineJoin.Round };
        if (dashed) { p.DashStyle = new DashStyle(new double[] { 12 / w, 8 / w }, 0); p.DashCap = PenLineCap.Flat; }
        p.Freeze();
        return p;
    }

    static bool Ok(double v) => !double.IsNaN(v) && !double.IsInfinity(v);

    static void DrawBox(DrawingContext dc, BoxOp b)
    {
        var r = b.Rect;
        if (!Ok(r.X + r.Y + r.W + r.H) || r.W <= 0 || r.H <= 0) throw new ArgumentException("empty box");
        var c = Hex(Retrace.Core.Markers.Color(b.Marker), Colors.Black);
        var rect = new Rect(r.X, r.Y, r.W, r.H);
        dc.DrawRoundedRectangle(null, MakePen(Colors.White, 7), rect, 5, 5);
        dc.DrawRoundedRectangle(null, MakePen(c, 4, b.Dashed), rect, 5, 5);
    }

    static void DrawRing(DrawingContext dc, RingOp r)
    {
        if (!Ok(r.X + r.Y + r.Radius) || r.Radius <= 0) throw new ArgumentException("empty ring");
        var c = Hex(Retrace.Core.Markers.Color(r.Marker), Colors.Black);
        dc.DrawEllipse(null, MakePen(Colors.White, 7), new Point(r.X, r.Y), r.Radius, r.Radius);
        dc.DrawEllipse(null, MakePen(c, 4), new Point(r.X, r.Y), r.Radius, r.Radius);
    }

    static void DrawLeader(DrawingContext dc, LeaderOp l)
    {
        if (!Ok(l.X1 + l.Y1 + l.X2 + l.Y2)) throw new ArgumentException("bad leader");
        var c = Hex(Retrace.Core.Markers.Color(l.Marker), Colors.Black);
        dc.DrawLine(MakePen(Colors.White, 7), new Point(l.X1, l.Y1), new Point(l.X2, l.Y2));
        dc.DrawLine(MakePen(c, 4), new Point(l.X1, l.Y1), new Point(l.X2, l.Y2));
    }

    /// <summary>The shape of a new object over the (faded) picture, clipped to the picture's place.</summary>
    static bool DrawStroke(DrawingContext dc, StrokeOp s, Dictionary<string, Pixels?> cache)
    {
        var pts = s.Points?.Where(p => Ok(p.X) && Ok(p.Y)).Select(p => new Point(p.X, p.Y)).ToList();
        if (pts == null || pts.Count < 2 || !Ok(s.Clip.X + s.Clip.Y + s.Clip.W + s.Clip.H) || s.Clip.W <= 0 || s.Clip.H <= 0) return false;
        bool light = Load(s.BackgroundOf, cache)?.Light == true;
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            bool closed = pts.Count > 2 && (pts[0] - pts[pts.Count - 1]).Length < 1;
            g.BeginFigure(pts[0], false, closed);
            for (int n = 1; n < pts.Count; n++) g.LineTo(pts[n], true, true);
        }
        geo.Freeze();
        dc.PushClip(new RectangleGeometry(new Rect(s.Clip.X, s.Clip.Y, s.Clip.W, s.Clip.H)));
        dc.DrawGeometry(null, MakePen(light ? Hex(s.LightColor, Colors.Teal) : Hex(s.Color, Colors.Cyan), s.Width > 0 ? s.Width : 3.5, false, PenLineCap.Round), geo);
        dc.Pop();
        return true;
    }

    static bool DrawArrow(DrawingContext dc, ArrowOp a)
    {
        var pts = a.Points?.Where(p => Ok(p.X) && Ok(p.Y)).Select(p => new Point(p.X, p.Y)).ToList();
        if (pts == null || pts.Count < 2) return false;
        var color = Hex(a.Color, Ink);
        const double w = 5;
        // the head is 5 line widths long and wide (the mock-up's marker); the line stops at its base
        double head = 5 * w;
        var tip = pts[pts.Count - 1];
        int i = pts.Count - 2;
        while (i > 0 && (pts[i] - tip).Length < 0.5) i--;
        var from = pts[i];
        var dir = tip - from;
        if (dir.Length < 0.5) return false;
        dir.Normalize();
        var baseCentre = tip - dir * head;
        var line = new List<Point>(pts.Take(pts.Count - 1)) { baseCentre };
        // drop points that lie beyond the base (a short last segment)
        while (line.Count > 2 && (line[line.Count - 2] - tip).Length < head) line.RemoveAt(line.Count - 2);
        var geo = new StreamGeometry();
        using (var g = geo.Open())
        {
            g.BeginFigure(line[0], false, false);
            for (int n = 1; n < line.Count; n++) g.LineTo(line[n], true, true);
        }
        geo.Freeze();
        dc.DrawGeometry(null, MakePen(color, w, a.Dashed), geo);
        var side = new Vector(-dir.Y, dir.X) * (head / 2);
        var tri = new StreamGeometry();
        using (var g = tri.Open())
        {
            g.BeginFigure(tip, true, true);
            g.LineTo(baseCentre + side, true, false);
            g.LineTo(baseCentre - side, true, false);
        }
        tri.Freeze();
        dc.DrawGeometry(Solid(color), null, tri);
        return true;
    }

    // ---- text ---------------------------------------------------------------------------------------------------------

    static FormattedText Format(string text, double size, bool bold, Color color) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(Font, FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal), size, Solid(color), 1.0)
        { Trimming = TextTrimming.None };

    /// <summary>Draws the text with its left edge at x, its middle (or baseline) line as given, squeezed sideways to at most <paramref name="width"/> (0 = natural width).</summary>
    static void DrawSqueezed(DrawingContext dc, FormattedText ft, double x, double top, double width, double centreIn = 0)
    {
        double w = ft.WidthIncludingTrailingWhitespace;
        if (w <= 0) return;
        double sx = width > 0 && w > width ? width / w : 1;
        double dx = x;
        if (centreIn > 0) dx = x + (centreIn - Math.Min(w, width > 0 ? width : w)) / 2;
        if (sx < 1)
        {
            dc.PushTransform(new TranslateTransform(dx, top));
            dc.PushTransform(new ScaleTransform(sx, 1));
            dc.DrawText(ft, new Point(0, 0));
            dc.Pop(); dc.Pop();
        }
        else dc.DrawText(ft, new Point(dx, top));
    }

    /// <summary>A text op's Y is the baseline (as in SVG).</summary>
    static bool DrawText(DrawingContext dc, TextOp t)
    {
        if (string.IsNullOrEmpty(t.Text) || !Ok(t.X + t.Y + t.Size + t.Width) || t.Size <= 0) return false;
        var ft = Format(t.Text, t.Size, t.Bold, Hex(t.Color, Color.FromRgb(0x55, 0x55, 0x55)));
        DrawSqueezed(dc, ft, t.X, t.Y - ft.Baseline, t.Width);
        return true;
    }

    /// <summary>X is the left edge, Y the middle. The label is white on the marker's colour; the value, dark on white, starts 7 units into the white part and is squeezed into
    /// <see cref="BubbleOp.ValueWidth"/> minus 20 (7 before it, 13 after, as in the mock-up).</summary>
    static void DrawBubble(DrawingContext dc, BubbleOp b)
    {
        if (!Ok(b.X + b.Y + b.LabelWidth + b.ValueWidth + b.Height) || b.Height <= 0 || b.LabelWidth <= 0) throw new ArgumentException("empty bubble");
        var c = Hex(Retrace.Core.Markers.Color(b.Marker), Colors.Black);
        double h = b.Height, r = h / 2, top = b.Y - r;
        bool hasValue = b.ValueWidth > 0 && !string.IsNullOrEmpty(b.Value);
        double total = b.LabelWidth + (hasValue ? b.ValueWidth : 0);
        var fill = Solid(c);
        dc.DrawRoundedRectangle(Brushes.White, MakePen(c, 3), new Rect(b.X, top, total, h), r, r);
        dc.DrawRoundedRectangle(fill, null, new Rect(b.X, top, b.LabelWidth, h), r, r);
        var lab = Format(b.Label ?? "", h * 0.66, true, Colors.White);
        DrawSqueezed(dc, lab, b.X, b.Y - lab.Height / 2, b.LabelWidth - 8, b.LabelWidth);
        if (hasValue)
        {
            var val = Format(b.Value, h * 0.625, true, Ink);
            DrawSqueezed(dc, val, b.X + b.LabelWidth + 7, b.Y - val.Height / 2, Math.Max(1, b.ValueWidth - 20));
        }
    }

    // ---- pictures -----------------------------------------------------------------------------------------------------

    /// <summary>A decoded picture: B, G, R, A bytes, row by row.</summary>
    sealed class Pixels
    {
        public int W, H;
        public byte[] Data = Array.Empty<byte>();
        /// <summary>The part last shown has a light background (null: not shown yet).</summary>
        public bool? Light;
    }

    static Pixels? Load(string? file, Dictionary<string, Pixels?> cache)
    {
        if (string.IsNullOrEmpty(file)) return null;
        if (cache.TryGetValue(file!, out var have)) return have;
        Pixels? p = null;
        try
        {
            if (File.Exists(file))
            {
                byte[] bytes = File.ReadAllBytes(file);
                using var ms = new MemoryStream(bytes);
                var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                var conv = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
                int w = conv.PixelWidth, h = conv.PixelHeight;
                if (w > 0 && h > 0)
                {
                    var data = new byte[w * h * 4];
                    conv.CopyPixels(data, w * 4, 0);
                    p = new Pixels { W = w, H = h, Data = data };
                }
            }
        }
        catch (Exception) { p = null; }
        cache[file!] = p;
        return p;
    }

    static bool DrawPicture(DrawingContext dc, PictureOp op, Dictionary<string, Pixels?> cache)
    {
        var img = Load(op.File, cache);
        if (img == null) return false;
        var t = op.Target;
        if (!Ok(t.X + t.Y + t.W + t.H) || t.W <= 0 || t.H <= 0) return false;
        var s = op.Source;
        if (s.Width <= 0 || s.Height <= 0) return false;
        // the part of the crop that is inside the picture; the target shrinks with it
        int l = Math.Max(0, s.Left), tp = Math.Max(0, s.Top), r = Math.Min(img.W, s.Right), bt = Math.Min(img.H, s.Bottom);
        if (r <= l || bt <= tp) return false;
        double kx = t.W / s.Width, ky = t.H / s.Height;
        var target = new Rect(t.X + (l - s.Left) * kx, t.Y + (tp - s.Top) * ky, (r - l) * kx, (bt - tp) * ky);
        int cw = r - l, ch = bt - tp;

        var crop = new byte[cw * ch * 4];
        for (int y = 0; y < ch; y++) Buffer.BlockCopy(img.Data, ((tp + y) * img.W + l) * 4, crop, y * cw * 4, cw * 4);

        bool fade = op.Fade < 1 - 1e-6;
        Pixels? before = op.Fresh != null ? Load(op.Fresh.BeforeFile, cache) : null;
        if (before != null && (before.W != img.W || before.H != img.H)) before = null;
        bool ink = op.Fresh != null && string.IsNullOrEmpty(op.Fresh.BeforeFile);   // no picture from before on purpose: what is in the boxes is the object's
        if (op.Fresh != null && before == null && !ink) fade = false;   // nothing to tell what is new from: show the picture as it is, never all of it pale
        var bg = Background(crop);
        img.Light = bg.R + bg.G + bg.B >= 384;
        if (fade || before != null || ink) Recolour(bg, img, before, op, l, tp, cw, ch, crop);

        var bmp = BitmapSource.Create(cw, ch, 96, 96, PixelFormats.Bgra32, null, crop, cw * 4);
        bmp.Freeze();
        bool round = op.Radius > 0;
        if (round) dc.PushClip(new RectangleGeometry(target, op.Radius, op.Radius));
        if (op.Opacity < 1) dc.PushOpacity(Math.Max(0, op.Opacity));
        dc.DrawImage(bmp, target);
        if (op.Opacity < 1) dc.Pop();
        if (round) dc.Pop();
        if (op.Border)
        {
            double rr = op.Radius > 0 ? op.Radius : 4;
            dc.DrawRoundedRectangle(null, MakePen(Ink, 3), target, rr, rr);
        }
        return true;
    }

    /// <summary>The most frequent colour of the shown part.</summary>
    static Color Background(byte[] crop)
    {
        var counts = new Dictionary<int, int>();
        int key = 0, best = -1;
        for (int i = 0; i < crop.Length; i += 4)
        {
            int k = crop[i] | (crop[i + 1] << 8) | (crop[i + 2] << 16);
            counts.TryGetValue(k, out var n);
            counts[k] = ++n;
            if (n > best) { best = n; key = k; }
        }
        return Color.FromRgb((byte)((key >> 16) & 255), (byte)((key >> 8) & 255), (byte)(key & 255));
    }

    /// <summary>The largest difference of one colour channel between the pixel at <paramref name="i"/> and a colour.</summary>
    static int Far(byte[] d, int i, int b, int g, int r) => Math.Max(Math.Abs(d[i] - b), Math.Max(Math.Abs(d[i + 1] - g), Math.Abs(d[i + 2] - r)));

    /// <summary>Fades the crop towards the picture's own background and paints the new pixels in the highlight colour (the mock-up's `faded`):
    /// new = inside a box, another colour than in the before picture and further from the background than it was there,
    /// painted with the pixel to its left and the one above it (one pixel thicker).</summary>
    static void Recolour(Color bg, Pixels img, Pixels? before, PictureOp op, int l, int t, int cw, int ch, byte[] crop)
    {
        int bgB = bg.B, bgG = bg.G, bgR = bg.R;
        bool darkBg = bgR + bgG + bgB < 384;

        bool[]? fresh = null;
        if (op.Fresh != null)
        {
            var hi = darkBg ? Hex(op.Fresh.Color, Color.FromRgb(0x3C, 0xE8, 0xF0)) : Hex(Retrace.Core.Markers.Color(Retrace.Core.Markers.Result), Colors.Teal);   // the bright colour cannot be read on a light drawing
            fresh = new bool[cw * ch];
            var mask = new bool[cw * ch];
            foreach (var box in op.Fresh.Boxes)
            {
                int x0 = Math.Max(l, box.Left), x1 = Math.Min(l + cw, box.Right), y0 = Math.Max(t, box.Top), y1 = Math.Min(t + ch, box.Bottom);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        int a = (y * img.W + x) * 4;
                        // ink of any colour: clearly another colour than before, and further from the background than before (a pure red or blue line is hardly brighter than a dark background)
                        int far = Far(img.Data, a, bgB, bgG, bgR);
                        if (before == null ? far > 60
                            : Far(img.Data, a, before.Data[a], before.Data[a + 1], before.Data[a + 2]) > 60 && far > Far(before.Data, a, bgB, bgG, bgR)) mask[(y - t) * cw + (x - l)] = true;
                    }
            }
            // a pixel is painted when it, its left or its upper neighbour is new (the neighbours outside the crop are not looked at)
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    int k = y * cw + x;
                    fresh[k] = mask[k] || (x > 0 && mask[k - 1]) || (y > 0 && mask[k - cw]);
                }
            for (int k = 0; k < fresh.Length; k++)
                if (fresh[k]) { int i = k * 4; crop[i] = hi.B; crop[i + 1] = hi.G; crop[i + 2] = hi.R; crop[i + 3] = 255; }
        }
        double f = Math.Max(0, Math.Min(1, op.Fade));
        if (f >= 1) return;
        for (int k = 0; k < cw * ch; k++)
        {
            if (fresh != null && fresh[k]) continue;
            int i = k * 4;
            crop[i] = (byte)Math.Round(bgB + (crop[i] - bgB) * f);
            crop[i + 1] = (byte)Math.Round(bgG + (crop[i + 1] - bgG) * f);
            crop[i + 2] = (byte)Math.Round(bgR + (crop[i + 2] - bgR) * f);
        }
    }
}
