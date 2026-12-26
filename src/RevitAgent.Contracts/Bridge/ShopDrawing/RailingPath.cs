namespace RevitAgent.Contracts.Bridge.ShopDrawing
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>The path of a railing as the caller gave it, in feet: open, or closed when it ends where it starts.</summary>
    public sealed class RailingPath
    {
        private const double Millimeter = 1 / 304.8;
        private const double BackOnItself = 1e-6; // of the sine of the angle between two segments

        private readonly List<P3> _corners;

        public RailingPath(IReadOnlyList<P3> points)
        {
            Closed = points.Count > 3 && points[0].DistanceTo(points[points.Count - 1]) < Millimeter;
            _corners = points.Take(Closed ? points.Count - 1 : points.Count).ToList();
            Segments = Enumerable.Range(0, Closed ? _corners.Count : Math.Max(0, _corners.Count - 1)).Select(i => (_corners[i], _corners[(i + 1) % _corners.Count])).ToList();
        }

        public bool Closed { get; }

        /// <summary>In the order of the points. The last one of a closed path ends in the very point where the first starts.</summary>
        public IReadOnlyList<(P3 From, P3 To)> Segments { get; }

        public double Length => Segments.Sum(s => s.From.DistanceTo(s.To));

        /// <summary>Why Revit cannot build this path, in the words of the caller; null when it can.</summary>
        public string? Problem(CheckUnit unit)
        {
            for (var i = 1; i < _corners.Count; i++)
            {
                var rise = _corners[i].Z - _corners[0].Z;
                if (Math.Abs(rise) > Millimeter)
                {
                    return Name(i) + " is " + unit.Text(Math.Abs(rise)) + (rise > 0 ? " higher" : " lower") + " than points[0], but the path of a railing is level: give all points the same z, or none. To follow a stair, ramp or roof pass its id as element";
                }
            }

            // Where three or more segments meet Revit builds nothing.
            for (var i = 0; i < _corners.Count; i++)
            {
                for (var j = i + 2; j < _corners.Count; j++)
                {
                    if (_corners[i].DistanceTo(_corners[j]) < Millimeter && !IsBack(i + 1))
                    {
                        return Name(i) + " and " + Name(j) + " are the same place, and a railing goes through a point once: use one item per branch";
                    }
                }
            }

            for (var i = Closed ? 0 : 1; i < _corners.Count - (Closed ? 0 : 1); i++)
            {
                if (IsBack(i))
                {
                    return "the path runs back over itself at " + Name(i) + ": correct or leave out this point";
                }
            }

            return null;
        }

        /// <summary>What to say when the top of the rail is not where the type of the railing puts it; null when it is, or when one of them is not known.</summary>
        /// <param name="ofType">The height of the top rail in the type.</param>
        /// <param name="measured">From the path up to the top of the rail.</param>
        public static string? HeightNote(double? ofType, double? measured, CheckUnit unit) =>
            ofType is { } asked && measured is { } got && Math.Abs(asked - got) > Millimeter
                ? "the top of the rail is " + unit.Text(got) + " above its path, the type has " + unit.Text(asked) + " as height of the top rail."
                : null;

        private bool IsBack(int corner)
        {
            var (before, at, after) = (_corners[(corner + _corners.Count - 1) % _corners.Count], _corners[corner], _corners[(corner + 1) % _corners.Count]);
            var (come, go) = ((at - before).Unit(), (after - at).Unit());
            return come.Dot(go) < 0 && come.Cross(go).Length < BackOnItself;
        }

        private static string Name(int point) => "points[" + point.ToString(CultureInfo.InvariantCulture) + "]";    }
}
