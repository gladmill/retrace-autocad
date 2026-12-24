// Console harness for SceneRender. Not part of the product.
//   SceneHarness samples <screenshots folder> <out folder>   the example's scenes (mock-up positions), plus a light-background copy of them
//   SceneHarness json <scene.json> <out.png>                  one scene from a file (format in README.md)
using System.Globalization;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Retrace.Core;
using Retrace.Engine.Guide;
using Retrace.AutoCad;

namespace SceneHarness;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args.Length == 3 && args[0] == "samples") return Samples(args[1], args[2]);
            if (args.Length == 2 && args[0] == "settings") return SettingsGroup(args[1]);
            if (args.Length == 3 && args[0] == "json") return OneJson(args[1], args[2]);
            Console.Error.WriteLine("usage: SceneHarness samples <screenshots> <out>  |  SceneHarness json <scene.json> <out.png>");
            return 2;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    /// <summary>The Settings window's "Test document" group (Ui/TestDocumentGroup.cs) hosted in a plain window and drawn to a PNG, with the default values and with a changed set.</summary>
    static int SettingsGroup(string png)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(png)) ?? ".";
        foreach (var (name, markers, overview, all) in new[] { ("default", "ciper", true, false), ("changed", "pr", false, true) })
        {
            var group = new Retrace.Ui.TestDocumentGroup(markers, overview, all,
                new System.Windows.Controls.CheckBox { Content = "Also write Word (.docx)", IsChecked = true }, new System.Windows.Controls.CheckBox { Content = "Also write Excel (.xlsx)" });
            var inner = new System.Windows.Controls.StackPanel { Width = 640 };
            inner.Children.Add(group.Box);
            var host = new System.Windows.Controls.Border { Padding = new System.Windows.Thickness(14), Background = Brushes.White, Child = inner };
            var win = new System.Windows.Window { Content = host, SizeToContent = System.Windows.SizeToContent.WidthAndHeight, WindowStyle = System.Windows.WindowStyle.None, ShowInTaskbar = false, Left = -10000, Top = -10000 };
            win.Show();
            host.UpdateLayout();
            var rtb = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth * 2), (int)Math.Ceiling(host.ActualHeight * 2), 192, 192, PixelFormats.Pbgra32);
            rtb.Render(host);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(rtb));
            var file = Path.Combine(dir, Path.GetFileNameWithoutExtension(png) + "-" + name + ".png");
            using (var fs = File.Create(file)) enc.Save(fs);
            Console.WriteLine($"{file}: markers={group.Markers} overview={group.Overview} all={group.AllPictures}");
            win.Close();
        }
        return 0;
    }

    static int OneJson(string json, string png)
    {
        var scene = SceneJson.Read(json);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var (w, h) = SceneRender.Render(scene, png);
        Console.WriteLine($"{png}: {w}x{h}, {new FileInfo(png).Length / 1024} KB, {sw.ElapsedMilliseconds} ms");
        return 0;
    }

    static int Samples(string shots, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var light = Path.Combine(outDir, "light");
        Directory.CreateDirectory(light);
        foreach (var n in new[] { "step-01-command", "step-01-end", "step-03-check", "step-06-check", "step-04-command", "step-05-command" })
            Invert(Path.Combine(shots, n + ".png"), Path.Combine(light, n + ".png"));
        int bad = 0;
        foreach (var (name, scene) in Sample.All(shots)) bad += Write(scene, Path.Combine(outDir, name + ".png"));
        foreach (var (name, scene) in Sample.All(light)) bad += Write(scene, Path.Combine(light, name + ".png"));
        // robustness: ops that cannot be drawn are skipped, a scene with nothing drawable throws
        var junk = new Scene(300, 100, new SceneOp[]
        {
            new PictureOp(Path.Combine(shots, "missing.png"), new PxRect(0, 0, 10, 10), new RectD(0, 0, 10, 10)),
            new PictureOp(Path.Combine(shots, "step-03-check.png"), new PxRect(5000, 5000, 6000, 6000), new RectD(0, 0, 10, 10)),
            new PictureOp(Path.Combine(shots, "step-03-check.png"), new PxRect(0, 0, 0, 0), new RectD(0, 0, 10, 10)),
            new BubbleOp('c', "c1", "", 10, 50, 0, 0, 0),
            new BubbleOp('c', "c1", "Ok, a value", 10, 50, 44, 90, 32),
        });
        bad += Write(junk, Path.Combine(outDir, "robust.png"));
        try { SceneRender.Render(new Scene(100, 100, new SceneOp[] { new PictureOp("none.png", new PxRect(0, 0, 1, 1), new RectD(0, 0, 1, 1)) }), Path.Combine(outDir, "nothing.png")); bad++; Console.WriteLine("FAIL: nothing drawable did not throw"); }
        catch (InvalidOperationException) { Console.WriteLine("ok: nothing drawable throws"); }
        return bad == 0 ? 0 : 1;
    }

    static int Write(Scene scene, string png)
    {
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (w, h) = SceneRender.Render(scene, png);
            Console.WriteLine($"{Path.GetFileName(png)}: {w}x{h}, {new FileInfo(png).Length / 1024} KB, {sw.ElapsedMilliseconds} ms");
            return 0;
        }
        catch (Exception ex) { Console.WriteLine($"FAIL {png}: {ex.Message}"); return 1; }
    }

    /// <summary>A copy with every colour inverted: a light drawing for the fade and the new-pixels rule.</summary>
    static void Invert(string src, string dst)
    {
        var conv = new FormatConvertedBitmap(BitmapFrame.Create(new Uri(Path.GetFullPath(src))), PixelFormats.Bgra32, null, 0);
        int w = conv.PixelWidth, h = conv.PixelHeight;
        var px = new byte[w * h * 4];
        conv.CopyPixels(px, w * 4, 0);
        for (int i = 0; i < px.Length; i += 4) { px[i] = (byte)(255 - px[i]); px[i + 1] = (byte)(255 - px[i + 1]); px[i + 2] = (byte)(255 - px[i + 2]); }
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4)));
        using var fs = File.Create(dst);
        enc.Save(fs);
    }
}

