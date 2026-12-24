// Where the bubbles of a picture go. Pure geometry, deterministic: each bubble tries positions around its target (right, left, above, below, the corners, growing distance), every try is scored
// (covering a target or a bubble, leaving the picture, leaders that cross things, distance) and the best wins; a second pass re-places each bubble with all the others fixed.
namespace Retrace.Engine.Guide;

/// <summary>A bubble to place. <see cref="Target"/> is what it points at; <see cref="Keep"/> is the part of the target it must not cover (the target itself, or less for a box whose border it may touch).</summary>
public sealed record BubbleReq(int Id, double W, double H, RectD Target, RectD Keep, bool Leader = false, bool RightFirst = true);

/// <summary>A placed bubble: its rectangle, and the leader (from the nearest point of the target to the nearest point of the bubble) when it is not next to its target.</summary>
public sealed record BubblePlace(int Id, RectD Rect, bool HasLeader, (double X, double Y) LeaderFrom, (double X, double Y) LeaderTo, double Score);

public static class BubblePlacer
{
    public static double Overlap(RectD a, RectD b)
    {
        double w = Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X), h = Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y);
        return w > 0 && h > 0 ? w * h : 0;
    }

    public static bool Overlaps(RectD a, RectD b) => Overlap(a, b) > 0;

    static RectD Grow(RectD r, double m) => new(r.X - m, r.Y - m, r.W + 2 * m, r.H + 2 * m);

    /// <summary>Places the bubbles. <paramref name="keep"/>: every target's keep-out (own and others', bubbles stay off all of them). <paramref name="soft"/>: areas a bubble may cover but should not (a highlighted region, a picture inset).
    /// <paramref name="fixedRects"/>: bubbles already placed. The result has one entry per request, in the order given.</summary>
    public static List<BubblePlace> Place(IReadOnlyList<BubbleReq> reqs, IReadOnlyList<RectD> keep, IReadOnlyList<RectD> soft, RectD bounds, IReadOnlyList<RectD>? fixedRects = null, IReadOnlyList<RectD>? heavy = null)
    {
        var placed = new BubblePlace?[reqs.Count];
        var fixedList = fixedRects ?? Array.Empty<RectD>();
        for (int pass = 0; pass < 3; pass++)
            for (int i = 0; i < reqs.Count; i++)
            {
                var others = new List<RectD>(fixedList);
                for (int j = 0; j < reqs.Count; j++) if (j != i && placed[j] != null) others.Add(placed[j]!.Rect);
                var best = Best(reqs[i], keep, soft, heavy ?? Array.Empty<RectD>(), others, bounds, reqs.Where((_, j) => j != i).Select(r => r.Target).ToList());
                placed[i] = best;
            }
        return placed.Select(p => p!).ToList();
    }

    static BubblePlace Best(BubbleReq r, IReadOnlyList<RectD> keep, IReadOnlyList<RectD> soft, IReadOnlyList<RectD> heavy, List<RectD> others, RectD bounds, List<RectD> otherTargets)
    {
        BubblePlace? best = null;
        foreach (var c in Candidates(r, bounds))
        {
            var s = Score(r, c.Rect, c.Dist, keep, soft, heavy, others, bounds, otherTargets, out var leader);
            if (best == null || s < best.Score - 1e-9) best = Make(r, c.Rect, s, leader);
        }
        // nothing clean around the target: look anywhere in the bounds on a grid, nearest to the target first
        if (best != null && best.Score >= 900)
        {
            var cx = r.Target.X + r.Target.W / 2; var cy = r.Target.Y + r.Target.H / 2;
            var spots = new List<(double D, RectD Rect)>();
            for (double y = bounds.Y; y + r.H <= bounds.Bottom + 1e-6; y += 6)
                for (double x = bounds.X; x + r.W <= bounds.Right + 1e-6; x += 6)
                    spots.Add((Math.Abs(x + r.W / 2 - cx) + Math.Abs(y + r.H / 2 - cy), new RectD(x, y, r.W, r.H)));
            foreach (var sp in spots.OrderBy(s => s.D).ThenBy(s => s.Rect.Y).ThenBy(s => s.Rect.X).Take(4000))
            {
                var s = Score(r, sp.Rect, Gap(r.Target, sp.Rect), keep, soft, heavy, others, bounds, otherTargets, out var leader);
                if (s < best.Score - 1e-9) best = Make(r, sp.Rect, s, leader);
                if (s < 900) break;
            }
        }
        return best ?? Make(r, new RectD(bounds.X, bounds.Y, r.W, r.H), 1e9, null);
    }

    static BubblePlace Make(BubbleReq r, RectD rect, double score, ((double, double), (double, double))? leader) =>
        new(r.Id, rect, leader != null, leader?.Item1 ?? default, leader?.Item2 ?? default, score);

    static double Gap(RectD t, RectD b)
    {
        double dx = Math.Max(0, Math.Max(t.X - b.Right, b.X - t.Right)), dy = Math.Max(0, Math.Max(t.Y - b.Bottom, b.Y - t.Bottom));
        return Math.Sqrt(dx * dx + dy * dy);
    }

    static IEnumerable<(RectD Rect, double Dist)> Candidates(BubbleReq r, RectD bounds)
    {
        var t = r.Target;
        double cx = t.X + t.W / 2, cy = t.Y + t.H / 2, w = r.W, h = r.H;
        double[] ds = r.Leader ? new[] { 16.0, 28, 44, 66, 96, 140, 200, 260 } : new[] { 3.0, 10, 22, 40, 54, 72, 96, 120, 150, 200, 260 };
        foreach (var d in ds)
        {
            // the order is the preference: right (labels are on the left of fields), above, below, left, then the corners
            yield return (new RectD(t.Right + d, cy - h / 2, w, h), d);
            yield return (new RectD(cx - w / 2, t.Y - d - h, w, h), d);
            yield return (new RectD(cx - w / 2, t.Bottom + d, w, h), d);
            yield return (new RectD(t.X - d - w, cy - h / 2, w, h), d);
            yield return (new RectD(t.Right + d, t.Y - d - h, w, h), d);
            yield return (new RectD(t.Right + d, t.Bottom + d, w, h), d);
            yield return (new RectD(t.X - d - w, t.Y - d - h, w, h), d);
            yield return (new RectD(t.X - d - w, t.Bottom + d, w, h), d);
            yield return (new RectD(t.Right + d, t.Y, w, h), d);
            yield return (new RectD(t.Right + d, t.Bottom - h, w, h), d);
            yield return (new RectD(t.X, t.Y - d - h, w, h), d);
            yield return (new RectD(t.Right - w, t.Y - d - h, w, h), d);
            yield return (new RectD(t.X, t.Bottom + d, w, h), d);
            yield return (new RectD(t.Right - w, t.Bottom + d, w, h), d);
        }
    }

    static double Score(BubbleReq r, RectD b, double dist, IReadOnlyList<RectD> keep, IReadOnlyList<RectD> soft, IReadOnlyList<RectD> heavy, List<RectD> others, RectD bounds, List<RectD> otherTargets, out ((double, double), (double, double))? leader)
    {
        double area = b.W * b.H, s = 0;
        // outside the picture
        double inside = Overlap(b, bounds);
        if (inside < area - 1e-6) s += 1000 + 1000 * (1 - inside / area);
        foreach (var k in keep) { var o = Overlap(b, k); if (o > 0) s += 1000 + 1000 * Math.Min(1, o / area); }
        foreach (var o2 in others) { var o = Overlap(b, o2); if (o > 0) s += 1000 + 1000 * Math.Min(1, o / area); }
        foreach (var sf in soft) { var o = Overlap(b, sf); if (o > 0) s += 60 * Math.Min(1, o / area); }
        foreach (var hv in heavy) { var o = Overlap(b, hv); if (o > 0) s += 300 * Math.Min(1, o / area); }
        s += 0.5 * dist;
        // the leader runs from the target to the bubble; it must not cross another bubble or target
        leader = null;
        bool needLeader = r.Leader || dist > 8;
        if (needLeader)
        {
            var (from, to) = LeaderPoints(r.Target, b);
            leader = (from, to);
            foreach (var o in others) if (SegmentHits(from, to, Grow(o, 1))) s += 300;
            foreach (var k in otherTargets) if (SegmentHits(from, to, k)) s += 150;
        }
        return s;
    }

    /// <summary>The leader's ends: on the target's edge and on the bubble's edge, along the line between their centres.</summary>
    public static ((double X, double Y) From, (double X, double Y) To) LeaderPoints(RectD target, RectD bubble)
    {
        double tx = target.X + target.W / 2, ty = target.Y + target.H / 2, bx = bubble.X + bubble.W / 2, by = bubble.Y + bubble.H / 2;
        return (EdgePoint(target, bx, by), EdgePoint(bubble, tx, ty));
    }

    /// <summary>Where the line from the centre of <paramref name="r"/> towards (x, y) leaves the rectangle (for a round target the rectangle is the square around it).</summary>
    public static (double X, double Y) EdgePoint(RectD r, double x, double y)
    {
        double cx = r.X + r.W / 2, cy = r.Y + r.H / 2, dx = x - cx, dy = y - cy;
        if (Math.Abs(dx) < 1e-9 && Math.Abs(dy) < 1e-9) return (cx, cy);
        double sx = Math.Abs(dx) < 1e-9 ? double.MaxValue : (r.W / 2) / Math.Abs(dx), sy = Math.Abs(dy) < 1e-9 ? double.MaxValue : (r.H / 2) / Math.Abs(dy);
        double k = Math.Min(sx, sy);
        return (cx + dx * k, cy + dy * k);
    }

    /// <summary>True when the segment passes through the rectangle (a Liang-Barsky clip).</summary>
    public static bool SegmentHits((double X, double Y) a, (double X, double Y) b, RectD r)
    {
        double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
        bool Clip(double p, double q)
        {
            if (Math.Abs(p) < 1e-12) return q >= 0;
            double t = q / p;
            if (p < 0) { if (t > t1) return false; if (t > t0) t0 = t; }
            else { if (t < t0) return false; if (t < t1) t1 = t; }
            return true;
        }
        return Clip(-dx, a.X - r.X) && Clip(dx, r.Right - a.X) && Clip(-dy, a.Y - r.Y) && Clip(dy, r.Bottom - a.Y) && t1 - t0 > 1e-9;
    }
}
