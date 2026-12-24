// The picture of a step as a scene: a band on top (a ribbon crop, a dialog, a palette, or a row of bubbles with the typed values) and below it the drawing, older things faded, new things
// bright, rings and leaders for points, boxes for objects. Every position is decided here; a renderer only draws.
using System.Globalization;
using Retrace.Core;

namespace Retrace.Engine.Guide;

public static class SceneLayout
{
    public const double SceneW = 680;
    public const double BubbleH = 32, FontLabel = 21, FontValue = 20, RingR = 11;
    const string Ink = "1D2126";
    public const string Cyan = "3CE8F0";

    sealed class Placed
    {
        public ActionData A = null!;
        public RectD Box;            // control / object box in scene units (not for a point)
        public (double X, double Y)? Pt;
        public RectD Target;         // what the bubble points at
        public RectD Keep;           // what it must not cover
        public int Req = -1;
    }

    sealed class Inset
    {
        public StepPic Pic = null!;
        public PxRect Src;
        public RectD Target;
        public double Scale;
        public List<(ActionData A, PxRect Box)> Marks = new();
        public bool Ribbon;
        public bool Pick;
        /// <summary>Picked points shown on the inset (a picture at another view than the end picture).</summary>
        public List<(ActionData A, double X, double Y)> Pts = new();
    }

    static bool Same(ShotInfo? a, ShotInfo? b) => a != null && b != null && a.View != null && a.View == b.View && a.Width == b.Width && a.Height == b.Height && a.Area.Equals(b.Area);

    static double LabelW(string label) => Math.Max(32, TextMeasure.Width(label, FontLabel, true) + 22);

    static RectD Union(RectD a, RectD b) { double x = Math.Min(a.X, b.X), y = Math.Min(a.Y, b.Y); return new RectD(x, y, Math.Max(a.Right, b.Right) - x, Math.Max(a.Bottom, b.Bottom) - y); }

    /// <summary>The box grown outwards by <paramref name="n"/> picture pixels, kept inside the picture: frames must not lie on the text of small controls and objects.</summary>
    public static PxRect Pad(PxRect b, int n, int w, int h) => new(Math.Max(0, b.Left - n), Math.Max(0, b.Top - n), w > 0 ? Math.Min(w, b.Right + n) : b.Right + n, h > 0 ? Math.Min(h, b.Bottom + n) : b.Bottom + n);

    static RectD Px(PxRect r) => new(r.Left, r.Top, r.Width, r.Height);

    /// <summary>The scene of a step built by <see cref="GuideBuilder.Build"/>; null when nothing can be drawn (no picture that says where things are). Sets <see cref="GuideStep.ListActions"/>.</summary>
    public static Scene? Compose(GuideStep gs, GuideOptions o)
    {
        var sd = GuideBuilder.DataOf(gs);
        if (sd == null) { gs.ListActions = true; return null; }
        try { return Compose(gs, sd, o) ?? Fail(gs); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return Fail(gs); }
    }

    static Scene? Fail(GuideStep gs) { gs.ListActions = true; return null; }

