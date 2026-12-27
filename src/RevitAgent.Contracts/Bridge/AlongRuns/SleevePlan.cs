namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>One place where runs go through hosts, and the sleeve it gets, or why it gets none.</summary>
    public sealed class SleevePlace
    {
        internal SleevePlace(RunCrossing first)
        {
            Parts.Add(first);
            (From, To, Angle) = (first.Crossing.From, first.Crossing.To, first.Crossing.Angle);
            Axis = first.Body.Along;
        }

        /// <summary>The crossings it covers: more than one when hosts overlap.</summary>
        public List<RunCrossing> Parts { get; } = new List<RunCrossing>();

        public RunBody Run => Parts[0].Body;

        public IEnumerable<long> Runs => Parts.SelectMany(p => p.Runs).Distinct();

        public IEnumerable<string> Hosts => Parts.Select(p => p.Host).Distinct();

        /// <summary>The way through the hosts, as distances from the start of <see cref="Run"/>.</summary>
        public double From { get; internal set; }

        public double To { get; internal set; }

        /// <summary>On the axis of the run, half way through.</summary>
        public P3 Middle => Run.From + (Run.Along * ((From + To) / 2));

        /// <summary>Of the sleeve, length 1.</summary>
        public P3 Axis { get; internal set; }

        /// <summary>Between the axis of the sleeve and the straight way through, in degrees.</summary>
        public double Angle { get; internal set; }

        public double Thickness { get; internal set; }

        /// <summary>The diameter of a round sleeve.</summary>
        public double Width { get; internal set; }

        public double Height { get; internal set; }

        public double Length { get; internal set; }

        /// <summary>Why there is no sleeve here; null when one is to be placed.</summary>
        public string? Why { get; set; }

        /// <summary>It has a sleeve or a door already.</summary>
        public bool HasOne { get; internal set; }

        /// <summary>The only reason against a sleeve is that this family cannot take the direction of the run.</summary>
        public bool CannotTurn { get; internal set; }

        /// <summary>One of the notes tells of something that has to be looked at.</summary>
        public bool NeedsLook { get; internal set; }

        public List<string> Notes { get; } = new List<string>();

        /// <summary>The sleeves that are closer than the rule allows, with the free distance; below 0 they overlap.</summary>
        public List<(SleevePlace Other, double Gap)> Close { get; } = new List<(SleevePlace Other, double Gap)>();

        /// <summary>Its number in a group of sleeves that are too close to each other; 0 for a sleeve that stands alone.</summary>
        public int Group { get; internal set; }

        internal RunBody Body(bool round) =>
            new RunBody(Middle - (Axis * (Length / 2)), Middle + (Axis * (Length / 2)), round, Width, Height, Run.Across);
    }

    /// <summary>The directions a family can take: one that stands on a level turns around the vertical only.</summary>
    public enum SleevePose
    {
        Any,
        Level,
        Upright,
    }

    /// <summary>
    /// Turns the crossings of runs and hosts into sleeves: which hosts share one, size, length and axis, and which sleeves come too close to
    /// each other. No Revit type is used. Feet, coordinates of the model.
    /// </summary>
    public static class SleevePlan
    {
        private const double MaxOff = 15; // degrees; a run that is farther off does not go through a level sleeve of its size
        private const double SameLine = 0.5; // degrees
        internal const double MaxThickness = 2000 / 304.8; // no wall or beam: a pipe in a slab enters it at the edge

        /// <param name="crossings">After <see cref="Penetrations.Joined"/>.</param>
        /// <param name="taken">Why a crossing needs no sleeve (it has one), or null.</param>
        /// <param name="wall"><see cref="SleeveParameters.Wall"/>.</param>
        internal static List<SleevePlace> Make(IEnumerable<RunCrossing> crossings, SleeveRule rule, bool round, SleevePose pose, CheckUnit unit, Func<RunCrossing, string?> taken, double wall = 0)
        {
            var places = Merged(crossings, rule.Join);
            foreach (var place in places)
            {
                place.Why = place.Parts.Select(taken).FirstOrDefault(t => t != null);
                place.HasOne = place.Why != null;
                place.Why ??= WhyNot(place, unit) ?? Shape(place, rule, round, pose, unit, wall);
            }

            FindClose(places.Where(p => p.Why == null).ToList(), rule.Gap, round, unit);
            return places;
        }

        /// <summary>
        /// One place for hosts that overlap along the run (the same wall in two links, a beam in a wall), or that are at most
        /// <paramref name="join"/> apart.
        /// </summary>
        internal static List<SleevePlace> Merged(IEnumerable<RunCrossing> crossings, double? join)
        {
            var places = new List<SleevePlace>();
            var last = new Dictionary<long, List<SleevePlace>>();
            foreach (var c in crossings.OrderByDescending(c => c.Through))
            {
                if (!last.TryGetValue(c.Chain, out var near))
                {
                    last[c.Chain] = near = new List<SleevePlace>();
                }

                var place = new SleevePlace(c);
                near.Add(place);
                for (var again = true; again;)
                {
                    again = false;
                    foreach (var other in near.Where(o => o != place && o.Parts[0].Through == place.Parts[0].Through))
                    {
                        if (Apart(place, other) is { } apart && apart < (join ?? -Penetrations.Touch) + (join == null ? 0 : Penetrations.Touch))
                        {
                            Take(other, place);
                            near.Remove(place);
                            places.Remove(place);
                            place = other; // the longer place may reach a third host
                            again = true;
                            break;
                        }
                    }
                }

                if (!places.Contains(place))
                {
                    places.Add(place);
                }
            }

            foreach (var place in places)
            {
                place.Thickness = place.Parts.Count == 1 ? place.Parts[0].Crossing.Thickness : (place.To - place.From) * Math.Cos(place.Angle * Math.PI / 180);
            }

            return places;
        }

        /// <summary>The sleeves that touch directly or through others, each group with the smallest rectangle (seen along the first one) that holds all of them.</summary>
        public static List<(List<SleevePlace> Members, double Width, double Height)> Groups(IEnumerable<SleevePlace> places) =>
            places.Where(p => p.Group > 0).GroupBy(p => p.Group).Select(g =>
            {
                var members = g.ToList();
                var body = members[0].Run;
                double x0 = double.MaxValue, x1 = double.MinValue, y0 = double.MaxValue, y1 = double.MinValue;
                foreach (var m in members)
                {
                    var from = m.Middle - body.From;
                    var (x, y) = (from.Dot(body.Across), from.Dot(body.Up));
                    (x0, x1) = (Math.Min(x0, x - (m.Width / 2)), Math.Max(x1, x + (m.Width / 2)));
                    (y0, y1) = (Math.Min(y0, y - (m.Height / 2)), Math.Max(y1, y + (m.Height / 2)));
                }

                return (members, x1 - x0, y1 - y0);
            }).ToList();

        /// <summary>The free distance between two sleeves; below 0 they overlap.</summary>
        internal static double GapBetween(RunBody a, RunBody b)
        {
            var near = Lines.Nearest(a.From, a.To, b.From, b.To);
            if (!a.Round && !b.Round && a.Along.Cross(b.Along).Length < 0.01)
            {
                var ends = new[] { a.At(b.From), a.At(b.To) };
                var beside = Math.Max(ends.Min() - a.Length, -ends.Max()); // above 0: one behind the other
                var d = b.From - a.From;
                var (w, h) = Math.Abs(a.Across.Dot(b.Across)) > 0.7 ? (b.Width, b.Height) : (b.Height, b.Width);
                var (x, y) = (Math.Abs(d.Dot(a.Across)) - ((a.Width + w) / 2), Math.Abs(d.Dot(a.Up)) - ((a.Height + h) / 2));
                return Math.Max(beside, x > 0 && y > 0 ? Math.Sqrt((x * x) + (y * y)) : Math.Max(x, y));
            }

            double Reach(RunBody s) => s.Round ? s.Width / 2 : Math.Sqrt((s.Width * s.Width) + (s.Height * s.Height)) / 2;
            return near.Distance - Reach(a) - Reach(b);
        }

        private static string? WhyNot(SleevePlace place, CheckUnit unit)
        {
            var part = place.Parts[0];
            if (part.Through)
            {
                return null;
            }

            var inside = Math.Min(place.To, part.Body.Length) - Math.Max(place.From, 0);
            return "the run ends inside the host: " + unit.Text(inside) + " of " + unit.Text(place.To - place.From) + " (an elbow or a tee in it, or an open end)";
        }

        private static string? Shape(SleevePlace place, SleeveRule rule, bool round, SleevePose pose, CheckUnit unit, double wall)
        {
            var run = place.Run;
            var rise = Math.Asin(Math.Min(1, Math.Abs(run.Along.Z))) * 180 / Math.PI;
            if (pose != SleevePose.Any)
            {
                var off = pose == SleevePose.Level ? rise : 90 - rise;
                if (off > MaxOff)
                {
                    place.CannotTurn = true;
                    return "the run rises at " + Degrees(rise) + " and this family always " + (pose == SleevePose.Level ? "lies level" : "stands upright") + ": pass a type that is placed on a work plane or face";
                }

                place.Axis = (pose == SleevePose.Level ? new P3(run.Along.X, run.Along.Y, 0) : new P3(0, 0, run.Along.Z)).Unit();
                place.Angle = Math.Acos(Math.Min(1, Math.Cos(place.Angle * Math.PI / 180) / Math.Cos(off * Math.PI / 180))) * 180 / Math.PI;
                if (off > 0.05)
                {
                    place.Notes.Add("the run is " + Degrees(off) + " off, the sleeve " + (pose == SleevePose.Level ? "lies level" : "stands upright"));
                }
            }

            if (place.Thickness > MaxThickness)
            {
                return "the run lies inside the host for " + unit.Text(place.Thickness) + ", it does not cross it";
            }

            if (place.Angle > SleeveRule.MaxAngle)
            {
                return "the run slants through the host at " + Degrees(place.Angle) + "; a sleeve is placed up to " + Degrees(SleeveRule.MaxAngle);
            }

            if (!(rule.SizeFor(run, round, unit, out var why, wall) is { } size))
            {
                return why;
            }

            (place.Width, place.Height) = size;
            var needed = rule.LengthFor(place.Thickness, place.Angle, round ? size.Width : Math.Sqrt((size.Width * size.Width) + (size.Height * size.Height)));
            if (!(rule.StockLength(needed, unit, out why) is { } length))
            {
                return why;
            }

            place.Length = length;
            if (length < needed - UpToTable.Same)
            {
                place.NeedsLook = true;
                place.Notes.Add("the fixed length of rule.lengths is " + unit.Text(needed - length) + " shorter than the way through the host");
            }

            if (rule.InsulationNote(run, round, size, unit, wall) is { } insulated)
            {
                place.Notes.Add(insulated);
            }

            var beyond = (length / 2) + Math.Max(-(place.From + place.To) / 2, ((place.From + place.To) / 2) - run.Length);
            if (beyond > Penetrations.Touch && place.Parts[0].Runs.Count == 1)
            {
                place.NeedsLook = true;
                place.Notes.Add("the sleeve reaches " + unit.Text(beyond) + " beyond the end of the run: check that the fitting there fits into it");
            }

            if (place.Angle > SleeveRule.SquareWithin)
            {
                place.Notes.Add("the run slants at " + Degrees(place.Angle) + ": the sleeve is longer than the host is thick");
            }

            if (place.Parts[0].Runs.Count > 1)
            {
                place.Notes.Add("a fitting joins the runs inside the host: check that it fits into the sleeve");
            }

            return null;
        }

        private static void FindClose(List<SleevePlace> places, double gap, bool round, CheckUnit unit)
        {
            var bodies = places.Select(p => p.Body(round)).ToList();
            var group = 0;
            BoxPairs.Within(bodies.Select(b => b.Box).ToList(), gap, (i, j) =>
            {
                var (a, b) = (places[i], places[j]);
                if (a.Parts[0].Chain == b.Parts[0].Chain)
                {
                    if (Apart(a, b) is { } apart && ((a.Length + b.Length) / 2) - a.Middle.DistanceTo(b.Middle) is var common && common > UpToTable.Same)
                    {
                        foreach (var p in new[] { a, b })
                        {
                            p.NeedsLook = true;
                            p.Notes.Add("overlaps the next sleeve of the same run by " + unit.Text(common) + ": rule.join " + unit.Text(Math.Max(0, apart)) + " gives both hosts one sleeve");
                        }
                    }
                }
                else if (GapBetween(bodies[i], bodies[j]) is var free && free < gap - UpToTable.Same)
                {
                    a.Close.Add((b, free));
                    b.Close.Add((a, free));
                    var (keep, drop) = a.Group == 0 ? (b.Group, 0) : (a.Group, b.Group);
                    keep = keep == 0 ? ++group : keep;
                    foreach (var p in places.Where(p => drop > 0 && p.Group == drop))
                    {
                        p.Group = keep;
                    }

                    a.Group = b.Group = keep;
                }

                return true;
            });
        }

        /// <summary>How far two places of one run are apart along it, below 0 when they overlap; null when the pieces do not lie on one line.</summary>
        private static double? Apart(SleevePlace a, SleevePlace b)
        {
            var (from, to) = Along(a, b);
            return b.Run.Along.Cross(a.Run.Along).Length < Math.Sin(SameLine * Math.PI / 180) && Lines.ToPiece(b.Middle, a.Middle - (a.Run.Along * 1000), a.Middle + (a.Run.Along * 1000)).Distance < Penetrations.Touch
                ? Math.Max(from - a.To, a.From - to)
                : (double?)null;
        }

        private static (double From, double To) Along(SleevePlace a, SleevePlace b)
        {
            var (p, q) = (a.Run.At(b.Run.From + (b.Run.Along * b.From)), a.Run.At(b.Run.From + (b.Run.Along * b.To)));
            return (Math.Min(p, q), Math.Max(p, q));
        }

        private static void Take(SleevePlace into, SleevePlace other)
        {
            var (from, to) = Along(into, other);
            into.From = Math.Min(into.From, from);
            into.To = Math.Max(into.To, to);
            into.Angle = Math.Min(into.Angle, other.Angle); // the straighter host leads: a slanting face is the end of another wall
            into.Parts.AddRange(other.Parts);
        }

        internal static string Degrees(double angle) => Math.Round(angle, 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + " degrees";
    }

    /// <summary>What was really built, measured on the geometry of the new sleeve, against what was asked.</summary>
    public static class SleeveCheck
    {
        /// <summary>Largest difference in place, size and length that counts as right.</summary>
        public const double Tolerance = 1 / 304.8;

        private const double SameAxis = 0.1; // degrees

        /// <summary>What is wrong with the sleeve; empty when it is as asked.</summary>
        /// <param name="built">The measured sleeve: its axis from end to end and its size, as the rule counts it.</param>
        /// <param name="inside">The free space in it, when that is smaller.</param>
        internal static List<string> Problems(SleevePlace place, RunBody built, CheckUnit unit, RunBody? inside = null)
        {
            var problems = new List<string>();
            var middle = (built.From + built.To) * 0.5;
            var off = middle.DistanceTo(place.Middle);
            var turn = Math.Min(built.Along.DegreesTo(place.Axis), built.Along.DegreesTo(place.Axis * -1));
            if (off > Tolerance)
            {
                problems.Add("its middle is " + unit.Text(off) + " beside the place");
            }

            if (turn > SameAxis)
            {
                problems.Add("its axis is " + SleevePlan.Degrees(turn) + " off");
            }

            if (Math.Abs(built.Length - place.Length) > Tolerance)
            {
                problems.Add("it is " + unit.Text(built.Length) + " long, asked " + unit.Text(place.Length));
            }

            if (Math.Abs(built.Width - place.Width) > Tolerance || Math.Abs(built.Height - place.Height) > Tolerance)
            {
                problems.Add("its size is " + unit.Size(built.Round, built.Width, built.Height) + ", asked " + unit.Size(built.Round, place.Width, place.Height));
            }

            if (problems.Count == 0 && Clearance(place.Run, inside ?? built) is var free && free < 0)
            {
                problems.Add("the run sticks out of it by " + unit.Text(-free));
            }

            return problems;
        }

        /// <summary>Tells when the run has less space than the rule asks for, as measured: the wall is thicker than it was on the probe, or the run lies askew in it.</summary>
        internal static string? Tight(double clearance, SleeveRule rule, CheckUnit unit) =>
            clearance < rule.Clearance - Tolerance ? "clearance " + unit.Text(clearance) + " as measured, rule.clearance asks for " + unit.Text(rule.Clearance) : null;

        /// <summary>The smallest free distance between the run and the sleeve at both ends of the sleeve; below 0 the run is not inside.</summary>
        public static double Clearance(RunBody run, RunBody sleeve) => new[] { sleeve.From, sleeve.To }.Min(end =>
        {
            var speed = run.Along.Dot(sleeve.Along);
            if (Math.Abs(speed) < 0.1)
            {
                return -sleeve.Length;
            }

            var middle = run.From + (run.Along * ((end - run.From).Dot(sleeve.Along) / speed)); // where the run meets the end of the sleeve
            var corners = run.Round
                ? new[] { middle }
                : new[] { (1, 1), (1, -1), (-1, 1), (-1, -1) }.Select(c => middle + (run.Across * (c.Item1 * run.Width / 2)) + (run.Up * (c.Item2 * run.Height / 2))).ToArray();
            var radius = run.Round ? run.Width / 2 : 0;
            return corners.Min(c =>
            {
                var (x, y) = (Math.Abs((c - end).Dot(sleeve.Across)), Math.Abs((c - end).Dot(sleeve.Up)));
                return sleeve.Round ? (sleeve.Width / 2) - Math.Sqrt((x * x) + (y * y)) - radius : Math.Min((sleeve.Width / 2) - x, (sleeve.Height / 2) - y) - radius;
            });
        });
    }
}
