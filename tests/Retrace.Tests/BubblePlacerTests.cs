using Retrace.Engine.Guide;

namespace Retrace.Tests;

public class BubblePlacerTests
{
    [Fact]
    public void Random_targets_get_bubbles_that_cover_nothing()
    {
        var bounds = new RectD(0, 0, 680, 463);
        int cases = 0;
        for (int seed = 1; seed <= 400; seed++)
        {
            var rnd = new Random(seed);
            int n = rnd.Next(1, 7);
            var targets = new List<RectD>();
            for (int i = 0; i < n; i++)
            {
                bool ring = rnd.Next(2) == 0;
                double w = ring ? 22 : rnd.Next(40, 200), h = ring ? 22 : rnd.Next(20, 90);
                var r = new RectD(rnd.Next(10, (int)(680 - w - 10)), rnd.Next(10, (int)(463 - h - 10)), w, h);
                if (targets.Any(t => BubblePlacer.Overlaps(new RectD(t.X - 6, t.Y - 6, t.W + 12, t.H + 12), r))) continue;
                targets.Add(r);
            }
            var reqs = targets.Select((t, i) => new BubbleReq(i, rnd.Next(32, 190), 32, t, t, t.W == 22)).ToList();
            var placed = BubblePlacer.Place(reqs, targets, new List<RectD>(), bounds);
            Assert.Equal(reqs.Count, placed.Count);
            for (int i = 0; i < placed.Count; i++)
            {
                var b = placed[i].Rect;
                Assert.True(b.X >= -1e-6 && b.Y >= -1e-6 && b.Right <= 680 + 1e-6 && b.Bottom <= 463 + 1e-6, $"seed {seed}: bubble {i} outside");
                foreach (var t in targets) Assert.False(BubblePlacer.Overlaps(b, t), $"seed {seed}: bubble {i} covers a target");
                for (int j = i + 1; j < placed.Count; j++) Assert.False(BubblePlacer.Overlaps(b, placed[j].Rect), $"seed {seed}: bubbles {i} and {j} overlap");
            }
            // deterministic
            var again = BubblePlacer.Place(reqs, targets, new List<RectD>(), bounds);
            Assert.Equal(placed.Select(p => p.Rect), again.Select(p => p.Rect));
            cases++;
        }
        Assert.True(cases > 300);
    }

    [Fact]
    public void Value_width_is_measured_with_the_font_metrics()
    {
        Assert.True(TextMeasure.Width("DRAWGRID", 20, true) > TextMeasure.Width("6", 20, true));
        Assert.True(TextMeasure.Width("", 20) == 0);
        var cut = TextMeasure.Fit("A very long layer name that does not fit", 20, true, 120);
        Assert.EndsWith("…", cut);
        Assert.True(TextMeasure.Width(cut, 20, true) <= 120);
    }

    [Fact]
    public void The_drawing_crop_keeps_context_and_all_marks()
    {
        var area = new Retrace.Core.PxRect(10, 192, 1320, 738);
        var c = SceneLayout.CropDrawing(area, new[] { new RectD(600, 500, 20, 20) });
        Assert.True(c.Width >= 0.45 * area.Width - 2 && c.Height >= 0.45 * area.Height - 2);
        Assert.True(c.Left <= 596 && c.Right >= 624 && c.Top <= 496 && c.Bottom >= 524);
        Assert.True(c.Left >= area.Left && c.Right <= area.Right && c.Top >= area.Top && c.Bottom <= area.Bottom);
        var edge = SceneLayout.CropDrawing(area, new[] { new RectD(12, 700, 20, 20) });
        Assert.True(edge.Left <= 12 && edge.Bottom >= 720);
    }
}

public class GuideFactoryTests
{
    [Fact]
    public void Composes_to_the_guide_folder_deletes_stale_files_and_falls_back_per_step()
    {
        var dir = GuideBuilderTests.ExampleFolder();
        var folder = Path.Combine(dir, "screenshots", "guide");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "step-99.png"), "old");
        File.WriteAllText(Path.Combine(folder, "keep.txt"), "x");
        var before = SceneRenderer.Render;
        try
        {
            SceneRenderer.Render = (scene, path) =>
            {
                if (path.EndsWith("step-04.png")) throw new InvalidOperationException("boom");
                File.WriteAllText(path, "png");
                return ((int)scene.Width * 2, (int)scene.Height * 2);
            };
            var d = GuideFactory.Create(Path.Combine(dir, "recording.jsonl"), new GuideOptions());
            Assert.False(File.Exists(Path.Combine(folder, "step-99.png")));
            Assert.True(File.Exists(Path.Combine(folder, "keep.txt")));
            Assert.NotNull(d.Steps.First(x => x.Number == 1).Composed);
            Assert.Equal(Path.Combine(folder, "step-01.png"), d.Steps.First(x => x.Number == 1).Composed!.Value.File);
            Assert.Null(d.Steps.First(x => x.Number == 4).Composed);   // the renderer failed: the writers use Raw
            Assert.True(d.Steps.First(x => x.Number == 4).ListActions);
        }
        finally { SceneRenderer.Render = before; }
    }
}