    static Scene? Compose(GuideStep gs, StepData sd, GuideOptions o)
    {
        var kinds = Markers.Clean(o.PictureMarkers);
        bool Drawn(char k) => kinds.Contains(k);
        if (gs.IsCheck) return ComposeCheck(gs, sd);

        // the picture of the drawing: the step's last picture of the window
        // (the picture that shows most of the picked points and selected objects; the last one when they tie: after a zoom the end picture may no longer show the points)
        var windows = sd.Pics.Where(p => p.IsWindow && p.Info?.Area != null && p.Info.Width > 0).OrderBy(p => p.N == 0 ? long.MaxValue : p.N).ThenBy(p => p.T).ToList();
        int Score(StepPic c) => sd.Actions.Count(a => a.Marker is Markers.Point or Markers.Entity && a.Marks.Any(m => ReferenceEquals(m.Pic, c) || Same(m.Pic.Info, c.Info)));
        // an erased object's box is where the object was: it belongs on a picture from before the erase (same view), never on the picture after it
        var erasedAt = sd.Actions.SelectMany(a => a.Marks).Where(m => m.Mark.What == "erased").Select(m => m.Pic).ToList();
        var baseCands = windows;
        if (erasedAt.Count > 0)
        {
            long lim = erasedAt.Min(p => p.N == 0 ? long.MaxValue : p.N);
            var earlier = windows.Where(w => (w.N == 0 ? long.MaxValue : w.N) < lim).ToList();
            if (earlier.Count > 0) baseCands = earlier;
        }
        var baseP = baseCands.Count == 0 ? null : baseCands.OrderBy(c => Score(c)).ThenBy(c => baseCands.IndexOf(c)).Last();
        var drawMarks = new List<Placed>();
        bool unplaced = false;

        // ---- the marks in the drawing
        double scaleDummy = 1;
        var placedDraw = new List<(ActionData A, ShotMark M, StepPic P)>();
        foreach (var a in sd.Actions.Where(a => a.Marker is Markers.Point or Markers.Entity))
        {
            if (!Drawn(a.Marker)) continue;
            var hits = baseP == null ? new List<(ShotMark Mark, StepPic Pic)>() : a.Marks.Where(m => !(m.Mark.What == "erased" && ReferenceEquals(m.Pic, baseP)) && (ReferenceEquals(m.Pic, baseP) || Same(m.Pic.Info, baseP.Info))).ToList();
            if (hits.Count == 0) { if (!a.Marks.All(m => m.Mark.What == "erased")) unplaced = true; continue; }
            // a selection of several objects has a box for each; a point has one place
            if (a.Marker == Markers.Point) hits = hits.Take(1).ToList();
            foreach (var h in hits) placedDraw.Add((a, h.Mark, h.Pic));
        }
        // the view changed inside the step (a zoom): the end picture has the result boxes, the picture of the picks has the points; the first goes below, the second becomes an inset
        StepPic? endP = null;
        if (baseP != null && Drawn(Markers.Result))
        {
            var cand = windows.LastOrDefault(w => sd.ResultMarks.Any(r => ReferenceEquals(r.Pic, w)));
            if (cand != null && !ReferenceEquals(cand, baseP) && !Same(cand.Info, baseP.Info)) endP = cand;
        }
        var drawP = endP ?? baseP;
        var results = new List<(ShotMark M, StepPic P)>();
        if (drawP != null && Drawn(Markers.Result))
            foreach (var r in sd.ResultMarks.Where(r => ReferenceEquals(r.Pic, drawP) || Same(r.Pic.Info, drawP.Info)))
                if (!results.Any(x => x.M.Box.Equals(r.Mark.Box) && x.M.What == r.Mark.What)) results.Add((r.Mark, r.Pic));
        bool resultsText = gs.Actions.Any(a => a.Marker == Markers.Result);
        // many result boxes, or boxes that touch, are one box around them
        static bool Special(ShotMark m) => m.Path is { Count: >= 2 } || m.Ink;
        var specialResults = results.Where(r => Special(r.M)).ToList();
        results = results.Where(r => !Special(r.M)).ToList();
        if (results.Count > 1)
        {
            bool Touch(RectD a, RectD b) => a.X <= b.Right + 8 && b.X <= a.Right + 8 && a.Y <= b.Bottom + 8 && b.Y <= a.Bottom + 8;
            var rects = results.Select(r => Px(r.M.Box!.Value)).ToList();
            bool anyTouch = false;
            for (int i = 0; i < rects.Count && !anyTouch; i++) for (int j = i + 1; j < rects.Count; j++) if (Touch(rects[i], rects[j])) { anyTouch = true; break; }
            if (results.Count > 3 || anyTouch)
            {
                var u = rects.Aggregate(Union);
                var what = results.Any(r => r.M.What == "new") ? "new" : "changed";
                results = new List<(ShotMark M, StepPic P)> { (new ShotMark(Markers.Result, new PxRect((int)u.X, (int)u.Y, (int)Math.Ceiling(u.Right), (int)Math.Ceiling(u.Bottom)), null, null, null, what, null), results[0].P) };
            }
        }
        results.AddRange(specialResults);

        // ---- the insets of the band
        var insets = BuildInsets(sd, Drawn, ref unplaced);
        if (endP != null && placedDraw.Count > 0)
        {
            var (pw, ph) = SizeOf(baseP!);
            var boxes = placedDraw.Select(d => d.M.At is { } at ? new PxRect(at.X - 14, at.Y - 14, at.X + 14, at.Y + 14) : d.M.Box!.Value).ToList();
            // the picture in which the first object was selected or point picked (the object is still at its old place); the later points of the same view are drawn on it
            var pickPic = placedDraw[0].P;
            var pi = new Inset { Pick = true, Pic = pickPic, Src = CropAround(boxes, pickPic.Info?.Area ?? new PxRect(0, 0, pw, ph), 600, 360, 170) };
            foreach (var d in placedDraw)
                if (d.M.At is { } at) pi.Pts.Add((d.A, at.X, at.Y)); else pi.Marks.Add((d.A, Pad(d.M.Box!.Value, 3, pw, ph)));
            insets.Add(pi);
            placedDraw.Clear();
        }
        var rowActs = sd.Actions.Where(a => a.Marker == Markers.Input && a.Dialog == null && !a.OfPalette).ToList();
        foreach (var a in sd.Actions.Where(a => a.Marker == Markers.Click && !insets.Any(i => i.Marks.Any(m => m.A == a))))
            if (Drawn(Markers.Click)) unplaced = true;
        foreach (var a in sd.Actions.Where(a => a.Marker == Markers.Input && (a.Dialog != null || a.OfPalette) && !insets.Any(i => i.Marks.Any(m => m.A == a))))
            if (Drawn(Markers.Input)) unplaced = true;
        bool hasDrawMarks = placedDraw.Count > 0 || results.Count > 0 || sd.Objects.Count > 0 || (drawP != null && Drawn(Markers.Result) && sd.OpenedMarks.Any(o => ReferenceEquals(o.Pic, drawP) || Same(o.Pic.Info, drawP.Info)));
        bool showDrawing = drawP != null && (hasDrawMarks || insets.Count == 0);
        if (!showDrawing && insets.Count == 0 && !(rowActs.Count > 0 && Drawn(Markers.Input))) return null;
        if (drawP == null && insets.Count == 0) return null;
        if (!showDrawing && sd.Actions.Any(a => a.Marker is Markers.Point or Markers.Entity) && Drawn(Markers.Point)) unplaced = true;

        int valueCount = rowActs.Count + insets.Sum(i => i.Marks.Count(m => m.A.Marker == Markers.Input));
        bool anyMarks(Inset i) => i.Marks.Count + i.Pts.Count > 0;
        bool labelsOnly = valueCount > 6;
        var ops = new List<SceneOp>();
        double y = 0;

        // ---- the band
        // typed values before the first control of a picture (the command that opens a dialog) stand left of it, with the arrow into it; values after it (the prompts that follow) stand below it
        int firstInset = sd.Actions.FindIndex(a => insets.Any(i => !i.Pick && (i.Marks.Any(m => m.A == a))));
        var lead = Drawn(Markers.Input) && (insets.Count > 0 || !showDrawing) ? rowActs.Where(a => firstInset < 0 || sd.Actions.IndexOf(a) < firstInset).ToList() : new List<ActionData>();
        var after = Drawn(Markers.Input) && insets.Count > 0 && firstInset >= 0 ? rowActs.Where(a => sd.Actions.IndexOf(a) > firstInset).ToList() : new List<ActionData>();
        double bandBottom = 0;
        var fixedBubbles = new List<RectD>();
        var bandOps = new List<SceneOp>();
        double arrowX = SceneW / 2;
        if (insets.Count > 0)
        {
            bandBottom = LayoutInsets(sd, insets, lead, after, showDrawing, labelsOnly, bandOps, out arrowX);
        }
        else if (rowActs.Count > 0 && Drawn(Markers.Input))
        {
            bandBottom = LayoutRow(gs, sd, labelsOnly, bandOps);
        }
        ops.AddRange(bandOps);
        y = bandBottom;
        if (!showDrawing)
        {
            if (ops.Count == 0) return null;
            gs.ListActions = unplaced || labelsOnly;
            return new Scene(SceneW, Math.Max(bandBottom, 40), ops);
        }

        // ---- the drawing
        double top = insets.Count > 0 ? bandBottom + 36 : bandBottom > 0 ? bandBottom + 24 : 0;
        if (insets.Count > 0 && Drawn(Markers.Click) || insets.Count > 0) ops.Add(new ArrowOp(new[] { (arrowX, bandBottom + 2), (arrowX, top - 4) }, Ink));
        DrawDrawing(gs, sd, drawP!, placedDraw, results, resultsText, top, Drawn, ops, out var bottom);
        if (unplaced || labelsOnly) gs.ListActions = true; else gs.ListActions = false;
        _ = scaleDummy; _ = fixedBubbles; _ = drawMarks; _ = y;
        return new Scene(SceneW, bottom, ops);
    }

