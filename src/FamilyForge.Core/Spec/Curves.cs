using System;
using System.Collections.Generic;

namespace FamilyForge.Core.Spec
{
    /// <summary>A straight segment, or an arc through A → M → B.</summary>
    public class Seg
    {
        public bool IsArc;
        public double[] A, B, M;
        public static Seg Line(double[] a, double[] b) => new Seg { A = a, B = b };
        public static Seg Arc(double[] a, double[] b, double[] m) => new Seg { IsArc = true, A = a, B = b, M = m };
    }

    /// <summary>
    /// Rounded corners for closed 2D profiles and smooth bends for open 3D sweep paths.
    /// Shared by the validator, the Revit builder and (mirrored in geom.js) the preview.
    /// </summary>
    public static class Curves
    {
        private const double Eps = 1e-6;
        private const double MinRoundedEdgeMm = 1.0;
        public const double MinCurveMm = 1.0;

        /// <summary>Closed polygon of [u, v] or [u, v, r] points → lines and corner arcs (r = fillet radius at that corner).</summary>
        public static List<Seg> Fillet2D(IList<double[]> pts)
        {
            int n = pts.Count;
            var corner = new Corner[n];
            for (int i = 0; i < n; i++)
            {
                double r = pts[i].Length > 2 ? pts[i][2] : 0;
                corner[i] = MakeCorner(P(pts[(i - 1 + n) % n]), P(pts[i]), P(pts[(i + 1) % n]), r);
            }
            var segs = new List<Seg>();
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                var from = corner[i].Out; var to = corner[j].In;
                if (Dist(from, to) > Eps) segs.Add(Seg.Line(from, to));
                if (corner[j].HasArc) segs.Add(Seg.Arc(corner[j].In, corner[j].Out, corner[j].Mid));
            }
            return segs;
        }

        /// <summary>Open path of [x, y, z] points → lines and bend arcs of the given radius at interior corners.</summary>
        public static List<Seg> Bend3D(IList<double[]> path, double bend)
        {
            int n = path.Count;
            var corner = new Corner[n];
            corner[0] = Corner.Sharp(path[0]);
            corner[n - 1] = Corner.Sharp(path[n - 1]);
            for (int i = 1; i < n - 1; i++) corner[i] = MakeCorner(path[i - 1], path[i], path[i + 1], bend);
            var segs = new List<Seg>();
            for (int i = 0; i < n - 1; i++)
            {
                var from = corner[i].Out; var to = corner[i + 1].In;
                if (Dist(from, to) > Eps) segs.Add(Seg.Line(from, to));
                if (corner[i + 1].HasArc) segs.Add(Seg.Arc(corner[i + 1].In, corner[i + 1].Out, corner[i + 1].Mid));
            }
            return segs;
        }

