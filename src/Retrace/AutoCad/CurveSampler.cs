using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Retrace.AutoCad;

/// <summary>The shape of an entity as a chain of WCS points, sampled once when a step ends (`path` of an `r` mark; the view comes later: <c>Core/CurvePath</c> projects and thins it). A line is its two ends, a polyline its vertices with the bulges
/// sampled as arcs, a circle, arc, ellipse, spline or other curve a fixed number of points by parameter; a closed curve repeats its first point. An entity that is not a curve is "ink" (text, point, block, dimension, hatch: what is drawn in its box is
/// its own). A ray or construction line has neither (its extents are not a place). Never throws.</summary>
static class CurveSampler
{
    /// <summary>Points for a full circle, ellipse or spline; an arc gets its share of them.</summary>
    const int Full = Core.ArcSamples.Full;

    public enum Kind { Path, Ink, None }

    /// <summary>Points for a full circle when many objects are read (a bulk step): the thinning at picture time keeps what a picture can show.</summary>
    public const int Coarse = 64;

    public static (Kind Kind, List<double[]>? Chain) Of(Entity ent, int full = Full)
    {
        try
        {
            if (ent is Ray or Xline) return (Kind.None, null);
            if (ent is not Curve c) return (Kind.Ink, null);
            var chain = ent switch
            {
                Line l => new List<double[]> { P(l.StartPoint), P(l.EndPoint) },
                Autodesk.AutoCAD.DatabaseServices.Polyline pl => Poly(pl, full),
                Arc a => ByParam(a, Core.ArcSamples.Count(a.TotalAngle, 8, full)),   // the sweep, not the difference of the end angles (negative across 0 degrees)
                Ellipse el when !el.Closed => ByParam(el, Core.ArcSamples.Count(Core.ArcSamples.Sweep(el.StartAngle, el.EndAngle), 8, full)),
                Polyline2d p2 when p2.PolyType == Poly2dType.SimplePoly => AtIntegers(p2),
                Polyline3d p3 when p3.PolyType == Poly3dType.SimplePoly => AtIntegers(p3),
                _ => ByParam(c, full),
            };
            if (chain == null || chain.Count < 2) return (Kind.None, null);
            if (c.Closed && !Same(chain[0], chain[^1])) chain.Add(chain[0]);
            return (Kind.Path, chain);
        }
        catch (Exception) { return (Kind.None, null); }
    }

    static double[] P(Point3d p) => new[] { p.X, p.Y, p.Z };
    static bool Same(double[] a, double[] b) => Math.Abs(a[0] - b[0]) + Math.Abs(a[1] - b[1]) + Math.Abs(a[2] - b[2]) < 1e-12;

    static List<double[]> ByParam(Curve c, int n)
    {
        double a = c.StartParam, b = c.EndParam;
        var res = new List<double[]>(n + 1);
        for (int i = 0; i <= n; i++) res.Add(P(c.GetPointAtParameter(a + (b - a) * i / n)));
        return res;
    }

    /// <summary>The vertices of a simple 2D or 3D polyline: the curve's integer parameters.</summary>
    static List<double[]> AtIntegers(Curve c)
    {
        var res = new List<double[]>();
        for (double t = Math.Ceiling(c.StartParam - 1e-9); t <= c.EndParam + 1e-9; t += 1) res.Add(P(c.GetPointAtParameter(t)));
        return res;
    }

    /// <summary>A lightweight polyline: line segments are their vertices, a segment with a bulge is an arc sampled by angle.</summary>
    static List<double[]> Poly(Autodesk.AutoCAD.DatabaseServices.Polyline pl, int full)
    {
        var res = new List<double[]>();
        int n = pl.NumberOfVertices, segs = pl.Closed ? n : n - 1;
        for (int i = 0; i < segs; i++)
        {
            res.Add(P(pl.GetPoint3dAt(i)));
            if (pl.GetSegmentType(i) == SegmentType.Arc)
            {
                var arc = pl.GetArcSegmentAt(i);
                int k = Core.ArcSamples.Count(Core.ArcSamples.BulgeSweep(pl.GetBulgeAt(i)), 4, full);   // from the bulge: the angles of the arc are not a sweep across 0 degrees
                var pts = arc.GetSamplePoints(k);
                for (int j = 1; j < pts.Length - 1; j++) res.Add(P(pts[j].Point));
            }
        }
        res.Add(P(pl.GetPoint3dAt(pl.Closed ? 0 : n - 1)));
        return res;
    }
}