    // ---------------------------------------------------------------- check

    static Scene? ComposeCheck(GuideStep gs, StepData sd)
    {
        var p = sd.CheckPic;
        if (p?.Info?.Area is not { } area) return null;
        var a = sd.CheckCrop ?? area;
        double s = SceneW / a.Width, h = a.Height * s;
        gs.ListActions = false;
        return new Scene(SceneW, h, new SceneOp[] { new PictureOp(p.File, a, new RectD(0, 0, SceneW, h), 10) });
    }

    // ---------------------------------------------------------------- insets (ribbon, dialogs, palette)

    static List<Inset> BuildInsets(StepData sd, Func<char, bool> drawn, ref bool unplaced)
    {
        var list = new List<Inset>();
        // the ribbon click
        foreach (var a in sd.Actions.Where(a => a.OfRibbon && a.Marker == Markers.Click && drawn(a.Marker)))
        {
            var hit = a.Marks.FirstOrDefault(m => m.Mark.Box != null);
            if (hit.Mark == null) continue;
            var (w, h) = SizeOf(hit.Pic);
            var b = hit.Mark.Box!.Value;
            int cw = Math.Min(w, 370), ch = Math.Min(h, 136);
            int x0 = Math.Clamp((b.Left + b.Right) / 2 - cw / 2, 0, Math.Max(0, w - cw)), y0 = Math.Clamp(b.Top - 30, 0, Math.Max(0, h - ch));
            int x1 = x0 + cw, y1 = y0 + ch;
            // a crop that starts or ends close to the picture's left or right edge goes to the edge ("Line" and "Home" are not cut); never upwards: it starts at the tab row
            if (x0 < 60) x0 = 0;
            if (w - x1 < 60) x1 = w;
            var ins = new Inset { Pic = hit.Pic, Src = new PxRect(x0, y0, x1, y1), Ribbon = true };
            ins.Marks.Add((a, Pad(b, 3, w, h)));
            list.Add(ins);
        }
        // the dialogs (two at most side by side)
        foreach (var dd in sd.Dialogs.Take(2))
        {
            var pic = dd.Shown;
            if (pic == null) continue;
            var (w, h) = SizeOf(pic);
            if (w <= 0) continue;
            var ins = new Inset { Pic = pic, Src = new PxRect(0, 0, w, h) };
            foreach (var a in sd.Actions.Where(a => a.Dialog == dd && (a.Marker is Markers.Input or Markers.Click) && drawn(a.Marker)))
            {
                var hit = a.Marks.FirstOrDefault(m => m.Mark.Box != null && (m.Pic.File == pic.File || (SizeOf(m.Pic) == (w, h) && m.Pic.Where is "dialog" or "click" or "pick")));
                if (hit.Mark != null) ins.Marks.Add((a, Pad(hit.Mark.Box!.Value, 3, w, h)));
            }
            list.Add(ins);
        }
        // a palette
        var palActs = sd.Actions.Where(a => a.OfPalette).ToList();
        if (palActs.Count > 0 || (sd.Step.Kind == "palette" && sd.Dialogs.Count == 0))
        {
            var pic = sd.Pics.LastOrDefault(p => p.What == "palette") ?? sd.Pics.FirstOrDefault(p => p.Where == "palette" && (p.Info?.Marks.Count ?? 0) > 0) ?? sd.Pics.FirstOrDefault(p => p.Where is "start" or "palette");
            if (pic != null)
            {
                var (w, h) = SizeOf(pic);
                if (w > 0)
                {
                    var boxes = new List<(ActionData, PxRect)>();
                    foreach (var a in palActs.Where(a => drawn(a.Marker)))
                    {
                        var hit = a.Marks.FirstOrDefault(m => m.Mark.Box != null && m.Pic.File == pic.File);
                        if (hit.Mark != null) boxes.Add((a, Pad(hit.Mark.Box!.Value, 3, w, h)));
                    }
                    var src = new PxRect(0, 0, w, h);
                    if (w > 700 && boxes.Count > 0) src = CropAround(boxes.Select(b => b.Item2), w, h, 420, 260, 80);
                    else if (w > 700) pic = null!;
                    if (pic != null)
                    {
                        var ins = new Inset { Pic = pic, Src = src };
                        ins.Marks.AddRange(boxes);
                        list.Add(ins);
                    }
                }
            }
        }
        return list;
    }

    static (int W, int H) SizeOf(StepPic p) => p.Info is { Width: > 0, Height: > 0 } i ? (i.Width, i.Height) : GuideBuilder.PngSize(p.File);

    static PxRect CropAround(IEnumerable<PxRect> boxes, int w, int h, int minW, int minH, int margin) => CropAround(boxes, new PxRect(0, 0, w, h), minW, minH, margin);

