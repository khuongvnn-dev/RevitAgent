namespace RevitAgent.Contracts.Bridge.Views
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>An upright rectangle in the plane of a view, in feet: u to the right, v up on the screen.</summary>
    internal sealed class ViewFrame
    {
        public ViewFrame(double minU, double minV, double maxU, double maxV) => (MinU, MinV, MaxU, MaxV) = (minU, minV, maxU, maxV);

        public double MinU { get; }

        public double MinV { get; }

        public double MaxU { get; }

        public double MaxV { get; }

        public double Width => MaxU - MinU;

        public double Height => MaxV - MinV;

        public ViewFrame Grown(double margin) => new ViewFrame(MinU - margin, MinV - margin, MaxU + margin, MaxV + margin);

        /// <summary>The smallest one around points { u, v }; null without any.</summary>
        public static ViewFrame? Around(IEnumerable<double[]> points)
        {
            var all = points.ToList();
            return all.Count == 0 ? null : new ViewFrame(all.Min(p => p[0]), all.Min(p => p[1]), all.Max(p => p[0]), all.Max(p => p[1]));
        }
    }

    /// <summary>
    /// The plane a view is drawn in, for its crop: which rectangle there a box in model coordinates is, and back. Feet from the internal
    /// origin. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal sealed class ViewPlane
    {
        private const double Straight = 1e-6;
        private const double Smallest = 1 / 304.8; // feet: a millimetre

        private readonly double[] _origin;
        private readonly double[] _right;
        private readonly double[] _up;

        /// <param name="right">Unit vector to the right on the screen.</param>
        /// <param name="up">Unit vector up on the screen.</param>
        public ViewPlane(double[] origin, double[] right, double[] up) => (_origin, _right, _up) = (origin, right, up);

        /// <summary>Seen from above or below.</summary>
        public bool IsPlan => Math.Abs(_right[2]) < Straight && Math.Abs(_up[2]) < Straight;

        /// <summary>The axis a section or elevation runs along: 0 for x, 1 for y; null for one at an angle, a plan and a 3D view.</summary>
        public int? Along => Math.Abs(_up[2]) < 1 - Straight ? null : Math.Abs(_right[0]) > 1 - Straight ? 0 : Math.Abs(_right[1]) > 1 - Straight ? 1 : (int?)null;

        /// <summary>A model point as { u, v }.</summary>
        public double[] ToView(double[] p)
        {
            var way = Enumerable.Range(0, 3).Select(i => p[i] - _origin[i]).ToArray();
            return new[] { Dot(way, _right), Dot(way, _up) };
        }

        public double[] ToModel(double u, double v) => Enumerable.Range(0, 3).Select(i => _origin[i] + (u * _right[i]) + (v * _up[i])).ToArray();

        /// <summary>
        /// The rectangle of the view around the box from <paramref name="min"/> to <paramref name="max"/>. Three numbers are a model point; two are
        /// [x, y] in a plan and [x or y, z] in a section or elevation along that axis.
        /// </summary>
        public ViewFrame? FrameOf(double[] min, double[] max, out string? problem)
        {
            problem = null;
            if (Full(min) is { } a && Full(max) is { } b)
            {
                var frame = ViewFrame.Around(Corners(a, b).Select(ToView))!;
                if (frame.Width > Smallest && frame.Height > Smallest)
                {
                    return frame;
                }

                problem = "min and max span no area in this view" + (Along is { } axis ? ": it shows " + "xy"[axis] + " and z" : IsPlan ? ": it shows x and y" : string.Empty);
                return null;
            }

            problem = "this view does not run along x or y: pass min and max as model points [x, y, z], or fit";
            return null;
        }

        /// <summary>The rectangle in the numbers <see cref="FrameOf"/> takes: [x, y], [x or y, z], else the model points around it.</summary>
        public (double[] Min, double[] Max) Shown(ViewFrame frame)
        {
            var corners = new[] { ToModel(frame.MinU, frame.MinV), ToModel(frame.MaxU, frame.MinV), ToModel(frame.MinU, frame.MaxV), ToModel(frame.MaxU, frame.MaxV) };
            var axes = IsPlan ? new[] { 0, 1 } : Along is { } along ? new[] { along, 2 } : new[] { 0, 1, 2 };
            return (axes.Select(i => corners.Min(c => c[i])).ToArray(), axes.Select(i => corners.Max(c => c[i])).ToArray());
        }

        /// <summary>
        /// The part of the endless line through <paramref name="a"/> and <paramref name="b"/> that lies in the rectangle, <paramref name="beyond"/> longer
        /// at both ends (shorter when negative), in the direction of a to b; null when the line misses it or nothing would be left.
        /// </summary>
        public double[][]? Cut(double[] a, double[] b, ViewFrame frame, double beyond)
        {
            var (from, to) = (ToView(a), ToView(b));
            var way = new[] { to[0] - from[0], to[1] - from[1] };
            var length = Math.Sqrt((way[0] * way[0]) + (way[1] * way[1]));
            if (length < Smallest)
            {
                return null; // it is seen as a point
            }

            var (first, last) = (double.NegativeInfinity, double.PositiveInfinity);
            foreach (var (start, step, low, high) in new[] { (from[0], way[0], frame.MinU, frame.MaxU), (from[1], way[1], frame.MinV, frame.MaxV) })
            {
                if (Math.Abs(step) < Straight * length)
                {
                    if (start < low || start > high)
                    {
                        return null;
                    }

                    continue;
                }

                var (one, other) = ((low - start) / step, (high - start) / step);
                first = Math.Max(first, Math.Min(one, other));
                last = Math.Min(last, Math.Max(one, other));
            }

            first -= beyond / length;
            last += beyond / length;
            return (last - first) * length < Smallest ? null : new[] { first, last }.Select(t => Enumerable.Range(0, 3).Select(i => a[i] + (t * (b[i] - a[i]))).ToArray()).ToArray();
        }

        /// <summary>The eight corners of an upright box.</summary>
        public static IEnumerable<double[]> Corners(double[] a, double[] b) =>
            from x in new[] { a[0], b[0] } from y in new[] { a[1], b[1] } from z in new[] { a[2], b[2] } select new[] { x, y, z };

        /// <summary>A model point from what the caller gave; the number the view does not show does not matter. Null when two numbers say too little.</summary>
        private double[]? Full(double[] p)
        {
            if (p.Length == 3)
            {
                return p;
            }

            if (IsPlan)
            {
                return new[] { p[0], p[1], _origin[2] };
            }

            return Along is { } axis ? new[] { axis == 0 ? p[0] : _origin[0], axis == 1 ? p[0] : _origin[1], p[1] } : null;
        }

        private static double Dot(double[] a, double[] b) => (a[0] * b[0]) + (a[1] * b[1]) + (a[2] * b[2]);
    }
}
