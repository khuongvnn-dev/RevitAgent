namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// A point or a direction, lengths in feet. The checks of model_check are plain C# so that they can be tested without Revit; the
    /// Bridge (linked source) turns Revit's XYZ into this. Plain C# for net48 and net8+.
    /// </summary>
    public readonly struct P3
    {
        public P3(double x, double y, double z)
        {
            X = x;
            Y = y;
            Z = z;
        }

        public double X { get; }

        public double Y { get; }

        public double Z { get; }

        public double Length => Math.Sqrt(Dot(this));

        public static P3 operator +(P3 a, P3 b) => new P3(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static P3 operator -(P3 a, P3 b) => new P3(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static P3 operator *(P3 a, double k) => new P3(a.X * k, a.Y * k, a.Z * k);

        public double Dot(P3 o) => (X * o.X) + (Y * o.Y) + (Z * o.Z);

        public P3 Cross(P3 o) => new P3((Y * o.Z) - (Z * o.Y), (Z * o.X) - (X * o.Z), (X * o.Y) - (Y * o.X));

        public double DistanceTo(P3 o) => (this - o).Length;

        /// <summary>The direction with length 1; a zero vector stays zero.</summary>
        public P3 Unit()
        {
            var length = Length;
            return length < 1e-12 ? this : this * (1 / length);
        }

        /// <summary>Some direction of length 1 that is square to this one.</summary>
        public P3 AnySquare() => Cross(Math.Abs(Z) > 0.9 * Length ? new P3(1, 0, 0) : new P3(0, 0, 1)).Unit();

        /// <summary>The angle between two directions in degrees, 0 to 180.</summary>
        public double DegreesTo(P3 o) => Math.Atan2(Cross(o).Length, Dot(o)) * 180 / Math.PI;

        public override string ToString() => "(" + X + ", " + Y + ", " + Z + ")";
    }

    /// <summary>A box along the axes of the model.</summary>
    public readonly struct Box
    {
        public Box(P3 min, P3 max)
        {
            Min = min;
            Max = max;
        }

        public P3 Min { get; }

        public P3 Max { get; }

        public P3 Middle => (Min + Max) * 0.5;

        /// <summary>The box around <paramref name="points"/>; null when there are none.</summary>
        public static Box? Around(IEnumerable<P3> points)
        {
            double x0 = double.MaxValue, y0 = double.MaxValue, z0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue, z1 = double.MinValue;
            var any = false;
            foreach (var p in points)
            {
                any = true;
                x0 = Math.Min(x0, p.X);
                y0 = Math.Min(y0, p.Y);
                z0 = Math.Min(z0, p.Z);
                x1 = Math.Max(x1, p.X);
                y1 = Math.Max(y1, p.Y);
                z1 = Math.Max(z1, p.Z);
            }

            return any ? new Box(new P3(x0, y0, z0), new P3(x1, y1, z1)) : (Box?)null;
        }

        public Box Grown(double by) => new Box(Min - new P3(by, by, by), Max + new P3(by, by, by));

        public bool Overlaps(Box o) =>
            Min.X <= o.Max.X && o.Min.X <= Max.X && Min.Y <= o.Max.Y && o.Min.Y <= Max.Y && Min.Z <= o.Max.Z && o.Min.Z <= Max.Z;

        public bool Contains(P3 p) => p.X >= Min.X && p.X <= Max.X && p.Y >= Min.Y && p.Y <= Max.Y && p.Z >= Min.Z && p.Z <= Max.Z;

        public IEnumerable<P3> Corners()
        {
            for (var i = 0; i < 8; i++)
            {
                yield return new P3((i & 1) == 0 ? Min.X : Max.X, (i & 2) == 0 ? Min.Y : Max.Y, (i & 4) == 0 ? Min.Z : Max.Z);
            }
        }

        /// <summary>Whether the straight piece from <paramref name="a"/> to <paramref name="b"/> touches the box.</summary>
        public bool Touches(P3 a, P3 b) => Inside(a, b) != null;

        /// <summary>The part of the straight piece that is inside the box, as shares of its length (0 = a, 1 = b); null when none is.</summary>
        public (double From, double To)? Inside(P3 a, P3 b)
        {
            double from = 0, to = 1;
            var d = b - a;
            return Clip(a.X, d.X, Min.X, Max.X, ref from, ref to) && Clip(a.Y, d.Y, Min.Y, Max.Y, ref from, ref to) && Clip(a.Z, d.Z, Min.Z, Max.Z, ref from, ref to)
                ? (from, to)
                : ((double From, double To)?)null;
        }

        private static bool Clip(double start, double step, double min, double max, ref double from, ref double to)
        {
            if (Math.Abs(step) < 1e-12)
            {
                return start >= min && start <= max;
            }

            var (a, b) = ((min - start) / step, (max - start) / step);
            from = Math.Max(from, Math.Min(a, b));
            to = Math.Min(to, Math.Max(a, b));
            return from <= to;
        }
    }

    /// <summary>Distances of straight pieces.</summary>
    public static class Lines
    {
        /// <summary>The nearest point of the piece from <paramref name="a"/> to <paramref name="b"/>; At is its distance from a.</summary>
        public static (double Distance, P3 Point, double At) ToPiece(P3 p, P3 a, P3 b)
        {
            var d = b - a;
            var length = d.Length;
            if (length < 1e-12)
            {
                return (p.DistanceTo(a), a, 0);
            }

            var t = Math.Max(0, Math.Min(1, (p - a).Dot(d) / (length * length)));
            var q = a + (d * t);
            return (p.DistanceTo(q), q, t * length);
        }

        /// <summary>The nearest points of the pieces a-b and c-d.</summary>
        public static (double Distance, P3 OnFirst, P3 OnSecond) Nearest(P3 a, P3 b, P3 c, P3 d)
        {
            var (u, v, w) = (b - a, d - c, a - c);
            var (uu, uv, vv, uw, vw) = (u.Dot(u), u.Dot(v), v.Dot(v), u.Dot(w), v.Dot(w));
            var det = (uu * vv) - (uv * uv);
            if (det > 1e-12 * uu * vv && uu > 0 && vv > 0)
            {
                var s = ((uv * vw) - (vv * uw)) / det;
                var t = ((uu * vw) - (uv * uw)) / det;
                if (s >= 0 && s <= 1 && t >= 0 && t <= 1)
                {
                    var (p, q) = (a + (u * s), c + (v * t));
                    return (p.DistanceTo(q), p, q);
                }
            }

            // Otherwise the shortest way starts at an end of one of the pieces.
            var best = (Distance: double.MaxValue, OnFirst: a, OnSecond: c);
            void Take((double Distance, P3 Point, double At) hit, P3 end, bool endOnFirst)
            {
                if (hit.Distance < best.Distance)
                {
                    best = (hit.Distance, endOnFirst ? end : hit.Point, endOnFirst ? hit.Point : end);
                }
            }

            Take(ToPiece(a, c, d), a, true);
            Take(ToPiece(b, c, d), b, true);
            Take(ToPiece(c, a, b), c, false);
            Take(ToPiece(d, a, b), d, false);
            return best;
        }
    }

    /// <summary>
    /// Finds the pairs of boxes that touch, without comparing each with each: the boxes are sorted along x and only those that share a
    /// stretch of x are compared (sort and sweep).
    /// </summary>
    public static class BoxPairs
    {
        /// <summary>Calls <paramref name="visit"/> with every touching pair (index in first, index in second); it returns false to stop. False when stopped.</summary>
        public static bool Between(IReadOnlyList<Box> first, IReadOnlyList<Box> second, double reach, Func<int, int, bool> visit)
        {
            var grown = new Box[first.Count];
            for (var i = 0; i < grown.Length; i++)
            {
                grown[i] = reach == 0 ? first[i] : first[i].Grown(reach);
            }

            var (a, b) = (Order(grown), Order(second));
            var (openA, openB) = (new List<int>(), new List<int>());
            int nextA = 0, nextB = 0;
            while (nextA < a.Length || nextB < b.Length)
            {
                var takeFirst = nextB >= b.Length || (nextA < a.Length && grown[a[nextA]].Min.X <= second[b[nextB]].Min.X);
                if (takeFirst)
                {
                    var i = a[nextA++];
                    var x = grown[i].Min.X;
                    openB.RemoveAll(j => second[j].Max.X < x);
                    foreach (var j in openB)
                    {
                        if (grown[i].Overlaps(second[j]) && !visit(i, j))
                        {
                            return false;
                        }
                    }

                    openA.Add(i);
                }
                else
                {
                    var j = b[nextB++];
                    var x = second[j].Min.X;
                    openA.RemoveAll(i => grown[i].Max.X < x);
                    foreach (var i in openA)
                    {
                        if (grown[i].Overlaps(second[j]) && !visit(i, j))
                        {
                            return false;
                        }
                    }

                    openB.Add(j);
                }
            }

            return true;
        }

        /// <summary>The same inside one list; every pair comes once, the lower index first.</summary>
        public static bool Within(IReadOnlyList<Box> boxes, double reach, Func<int, int, bool> visit)
        {
            var order = Order(boxes);
            var open = new List<int>();
            foreach (var i in order)
            {
                var box = reach == 0 ? boxes[i] : boxes[i].Grown(reach);
                open.RemoveAll(j => boxes[j].Max.X < box.Min.X);
                foreach (var j in open)
                {
                    if (box.Overlaps(boxes[j]) && !visit(Math.Min(i, j), Math.Max(i, j)))
                    {
                        return false;
                    }
                }

                open.Add(i);
            }

            return true;
        }

        private static int[] Order(IReadOnlyList<Box> boxes)
        {
            var order = new int[boxes.Count];
            var keys = new double[boxes.Count];
            for (var i = 0; i < order.Length; i++)
            {
                order[i] = i;
                keys[i] = boxes[i].Min.X;
            }

            Array.Sort(keys, order);
            return order;
        }
    }
}