/// <summary>The example's scenes at the positions of the approved mock-up (spec e.html): pictures are crops of 1360 x 894 screenshots.</summary>
static class Sample
{

    public static IEnumerable<(string, Scene)> All(string shots)
    {
        string F(string n) => Path.Combine(shots, n + ".png");
        const int SW = 1360, SH = 894;
        PxRect Whole = new(0, 0, SW, SH);

        // helpers in the mock-up's terms. Marks are in screenshot pixels and are moved by (-350, top - 262) into the scene.
        const double h = 32;
        double Est(string v) => v.Length * 11.5;
        BubbleOp Bub(string label, string value, double x, double y, char anchor, double dx = 0, double dy = 0)
        {
            double bw = label.Length > 1 ? 44 : 32, vw = value.Length > 0 ? Est(value) + 20 : 0, W = bw + vw;
            double left = x - (anchor == 'l' ? 0 : anchor == 'r' ? W : W / 2);
            return new BubbleOp(label[0], label, value, left + dx, y + dy, bw, vw, h);
        }
        List<SceneOp> Mark(string label, string value, double? px, double? py, double[]? box, double ax, double ay, char anchor, double dx, double dy)
        {
            var l = new List<SceneOp>();
            char m = label[0];
            if (box != null) l.Add(new BoxOp(m, new RectD(box[0] + dx, box[1] + dy, box[2] - box[0], box[3] - box[1])));
            if (px != null)
            {
                l.Add(new LeaderOp(m, px.Value + dx, py!.Value + dy, ax + dx, ay + dy));
                l.Add(new RingOp(m, px.Value + dx, py.Value + dy, 11));
            }
            l.Add(Bub(label, value, ax, ay, anchor, dx, dy));
            return l;
        }
        PictureOp Pic(string file, double top, string? before, PxRect boxes) =>
            new(F(file), new PxRect(350, 262, 1030, 725), new RectD(0, top, 680, 463), 10, before == null ? 1 : 0.42,
                before == null ? null : new FreshPixels(F(before), new[] { boxes }));

        // 1: Rectangle
        {
            var ops = new List<SceneOp> { Pic("step-01-end", 250, "step-01-command", new PxRect(402, 330, 975, 704)) };
            double dx = -350, dy = 250 - 262;
            ops.AddRange(Mark("p2", "", 408, 697, null, 470, 640, 'c', dx, dy));
            ops.AddRange(Mark("p3", "", 968, 337, null, 905, 395, 'c', dx, dy));
            ops.AddRange(Mark("r", "1 polyline", null, null, null, 688, 337, 'c', dx, dy));
            ops.Add(new PictureOp(F("step-01-click"), new PxRect(0, 28, 370, 164), new RectD(30, 8, 560, 206), 0, 1, null, true));
            ops.AddRange(Mark("c1", "", null, null, new double[] { 305, 53, 362, 91 }, 395, 28, 'c', 0, 0));
            ops.Add(new ArrowOp(new[] { (310.0, 216.0), (310.0, 246.0) }, "1D2126"));
            yield return ("step-01", new Scene(680, 713, ops));
        }
        // 2: DRAWGRID with its dialog
        {
            var ops = new List<SceneOp> { Pic("step-03-check", 250, "step-01-end", new PxRect(486, 370, 890, 660)) };
            double dx = -350, dy = -12;
            ops.AddRange(Mark("p5", "", 520, 630, null, 430, 672, 'c', dx, dy));
            ops.AddRange(Mark("r", "12 points", null, null, null, 700, 360, 'c', dx, dy));
            ops.Add(Bub("i1", "DRAWGRID", 4, 30, 'l'));
            ops.Add(new ArrowOp(new[] { (90.0, 52.0), (90.0, 96.0), (176.0, 96.0) }, "1D2126"));
            ops.Add(new PictureOp(F("step-02-dialog-after"), new PxRect(0, 0, 251, 203), new RectD(184, 4, 296, 239), 0, 1, null, true));
            ops.AddRange(Mark("i2", "20", null, null, new double[] { 293, 115, 419, 147 }, 500, 131, 'l', 0, 0));
            ops.AddRange(Mark("i3", "HOLES", null, null, new double[] { 293, 153, 462, 181 }, 500, 168, 'l', 0, 0));
            ops.AddRange(Mark("c4", "", null, null, new double[] { 299, 198, 377, 228 }, 250, 213, 'c', 0, 0));
            yield return ("step-02", new Scene(680, 713, ops));
        }
        // 4: DRAWLABEL
        {
            var ops = new List<SceneOp> { Pic("step-05-command", 70, "step-04-command", new PxRect(622, 528, 860, 574)) };
            double dx = -350, dy = 70 - 262;
            ops.AddRange(Mark("p3", "", 628, 568, null, 560, 625, 'c', dx, dy));
            ops.AddRange(Mark("r", "1 text", null, null, null, 790, 590, 'c', dx, dy));
            ops.Add(Bub("i1", "DRAWLABEL", 0, 28, 'l'));
            ops.Add(Bub("i2", "PLATE-A", 232, 28, 'l'));
            ops.Add(new TextOp("then p3, then", 400, 35, 20, 0, "555555"));
            ops.Add(Bub("i4", "6", 530, 28, 'l'));
            yield return ("step-04", new Scene(680, 533, ops));
        }
        // 5: MOVE, the label moved (the old place faded in a small inset, a dashed arrow to the new one)
        {
            var ops = new List<SceneOp> { Pic("step-06-check", 70, "step-05-command", new PxRect(560, 262, 815, 312)) };
            double dx = -350, dy = 70 - 262;
            ops.AddRange(Mark("e2", "", null, null, new double[] { 618, 526, 864, 578 }, 850, 526, 'c', dx, dy));
            ops.AddRange(Mark("p3", "", 628, 568, null, 560, 625, 'c', dx, dy));
            ops.AddRange(Mark("p4", "", 575, 308, null, 500, 300, 'c', dx, dy));
            ops.AddRange(Mark("r", "moved", null, null, null, 880, 290, 'c', dx, dy));
            ops.Add(Bub("i1", "MOVE", 0, 28, 'l'));
            var pts = new List<(double, double)>();
            (double X, double Y) p0 = (388, 326), p1 = (388, 260), p2 = (350, 200), p3 = (330, 130);
            for (int i = 0; i <= 24; i++)
            {
                double t = i / 24.0, u = 1 - t;
                pts.Add((u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X, u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y));
            }
            ops.Add(new ArrowOp(pts, "3CE8F0", true));
            ops.Add(new PictureOp(F("step-05-command"), new PxRect(618, 526, 864, 578), new RectD(268, 334, 246, 52), 0, 1, null, false, 0.55));
            ops.AddRange(Mark("e2", "", null, null, new double[] { 618, 526, 864, 578 }, 850, 526, 'c', -350, 334 - 526));
            ops.AddRange(Mark("p3", "", 628, 568, null, 560, 625, 'c', -350, 334 - 526));
            yield return ("step-05", new Scene(680, 533, ops));
        }
        // check pictures: a wide crop of the drawing, nothing drawn on it
        yield return ("check-3", new Scene(1130, 500, new SceneOp[] { new PictureOp(F("step-03-check"), new PxRect(130, 225, 1260, 725), new RectD(0, 0, 1130, 500), 10) }));
        yield return ("check-6", new Scene(1130, 500, new SceneOp[] { new PictureOp(F("step-06-check"), new PxRect(130, 225, 1260, 725), new RectD(0, 0, 1130, 500), 10) }));
        // a long value squeezed, a label in other scripts
        yield return ("text", new Scene(520, 190, new SceneOp[]
        {
            Bub("i7", "a very long value that has to be squeezed into its place", 10, 30, 'l') with { ValueWidth = 300 },
            Bub("i8", "你好世界 Привет שלום", 10, 80, 'l') with { ValueWidth = 330 },
            Bub("p1", "", 10, 130, 'l'),
            new TextOp("a plain text that is much too long for its width", 10, 175, 20, 220),
        }));
    }
}