    /// <summary>A part of <paramref name="bounds"/> around the boxes, with a margin, at least minW x minH (less when the bounds are smaller).</summary>
    static PxRect CropAround(IEnumerable<PxRect> boxes, PxRect bounds, int minW, int minH, int margin)
    {
        int w = bounds.Right, h = bounds.Bottom;
        var bs = boxes.ToList();
        int l = bs.Min(b => b.Left) - margin, t = bs.Min(b => b.Top) - margin, r = bs.Max(b => b.Right) + margin, b2 = bs.Max(b => b.Bottom) + margin;
        int cw = Math.Min(bounds.Width, Math.Max(r - l, minW)), ch = Math.Min(bounds.Height, Math.Max(b2 - t, minH));
        int x0 = Math.Clamp((l + r) / 2 - cw / 2, bounds.Left, w - cw), y0 = Math.Clamp((t + b2) / 2 - ch / 2, bounds.Top, h - ch);
        return new PxRect(x0, y0, x0 + cw, y0 + ch);
    }

    /// <summary>Lays out the insets, the leading bubbles and the bubbles beside the controls. Returns the bottom of the band.</summary>
    static double LayoutInsets(StepData sd, List<Inset> insets, List<ActionData> lead, List<ActionData> after, bool withDrawing, bool labelsOnly, List<SceneOp> ops, out double arrowX)
    {
        // the leading bubbles (typed command, ...) stand in a column on the left
        var leadItems = new List<(ActionData A, double LW, double VW)>();
        foreach (var a in lead)
        {
            var label = a.Action?.Label ?? "i";
            double lw = LabelW(label), vw = labelsOnly ? 0 : Math.Min(190, TextMeasure.Width(a.Value, FontValue, true) + 20);
            leadItems.Add((a, lw, vw));
        }
        double leadW = leadItems.Count == 0 ? 0 : leadItems.Max(l => l.LW + l.VW) + 10;
        double gapLead = leadW > 0 ? 44 : 0;
        double availW = SceneW - leadW - gapLead - 8;
        double sumW = insets.Sum(i => (double)i.Src.Width) + 10 * (insets.Count - 1);
        double maxH = withDrawing ? 250 : 520, maxScale = withDrawing ? 1.6 : 2.4;
        double scale = Math.Min(maxScale, Math.Min((availW - 12) / sumW, maxH / insets.Max(i => (double)i.Src.Height)));
        if (scale < 0.3) scale = 0.3;
        // the bubbles of the inputs need room beside the inset: leave a share of the width free when there is a field to point at
        bool fields = insets.Any(i => i.Marks.Any(m => m.A.Marker == Markers.Input));
        bool anyRing = insets.Any(i => i.Pts.Count > 0);
        if (fields && !withDrawing) scale = Math.Min(scale, (availW - 190) / sumW);
        else if (fields) scale = Math.Min(scale, Math.Max(1.0, (availW - 150) / sumW));
        scale = Math.Max(scale, Math.Min(0.3, 1));
        // an inset of the picks is as wide as a dialog inset would be (about 60 % of the scene) and shows much of the drawing
        if (insets.All(i => i.Pick)) scale = Math.Min(maxH / insets.Max(i => (double)i.Src.Height), 0.6 * SceneW / sumW);
        double totalW = sumW * scale;
        double x = leadW + gapLead + Math.Max(0, (availW - totalW) / 2);
        if (leadW > 0 && fields) x = leadW + gapLead;
        // a bubble for the clicked ribbon button stands above the inset, in the band: room for it
        double y0 = insets.Any(i => i.Ribbon && i.Marks.Count > 0) ? 6 + BubbleH + 20 : 6;
        double maxBottom = y0;
        foreach (var ins in insets)
        {
            double w = ins.Src.Width * scale, h = ins.Src.Height * scale;
            ins.Scale = scale;
            ins.Target = new RectD(x, y0, w, h);
            ops.Add(new PictureOp(ins.Pic.File, ins.Src, ins.Target, 4, 1, null, true));
            x += w + 10;
            maxBottom = Math.Max(maxBottom, y0 + h);
        }
        double bandBottom = maxBottom + 8;

        // boxes and rings, then the bubbles beside them
        var reqs = new List<BubbleReq>();
        var info = new List<(ActionData A, RectD Box, bool Value, bool Ring, double Cx, double Cy)>();
        var keeps = new List<RectD>();
        foreach (var ins in insets)
        {
            foreach (var (a, b) in ins.Marks)
            {
                var r = new RectD(ins.Target.X + (b.Left - ins.Src.Left) * scale, ins.Target.Y + (b.Top - ins.Src.Top) * scale, b.Width * scale, b.Height * scale);
                ops.Add(new BoxOp(a.Marker, r));
                var k = new RectD(r.X + 2, r.Y + 2, Math.Max(2, r.W - 4), Math.Max(2, r.H - 4));
                keeps.Add(k);
                if (info.Any(x => x.A == a)) continue;   // one bubble for a group of boxes
                info.Add((a, r, a.Marker == Markers.Input && !labelsOnly, false, 0, 0));
            }
            foreach (var (a, px, py) in ins.Pts)
            {
                double cx = ins.Target.X + (px - ins.Src.Left) * scale, cy = ins.Target.Y + (py - ins.Src.Top) * scale;
                ops.Add(new RingOp(a.Marker, cx, cy, RingR));
                var sq = new RectD(cx - RingR, cy - RingR, 2 * RingR, 2 * RingR);
                keeps.Add(sq);
                info.Add((a, sq, false, true, cx, cy));
            }
        }
        var fixedRects = new List<RectD>();
        // the leading column
        double ly = y0 + 22;
        var lastLead = default(RectD);
        foreach (var (a, lw, vw) in leadItems)
        {
            var rect = new RectD(4, ly - BubbleH / 2, lw + vw, BubbleH);
            ops.Add(MakeBubble(a, a.Action?.Label ?? "i", vw > 0 ? a.Value : "", rect.X, ly, lw, vw));
            fixedRects.Add(rect);
            lastLead = rect;
            ly += BubbleH + 8;
        }
        // the values that come after the control: a row below the insets, an arrow from them into it
        double afterAx = -1;
        if (after.Count > 0)
        {
            double rx0 = Math.Max(4, insets[0].Target.X), ry = maxBottom + 38 + BubbleH / 2, ax = rx0 + 18, ax2 = rx0;
            ops.Add(new ArrowOp(new[] { (ax, maxBottom + 2), (ax, maxBottom + 32) }, Ink));
            fixedRects.Add(new RectD(ax - 10, maxBottom, 20, 34));
            bool firstAfter = true;
            foreach (var a in after)
            {
                string label = a.Action?.Label ?? "i";
                double lw = LabelW(label);
                string val = labelsOnly ? "" : TextMeasure.Fit(a.Value ?? "", FontValue, true, 300);
                double vw = val.Length > 0 ? TextMeasure.Width(val, FontValue, true) + 20 : 0;
                if (!firstAfter && ax2 + lw + vw > SceneW - 4) { ax2 = rx0; ry += 40; }
                var rect = new RectD(ax2, ry - BubbleH / 2, lw + vw, BubbleH);
                ops.Add(MakeBubble(a, label, val, rect.X, ry, lw, vw));
                fixedRects.Add(rect);
                ax2 += lw + vw + 14;
                firstAfter = false;
            }
            bandBottom = Math.Max(bandBottom, ry + BubbleH / 2 + 8);
            afterAx = ax;
        }
        foreach (var (a, r, hasValue, ring, _, _) in info)
        {
            double lw = LabelW(a.Action?.Label ?? "c"), maxVal = 170;
            string val = hasValue ? TextMeasure.Fit(a.Value ?? "", FontValue, true, maxVal) : "";
            double vw = val.Length > 0 ? TextMeasure.Width(val, FontValue, true) + 20 : 0;
            reqs.Add(new BubbleReq(reqs.Count, lw + vw, BubbleH, r, ring ? r : new RectD(r.X + 2, r.Y + 2, Math.Max(2, r.W - 4), Math.Max(2, r.H - 4)), ring));
        }
        // the elbow arrow from the right end of the last leading bubble to the first dialog (no bubble and no ring may be touched: its segments are kept free)
        (double X, double Y)[]? arrowPts = null;
        var firstDlg = insets.FirstOrDefault(i => !i.Ribbon && !i.Pick);
        if (leadItems.Count > 0 && firstDlg != null)
        {
            double sx = lastLead.Right + 3, sy = lastLead.Y + BubbleH / 2, tx = firstDlg.Target.X - 3, ty = Math.Clamp(sy, firstDlg.Target.Y + 10, firstDlg.Target.Bottom - 10);
            double midX = sx + (tx - sx) / 2;
            arrowPts = Math.Abs(ty - sy) < 4 ? new[] { (sx, sy), (tx, sy) } : new[] { (sx, sy), (midX, sy), (midX, ty), (tx, ty) };
            for (int k = 0; k + 1 < arrowPts.Length; k++)
            {
                var (p0, p1) = (arrowPts[k], arrowPts[k + 1]);
                keeps.Add(new RectD(Math.Min(p0.X, p1.X) - 5, Math.Min(p0.Y, p1.Y) - 5, Math.Abs(p1.X - p0.X) + 10, Math.Abs(p1.Y - p0.Y) + 10));
            }
        }
        arrowX = afterAx >= 0 ? afterAx : insets[^1].Target.X + insets[^1].Target.W / 2;
        // the arrow down to the drawing is no place for a bubble; the gap under the band is (bubbles may stand there)
        if (withDrawing) keeps.Add(new RectD(arrowX - 18, afterAx >= 0 ? bandBottom : maxBottom, 36, 40));
        var bounds = new RectD(0, 0, SceneW, Math.Max(bandBottom, ly + 4) + (withDrawing ? 30 : 0));
        // a bubble covers the content of an inset only when no free place outside exists
        var heavy = insets.Select(i => i.Target).ToList();
        var placed = BubblePlacer.Place(reqs, keeps, new List<RectD>(), bounds, fixedRects, heavy);
        for (int i = 0; i < placed.Count; i++)
        {
            var (a, r, hasValue, ring, rcx, rcy) = info[i];
            var p = placed[i];
            double lw = LabelW(a.Action?.Label ?? "c");
            string val = hasValue ? TextMeasure.Fit(a.Value ?? "", FontValue, true, 170) : "";
            double vw = val.Length > 0 ? TextMeasure.Width(val, FontValue, true) + 20 : 0;
            if (p.HasLeader) { var from = ring ? RingEdge((rcx, rcy), p.Rect) : p.LeaderFrom; ops.Add(new LeaderOp(a.Marker, from.X, from.Y, p.LeaderTo.X, p.LeaderTo.Y)); }
            ops.Add(MakeBubble(a, a.Action?.Label ?? "c", val, p.Rect.X, p.Rect.Y + p.Rect.H / 2, lw, vw));
        }
        bandBottom = Math.Max(bandBottom, leadItems.Count > 0 ? ly + 2 : 0);
        if (arrowPts != null) ops.Add(new ArrowOp(arrowPts, Ink));
        return bandBottom;
    }

