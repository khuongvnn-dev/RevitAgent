namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// One flat or round face of a wall, floor, roof or beam with the edges around it and around its holes. A run that goes through a hole
    /// never meets the solid of the host, so its axis is followed through the faces instead.
    /// </summary>
    public sealed class HostFace
    {
        /// <summary>A run that meets a face at less than about 3 degrees runs along it, not through it.</summary>
        private const double AlongFace = 0.05;

        private readonly P3 _origin;
        private readonly P3 _axis; // normal of a flat face, axis of a round one
        private readonly P3 _u;
        private readonly P3 _v;
        private readonly double _radius; // 0 = flat
        private readonly bool _outward;
        private readonly List<IReadOnlyList<P3>> _loops;
        private readonly List<List<(double U, double V)>> _maps;

        private HostFace(P3 origin, P3 axis, P3 u, double radius, bool outward, IEnumerable<IReadOnlyList<P3>> loops)
        {
            _origin = origin;
            _axis = axis;
            _u = u;
            _v = axis.Cross(u);
            _radius = radius;
            _outward = outward;
            _loops = loops.Where(l => l.Count > 2).ToList();
            _maps = _loops.Select(l => l.Select(Map).ToList()).ToList();
        }

        /// <summary>A flat face; <paramref name="normal"/> points out of the material. Loops are lists of corners, in any order.</summary>
        public static HostFace Flat(P3 origin, P3 normal, IEnumerable<IReadOnlyList<P3>> loops) =>
            new HostFace(origin, normal.Unit(), normal.Unit().AnySquare(), 0, true, loops);

        /// <summary>A round face around <paramref name="axis"/>; <paramref name="outward"/>: the material lies on the side of the axis.</summary>
        public static HostFace Curved(P3 origin, P3 axis, double radius, bool outward, IEnumerable<IReadOnlyList<P3>> loops)
        {
            var all = loops.ToList();
            axis = axis.Unit();
            var middle = new P3(0, 0, 0);
            foreach (var p in all.SelectMany(l => l))
            {
                middle += p - origin; // the angles are counted from the middle of the face, so that they do not jump inside it
            }

            var u = (middle - (axis * middle.Dot(axis))).Unit();
            return new HostFace(origin, axis, u.Length < 0.5 ? axis.AnySquare() : u, radius, outward, all);
        }

        internal bool IsFlat => _radius == 0;

        /// <summary>The normal of a flat face, the axis of a round one.</summary>
        internal P3 Axis => _axis;

        internal IReadOnlyList<IReadOnlyList<P3>> Loops => _loops;

        /// <summary>The corners of all its edges.</summary>
        internal IEnumerable<P3> Corners => _loops.SelectMany(l => l);

        /// <summary>The edges of the holes in it; a notch in its outer edge is none.</summary>
        internal IEnumerable<IReadOnlyList<P3>> Holes =>
            Enumerable.Range(0, _loops.Count).Where(i => Enumerable.Range(0, _maps.Count).Count(j => j != i && Inside(_maps[i][0], _maps[j])) % 2 == 1).Select(i => _loops[i]);

        /// <summary>Where the endless line through <paramref name="from"/> along <paramref name="along"/> (length 1) meets the face.</summary>
        internal IEnumerable<FaceHit> Hits(P3 from, P3 along) => Meetings(from, along).Where(h => !h.Beside);

        /// <summary>Also where the line passes the plane of the face beside the face itself but within its extent: in a notch in its edge, for example.</summary>
        internal IEnumerable<FaceHit> Meetings(P3 from, P3 along)
        {
            foreach (var t in Meets(from, along))
            {
                var at = from + (along * t);
                var normal = NormalAt(at);
                var cosine = along.Dot(normal);
                if (Math.Abs(cosine) < AlongFace)
                {
                    continue;
                }

                var p = Map(at);
                var around = Enumerable.Range(0, _maps.Count).Where(i => Inside(p, _maps[i])).ToList();
                if (around.Count == 0)
                {
                    if (InExtent(p))
                    {
                        yield return new FaceHit(t, at, normal, cosine, null, beside: true);
                    }

                    continue;
                }

                // Odd: on the face. Even: in a hole, whose edge is the smallest loop around the point.
                var hole = around.Count % 2 == 0 ? _loops[around.OrderBy(i => Area(_maps[i])).First()] : null;
                yield return new FaceHit(t, at, normal, cosine, hole);
            }
        }

        /// <summary>From a point in the material straight to the face, and where the face looks to there; null when the point does not lie behind the face itself.</summary>
        internal (double Distance, P3 Normal)? Behind(P3 at)
        {
            double distance;
            P3 normal;
            if (_radius == 0)
            {
                (distance, normal) = ((_origin - at).Dot(_axis), _axis);
            }
            else
            {
                var fromAxis = (at - _origin) - (_axis * (at - _origin).Dot(_axis));
                (distance, normal) = ((_radius - fromAxis.Length) * (_outward ? 1 : -1), fromAxis.Unit() * (_outward ? 1 : -1));
            }

            var foot = Map(at + (normal * distance));
            return distance > 0 && _maps.Count(m => Inside(foot, m)) % 2 == 1 ? (distance, normal) : ((double Distance, P3 Normal)?)null;
        }

        private IEnumerable<double> Meets(P3 from, P3 along)
        {
            if (_radius == 0)
            {
                var speed = along.Dot(_axis);
                if (Math.Abs(speed) >= AlongFace)
                {
                    yield return (_origin - from).Dot(_axis) / speed;
                }

                yield break;
            }

            var (d, s) = (along - (_axis * along.Dot(_axis)), (from - _origin) - (_axis * (from - _origin).Dot(_axis)));
            var (a, b, c) = (d.Dot(d), s.Dot(d), s.Dot(s) - (_radius * _radius));
            var root = (b * b) - (a * c);
            if (a > 1e-12 && root > 0)
            {
                yield return (-b - Math.Sqrt(root)) / a;
                yield return (-b + Math.Sqrt(root)) / a;
            }
        }

        private P3 NormalAt(P3 p)
        {
            if (_radius == 0)
            {
                return _axis;
            }

            var out_ = ((p - _origin) - (_axis * (p - _origin).Dot(_axis))).Unit();
            return _outward ? out_ : out_ * -1;
        }

        private (double U, double V) Map(P3 p)
        {
            var d = p - _origin;
            return _radius == 0 ? (d.Dot(_u), d.Dot(_v)) : (Math.Atan2(d.Dot(_v), d.Dot(_u)) * _radius, d.Dot(_axis));
        }

        private bool InExtent((double U, double V) p)
        {
            const double Near = Penetrations.Touch;
            var all = _maps.SelectMany(m => m).ToList();
            return all.Count > 0 && p.U > all.Min(q => q.U) - Near && p.U < all.Max(q => q.U) + Near && p.V > all.Min(q => q.V) - Near && p.V < all.Max(q => q.V) + Near;
        }

        internal static bool Inside((double U, double V) p, IReadOnlyList<(double U, double V)> loop)
        {
            var inside = false;
            for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
            {
                if ((loop[i].V > p.V) != (loop[j].V > p.V) && p.U < ((loop[j].U - loop[i].U) * (p.V - loop[i].V) / (loop[j].V - loop[i].V)) + loop[i].U)
                {
                    inside = !inside;
                }
            }

            return inside;
        }

        private static double Area(List<(double U, double V)> loop)
        {
            double sum = 0;
            for (int i = 0, j = loop.Count - 1; i < loop.Count; j = i++)
            {
                sum += (loop[j].U * loop[i].V) - (loop[i].U * loop[j].V);
            }

            return Math.Abs(sum) / 2;
        }
    }

    /// <summary>One meeting of a line with a face.</summary>
    internal readonly struct FaceHit
    {
        public FaceHit(double at, P3 point, P3 normal, double cosine, IReadOnlyList<P3>? hole, bool beside = false)
        {
            At = at;
            Point = point;
            Normal = normal;
            Cosine = cosine;
            Hole = hole;
            Beside = beside;
        }

        /// <summary>The distance along the line.</summary>
        public double At { get; }

        public P3 Point { get; }

        public P3 Normal { get; }

        /// <summary>Below 0 the line goes into the host here, above 0 it comes out.</summary>
        public double Cosine { get; }

        /// <summary>The edge of the hole the line goes through; null when it meets the material.</summary>
        public IReadOnlyList<P3>? Hole { get; }

        /// <summary>The line misses the face, but passes its plane within the extent of the face.</summary>
        public bool Beside { get; }
    }
}
