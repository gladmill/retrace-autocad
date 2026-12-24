using Retrace.Engine.Guide;

namespace Retrace.Tests;

/// <summary>GuideDoc objects made by hand (the plate with holes of the mock-up, and bigger ones) for the writer tests. Pictures are plain PNGs written into a folder; when the folder named by
/// RETRACE_GUIDE_SAMPLES has `comp1.png` ... the real crops are used instead (a visual check on a developer's machine).</summary>
public static class GuideSamples
{
    public static string Png(string dir, string name, int w, int h, byte shade = 60)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        var px = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                bool line = x % 40 == 0 || y % 40 == 0;
                px[i] = (byte)(line ? 200 : shade); px[i + 1] = (byte)(line ? 200 : shade + 10); px[i + 2] = (byte)(line ? 220 : shade + 20); px[i + 3] = 255;
            }
        Retrace.Core.Png.Write(path, w, h, px);
        return path;
    }

    static string Pic(string dir, string name, int w, int h)
    {
        var real = Environment.GetEnvironmentVariable("RETRACE_GUIDE_SAMPLES");
        if (real != null && File.Exists(Path.Combine(real, name))) return Path.Combine(real, name);
        return Png(dir, name, w, h);
    }

    /// <summary>The six steps of the mock-up: two stages, two checks.</summary>
    public static GuideDoc Plate(string dir, bool composed = true)
    {
        var g = new GuideDoc { Title = "Plate with holes", Meta = "Created 2026-12-24, with AutoCAD 2026", UsedMarkers = "cipre", EndCheck = "Model space has 14 objects, 2 layers, 2 layouts" };
        g.Needs.AddRange(["AutoCAD 2026", "A new, empty drawing", "The commands DRAWGRID and DRAWLABEL"]);
        g.NewLayers.Add("HOLES");
        g.Products.Add(new GuideProduct(1, "Polyline", "0", "new", [1]));
        g.Products.Add(new GuideProduct(12, "Point", "HOLES", "new", [2]));
        g.Products.Add(new GuideProduct(1, "Text", "0", "new", [4, 5]));
        var end = Pic(dir, "finished.png", 1360, 894);
        g.Finished = new GuidePicture(end, new Retrace.Core.PxRect(200, 100, 1160, 800));
        var s1 = new GuideStage { Number = 1, Title = "plate and holes", Picture = new GuidePicture(end, new Retrace.Core.PxRect(200, 100, 1160, 800)) };
        var s2 = new GuideStage { Number = 2, Title = "label", Picture = new GuidePicture(end, new Retrace.Core.PxRect(200, 100, 1160, 800)) };
        g.Stages.AddRange([s1, s2]);
        GuideStep Step(int n, string title, string caption, string detail, string[] use, string pic, int w, int h, params GuideAction[] actions)
        {
            var s = new GuideStep { Number = n, Title = title, Caption = caption, Detail = detail };
            s.Use.AddRange(use);
            s.Actions.AddRange(actions);
            var f = Pic(dir, pic, w, h);
            if (composed) s.Composed = (f, w, h); else s.Raw.Add(f);
            return s;
        }
        s1.Steps.Add(Step(1, "Click Rectangle", "Click Rectangle, then pick two corners.", "Ribbon › Home › Draw. p2 at 10.68, 4.23. p3 at 110.93, 68.62.", ["Rectangle", "2 points"], "comp1.png", 538, 567,
            new GuideAction('c', 1, "Click Rectangle"), new GuideAction('p', 2, "Pick the first corner"), new GuideAction('p', 3, "Pick the other corner")));
        s1.Steps.Add(Step(2, "Type DRAWGRID", "Type DRAWGRID, fill in the dialog, then pick the lower-left point.", "p5 at 30.73, 16.39.", ["DRAWGRID", "20", "HOLES", "1 point"], "comp2.png", 538, 567,
            new GuideAction('i', 1, "Type DRAWGRID"), new GuideAction('i', 2, "Spacing", "20"), new GuideAction('i', 3, "Layer name", "HOLES"), new GuideAction('c', 4, "Click OK")));
        s1.Steps.Add(new GuideStep { Number = 3, IsCheck = true, Title = "Check", CheckName = "The plate has 12 holes.", CheckState = "12 points and 1 polyline in the drawing", Composed = (Pic(dir, "check3.png", 1105, 574), 1105, 574) });
        s2.Steps.Add(Step(4, "Type DRAWLABEL", "Type DRAWLABEL, enter the text, pick a point, enter the height.", "Press Enter after each value. p3 at 50.06, 27.48.", ["DRAWLABEL", "PLATE-A", "6", "1 point"], "comp4.png", 538, 432,
            new GuideAction('i', 1, "Type DRAWLABEL"), new GuideAction('i', 2, "Label text", "PLATE-A"), new GuideAction('p', 3, "Pick the insertion point"), new GuideAction('i', 4, "Text height", "6")));
        s2.Steps.Add(Step(5, "Type MOVE", "Type MOVE, select the text, then pick two points.", "Press Enter after you select it. p3 at 50.06, 27.48. p4 at 40.58, 73.98.", ["MOVE", "the label", "2 points"], "comp5.png", 538, 432,
            new GuideAction('i', 1, "Type MOVE"), new GuideAction('e', 2, "Select the text"), new GuideAction('p', 3, "Pick the base point"), new GuideAction('p', 4, "Pick the second point")));
        s2.Steps.Add(new GuideStep { Number = 6, IsCheck = true, Title = "Check", CheckName = "The label is above the plate.", CheckState = "12 points, 1 polyline and 1 text in the drawing", Composed = (Pic(dir, "check6.png", 1105, 497), 1105, 497) });
        return g;
    }

    /// <summary>n numbered steps in stages of ten (every fifth a check), for the many-steps cases.</summary>
    public static GuideDoc Many(string dir, int n, int checkEvery = 5, int actionsPerStep = 3)
    {
        var g = new GuideDoc { Title = "Many steps", UsedMarkers = "cipre" };
        g.Needs.Add("AutoCAD 2026");
        var pic = Png(dir, "many.png", 600, 400);
        GuideStage? st = null;
        for (int i = 1; i <= n; i++)
        {
            if (st == null || (i - 1) % 10 == 0) { st = new GuideStage { Number = g.Stages.Count + 1, Title = "part " + (g.Stages.Count + 1), Picture = new GuidePicture(pic, new Retrace.Core.PxRect(0, 0, 300, 200)) }; g.Stages.Add(st); }
            if (checkEvery > 0 && i % checkEvery == 0)
                st.Steps.Add(new GuideStep { Number = i, IsCheck = true, Title = "Check", CheckName = "Check " + i, CheckState = "3 objects", Composed = (pic, 600, 400) });
            else
            {
                var s = new GuideStep { Number = i, Title = "Click " + i, Caption = "Click button " + i + ".", Detail = "Ribbon", Composed = (pic, 600, 400) };
                s.Use.Add("Button " + i);
                for (int a = 1; a <= actionsPerStep; a++) s.Actions.Add(new GuideAction(a == 1 ? 'c' : 'i', a, "Action " + a, a == 1 ? null : "v" + a));
                st.Steps.Add(s);
            }
        }
        return g;
    }
}