    static BubbleOp MakeBubble(ActionData a, string label, string value, double x, double yMid, double lw, double vw) =>
        new(a.Marker, label, value ?? "", x, yMid, lw, vw, BubbleH);

    // ---------------------------------------------------------------- the row of typed values

    static double LayoutRow(GuideStep gs, StepData sd, bool labelsOnly, List<SceneOp> ops)
    {
        double x = 4, rowY = 6 + BubbleH / 2;
        const double rowStep = 40;
        var pending = new List<string>();
        bool first = true;
        foreach (var a in sd.Actions)
        {
            if (a.Marker == Markers.Input && a.Dialog == null && !a.OfPalette)
            {
                string label = a.Action?.Label ?? "i";
                double lw = LabelW(label);
                string val = labelsOnly ? "" : TextMeasure.Fit(a.Value ?? "", FontValue, true, 300);
                double vw = val.Length > 0 ? TextMeasure.Width(val, FontValue, true) + 20 : 0;
                string then = pending.Count > 0 ? "then " + string.Join(", ", pending) + ", then" : "";
                double tw = then.Length > 0 ? TextMeasure.Width(then, FontValue) + 12 : 0;
                if (!first && x + tw + lw + vw > SceneW - 4) { x = 4; rowY += rowStep; tw = 0; then = ""; }
                if (then.Length > 0 && tw > 0) { ops.Add(new TextOp(then, x, rowY + 7, FontValue, tw - 12, "555555")); x += tw; }
                ops.Add(new BubbleOp(a.Marker, label, val, x, rowY, lw, vw, BubbleH));
                x += lw + vw + 14;
                pending.Clear();
                first = false;
            }
            else if (a.Marker is Markers.Point or Markers.Entity && a.Action != null && !first) pending.Add(a.Action.Label);
        }
        return rowY + BubbleH / 2 + 6;
    }

