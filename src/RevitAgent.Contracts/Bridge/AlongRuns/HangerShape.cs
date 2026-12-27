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
        internal const double Margin = 50 / 304.8; // a bar reaches this far beyond the run on each side
        internal const double LeastMargin = 30 / 304.8; // and has to: its rod stands 15 from its end and needs room beside the run
        internal const double FromEnd = 15 / 304.8; // and its rods stand this far from its ends
        private const double Tolerance = 1 / 304.8;
        private const double Loose = 20 / 304.8;
        private const double SameAlong = 50 / 304.8; // two hangers this near to each other on one run are one too many
        private const double SameBeside = 5 / 304.8; // the next pipe of a rack may be as near as its own thickness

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

        /// <summary>A ring with nothing that goes up from it: a sleeve or a collar around the run, whatever its name is.</summary>
        public bool IsTube => HasRing && Height <= (Wide / 2) + Tolerance;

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

        /// <summary>Its size in this level direction, however it stands in the model.</summary>
        internal double Across(P3 side) => _body.Along(side);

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

        /// <summary>Why this hanger cannot carry the run; null when it can.</summary>
        public string? Misfit(RunBody run, CheckUnit unit)
        {
            var (has, needs) = Room(run);
            return has >= needs - Tolerance ? null
                : HasRing ? "its ring is " + unit.Text(has) + " wide inside and the run needs " + unit.Text(needs) + ": pass a type for this size, or name the parameter of the ring in rule.params.diameter"
                : "it is " + unit.Text(has) + " wide and the run needs " + unit.Text(needs) + ": pass a wider type, or name the parameter of its width in rule.params.width";
        }

        /// <summary>It is a bar that has room for runs over this width and for its rods beside them.</summary>
        /// <param name="width">From the outside of the first run to that of the last one.</param>
        public bool IsWideFor(double width) => !HasRing && Wide >= width + (2 * LeastMargin) - Tolerance;

        /// <summary>It can carry the run, but not as it should: something to look at; else null.</summary>
        public string? Doubt(RunBody run, CheckUnit unit)
        {
            var (has, needs) = Room(run);
            var more = has - needs;
            return HasRing && more > Loose ? "its ring is " + unit.Text(more) + " wider than the run, which does not rest in it"
                : !HasRing && more < Loose ? "it is only " + unit.Text(Math.Max(0, more)) + " wider than the run: check that its rods clear it"
                : null;
        }

        /// <summary>It holds this run at this place already, or so near to it that a second hanger is of no use.</summary>
        public bool StandsAt(RunBody run, P3 at)
        {
            var off = new P3(Middle.X - at.X, Middle.Y - at.Y, HoldsAt - HoldsRunAt(run, at));
            var along = off.Dot(run.Along);
            return Math.Abs(along) <= SameAlong && (off - (run.Along * along)).Length <= SameBeside;
        }

        /// <summary>
        /// Where along <paramref name="line"/> this hanger holds one of its runs, whatever type it is and also when it carries others beside it; null when
        /// it does not. What stands under a run without going up from it is a support, no hanger.
        /// </summary>
        public double? PlaceOn(HangerLine line)
        {
            var at = line.At(Middle);
            if (IsUpsideDown || at < -SameAlong || at > line.Length + SameAlong)
            {
                return null;
            }

            var (run, p) = (line.PieceAt(at).Body, line.Point(at));
            var side = new P3(line.Along.X, line.Along.Y, 0).Unit().Cross(new P3(0, 0, 1));
            var beside = Math.Abs((Middle - p).Dot(side));
            var holds = HasRing ? beside <= Loose : beside + (Level(run) / 2) <= (_body.Along(side) / 2) + Tolerance;
            return holds && Math.Abs(HoldsAt - HoldsRunAt(run, p)) <= Loose ? at : (double?)null;
        }

        /// <summary>It stands so near to this place of the line that a second hanger is of no use.</summary>
        /// <param name="placeOn">Of <see cref="PlaceOn"/>.</param>
        public static bool IsAt(double? placeOn, double at) => placeOn is { } there && Math.Abs(there - at) <= SameAlong;

        /// <summary>Why a place gets no new hanger: it has one.</summary>
        /// <param name="standIn">The one there is a stand-in of simple shapes.</param>
        /// <param name="wantsFamily">A real family is asked for now.</param>
        /// <param name="misfit"><see cref="Misfit"/> of the one there.</param>
        public static string Taken(long id, bool standIn, bool wantsFamily, string? misfit) =>
            "has the " + (standIn ? "stand-in " : "hanger ") + id + " already" + (standIn && wantsFamily ? ": rule.replace true puts the family there" : string.Empty)
            + (misfit == null ? string.Empty : ", but " + misfit);

        /// <summary>The same for a hanger family of another type.</summary>
        public static string TakenByOther(long id, string type, bool canReplace, string? misfit) =>
            "has the hanger " + id + " of another type already, '" + type + "'" + (canReplace ? ": rule.replace true puts this one there" : string.Empty) + (misfit == null ? string.Empty : ", but " + misfit);

        /// <summary>The inside a ring needs to go around this run, a rectangular one with its corners.</summary>
        public static double RingFor(RunBody run) => run.Round ? run.Width : Math.Sqrt((run.Width * run.Width) + (run.Height * run.Height));

        /// <summary>The size this hanger has for a run and the size the run needs, square to the run, however that lies in the model.</summary>
        private (double Has, double Needs) Room(RunBody run) =>
            HasRing ? (Ring, RingFor(run)) : (_body.Along(run.Along.Cross(new P3(0, 0, 1)).Unit()), Level(run));

        /// <summary>The size the width of a bar needs for this run.</summary>
        public static double BarFor(RunBody run) => Level(run) + (2 * Margin);

        /// <summary>How far the two rods of that bar stand beside the axis of the run.</summary>
        public static double RodsFor(RunBody run) => (BarFor(run) / 2) - FromEnd;

        /// <summary>From the axis of the run straight down to its outside.</summary>
        public static double Below(RunBody run) => run.Round ? run.Width / 2 : ((Math.Abs(run.Across.Z) * run.Width) + (Math.Abs(run.Up.Z) * run.Height)) / 2;

        /// <summary>The height of the underside of the run over or under <paramref name="p"/>, which lies beside its axis.</summary>
        internal static double UnderAt(RunBody run, P3 p)
        {
            var level = new P3(run.Along.X, run.Along.Y, 0);
            var share = level.Dot(level) < 1e-9 ? 0 : new P3(p.X - run.From.X, p.Y - run.From.Y, 0).Dot(level) / level.Dot(level);
            return run.From.Z + (run.Along.Z * share) - Below(run);
        }

        /// <summary>The width of the run seen from above.</summary>
        public static double Level(RunBody run) => run.Round ? run.Width : (Math.Sqrt(Math.Max(0, 1 - (run.Across.Z * run.Across.Z))) * run.Width) + (Math.Sqrt(Math.Max(0, 1 - (run.Up.Z * run.Up.Z))) * run.Height * Math.Abs(run.Across.Z));
    }
}
