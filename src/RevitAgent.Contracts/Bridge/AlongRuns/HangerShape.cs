namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// A hanger as its geometry shows it, seen from its insertion point: the part that holds the run (a ring around its axis, or the largest
    /// face that looks up) and the top that has to reach the structure. Feet; z is up, because hangers turn around the vertical only.
    /// </summary>
    public sealed class HangerShape
    {
        private const double Moves = 0.05;
        private const double Margin = 50 / 304.8; // a bar reaches this far beyond the run on each side

        private readonly FamilyShape _body;

        private HangerShape(FamilyShape body)
        {
            _body = body;
            if (body.IsRound)
            {
                (HoldsAt, Middle) = (body.Middle.Z, body.Middle);
            }
            else if (body.Shelves.Count > 0)
            {
                HoldsAt = body.Shelves.OrderByDescending(s => s.Area).First().Z;
                Middle = new P3(body.Box.Middle.X, body.Box.Middle.Y, HoldsAt);
            }
            else
            {
                HoldsAt = body.Box.Min.Z;
                Middle = new P3(body.Box.Middle.X, body.Box.Middle.Y, HoldsAt);
            }
        }

        /// <summary>It has a ring that goes around the axis of the run; otherwise the run lies on it.</summary>
        public bool HasRing => _body.IsRound;

        /// <summary>The inside of the ring.</summary>
        public double Ring => _body.Diameter;

        /// <summary>The height of the axis of the ring, or of the face the run lies on.</summary>
        public double HoldsAt { get; }

        /// <summary>The point of the hanger that belongs on the run.</summary>
        public P3 Middle { get; }

        public double Top => _body.Box.Max.Z;

        /// <summary>From the part that holds the run up to the top.</summary>
        public double Height => Top - HoldsAt;

        /// <summary>The level direction of the run through this hanger: the axis of the ring, or across its longer side. Length 1.</summary>
        public P3 Along => HasRing ? new P3(_body.Axis.X, _body.Axis.Y, 0).Unit() : _body.Size(0) > _body.Size(1) ? new P3(0, 1, 0) : new P3(1, 0, 0);

        /// <summary>Its size square to the run.</summary>
        public double Wide => HasRing ? _body.Diameters[_body.Diameters.Count - 1] : Math.Max(_body.Size(0), _body.Size(1));

        /// <summary>The part that holds the run is nearer to the top: the family is drawn to stand up from its face and must be turned over.</summary>
        public bool IsUpsideDown => Height < HoldsAt - _body.Box.Min.Z;

        /// <param name="body">Read with <c>ringOnly</c>.</param>
        public static HangerShape? Of(FamilyShape? body) => body == null ? null : new HangerShape(body);

        /// <summary>Finds the parameters by what they did; what the caller named wins. A role that nothing fills stays null, and the notes say so.</summary>
        public static (FoundParameter? Rod, FoundParameter? Diameter, FoundParameter? Width) Find(
            FamilyShape body, IReadOnlyList<ParameterTry> tries, IReadOnlyDictionary<string, string> names, List<string> problems)
        {
            var now = new HangerShape(body);
            var rod = Pick("rod", s => s.Height, s => s.HasRing ? s.Ring : s.Wide);
            var diameter = now.HasRing ? Pick("diameter", s => s.Ring, _ => 0) : Refused("diameter", "this hanger has no ring: name width");
            var width = !now.HasRing ? Pick("width", s => s.Wide, s => s.Height) : Refused("width", "this hanger has a ring: name diameter");
            return (rod, diameter, width);

            FoundParameter? Refused(string role, string why)
            {
                if (names.ContainsKey(role))
                {
                    problems.Add("rule.params." + role + ": " + why);
                }

                return null;
            }

            FoundParameter? Pick(string role, Func<HangerShape, double> measure, Func<HangerShape, double> other)
            {
                double Factor(ParameterTry t, Func<HangerShape, double> m) => t.Factor(s => m(new HangerShape(s)));
                var able = tries.Where(t => t.After != null && t.After.IsRound == body.IsRound && Math.Abs(Factor(t, measure)) > Moves).ToList();
                if (names.TryGetValue(role, out var name))
                {
                    if (able.FirstOrDefault(t => SleeveParameters.Same(t.Name, name)) is { } named)
                    {
                        return new FoundParameter(named, SleeveParameters.Rounded(Factor(named, measure)), measure(now));
                    }

                    problems.Add("rule.params." + role + ": '" + name + "' " + (tries.Any(t => SleeveParameters.Same(t.Name, name)) ? "does not change it" : "is no length parameter of this family that can be changed")
                        + (able.Count > 0 ? "; these do: '" + string.Join("', '", able.Select(t => t.Name)) + "'" : string.Empty));
                    return null;
                }

                var alone = able.Where(t => Math.Abs(Factor(t, other)) <= Moves).ToList();
                var best = (alone.Count > 0 ? alone : able).OrderBy(t => t.OnType).ThenBy(t => Math.Abs(Math.Abs(Factor(t, measure)) - 1)).FirstOrDefault();
                return best == null ? null : new FoundParameter(best, SleeveParameters.Rounded(Factor(best, measure)), measure(now));
            }
        }

        /// <summary>The height at which the hanger holds this run: its axis for a ring, else its underside.</summary>
        public double HoldsRunAt(RunBody run, P3 at) => HasRing ? at.Z : at.Z - Below(run);

        /// <summary>The size the width of a bar needs for this run.</summary>
        public static double BarFor(RunBody run) => Level(run) + (2 * Margin);

        /// <summary>From the axis of the run straight down to its outside.</summary>
        public static double Below(RunBody run) => run.Round ? run.Width / 2 : ((Math.Abs(run.Across.Z) * run.Width) + (Math.Abs(run.Up.Z) * run.Height)) / 2;

        /// <summary>The width of the run seen from above.</summary>
        public static double Level(RunBody run) => run.Round ? run.Width : (Math.Sqrt(Math.Max(0, 1 - (run.Across.Z * run.Across.Z))) * run.Width) + (Math.Sqrt(Math.Max(0, 1 - (run.Up.Z * run.Up.Z))) * run.Height * Math.Abs(run.Across.Z));
    }
}