    // ---------------------------------------------------------------- the drawing

    static void DrawDrawing(GuideStep gs, StepData sd, StepPic baseP, List<(ActionData A, ShotMark M, StepPic P)> pts, List<(ShotMark M, StepPic P)> results, bool resultsText, double top, Func<char, bool> drawn, List<SceneOp> ops, out double bottom)
    {
        var area = baseP.Info!.Area!.Value;
        // fresh pixels need a picture from before the step, of the same view
        StepPic? before = null;
        if (results.Count > 0)
        {
            long firstDlg = sd.Dialogs.Count > 0 ? sd.Dialogs.Min(d => d.Dlg.T) : long.MaxValue;
            before = sd.Pics.Where(p => p.IsWindow && p.Info?.Area != null && p.File != baseP.File && p.T < firstDlg && Same(p.Info, baseP.Info)).OrderBy(p => p.N == 0 ? long.MaxValue : p.N).FirstOrDefault();
            if (before == null && sd.PreviousEnd != null && Same(sd.PreviousEnd.Info, baseP.Info) && sd.PreviousEnd.File != baseP.File) before = sd.PreviousEnd;
            if (before != null && !File.Exists(before.File) && File.Exists(baseP.File)) before = null;
        }

        // ghosts of moved objects: the object's place where it was selected, and where it is now
        var ghosts = new List<(RectD Old, RectD New, StepPic P)>();
        foreach (var r in results.Where(r => r.M.What == "changed" && r.M.Box != null && r.M.Handle != null))
        {
            var e = pts.FirstOrDefault(p => p.A.Marker == Markers.Entity && p.M.Handle == r.M.Handle && p.M.Box != null && !p.M.Box.Equals(r.M.Box));
            if (e.M != null) ghosts.Add((Px(e.M.Box!.Value), Px(r.M.Box!.Value), e.P));
        }

        // the part of the picture to show: all marks inside with margin, at least 45 % of the area in both directions
        var pxBoxes = new List<RectD>();
        foreach (var p in pts) pxBoxes.Add(p.M.At is { } at ? new RectD(at.X - RingR, at.Y - RingR, 2 * RingR, 2 * RingR) : Px(p.M.Box!.Value));
        foreach (var r in results) if (BoxOf(r.M) is { } rb) pxBoxes.Add(Px(rb));
        var opened = drawn(Markers.Result) ? sd.OpenedMarks.Where(o => o.Mark.Box != null && (ReferenceEquals(o.Pic, baseP) || Same(o.Pic.Info, baseP.Info))).Select(o => o.Mark.Box!.Value).ToList() : new List<PxRect>();
        foreach (var o in opened) pxBoxes.Add(Px(o));
        var crop = CropDrawing(area, pxBoxes, sd.RespectZoom);
        double s = SceneW / crop.Width, h = crop.Height * s;
        double X(double px) => (px - crop.Left) * s;
        double Yy(double py) => top + (py - crop.Top) * s;
        RectD Map(RectD r) => new(X(r.X), Yy(r.Y), r.W * s, r.H * s);

        // what the step made is shown bright: objects with a path as strokes (cleaner than pixels), texts, points and blocks as their own pixels (against the picture from before when there is one), older
        // marks (a box only) as the pixels that changed when there is such a picture; with nothing of these the picture stays as it is and a dashed box shows the place
        static bool IsPath(ShotMark m) => m.Path is { Count: >= 2 };
        var strokeRes = results.Where(r => IsPath(r.M)).ToList();
        var inkBoxes = results.Where(r => !IsPath(r.M) && r.M.Ink && r.M.Box != null).Select(r => r.M.Box!.Value).ToList();
        var legacyBoxes = results.Where(r => !IsPath(r.M) && !r.M.Ink && r.M.Box != null).Select(r => r.M.Box!.Value).ToList();
        var freshBoxes = new List<PxRect>(inkBoxes);
        if (before != null) freshBoxes.AddRange(legacyBoxes);
        FreshPixels? fresh = freshBoxes.Count > 0 ? new FreshPixels(before?.File, freshBoxes, Cyan) : null;
        bool faded = fresh != null || strokeRes.Count > 0;
        var picRect = new RectD(0, top, SceneW, h);
        ops.Add(new PictureOp(baseP.File, crop, picRect, 10, faded ? 0.42 : 1, fresh));
        foreach (var sr in strokeRes)
            ops.Add(new StrokeOp(sr.M.Path!.Select(q => (X(q.X), Yy(q.Y))).ToList(), picRect, 3.5, Cyan, "00767D", baseP.File));
        foreach (var g in ghosts) ops.Add(new PictureOp(g.P.File, new PxRect((int)g.Old.X, (int)g.Old.Y, (int)(g.Old.Right), (int)(g.Old.Bottom)), Map(g.Old), 0, 1, null, false, 0.55));

        // marks
        var bounds = new RectD(0, top, SceneW, h);
        var reqs = new List<BubbleReq>();
        var reqInfo = new List<(char Marker, string Label, string Value, RectD Target, bool Ring, (double X, double Y) Ring0)>();
        var keeps = new List<RectD>();
        var softs = new List<RectD>();
        // the points; the objects of one selection are one group: every box is drawn (more than 12: one box around them), one bubble near the largest
        var erasedRects = new List<RectD>();
        foreach (var p in pts.Where(p => p.M.At != null))
        {
            var at = p.M.At!.Value;
            double cx = X(at.X), cy = Yy(at.Y);
            ops.Add(new RingOp(p.A.Marker, cx, cy, RingR));
            var t = new RectD(cx - RingR, cy - RingR, 2 * RingR, 2 * RingR);
            keeps.Add(t);
            reqInfo.Add((p.A.Marker, p.A.Action?.Label ?? "p", "", t, true, (cx, cy)));
            reqs.Add(new BubbleReq(reqs.Count, LabelW(p.A.Action?.Label ?? "p"), BubbleH, t, t, true));
        }
        foreach (var grp in pts.Where(p => p.M.At == null && p.M.Box != null).GroupBy(p => p.A))
        {
            var boxes = grp.Select(p => Pad(p.M.Box!.Value, 3, baseP.Info!.Width, baseP.Info.Height)).ToList();
            if (boxes.Count > 12) { var u = boxes.Select(Px).Aggregate(Union); boxes = new List<PxRect> { new PxRect((int)u.X, (int)u.Y, (int)Math.Ceiling(u.Right), (int)Math.Ceiling(u.Bottom)) }; }
            var mapped = boxes.Select(b => Map(Px(b))).ToList();
            foreach (var r in mapped)
            {
                ops.Add(new BoxOp(grp.Key.Marker, r));
                keeps.Add(new RectD(r.X + 3, r.Y + 3, Math.Max(2, r.W - 6), Math.Max(2, r.H - 6)));
            }
            if (grp.Any(p => p.M.What == "erased")) erasedRects.AddRange(mapped);
            var big = mapped.OrderByDescending(r => r.W * r.H).First();
            var kp = new RectD(big.X + 3, big.Y + 3, Math.Max(2, big.W - 6), Math.Max(2, big.H - 6));
            reqInfo.Add((grp.Key.Marker, grp.Key.Action?.Label ?? "e", "", big, false, default));
            reqs.Add(new BubbleReq(reqs.Count, LabelW(grp.Key.Action?.Label ?? "e"), BubbleH, big, kp));
        }
        if (ghosts.Count > 0)
        {
            // one arrow for the group: from all the old places to all the new ones
            var o2 = ghosts.Select(g => Map(g.Old)).Aggregate(Union); var n2 = ghosts.Select(g => Map(g.New)).Aggregate(Union);
            var from = BubblePlacer.EdgePoint(o2, n2.X + n2.W / 2, n2.Y + n2.H / 2);
            var to = BubblePlacer.EdgePoint(n2, o2.X + o2.W / 2, o2.Y + o2.H / 2);
            ops.Add(new ArrowOp(new[] { from, to }, Cyan, true));
        }
        // result bubbles
        var resultTexts = gs.Actions.Where(a => a.Marker == Markers.Result).Select(a => a.Value ?? a.Text).ToList();
        var placedResults = results.Where(r => BoxOf(r.M) != null).ToList();
        // every box is drawn; one bubble says the whole result, beside the largest box
        int largest = -1; double bestArea = -1;
        for (int i = 0; i < placedResults.Count; i++)
        {
            var bx = BoxOf(placedResults[i].M)!.Value; double ar = (double)bx.Width * bx.Height;
            if (ar > bestArea) { bestArea = ar; largest = i; }
        }
        for (int i = 0; i < placedResults.Count; i++)
        {
            var rm = placedResults[i].M;
            var r = Map(Px(Pad(BoxOf(rm)!.Value, 4, baseP.Info!.Width, baseP.Info.Height)));
            // an object larger than the picture is clipped: the box and the bubble go with its visible part
            double cl = Math.Max(r.X, bounds.X), ct = Math.Max(r.Y, bounds.Y), cr = Math.Min(r.Right, bounds.Right), cb = Math.Min(r.Bottom, bounds.Bottom);
            if (cr <= cl || cb <= ct) continue;
            r = new RectD(cl, ct, cr - cl, cb - ct);
            if (!IsPath(rm) && !rm.Ink && before == null) ops.Add(new BoxOp(Markers.Result, r, true));
            var clear = new RectD(r.X - 6 * s, r.Y - 6 * s, r.W + 12 * s, r.H + 12 * s);   // bubbles keep 6 px away from the result boxes
            keeps.Add(clear);
            if (i != largest) { softs.Add(r); continue; }
            string text = string.Join(", ", resultTexts);
            if (text.Length == 0) text = placedResults[i].M.What == "changed" ? GuideWords.ChangedVerb(sd.Command) : "new";
            text = TextMeasure.Fit(text, FontValue, true, 230);
            double lw = LabelW("r"), vw = TextMeasure.Width(text, FontValue, true) + 20;
            softs.Add(r);
            reqInfo.Add((Markers.Result, "r", text, r, false, default));
            reqs.Add(new BubbleReq(reqs.Count, lw + vw, BubbleH, r, clear));
        }
        if (placedResults.Count == 0 && resultTexts.Count > 0 && drawn(Markers.Result) && erasedRects.Count > 0)
        {
            // what the step erased: the bubble stands at the boxes of the erased objects
            var u = erasedRects.Aggregate(Union);
            string text = TextMeasure.Fit(string.Join(", ", resultTexts), FontValue, true, 230);
            double lw = LabelW("r"), vw = TextMeasure.Width(text, FontValue, true) + 20;
            reqInfo.Add((Markers.Result, "r", text, u, false, default));
            reqs.Add(new BubbleReq(reqs.Count, lw + vw, BubbleH, u, new RectD(u.X + 3, u.Y + 3, Math.Max(2, u.W - 6), Math.Max(2, u.H - 6))));
        }
        else if (placedResults.Count == 0 && resultTexts.Count > 0 && drawn(Markers.Result))
        {
            string text = TextMeasure.Fit(string.Join(", ", resultTexts), FontValue, true, 230);
            double lw = LabelW("r"), vw = TextMeasure.Width(text, FontValue, true) + 20;
            var t = new RectD(SceneW / 2, top + 4, 1, 1);
            reqInfo.Add((Markers.Result, "r", text, t, false, default));
            reqs.Add(new BubbleReq(reqs.Count, lw + vw, BubbleH, t, t));
        }
        // a palette that opened: a box in the result colour and the bubble "opens" (no change of the drawing, no result)
        foreach (var o in opened)
        {
            var r = Map(Px(Pad(o, 4, baseP.Info!.Width, baseP.Info.Height)));
            ops.Add(new BoxOp(Markers.Result, r));
            var clear = new RectD(r.X - 6 * s, r.Y - 6 * s, r.W + 12 * s, r.H + 12 * s);
            keeps.Add(clear);
            double lw = LabelW("r"), vw = TextMeasure.Width("opens", FontValue, true) + 20;
            reqInfo.Add((Markers.Result, "r", "opens", r, false, default));
            reqs.Add(new BubbleReq(reqs.Count, lw + vw, BubbleH, r, clear));
        }
        var placed = BubblePlacer.Place(reqs, keeps, softs, bounds);
        for (int i = 0; i < placed.Count; i++)
        {
            var (m, label, val, target, ring, c0) = reqInfo[i];
            var pl = placed[i];
            if (pl.HasLeader && (ring || Math.Abs(pl.LeaderFrom.X - pl.LeaderTo.X) + Math.Abs(pl.LeaderFrom.Y - pl.LeaderTo.Y) > 24))
            {
                var from = ring ? RingEdge(c0, pl.Rect) : pl.LeaderFrom;
                ops.Add(new LeaderOp(m, from.X, from.Y, pl.LeaderTo.X, pl.LeaderTo.Y));
            }
            double lw = LabelW(label), vw = val.Length > 0 ? TextMeasure.Width(val, FontValue, true) + 20 : 0;
            ops.Add(new BubbleOp(m, label, val, pl.Rect.X, pl.Rect.Y + pl.Rect.H / 2, lw, vw, BubbleH));
        }
        bottom = top + h;
    }