        /// <summary>
        /// Why the rounding does not fit, or null. Each edge must hold the tangent lengths of both its corners.
        /// Profiles: closed [u, v, r] points (r per corner). Paths: open [x, y, z] points with one bend radius.
        /// </summary>
        /// <summary>
        /// Bent sheet / folded section: an open centreline [u, v] (or [u, v, r] to set one bend's centreline radius) becomes the
        /// closed outline of a sheet of the given thickness. Each bend gets inner radius R − t/2 and outer radius R + t/2
        /// (R = centreline radius: the point's r, else "bend", else 1.5 × thickness so the inner radius equals the thickness), so the wall keeps its thickness through the bend, as in folded metal.
        /// </summary>
        public static List<double[]> Thicken(IList<double[]> centre, double thickness, double bend)
        {
            int n = centre.Count;
            if (n < 2) throw new FormatException("a sheet centreline needs at least 2 points");
            if (thickness <= 0) throw new FormatException("'thickness' must be positive");
            double h = thickness / 2;
            var dirs = new List<double[]>();
            for (int i = 0; i < n - 1; i++)
            {
                double dx = centre[i + 1][0] - centre[i][0], dy = centre[i + 1][1] - centre[i][1], len = Math.Sqrt(dx * dx + dy * dy);
                if (len < Eps) throw new FormatException($"sheet centreline points {i + 1} and {i + 2} are the same");
                dirs.Add(new[] { dx / len, dy / len });
            }
            var left = new List<double[]>(); var right = new List<double[]>();
            for (int i = 0; i < n; i++)
            {
                double[] p = centre[i];
                double[] l, rr;
                if (i == 0 || i == n - 1)
                {
                    var d = dirs[i == 0 ? 0 : n - 2];
                    l = new[] { p[0] - d[1] * h, p[1] + d[0] * h, 0.0 };
                    rr = new[] { p[0] + d[1] * h, p[1] - d[0] * h, 0.0 };
                }
                else
                {
                    var a = dirs[i - 1]; var b = dirs[i];
                    double cross = a[0] * b[1] - a[1] * b[0];
                    // Mitre: the offset lines of both segments meet at p ± (normal sum) scaled by 1 / (1 + cos θ).
                    double nx = -(a[1] + b[1]), ny = a[0] + b[0];
                    double dot = a[0] * b[0] + a[1] * b[1];
                    if (1 + dot < 1e-6) throw new FormatException($"the sheet folds back on itself at point {i + 1}");
                    double k = h / (1 + dot);
                    l = new[] { p[0] + nx * k, p[1] + ny * k, 0.0 };
                    rr = new[] { p[0] - nx * k, p[1] - ny * k, 0.0 };
                    double R = p.Length > 2 && p[2] > 0 ? p[2] : bend;
                    if (Math.Abs(cross) > 1e-9 && R > 0)
                    {
                        if (R < h) throw new FormatException($"bend radius {R:0.#} at point {i + 1} is less than half the thickness");
                        // Turning left: the left side is inside the bend.
                        l[2] = cross > 0 ? R - h : R + h;
                        rr[2] = cross > 0 ? R + h : R - h;
                    }
                }
                left.Add(l); right.Add(rr);
            }
            var outline = new List<double[]>(left);
            for (int i = n - 1; i >= 0; i--) outline.Add(right[i]);
            return outline;
        }

        public static string CheckSimpleLoop(IList<double[]> pts, bool closed = true)
        {
            if (pts == null) return null;
            int n = pts.Count, edges = closed ? n : n - 1;
            for (int i = 0; i < edges; i++)
            {
                int j = (i + 1) % n;
                double len = Dist(pts[i], pts[j]);
                if (len < MinCurveMm - Eps)
                    return $"edge between points {i + 1} and {j + 1} is {len:0.##} mm (Revit needs at least {MinCurveMm:0.#} mm)";
            }
            return null;
        }

        public static string CheckProfile(IList<double[]> pts) => CheckFit(Positions2D(pts), Radii(pts), closed: true);

        public static string CheckPath(IList<double[]> path, double bend)
        {
            var radii = new double[path.Count];
            for (int i = 1; i < path.Count - 1; i++) radii[i] = bend;
            return CheckFit(path, radii, closed: false);
        }

        private static List<double[]> Positions2D(IList<double[]> pts)
        {
            var list = new List<double[]>();
            foreach (var p in pts) list.Add(P(p));
            return list;
        }

        private static double[] Radii(IList<double[]> pts)
        {
            var r = new double[pts.Count];
            for (int i = 0; i < pts.Count; i++) r[i] = pts[i].Length > 2 ? pts[i][2] : 0;
            return r;
        }