/// <summary>A scene file: {"width":680,"height":500,"ops":[{"op":"picture","file":"a.png","source":[l,t,r,b],"target":[x,y,w,h],"radius":10,"fade":0.42,
/// "fresh":{"before":"b.png","boxes":[[l,t,r,b]],"color":"3CE8F0"},"border":true,"opacity":1}, {"op":"bubble","marker":"i","label":"i2","value":"20","x":0,"y":0,
/// "labelWidth":44,"valueWidth":60,"height":32}, {"op":"box","marker":"e","rect":[x,y,w,h],"dashed":false}, {"op":"ring","marker":"p","x":0,"y":0,"radius":11},
/// {"op":"leader","marker":"p","x1":0,"y1":0,"x2":9,"y2":9}, {"op":"arrow","points":[[x,y],[x,y]],"color":"1D2126","dashed":false},
/// {"op":"text","text":"..","x":0,"y":0,"size":20,"width":0,"color":"555555","bold":false}]}. Relative picture paths are read against the scene file's folder.</summary>
static class SceneJson
{
    public static Scene Read(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".";
        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        var ops = new List<SceneOp>();
        foreach (var o in root.GetProperty("ops").EnumerateArray())
        {
            string F(string key) { var f = o.GetProperty(key).GetString() ?? ""; return Path.IsPathRooted(f) ? f : Path.Combine(dir, f); }
            double D(string k, double d = 0) => o.TryGetProperty(k, out var v) ? v.GetDouble() : d;
            string S(string k, string d = "") => o.TryGetProperty(k, out var v) ? v.GetString() ?? d : d;
            bool B(string k) => o.TryGetProperty(k, out var v) && v.GetBoolean();
            char M() => S("marker", "c")[0];
            RectD R(string k) { var a = o.GetProperty(k).EnumerateArray().Select(e => e.GetDouble()).ToArray(); return new RectD(a[0], a[1], a[2], a[3]); }
            switch (o.GetProperty("op").GetString())
            {
                case "picture":
                    FreshPixels? fresh = null;
                    if (o.TryGetProperty("fresh", out var fr))
                    {
                        var boxes = fr.GetProperty("boxes").EnumerateArray().Select(b => { var a = b.EnumerateArray().Select(e => e.GetInt32()).ToArray(); return new PxRect(a[0], a[1], a[2], a[3]); }).ToList();
                        var bf = fr.GetProperty("before").GetString() ?? "";
                        fresh = new FreshPixels(Path.IsPathRooted(bf) ? bf : Path.Combine(dir, bf), boxes, fr.TryGetProperty("color", out var c) ? c.GetString() ?? "3CE8F0" : "3CE8F0");
                    }
                    var s = o.GetProperty("source").EnumerateArray().Select(e => e.GetInt32()).ToArray();
                    ops.Add(new PictureOp(F("file"), new PxRect(s[0], s[1], s[2], s[3]), R("target"), D("radius"), D("fade", 1), fresh, B("border"), D("opacity", 1)));
                    break;
                case "bubble": ops.Add(new BubbleOp(M(), S("label"), S("value"), D("x"), D("y"), D("labelWidth", 44), D("valueWidth"), D("height", 32))); break;
                case "box": ops.Add(new BoxOp(M(), R("rect"), B("dashed"))); break;
                case "ring": ops.Add(new RingOp(M(), D("x"), D("y"), D("radius", 11))); break;
                case "leader": ops.Add(new LeaderOp(M(), D("x1"), D("y1"), D("x2"), D("y2"))); break;
                case "arrow":
                    ops.Add(new ArrowOp(o.GetProperty("points").EnumerateArray().Select(p => (p[0].GetDouble(), p[1].GetDouble())).ToList(), S("color", "1D2126"), B("dashed")));
                    break;
                case "text": ops.Add(new TextOp(S("text"), D("x"), D("y"), D("size", 20), D("width"), S("color", "555555"), B("bold"))); break;
                default: throw new FormatException("unknown op " + o.GetProperty("op").GetString());
            }
        }
        return new Scene(root.GetProperty("width").GetDouble(), root.GetProperty("height").GetDouble(), ops);
    }
}
