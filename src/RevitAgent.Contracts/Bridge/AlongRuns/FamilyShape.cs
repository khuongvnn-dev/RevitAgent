namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>A round face of a family.</summary>
    public sealed class RoundFace
    {
        /// <param name="edges">Points on its edges; they say how long it is.</param>
        public RoundFace(P3 origin, P3 axis, double radius, IReadOnlyList<P3> edges)
        {
            Origin = origin;
            Axis = axis.Unit();
            Radius = radius;
            Edges = edges;
        }

        public P3 Origin { get; }

        public P3 Axis { get; }

        public double Radius { get; }

        public IReadOnlyList<P3> Edges { get; }
    }

    /// <summary>A flat face of a family that looks straight up.</summary>
    public readonly struct Shelf
    {
        public Shelf(double z, double area)
        {
            Z = z;
            Area = area;
        }

        public double Z { get; }

        public double Area { get; }
    }

    /// <summary>
    /// The body of a placed family as its geometry shows it: a tube with axis, length and diameters, or a box. No parameter and no name is
    /// read, so that what a parameter does can be found by comparing two of these. Feet.
    /// </summary>
    public sealed class FamilyShape
    {
        private const double SameLine = 0.1 / 304.8;
        private const double SameDirection = 0.001; // sine
        private const double PartOfTheBody = 0.25; // a tube with a flange of more than twice its size is still a tube

        private readonly List<P3> _points;

        private FamilyShape(List<P3> points, Box box, IReadOnlyList<Shelf> shelves)
        {
            _points = points;
            Box = box;
            Shelves = shelves;
            Middle = box.Middle;
        }

        /// <summary>Around everything solid.</summary>
        public Box Box { get; }

        public IReadOnlyList<Shelf> Shelves { get; }

        /// <summary>The body is a tube or a full cylinder.</summary>
        public bool IsRound { get; private set; }

        /// <summary>Of the tube, length 1; meaningless for a box.</summary>
        public P3 Axis { get; private set; }

        /// <summary>Of the tube, on its axis; else of the box.</summary>
        public P3 Middle { get; private set; }

        /// <summary>Of the tube along its axis.</summary>
        public double Length { get; private set; }

        /// <summary>All diameters of the tube around the same axis, ascending: inside and outside, and flanges.</summary>
        public IReadOnlyList<double> Diameters { get; private set; } = new double[0];

        /// <summary>The free or the full diameter: the smallest of the faces that are as long as the tube.</summary>
        public double Diameter { get; private set; }

        /// <summary>The tube has an inside and an outside; a full cylinder does not tell which of them its diameter is.</summary>
        public bool IsHollow { get; private set; }

        /// <summary>Null when there is nothing solid.</summary>
        /// <param name="ringOnly">Take the tube with the largest diameter whose axis is level, also when it is only a small part of the body: the ring of a hanger.</param>
        public static FamilyShape? Of(IReadOnlyList<RoundFace> round, IReadOnlyList<P3> points, IReadOnlyList<Shelf>? shelves = null, bool ringOnly = false)
        {
            var all = points.Concat(round.SelectMany(r => r.Edges)).ToList();
            if (!(Box.Around(all) is { } box))
            {
                return null;
            }

            var shape = new FamilyShape(all, box, shelves ?? new Shelf[0]);
            var tubes = new List<List<RoundFace>>();
            foreach (var face in round.Where(r => r.Edges.Count > 0 && (!ringOnly || Math.Abs(r.Axis.Z) < 0.1)))
            {
                var tube = tubes.FirstOrDefault(t => t[0].Axis.Cross(face.Axis).Length < SameDirection && OffAxis(t[0], face.Origin) < SameLine);
                if (tube == null)
                {
                    tubes.Add(tube = new List<RoundFace>());
                }

                tube.Add(face);
            }

            foreach (var tube in ringOnly ? tubes.OrderByDescending(t => t.Max(f => f.Radius)) : tubes.OrderByDescending(t => t.Sum(f => f.Radius * Extent(t[0], f.Edges).Length)))
            {
                var first = tube[0];
                var sizes = tube.GroupBy(f => Math.Round(f.Radius / SameLine)).Select(g => (Radius: g.First().Radius, Extent: Extent(first, g.SelectMany(f => f.Edges)))).ToList();
                var longest = sizes.Max(s => s.Extent.Length);
                var main = sizes.Where(s => s.Extent.Length > longest - SameLine).OrderBy(s => s.Radius).ToList();
                var across = box.Corners().Select(c => OffAxis(first, c)).Max(); // for a tube alone: its radius * square root of 2
                if (!GoesAround(tube) || (!ringOnly && main[main.Count - 1].Radius < PartOfTheBody * across))
                {
                    continue; // the rounded corner of a box, or a bolt
                }

                shape.IsRound = true;
                shape.Axis = first.Axis;
                shape.Length = longest;
                shape.Middle = first.Origin + (first.Axis * ((main[0].Extent.From + main[0].Extent.To) / 2));
                shape.Diameters = sizes.Select(s => 2 * s.Radius).OrderBy(d => d).ToList();
                shape.Diameter = 2 * main[0].Radius;
                shape.IsHollow = main.Count > 1;
                break;
            }

            return shape;
        }

        /// <summary>The size of the box in direction 0 = x, 1 = y, 2 = z.</summary>
        public double Size(int axis)
        {
            var d = Box.Max - Box.Min;
            return axis == 0 ? d.X : axis == 1 ? d.Y : d.Z;
        }

        /// <summary>The size in any direction, for a body that does not stand along x and y.</summary>
        public double Along(P3 direction)
        {
            var at = _points.Select(p => p.Dot(direction)).ToList();
            return at.Max() - at.Min();
        }

        private static (double From, double To, double Length) Extent(RoundFace axis, IEnumerable<P3> points)
        {
            double from = double.MaxValue, to = double.MinValue;
            foreach (var p in points)
            {
                var at = (p - axis.Origin).Dot(axis.Axis);
                (from, to) = (Math.Min(from, at), Math.Max(to, at));
            }

            return (from, to, to - from);
        }

        /// <summary>The faces together reach around the axis, at least three quarters of the way.</summary>
        private static bool GoesAround(List<RoundFace> tube)
        {
            const int Sectors = 8;
            var (axis, u) = (tube[0], tube[0].Axis.AnySquare());
            var v = axis.Axis.Cross(u);
            return tube.SelectMany(f => f.Edges).Select(p => p - axis.Origin)
                .Select(d => (int)Math.Floor(((Math.Atan2(d.Dot(v), d.Dot(u)) / (2 * Math.PI)) + 1.0001) * Sectors) % Sectors).Distinct().Count() >= Sectors * 3 / 4;
        }

        private static double OffAxis(RoundFace axis, P3 p) => (p - axis.Origin).Cross(axis.Axis).Length;
    }

    /// <summary>One parameter that was changed to see what it does: its value before and after, and the body before and after.</summary>
    public sealed class ParameterTry
    {
        /// <param name="onType">A parameter of the type: every size needs a type of its own.</param>
        /// <param name="id">Of the parameter that was changed: a family may have a second one with this name.</param>
        public ParameterTry(string name, bool onType, double value, double changed, FamilyShape before, FamilyShape? after, long? id = null)
        {
            (Name, OnType, Value, Changed, Before, After, Id) = (name, onType, value, changed, before, after, id);
        }

        public long? Id { get; }

        public string Name { get; }

        public bool OnType { get; }

        public double Value { get; }

        public double Changed { get; }

        public FamilyShape Before { get; }

        /// <summary>Null when the family has no body with the changed value.</summary>
        public FamilyShape? After { get; }

        /// <summary>How much a measure of the body changes when the parameter changes by 1.</summary>
        internal double Factor(Func<FamilyShape, double> measure) => After == null ? 0 : (measure(After) - measure(Before)) / (Changed - Value);
    }

    /// <summary>A parameter whose effect on the body is known, so that the value for a wanted size can be computed.</summary>
    public sealed class FoundParameter
    {
        internal FoundParameter(ParameterTry from, double factor, double measured)
        {
            Name = from.Name;
            Id = from.Id;
            OnType = from.OnType;
            Factor = factor;
            Offset = measured - (factor * from.Value);
            if (Math.Abs(Offset) < 0.5 / 304.8)
            {
                Offset = 0;
            }
        }

        public string Name { get; }

        /// <summary>The one that has the effect; its name alone may lead to another one.</summary>
        public long? Id { get; }

        public bool OnType { get; }

        /// <summary>1 for a length or a diameter, 2 for a radius or half a length.</summary>
        public double Factor { get; }

        /// <summary>How much larger the body is than the parameter says: the wall of a tube, or flanges.</summary>
        public double Offset { get; }

        /// <summary>The value that makes the body measure exactly <paramref name="size"/>.</summary>
        public double ExactValue(double size) => (size - Offset) / Factor;

        /// <summary>The value for a nominal size: a sleeve of 150 has the parameter 150, also when its tube measures 164 outside.</summary>
        public double NominalValue(double size) => size / Factor;
    }
}