        private static string CheckFit(IList<double[]> pos, double[] radii, bool closed)
        {
            int n = pos.Count;
            var tan = new double[n];
            for (int i = 0; i < n; i++)
            {
                if (!closed && (i == 0 || i == n - 1)) continue;
                double r = radii[i];
                if (r < 0) return $"corner {i + 1} has a negative radius";
                if (r == 0) continue;
                var p = pos[i]; var a = pos[(i - 1 + n) % n]; var b = pos[(i + 1) % n];
                double theta = Angle(Sub(a, p), Sub(b, p));
                if (theta < 1e-3) return $"corner {i + 1} folds back on itself";
                if (Math.PI - theta < 1e-4) continue; // straight: nothing to round
                double sweep = Math.PI - theta;
                double chord = 2 * r * Math.Sin(sweep / 2);
                double arcLen = r * sweep;
                if (chord < MinCurveMm - Eps || arcLen < MinCurveMm - Eps)
                    return $"rounding arc at point {i + 1} is {chord:0.##} mm across (Revit needs at least {MinCurveMm:0.#} mm; increase corner radius or remove tiny fillet)";
                tan[i] = r / Math.Tan(theta / 2);
            }
            int edges = closed ? n : n - 1;
            for (int i = 0; i < edges; i++)
            {
                int j = (i + 1) % n;
                double len = Dist(pos[i], pos[j]);
                if (len < MinCurveMm - Eps)
                    return $"edge between points {i + 1} and {j + 1} is {len:0.##} mm (Revit needs at least {MinCurveMm:0.#} mm)";
                double left = len - tan[i] - tan[j];
                if (left < -Eps)
                    return $"the rounding at points {i + 1} and {j + 1} needs {tan[i] + tan[j]:0.#} mm but that edge is only {len:0.#} mm long";
                // Tangent calculations can leave an exact 1 mm edge a fraction below the limit.
                if ((tan[i] > 0 || tan[j] > 0) && left > Eps && left < MinRoundedEdgeMm - Eps)
                    return $"the rounding leaves a {left:0.######} mm sliver between points {i + 1} and {j + 1} (leave at least {MinRoundedEdgeMm} mm, or make the tangents meet)";
            }
            return null;
        }

        // ------------------------------------------------------------------ internals

        private struct Corner
        {
            public double[] In, Out, Mid;
            public bool HasArc;
            public static Corner Sharp(double[] p) => new Corner { In = p, Out = p };
        }

        private static Corner MakeCorner(double[] prev, double[] p, double[] next, double r)
        {
            prev = Pad(prev); p = Pad(p); next = Pad(next);
            if (r <= 0) return Corner.Sharp(p);
            var d1 = Norm(Sub(prev, p)); var d2 = Norm(Sub(next, p));
            double theta = Angle(d1, d2);
            if (theta < 1e-3 || Math.PI - theta < 1e-4) return Corner.Sharp(p);
            double t = r / Math.Tan(theta / 2);
            var a = Add(p, Mul(d1, t));
            var b = Add(p, Mul(d2, t));
            var bis = Norm(Add(d1, d2));
            var c = Add(p, Mul(bis, r / Math.Sin(theta / 2)));
            var mid = Add(c, Mul(Norm(Sub(p, c)), r));
            return new Corner { In = a, Out = b, Mid = mid, HasArc = true };
        }

        private static double[] P(double[] uvr) => new[] { uvr[0], uvr[1], 0.0 };
        /// <summary>3D point: x, y, z (2D profile points are converted with P() first).</summary>
        private static double[] Pad(double[] v) => v.Length >= 3 ? new[] { v[0], v[1], v[2] } : new[] { v[0], v[1], 0.0 };
        private static double[] Sub(double[] a, double[] b) => new[] { a[0] - b[0], a[1] - b[1], a[2] - b[2] };
        private static double[] Add(double[] a, double[] b) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };
        private static double[] Mul(double[] a, double k) => new[] { a[0] * k, a[1] * k, a[2] * k };
        private static double Len(double[] a) => Math.Sqrt(a[0] * a[0] + a[1] * a[1] + a[2] * a[2]);
        private static double[] Norm(double[] a) { double l = Len(a); return l < 1e-12 ? new[] { 0.0, 0.0, 0.0 } : Mul(a, 1 / l); }
        private static double Dist(double[] a, double[] b) => Len(Sub(Pad(a), Pad(b)));
        private static double Angle(double[] a, double[] b)
        {
            double la = Len(a), lb = Len(b);
            if (la < 1e-12 || lb < 1e-12) return 0;
            double c = (a[0] * b[0] + a[1] * b[1] + a[2] * b[2]) / (la * lb);
            return Math.Acos(Math.Max(-1, Math.Min(1, c)));
        }
    }
}
