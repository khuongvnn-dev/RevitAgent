namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;

    /// <summary>The surface of a solid as triangles, in feet in the coordinates of the model.</summary>
    public sealed class TriMesh
    {
        private readonly List<P3> _points = new List<P3>();
        private readonly List<(int A, int B, int C)> _triangles = new List<(int A, int B, int C)>();
        private List<Box>? _boxes;

        public IReadOnlyList<P3> Points => _points;

        public int Count => _triangles.Count;

        /// <summary>Some solid of the element could not be turned into triangles, so what is not found here may be there all the same.</summary>
        public bool IsPartial { get; set; }

        /// <summary>The box around everything; null when the mesh is empty.</summary>
        public Box? Around => Box.Around(_points);

        /// <summary>Adds the triangles of one part; the numbers count from the first of <paramref name="points"/>.</summary>
        public void Add(IEnumerable<P3> points, IEnumerable<(int A, int B, int C)> triangles)
        {
            var first = _points.Count;
            _points.AddRange(points);
            foreach (var (a, b, c) in triangles)
            {
                _triangles.Add((first + a, first + b, first + c));
            }

            _boxes = null;
        }

        public (P3 A, P3 B, P3 C) Triangle(int i) => (_points[_triangles[i].A], _points[_triangles[i].B], _points[_triangles[i].C]);

        public static TriMesh Of(Box box)
        {
            var mesh = new TriMesh();
            mesh.Add(box.Corners(), new[] { (0, 1, 3), (0, 3, 2), (4, 5, 7), (4, 7, 6), (0, 1, 5), (0, 5, 4), (2, 3, 7), (2, 7, 6), (0, 2, 6), (0, 6, 4), (1, 3, 7), (1, 7, 5) });
            return mesh;
        }

        /// <summary>The same surface at another place.</summary>
        public TriMesh Moved(P3 by)
        {
            var moved = new TriMesh { IsPartial = IsPartial };
            moved.Add(_points.ConvertAll(p => p + by), _triangles);
            return moved;
        }

        /// <summary>The numbers of the points of a triangle, to add it to another mesh.</summary>
        public (int A, int B, int C) Corners(int i) => _triangles[i];

        public IReadOnlyList<Box> Boxes()
        {
            if (_boxes == null)
            {
                _boxes = new List<Box>(_triangles.Count);
                for (var i = 0; i < _triangles.Count; i++)
                {
                    var (a, b, c) = Triangle(i);
                    _boxes.Add(Box.Around(new[] { a, b, c })!.Value);
                }
            }

            return _boxes;
        }

        /// <summary>The lines in which the plane through <paramref name="at"/>, square to <paramref name="normal"/>, cuts the surface.</summary>
        public List<(P3 From, P3 To)> Cut(P3 at, P3 normal)
        {
            var result = new List<(P3 From, P3 To)>();
            for (var i = 0; i < _triangles.Count; i++)
            {
                var (a, b, c) = Triangle(i);
                var (da, db, dc) = (Side(a), Side(b), Side(c));
                var ends = new List<P3>(2);
                if (da * db < 0)
                {
                    ends.Add(a + ((b - a) * (da / (da - db))));
                }

                if (db * dc < 0)
                {
                    ends.Add(b + ((c - b) * (db / (db - dc))));
                }

                if (dc * da < 0)
                {
                    ends.Add(c + ((a - c) * (dc / (dc - da))));
                }

                if (ends.Count == 2)
                {
                    result.Add((ends[0], ends[1]));
                }
            }

            return result;

            double Side(P3 p)
            {
                var d = (p - at).Dot(normal);
                return Math.Abs(d) < 1e-9 ? 1e-9 : d; // a corner in the plane counts as just above it, so no line is lost or found twice
            }
        }

        /// <summary>Whether <paramref name="p"/> is inside the closed surface.</summary>
        public bool Contains(P3 p)
        {
            var ray = new P3(0.5377, 0.2713, 0.7983); // no direction in which buildings have edges
            var hits = 0;
            for (var i = 0; i < _triangles.Count; i++)
            {
                var (a, b, c) = Triangle(i);
                if (MeshGap.Pierce(p, ray, a, b, c) is { } t && t > 0)
                {
                    hits++;
                }
            }

            return hits % 2 == 1;
        }
    }

    /// <summary>The distance between two surfaces, measured on their triangles.</summary>
    public static class MeshGap
    {
        /// <summary>
        /// The smallest distance and the point where it is; 0 when the surfaces cut or one body is inside the other; null when they are
        /// farther apart than <paramref name="reach"/>.
        /// </summary>
        /// <param name="firstIsOpen">The first is only a part of a surface, so nothing can be told to be inside it.</param>
        public static (double Distance, P3 At)? Between(TriMesh first, TriMesh second, double reach, bool firstIsOpen = false)
        {
            (double Distance, P3 At)? best = null;
            BoxPairs.Between(first.Boxes(), second.Boxes(), reach, (i, j) =>
            {
                var gap = Triangles(first.Triangle(i), second.Triangle(j));
                if (gap.Distance <= reach && (best == null || gap.Distance < best.Value.Distance))
                {
                    best = gap;
                }

                return best == null || best.Value.Distance > 0;
            });

            if ((best == null || best.Value.Distance > 0) && first.Count > 0 && second.Count > 0)
            {
                var (p, q) = (first.Points[0], second.Points[0]);
                if (second.Around!.Value.Contains(p) && second.Contains(p))
                {
                    return (0, p);
                }

                if (!firstIsOpen && first.Around!.Value.Contains(q) && first.Contains(q))
                {
                    return (0, q);
                }
            }

            return best;
        }

        private static (double Distance, P3 At) Triangles((P3 A, P3 B, P3 C) s, (P3 A, P3 B, P3 C) t)
        {
            var (es, et) = (new[] { s.A, s.B, s.C }, new[] { t.A, t.B, t.C });
            var best = (Distance: double.MaxValue, At: s.A);
            for (var i = 0; i < 3; i++)
            {
                if (Through(es[i], es[(i + 1) % 3], t) is { } p)
                {
                    return (0, p);
                }

                if (Through(et[i], et[(i + 1) % 3], s) is { } q)
                {
                    return (0, q);
                }

                Take(ToTriangle(es[i], t), es[i]);
                Take(ToTriangle(et[i], s), et[i]);
                for (var j = 0; j < 3; j++)
                {
                    var near = Lines.Nearest(es[i], es[(i + 1) % 3], et[j], et[(j + 1) % 3]);
                    Take(near.Distance, (near.OnFirst + near.OnSecond) * 0.5);
                }
            }

            return best;

            void Take(double distance, P3 at)
            {
                if (distance < best.Distance)
                {
                    best = (distance, at);
                }
            }
        }

        /// <summary>The distance straight down onto the triangle; infinite when that point lies beside it (then an edge is nearer).</summary>
        private static double ToTriangle(P3 p, (P3 A, P3 B, P3 C) t)
        {
            var normal = (t.B - t.A).Cross(t.C - t.A).Unit();
            var hit = Pierce(p, normal, t.A, t.B, t.C);
            return hit == null || normal.Length < 0.5 ? double.MaxValue : Math.Abs(hit.Value);
        }

        private static P3? Through(P3 a, P3 b, (P3 A, P3 B, P3 C) t) =>
            Pierce(a, b - a, t.A, t.B, t.C) is { } k && k >= 0 && k <= 1 ? a + ((b - a) * k) : (P3?)null;

        /// <summary>How many times <paramref name="direction"/> the line from <paramref name="from"/> reaches the triangle; null when it misses it.</summary>
        internal static double? Pierce(P3 from, P3 direction, P3 a, P3 b, P3 c)
        {
            var (ab, ac) = (b - a, c - a);
            var h = direction.Cross(ac);
            var det = ab.Dot(h);
            if (Math.Abs(det) < 1e-14)
            {
                return null;
            }

            var s = from - a;
            var u = s.Dot(h) / det;
            var q = s.Cross(ab);
            var v = direction.Dot(q) / det;
            return u < 0 || v < 0 || u + v > 1 ? (double?)null : ac.Dot(q) / det;
        }
    }
}