    static (double X, double Y) RingEdge((double X, double Y) c, RectD bubble)
    {
        double bx = bubble.X + bubble.W / 2, by = bubble.Y + bubble.H / 2, dx = bx - c.X, dy = by - c.Y, len = Math.Sqrt(dx * dx + dy * dy);
        return len < 1e-6 ? c : (c.X + dx / len * RingR, c.Y + dy / len * RingR);
    }

    /// <summary>The box of a result mark: its box, else the box around its path.</summary>
    static PxRect? BoxOf(ShotMark m)
    {
        if (m.Box != null) return m.Box;
        if (m.Path is { Count: > 0 } p) return new PxRect(p.Min(q => q.X), p.Min(q => q.Y), p.Max(q => q.X) + 1, p.Max(q => q.Y) + 1);
        return null;
    }

    /// <summary>The shape every drawing part has (width : height) unless the content needs more, and the most a crop is enlarged in the document.</summary>
    public const double DrawingAspect = 1.45, MaxEnlarge = 1.6;

    /// <summary>The part of a rectangle of the given size around <paramref name="bb"/>: margin, at least 45 % of the area in both directions, the document's aspect, at least SceneW / 1.6 wide, inside the area.</summary>
    static PxRect Shape(PxRect area, double l, double t, double r, double b, double minShare)
    {
        double aw = area.Width, ah = area.Height;
        double w = Math.Max(r - l, minShare * aw), h = Math.Max(b - t, minShare * ah);
        w = Math.Max(w, SceneW / MaxEnlarge);
        // one shape for every picture: grow the short side to the aspect (never shrink what the content needs)
        if (w / h < DrawingAspect) w = h * DrawingAspect; else h = w / DrawingAspect;
        if (w > aw) { w = aw; }
        if (h > ah) { h = ah; }
        double x0 = Math.Clamp((l + r) / 2 - w / 2, area.Left, area.Right - w), y0 = Math.Clamp((t + b) / 2 - h / 2, area.Top, area.Bottom - h);
        int L = (int)Math.Floor(x0), T = (int)Math.Floor(y0);
        return new PxRect(L, T, Math.Min(area.Right, L + (int)Math.Ceiling(w)), Math.Min(area.Bottom, T + (int)Math.Ceiling(h)));
    }

