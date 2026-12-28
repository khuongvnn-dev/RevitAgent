namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// Finds where the free ends of pipes, ducts, trays, conduits and equipment meet, and which fitting belongs there, from their positions,
    /// directions and sizes alone (kind "fitting" of model_create_elements, and the ends of a route). Every decision that needs no Revit is
    /// in here. Lengths are feet, angles degrees.
    /// </summary>
    internal static class MepJoints
    {
        /// <summary>How far an end may be from the place where it meets the other one, when the call names no tolerance: 10 mm.</summary>
        public const double DefaultTolerance = 10 * Millimeter;

        /// <summary>Two directions that differ by less count as one: Revit makes elbows from about 2 degrees on.</summary>
        public const double InLine = 2;

        private const double Millimeter = 1 / 304.8;
        private const double MaxSide = 10 * Millimeter; // how far two axes may miss each other whatever the tolerance: closing it moves or turns a run
        private const double OnePlace = 2 * MaxSide; // the meeting points of three or four ends differ by up to this
        private const double Rounding = 1e-6;
        private const double WorthTelling = 500 * Millimeter; // ends farther apart than this were hardly meant for each other

        private enum Reason
        {
            None,
            SameWay,
            Parallel,
            Side,
            Short,
            Long,
            BeyondRun,
            NearRunEnd,
            NoRoom,
            NoneMoves,
            Systems,
        }

        /// <param name="parts">The elements to join. Their free ends are matched with each other and with the middle of the runs.</param>
        /// <param name="tolerance">How far the end of a run may be from the place where the axes meet.</param>
        /// <param name="junction">"tee" or "takeoff" for a branch in the middle of a run; null: what the type of that run prefers.</param>
        /// <param name="nominal">Whether a pipe goes directly on a connector of the same nominal size (1" on DN 25) instead of through a transition.</param>
        public static MepPlan Plan(IReadOnlyList<MepPart> parts, double tolerance, string? junction, MepUnits units, bool nominal = true)
        {
            var plan = new MepPlan();
            var contacts = new List<Contact>();
            for (var i = 0; i < parts.Count; i++)
            {
                for (var j = i + 1; j < parts.Count; j++)
                {
                    if (parts[i].Domain == parts[j].Domain)
                    {
                        contacts.AddRange(Contacts(parts[i], parts[j], tolerance));
                    }
                    else if (parts.Count == 2)
                    {
                        plan.Problems.Add(parts[i].Id + " is a " + parts[i].Domain + " and " + parts[j].Id + " a " + parts[j].Domain + ": they cannot be joined.");
                        return plan;
                    }
                }
            }

            foreach (var place in Places(contacts))
            {
                var pipes = nominal && parts.Any(p => p.Domain == "pipe" && p.Free.Contains(place.Ends[0]));
                var joints = Choose(place, junction, units, pipes, out var problem);
                plan.Joints.AddRange(joints);
                if (problem != null)
                {
                    plan.Problems.Add(problem);
                }
            }

            if (plan.Joints.Count == 0 && plan.Problems.Count == 0 && parts.Count == 2 && Crossing(parts[0], parts[1]) is { } cross)
            {
                plan.Joints.Add(cross);
            }

            Explain(plan, parts, contacts, tolerance, units);
            NoteSystems(plan, parts);
            return plan;
        }

        // ---- where two elements meet ----

        private static IEnumerable<Contact> Contacts(MepPart a, MepPart b, double tolerance)
        {
            foreach (var end in a.Free)
            {
                foreach (var other in b.Free)
                {
                    yield return EndToEnd(end, other, Room(a), Room(b), tolerance);
                }
            }

            foreach (var (ends, run) in new[] { (a, b), (b, a) })
            {
                foreach (var end in run.IsRun ? ends.Free : new List<MepEnd>())
                {
                    if (EndToRun(end, Room(ends), run, tolerance) is { } contact)
                    {
                        yield return contact;
                    }
                }
            }
        }

        /// <summary>How far an end can be cut back before nothing is left of its run.</summary>
        private static double Room(MepPart part) => part.IsRun ? part.Start.To(part.End) : double.MaxValue;

        private static Contact EndToEnd(MepEnd a, MepEnd b, double roomA, double roomB, double tolerance)
        {
            var turn = a.Out.AngleTo(-b.Out);
            if (turn > 180 - InLine)
            {
                return new Contact(a, b, null, a.At, a.At.To(b.At), Reason.SameWay);
            }

            if (turn < InLine)
            {
                var gap = b.At - a.At;
                var along = gap.Dot(a.Out);
                var side = gap.Beside(a.Out).Length;

                // The longer run keeps its end, so that the shorter one has all the room for the fitting.
                var at = !a.IsRun ? a.At : !b.IsRun ? b.At : roomA >= roomB ? a.At : b.At;
                var facing = -along <= Over(tolerance, a, b.Profile) + Rounding;
                var why = !facing ? (side > Side(tolerance) ? Reason.SameWay : Reason.Long)
                    : side > Side(tolerance) && !(a.IsRun && b.IsRun && side <= tolerance && Overlap(a, b, side)) ? Reason.Parallel
                    : !a.IsRun && !b.IsRun && gap.Length > MepJoint.Touch ? Reason.NoneMoves
                    : along > tolerance + Rounding ? Reason.Short
                    : Compatible(a.System, b.System, a.IsRun && b.IsRun);
                return new Contact(a, b, null, at, Math.Max(Math.Abs(along), side), why) { Beside = side, InLine = true, Offset = side > Side(tolerance) };
            }

            Nearest(a.At, a.Out, b.At, b.Out, out var alongA, out var alongB);
            var (onA, onB) = (a.At + (a.Out * alongA), b.At + (b.Out * alongB));
            var beside = onA.To(onB);
            var place = !a.IsRun ? onA : !b.IsRun ? onB : (onA + onB) * 0.5;
            var reason = !a.IsRun && !b.IsRun ? Reason.NoneMoves
                : beside > Side(tolerance) ? Reason.Side
                : Reach(a, alongA, roomA, b.Profile, tolerance) is var first && first != Reason.None ? first
                : Reach(b, alongB, roomB, a.Profile, tolerance) is var second && second != Reason.None ? second
                : Compatible(a.System, b.System, a.IsRun && b.IsRun);
            return new Contact(a, b, null, place, Math.Max(beside, Math.Max(Math.Abs(alongA), Math.Abs(alongB))), reason) { Beside = beside };
        }

        /// <summary>The end and the middle of a run; null when the end runs along it or looks away from it.</summary>
        private static Contact? EndToRun(MepEnd end, double room, MepPart run, double tolerance)
        {
            var axis = (run.End - run.Start).Unit;
            var angle = end.Out.AngleTo(axis);
            if (angle < InLine || angle > 180 - InLine)
            {
                return null;
            }

            Nearest(end.At, end.Out, run.Start, axis, out var along, out var onRun);
            var length = run.Start.To(run.End);
            var at = run.Start + (axis * onRun);
            var beside = at.To(end.At + (end.Out * along));
            var nearStart = onRun < length / 2;
            var toEnd = nearStart ? onRun : length - onRun;
            var free = run.Free.Any(f => f.At.To(nearStart ? run.Start : run.End) < MepJoint.Touch);
            var profile = run.Free.FirstOrDefault()?.Profile ?? end.Profile;
            var why = beside > Side(tolerance) ? Reason.Side
                : toEnd < 0 ? Reason.BeyondRun
                : Reach(end, along, room, profile, tolerance) is var reach && reach != Reason.None ? reach
                : free && toEnd <= Over(tolerance, end, profile) + Rounding ? Reason.BeyondRun // the two ends meet: an elbow, not a tee
                : toEnd < MaxSide ? Reason.NearRunEnd
                : Compatible(end.System, run.System, end.IsRun);
            return new Contact(end, null, run, at, Math.Max(beside, Math.Max(Math.Abs(along), -toEnd)), why) { Beside = beside, ToRunEnd = toEnd };
        }

        /// <summary>
        /// Whether the end gets to a place <paramref name="along"/> ahead of it (negative: behind it, so the run is cut). A place behind the
        /// whole run is for its other end: between two elbows a duct is often shorter than what may be cut off it.
        /// </summary>
        private static Reason Reach(MepEnd end, double along, double room, MepProfile other, double tolerance)
        {
            if (!end.IsRun)
            {
                return along > MepJoint.Touch ? Reason.None : Reason.NoRoom;
            }

            return along > tolerance + Rounding ? Reason.Short : -along >= room - Rounding ? Reason.SameWay : -along > Over(tolerance, end, other) + Rounding ? Reason.Long : Reason.None;
        }

        /// <summary>
        /// Two parallel ends that look into each other: a transition can lead from one to the other although their axes are apart (flat on top or
        /// at the bottom, or from the side of a unit). Which family can is for Revit to say.
        /// </summary>
        private static bool Overlap(MepEnd a, MepEnd b, double side) =>
            side < (Math.Max(a.Profile.Width, a.Profile.Height) + Math.Max(b.Profile.Width, b.Profile.Height)) / 2;

        private static double Side(double tolerance) => Math.Min(tolerance, MaxSide) + Rounding;

        /// <summary>How much of a run may be cut off: runs are often drawn up to the far side of the other one, but a longer piece was meant to stay.</summary>
        private static double Over(double tolerance, MepEnd end, MepProfile other) =>
            Math.Min(tolerance, Math.Max(MaxSide, Math.Max(Math.Max(end.Profile.Width, end.Profile.Height), Math.Max(other.Width, other.Height)) / 2));

        /// <summary>
        /// The system tells which connector of equipment is meant. Two runs are joined whatever their systems (a vent goes into a drain); the
        /// plan has a note about it.
        /// </summary>
        private static Reason Compatible(string? a, string? b, bool runs) => runs || a == null || b == null || a == b ? Reason.None : Reason.Systems;

        /// <summary>The nearest points of two lines that are not parallel, as distances along their directions (length 1).</summary>
        private static void Nearest(Vec p, Vec along, Vec q, Vec other, out double onFirst, out double onSecond)
        {
            var between = p - q;
            var c = along.Dot(other);
            var (d, e) = (along.Dot(between), other.Dot(between));
            onFirst = ((c * e) - d) / (1 - (c * c));
            onSecond = (e - (c * d)) / (1 - (c * c));
        }

        /// <summary>Two runs that cross in the middle of both: only for two that were named, or every clash in a list would become a cross.</summary>
        private static MepJoint? Crossing(MepPart a, MepPart b)
        {
            if (!a.IsRun || !b.IsRun || a.Domain != b.Domain )
            {
                return null;
            }

            var (alongA, alongB) = ((a.End - a.Start).Unit, (b.End - b.Start).Unit);
            var angle = alongA.AngleTo(alongB);
            if (angle < InLine || angle > 180 - InLine)
            {
                return null;
            }

            Nearest(a.Start, alongA, b.Start, alongB, out var onA, out var onB);
            var at = a.Start + (alongA * onA);

            // A run that goes a little beyond the other one was meant to end there: a tee, and the message about its end says so.
            bool Inside(double s, MepPart run) => new[] { (run.Start, s), (run.End, run.Start.To(run.End) - s) }
                .All(e => e.Item2 > (run.Free.Any(f => f.At.To(e.Item1) < MepJoint.Touch) ? WorthTelling : MaxSide));
            return Inside(onA, a) && Inside(onB, b) && at.To(b.Start + (alongB * onB)) < MepJoint.Touch
                ? new MepJoint(MepFitting.Cross, at, new List<MepEnd>(), new[] { a.Id, b.Id }, Acute(angle))
                : null;
        }

        private static double Acute(double angle) => Math.Min(angle, 180 - angle);

        // ---- which ends belong to one joint ----

        /// <summary>Gathers the contacts that have one place in common. The nearest go first, so each end is joined to what is next to it.</summary>
        private static List<Place> Places(List<Contact> contacts)
        {
            var places = new List<Place>();
            var fixedPairs = new HashSet<(long, long)>();
            Place? Of(MepEnd end) => places.FirstOrDefault(p => p.Ends.Contains(end));

            // Both ends of a run never meet at one place, and an end does not break its own run.
            bool Twice(IEnumerable<MepEnd> ends, IEnumerable<MepPart?> runs) =>
                ends.Distinct().GroupBy(e => e.Element).Any(g => g.Count() > 1 || runs.Any(r => r?.Id == g.Key));

            foreach (var contact in contacts.Where(c => c.Why == Reason.None).OrderBy(c => c.Offset ? 2 : c.InLine ? 1 : 0).ThenBy(c => c.Way))
            {
                var (a, b) = (Of(contact.A), contact.B == null ? null : Of(contact.B));
                if (contact.InLine && (a != null || b != null))
                {
                    continue; // both are ends of one tee or cross already, or one of them has a nearer partner
                }

                // Of equipment only the nearest connector goes to a run, not every one that looks at it.
                var pair = contact.A.IsRun && contact.B?.IsRun != false ? default((long, long)?)
                    : !contact.A.IsRun ? (contact.A.Element, contact.B?.Element ?? contact.Run!.Id) : (contact.B!.Element, contact.A.Element);
                if (pair != null && !fixedPairs.Add(pair.Value))
                {
                    continue;
                }

                // One place has one run that goes through it, the nearest.
                bool Near(Place? p) => p == null || (p.At.To(contact.At) <= OnePlace && (p.Run == null || contact.Run == null || p.Run == contact.Run));
                if (!Near(a) || !Near(b) || (a?.Run != null && b?.Run != null && a.Run != b.Run))
                {
                    continue;
                }

                var place = a ?? b ?? places.FirstOrDefault(p => contact.Run != null && p.Run == contact.Run && Near(p));
                var together = new[] { place, b }.Where(p => p != null).ToList();
                if (Twice(together.SelectMany(p => p!.Ends).Concat(new[] { contact.A, contact.B }.Where(e => e != null).Select(e => e!)), together.Select(p => p!.Run).Concat(new[] { contact.Run })))
                {
                    continue;
                }

                if (place == null)
                {
                    places.Add(place = new Place(contact.At));
                }
                else if (a != null && b != null && a != b)
                {
                    a.Take(b);
                    places.Remove(b);
                }

                place.Take(contact);
            }

            return places;
        }

        /// <summary>The fitting for the ends and runs of one place; none and a problem when no fitting has this form.</summary>
        private static List<MepJoint> Choose(Place place, string? junction, MepUnits units, bool nominal, out string? problem)
        {
            problem = null;
            var ends = place.Ends;
            var run = place.Run;
            var through = run == null ? new List<long>() : new List<long> { run.Id };
            MepJoint One(string fitting, IReadOnlyList<MepEnd> order, double angle) => new MepJoint(fitting, place.At, order, through, angle);
            var lines = Lines(ends);

            if (run != null)
            {
                var axis = (run.End - run.Start).Unit;
                var tap = junction == null ? run.PrefersTap : junction == MepFitting.Takeoff;
                if (ends.Count == 1 || (ends.Count == 2 && tap))
                {
                    return ends.Select(e => One(tap ? MepFitting.Takeoff : MepFitting.Tee, new[] { e }, Acute(e.Out.AngleTo(axis)))).ToList();
                }

                if (ends.Count == 2 && lines.Count == 1)
                {
                    return new List<MepJoint> { One(MepFitting.Cross, ends, Acute(ends[0].Out.AngleTo(axis))) };
                }
            }
            else
            {
                switch (ends.Count)
                {
                    case 2 when lines.Count == 1:
                        var (a, b) = ends[0].IsRun ? (ends[0], ends[1]) : (ends[1], ends[0]);
                        if (place.Apart > 0)
                        {
                            return new List<MepJoint> { new MepJoint(MepFitting.Transition, (a.At + b.At) * 0.5, new[] { a, b }, through, 0, place.Apart) };
                        }

                        var one = a.Profile.Fits(b.Profile) || (nominal && !b.IsRun && MepNominal.IsPair(a.Profile, b.Profile));
                        var fitting = !one ? MepFitting.Transition : a.IsRun && b.IsRun ? MepFitting.Union : MepFitting.Direct;
                        return new List<MepJoint> { One(fitting, new[] { a, b }, 0) };
                    case 2:
                        return new List<MepJoint> { One(MepFitting.Elbow, ends, ends[0].Out.AngleTo(-ends[1].Out)) };
                    case 3 when lines.Count == 1:
                        var branch = ends.Single(e => e != lines[0].A && e != lines[0].B);
                        return new List<MepJoint> { One(MepFitting.Tee, new[] { lines[0].A, lines[0].B, branch }, Acute(branch.Out.AngleTo(lines[0].A.Out))) };
                    case 4 when lines.Count == 2:
                        var main = lines.OrderByDescending(l => Math.Max(l.A.Profile.Width, l.B.Profile.Width)).ToList();
                        return new List<MepJoint> { One(MepFitting.Cross, new[] { main[0].A, main[0].B, main[1].A, main[1].B }, Acute(main[0].A.Out.AngleTo(main[1].A.Out))) };
                }
            }

            var who = string.Join(", ", through.Concat(ends.Select(e => e.Element)).Distinct());
            problem = "no fitting has the form of what meets at " + units.Point(place.At) + " (" + who + "): "
                + (run != null ? (ends.Count == 2 ? "the two branches do not face each other. Let them meet the run at different places." : ends.Count + " ends meet one run there; two is the most.")
                    : ends.Count == 3 ? "a tee needs two of the three ends in line, facing each other."
                    : ends.Count == 4 ? "a cross needs two straight lines of two ends each."
                    : ends.Count + " ends; four is the most.");
            return new List<MepJoint>();
        }

        /// <summary>The pairs of ends that face each other in one line. An end is in one pair at most.</summary>
        private static List<(MepEnd A, MepEnd B)> Lines(List<MepEnd> ends)
        {
            var lines = new List<(MepEnd A, MepEnd B)>();
            for (var i = 0; i < ends.Count; i++)
            {
                for (var j = i + 1; j < ends.Count; j++)
                {
                    if (ends[i].Out.AngleTo(-ends[j].Out) < InLine && !lines.Any(l => l.A == ends[i] || l.B == ends[i] || l.A == ends[j] || l.B == ends[j]))
                    {
                        lines.Add((ends[i], ends[j]));
                    }
                }
            }

            return lines;
        }

        // ---- why ends stay open ----

        private static void Explain(MepPlan plan, IReadOnlyList<MepPart> parts, List<Contact> contacts, double tolerance, MepUnits units)
        {
            if (parts.Count == 2)
            {
                if (plan.Joints.Count + plan.Problems.Count == 0)
                {
                    var nearest = contacts.OrderBy(c => c.Why == Reason.Systems ? 0 : 1).ThenBy(c => c.Way).FirstOrDefault();
                    plan.Problems.Add(nearest != null ? Text(nearest, tolerance, units) : NothingToJoin(parts));
                }

                return;
            }

            var joined = new HashSet<MepEnd>(plan.Joints.SelectMany(j => j.Ends));
            var told = new HashSet<Contact>();
            foreach (var end in parts.SelectMany(p => p.Free).Where(e => e.IsRun && !joined.Contains(e)))
            {
                var nearest = contacts.Where(c => (c.A == end || c.B == end) && c.Missed && c.Way <= WorthTelling
                    && (c.B == null || !joined.Contains(c.A == end ? c.B : c.A))).OrderBy(c => c.Way).FirstOrDefault();
                if (nearest != null && told.Add(nearest))
                {
                    plan.Problems.Add(Text(nearest, tolerance, units));
                }
            }
        }

        private static void NoteSystems(MepPlan plan, IReadOnlyList<MepPart> parts)
        {
            foreach (var joint in plan.Joints)
            {
                var systems = parts.Where(p => p.System != null && joint.Elements.Contains(p.Id)).GroupBy(p => p.System).ToList();
                if (systems.Count > 1)
                {
                    plan.Notes.Add("joined runs of different systems: " + string.Join(" and ", systems.Select(s => string.Join(", ", s.Select(p => p.Id)) + " (" + s.Key + ")")) + ": check that this was meant.");
                }
            }
        }

        private static string NothingToJoin(IReadOnlyList<MepPart> parts)
        {
            var closed = parts.Where(p => p.Free.Count == 0).Select(p => p.Id).ToList();
            return closed.Count > 0
                ? string.Join(" and ", closed) + (closed.Count == 1 ? " has" : " have") + " no free end: everything is connected already, and no free end of the other one meets its middle."
                : parts[0].Id + " and " + parts[1].Id + " do not meet.";
        }

        private static string Text(Contact c, double tolerance, MepUnits units)
        {
            var (a, b) = (c.A.Element, c.B?.Element ?? c.Run!.Id);
            var at = units.Point(c.At);
            switch (c.Why)
            {
                case Reason.SameWay:
                    return "the ends of " + a + " and " + b + " look the same way; to be joined they must face each other or their axes must cross.";
                case Reason.Parallel:
                    return a + " and " + b + " are parallel, " + units.Num(c.Beside) + " apart; tolerance is " + units.Num(tolerance) + ". "
                        + (c.A.IsRun && c.B!.IsRun && Overlap(c.A, c.B, c.Beside) ? "With a 'tolerance' of " + units.Num(c.Way) + " an offset transition is tried. Or draw" : "Draw") + Bridge(c.A, c.B!, units);
                case Reason.Side:
                    return "the axes of " + a + " and " + b + " miss each other by " + units.Num(c.Beside) + " near " + at + "; at most " + units.Num(Side(tolerance)) + " is closed. Move one of them with model_transform_elements.";
                case Reason.Short:
                    var shortEnd = Farthest(c);
                    return "the end of " + shortEnd.Element + " at " + units.Point(shortEnd.At) + " is " + units.Num(shortEnd.At.To(c.InLine ? Other(c, shortEnd).At : c.At)) + " short of "
                        + (shortEnd.Element == a ? b : a) + "; tolerance is " + units.Num(tolerance) + ". Pass a larger 'tolerance' to lengthen it.";
                case Reason.Long:
                    var longEnd = Farthest(c);
                    return "the end of " + longEnd.Element + " goes " + units.Num(longEnd.At.To(c.InLine ? Other(c, longEnd).At : c.At)) + " beyond the place where it meets " + (longEnd.Element == a ? b : a) + ", " + at + ". Draw it to that place.";
                case Reason.BeyondRun:
                    return a + " would meet the axis of " + b + " at " + at + ", beyond the end of " + b + ".";
                case Reason.NearRunEnd:
                    return a + " meets " + b + " at " + at + ", " + units.Num(c.ToRunEnd) + " from an end that is connected already: there is no room for a fitting.";
                case Reason.NoRoom:
                    var still = c.A.IsRun ? c.B! : c.A;
                    return "the connector of " + still.Element + " at " + units.Point(still.At) + " looks along " + Direction(still.Out) + ": let the run end there in this line, or cross it farther ahead.";
                case Reason.NoneMoves:
                    return a + " and " + b + " have connectors that cannot move, at " + units.Point(c.A.At) + " and " + units.Point(c.B!.At) + ". Draw a run between them with element [" + a + ", " + b + "].";
                default:
                    return a + " belongs to a system " + c.A.System + " and " + b + " to " + (c.B == null ? c.Run!.System : c.B.System) + ": Revit joins connectors of one system only.";
            }
        }

        /// <summary>The end of a sentence that starts with "Draw": what joins two parallel ends when no fitting does.</summary>
        internal static string Bridge(MepEnd a, MepEnd b, MepUnits units) =>
            " a short run of the same kind between the ends, points [" + units.Point(a.At) + ", " + units.Point(b.At) + "], element [" + a.Element + ", " + b.Element + "]; it gets two elbows.";

        private static MepEnd Other(Contact c, MepEnd end) => c.A == end ? c.B! : c.A;

        /// <summary>The end that has the longest way to the place of the contact; of equipment none has to go anywhere.</summary>
        private static MepEnd Farthest(Contact c) => new[] { c.A, c.B }.Where(e => e != null && e.IsRun).Select(e => e!).OrderByDescending(e => e.At.To(c.At)).First();

        /// <summary>A direction for a message: "[0, 0, 1]".</summary>
        internal static string Direction(Vec v) =>
            "[" + string.Join(", ", Numbers(v).Select(n => ((double)n!).ToString(System.Globalization.CultureInfo.InvariantCulture))) + "]";

        internal static List<object?> Numbers(Vec v) => new[] { v.X, v.Y, v.Z }.Select(d => (object?)(Math.Round(d, 3) + 0.0)).ToList();

        /// <summary>Where an end comes near another end or the middle of a run, and why the two cannot be joined there.</summary>
        private sealed class Contact
        {
            public Contact(MepEnd a, MepEnd? b, MepPart? run, Vec at, double way, Reason why)
            {
                A = a;
                B = b;
                Run = run;
                At = at;
                Way = way;
                Why = why;
            }

            public MepEnd A { get; }

            public MepEnd? B { get; }

            public MepPart? Run { get; }

            public Vec At { get; }

            /// <summary>The farthest that something has to go to close it.</summary>
            public double Way { get; }

            public Reason Why { get; }

            public double Beside { get; set; }

            public double ToRunEnd { get; set; }

            public bool InLine { get; set; }

            /// <summary>In line, but with parallel axes that stay apart.</summary>
            public bool Offset { get; set; }

            /// <summary>True for a near miss; in a longer list the other reasons are true of most elements and say nothing.</summary>
            public bool Missed => Why is Reason.Systems or Reason.Parallel or Reason.Side or Reason.Short or Reason.Long or Reason.NearRunEnd;
        }

        private sealed class Place
        {
            private bool _onAxis; // of a run that goes through, or of a connector that cannot move

            public Place(Vec at) => At = at;

            public Vec At { get; private set; }

            public List<MepEnd> Ends { get; } = new List<MepEnd>();

            /// <summary>How far the axes of two parallel ends are apart that stay where they are.</summary>
            public double Apart { get; private set; }

            /// <summary>The run in the middle of which this place is.</summary>
            public MepPart? Run { get; private set; }

            public void Take(Contact contact)
            {
                var onAxis = contact.Run != null || !contact.A.IsRun || contact.B?.IsRun == false;
                if (onAxis && !_onAxis)
                {
                    At = contact.At;
                    _onAxis = true;
                }

                Apart = contact.Offset ? contact.Beside : Apart;
                Add(new[] { contact.A, contact.B }.Where(e => e != null).Select(e => e!), contact.Run);
            }

            public void Take(Place other)
            {
                if (other._onAxis && !_onAxis)
                {
                    At = other.At;
                    _onAxis = true;
                }

                Add(other.Ends, other.Run);
            }

            private void Add(IEnumerable<MepEnd> ends, MepPart? run)
            {
                Ends.AddRange(ends.Where(e => !Ends.Contains(e)).ToList());
                Run ??= run;
            }
        }
    }
}
