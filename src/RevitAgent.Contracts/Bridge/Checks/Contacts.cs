namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>Something beside a measured element that can carry it or be carried by it. Its surface is read only when its box comes near.</summary>
    internal sealed class Neighbour
    {
        private readonly Func<TriMesh> _read;
        private TriMesh? _mesh;

        /// <param name="id">The id, with the name of the link when it is in one.</param>
        /// <param name="category">OST_ name.</param>
        public Neighbour(object id, string category, Box box, Func<TriMesh> read) => (Id, Category, Box, _read) = (id, category, box, read);

        public object Id { get; }

        public string Category { get; }

        public Box Box { get; }

        public TriMesh Mesh => _mesh ??= _read();
    }

    /// <summary>What is nearest to an element or to a part of it.</summary>
    internal sealed class Contact
    {
        public const string OwnBody = "its own body";

        /// <summary>Null when nothing is within <see cref="Contacts.Look"/>.</summary>
        public Neighbour? By { get; set; }

        public double Gap { get; set; } = double.MaxValue;

        public P3 At { get; set; }

        /// <summary>Something near has no surface that could be measured, so "touches nothing" is not known.</summary>
        public object? Unclear { get; set; }

        /// <summary>It does touch this one, but nothing holds that one either.</summary>
        public Neighbour? OnlyTouches { get; set; }

        /// <summary>In words, for an answer that is not known.</summary>
        public string WhyUnclear => Equals(Unclear, OwnBody) ? OwnBody + " could not be turned into a whole surface" : Unclear + " beside it has no surface that can be measured, and nothing else touches it there";

        public LodAnswer Answer(double touch) => Gap <= touch ? LodAnswer.Yes : Unclear != null ? LodAnswer.Unknown : LodAnswer.No;
    }

    /// <summary>
    /// Whether bodies touch, for the rules of 350 of model_check lod: an interface that can be measured is a contact of the surfaces, not a
    /// box that comes near. Boxes only choose what is measured. Lengths are feet.
    /// </summary>
    internal static class Contacts
    {
        /// <summary>Surfaces this close touch: a rounded number, not a gap.</summary>
        public const double Touch = 3 / 304.8;

        /// <summary>Revit draws a steel beam cut back from what holds it; its connection fills that gap.</summary>
        public const double SteelTouch = BeamEnds.Gap + Touch;

        /// <summary>How far away the nearest neighbour is still named.</summary>
        public const double Look = 100 / 304.8;

        /// <summary>The part of a surface between two planes square to <paramref name="way"/>. It is open where it was cut.</summary>
        public static TriMesh Slice(TriMesh mesh, P3 way, double low, double high)
        {
            var part = new TriMesh { IsPartial = mesh.IsPartial };
            for (var i = 0; i < mesh.Count; i++)
            {
                var (a, b, c) = mesh.Triangle(i);
                var ring = Clip(Clip(new List<P3> { a, b, c }, way, low), way * -1, -high);
                if (ring.Count > 2)
                {
                    part.Add(ring, Enumerable.Range(1, ring.Count - 2).Select(k => (0, k, k + 1)));
                }
            }

            return part;
        }

        /// <summary>From where to where a body reaches along a direction.</summary>
        public static (double Low, double High) Extent(TriMesh mesh, P3 way)
        {
            var (low, high) = (double.MaxValue, double.MinValue);
            foreach (var p in mesh.Points)
            {
                var at = p.Dot(way);
                (low, high) = (Math.Min(low, at), Math.Max(high, at));
            }

            return (low, high);
        }

        /// <summary>The nearest of <paramref name="others"/>; the first that touches ends the search.</summary>
        /// <param name="part">A whole surface or a <see cref="Slice"/> of one.</param>
        public static Contact Nearest(TriMesh part, IEnumerable<Neighbour> others, double touch = Touch)
        {
            var best = new Contact();
            if (!(part.Around is { } around))
            {
                return best;
            }

            var close = others.Where(o => o.Box.Overlaps(around.Grown(Look))).ToList();
            foreach (var reach in new[] { touch, Look })
            {
                foreach (var other in close)
                {
                    var mesh = other.Mesh;
                    if (Between(part, mesh, reach) is { } found && found.Distance < best.Gap)
                    {
                        (best.By, best.Gap, best.At) = (other, found.Distance, found.At);
                        if (best.Gap <= touch)
                        {
                            return best;
                        }
                    }

                    if ((mesh.Count == 0 || mesh.IsPartial) && other.Box.Overlaps(around.Grown(touch)))
                    {
                        best.Unclear ??= other.Id;
                    }
                }
            }

            if (part.IsPartial)
            {
                best.Unclear ??= Contact.OwnBody;
            }

            return best;
        }

        /// <summary>The highest place where the upright line through a point meets the surface; null when it does not.</summary>
        public static double? TopAt(TriMesh mesh, double x, double y) => Heights(mesh, x, y).Select(z => (double?)z).DefaultIfEmpty(null).Max();

        /// <summary>The lowest place straight above a point where it meets the surface; null when nothing is above it.</summary>
        public static double? FirstAbove(TriMesh mesh, P3 from) => Heights(mesh, from.X, from.Y).Where(z => z > from.Z).Select(z => (double?)z).DefaultIfEmpty(null).Min();

        /// <summary>The highest place straight below a point where it meets the surface; null when nothing is below it.</summary>
        public static double? FirstBelow(TriMesh mesh, P3 from) => Heights(mesh, from.X, from.Y).Where(z => z <= from.Z).Select(z => (double?)z).DefaultIfEmpty(null).Max();

        private static IEnumerable<double> Heights(TriMesh mesh, double x, double y)
        {
            var boxes = mesh.Boxes();
            for (var i = 0; i < mesh.Count; i++)
            {
                if (x >= boxes[i].Min.X && x <= boxes[i].Max.X && y >= boxes[i].Min.Y && y <= boxes[i].Max.Y)
                {
                    var (a, b, c) = mesh.Triangle(i);
                    if (MeshGap.Pierce(new P3(x, y, 0), new P3(0, 0, 1), a, b, c) is { } z)
                    {
                        yield return z;
                    }
                }
            }
        }

        /// <summary>Like <see cref="MeshGap.Between"/>, for a first surface that may be open: only the second one can hold the other.</summary>
        private static (double Distance, P3 At)? Between(TriMesh part, TriMesh whole, double reach) => MeshGap.Between(part, whole, reach, firstIsOpen: true);

        /// <summary>What of a polygon lies where p along <paramref name="way"/> is at least <paramref name="low"/>.</summary>
        private static List<P3> Clip(List<P3> ring, P3 way, double low)
        {
            var kept = new List<P3>(ring.Count + 1);
            for (var i = 0; i < ring.Count; i++)
            {
                var (p, q) = (ring[i], ring[(i + 1) % ring.Count]);
                var (dp, dq) = (p.Dot(way) - low, q.Dot(way) - low);
                if (dp >= 0)
                {
                    kept.Add(p);
                }

                if ((dp > 0 && dq < 0) || (dp < 0 && dq > 0))
                {
                    kept.Add(p + ((q - p) * (dp / (dp - dq))));
                }
            }

            return kept;
        }
    }
}