    /// <summary>The part of the drawing area to show: around the marks with a margin, in the document's shape. <paramref name="whole"/>: the view was chosen on purpose, the whole area is shown.</summary>
    public static PxRect CropDrawing(PxRect area, IReadOnlyList<RectD> marks, bool whole = false)
    {
        if (whole || marks.Count == 0) return area;
        var bb = marks.Aggregate(Union);
        const double margin = 80;
        return Shape(area, bb.X - margin, bb.Y - margin, bb.Right + margin, bb.Bottom + margin, 0.45);
    }

    /// <summary>The part of a picture of the whole drawing to show: the union of what is known to be in it, 12 % margin on every side, at least 45 % of the area, in the document's shape; the whole area when nothing is known.</summary>
    public static PxRect ContentCrop(PxRect area, IReadOnlyList<RectD> known)
    {
        if (known.Count == 0) return area;
        var bb = known.Aggregate(Union);
        double mx = Math.Max(0.12 * bb.W, 20), my = Math.Max(0.12 * bb.H, 20);
        return Shape(area, bb.X - mx, bb.Y - my, bb.Right + mx, bb.Bottom + my, 0.45);
    }

    /// <summary>What the marks of the steps say is in the drawing at the view of <paramref name="pic"/>: points, selected objects, results.</summary>
    public static List<RectD> KnownContent(IEnumerable<StepData> steps, StepPic pic)
    {
        var list = new List<RectD>();
        foreach (var sd in steps)
            foreach (var p in sd.Pics)
            {
                if (p.Info == null || !(ReferenceEquals(p, pic) || Same(p.Info, pic.Info))) continue;
                foreach (var m in p.Info.Marks)
                {
                    if (m.Kind is not (Markers.Point or Markers.Entity or Markers.Result)) continue;
                    if (m.At is { } at) list.Add(new RectD(at.X - RingR, at.Y - RingR, 2 * RingR, 2 * RingR));
                    else if (m.Box is { } bx) list.Add(Px(bx));
                }
            }
        return list;
    }
}
