namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using static RevitAgent.Bridge.Tools.MepElements;

    /// <summary>
    /// Makes a tee between runs that Revit refuses for their angles: on square copies of them, which are deleted again. What turns the branch of
    /// the family is found by trying and measuring, <see cref="MepSkew"/> says where the tee goes, and the real runs are only made longer or
    /// shorter. Works inside the attempt of its caller, who rolls back when this throws. The log tells every way that was measured.
    /// </summary>
    internal sealed class MepSkewTee
    {
        private const double Degree = Math.PI / 180;

        private readonly Document _doc;
        private readonly MepUnits _units;
        private readonly IBridgeLog? _log;

        public MepSkewTee(Document doc, MepUnits units, IBridgeLog? log)
        {
            _doc = doc;
            _units = units;
            _log = log;
        }

        /// <summary>What the caller should know about the tee.</summary>
        public List<string> Notes { get; } = new List<string>();

        /// <summary>Set when the branch bends to one side and nothing tells which is right: the tee, and the run on that side.</summary>
        public (long Tee, long Run)? Bend { get; private set; }

        /// <param name="members">The two of the main, then the branch, each with its end at the tee.</param>
        /// <param name="at">Where the axes meet.</param>
        /// <param name="part">The type that the tee must have, or null.</param>
        /// <param name="length">Of the copies.</param>
        /// <param name="downstream">The run of the main (0 or 1) to which the flow leaves, or null.</param>
        /// <param name="kinks">Whether a small angle between the tee and a run will do.</param>
        public ElementId Make(IReadOnlyList<(MEPCurve Run, XYZ End)> members, XYZ at, FamilySymbol? part, double length, Func<int?> downstream, bool kinks)
        {
            var runs = members.Select(m => (m.Run, m.End, Far: new[] { 0, 1 }.Select(i => Axis(m.Run).GetEndPoint(i)).OrderByDescending(p => p.DistanceTo(m.End)).First())).ToList();
            var axes = runs.Select(r => new MepAxis(V(r.End), V(r.Far - r.End))).ToList();
            var (tee, connectors) = OnCopies(runs, axes, at, part, length);
            var orders = MepTurn.Ways(connectors.Select(c => Profile(Of(tee, c))).ToList(), runs.Select(r => Profile(EndAt(r.Run, r.End))).ToList());
            var ways = Ways(tee, connectors, axes, V(at), orders);
            var side = ways.Any(w => w.Bends != null) ? MepSkew.Long(axes, downstream) : null;
            var way = MepSkew.Best(ways, w => w.Seat, w => w.Bends == null || side == null || w.Bends == side, kinks);
            Log("the longer side belongs to run " + (side == null ? "?" : Ids.Of(runs[side.Value].Run.Id).ToString(CultureInfo.InvariantCulture)) + (kinks ? ", small angles allowed" : string.Empty)
                + "; taken: " + (way == null ? "none" : "way " + ways.IndexOf(way)));
            if (way == null)
            {
                throw new MepJoiner.NotJoined(ways.Count == 0 ? "it fits nowhere on these axes" : "made square, it stands " + MepUnits.Degrees(ways.Min(w => w.Seat.Kink)) + " degrees off a run, and nothing in its family turns the branch farther");
            }

            if (way.Angle != null && !Set(tee, connectors[2], way.Angle, way.Value))
            {
                throw new MepJoiner.NotJoined("its angle could not be set again");
            }

            _doc.Regenerate();
            Lay(tee, connectors, way);
            Connect(runs, V(at), tee, connectors, way);
            Check(runs, tee, connectors, way);
            Tell(runs, tee, way, side);
            return tee.Id;
        }

        /// <summary>The tee on square copies of the runs, alone again, and the ids of its connectors in the order of the runs.</summary>
        private (FamilyInstance Tee, int[] Connectors) OnCopies(IReadOnlyList<(MEPCurve Run, XYZ End, XYZ Far)> runs, List<MepAxis> axes, XYZ at, FamilySymbol? part, double length)
        {
            var (main, branch) = MepSkew.Copies(axes);
            var away = new[] { main, -main, branch };
            var copies = runs.Select((r, i) => (MEPCurve)_doc.GetElement(MepJoiner.LongCopy(r.Run, r.End, at, P(away[i]), length))).ToList();
            _doc.Regenerate();
            var tee = _doc.Create.NewTeeFitting(EndAt(copies[0], at), EndAt(copies[1], at), EndAt(copies[2], at));
            _doc.Regenerate();
            if (part != null && tee.GetTypeId() != part.Id)
            {
                throw new MepJoiner.NotJoined("Revit did not take it");
            }

            var pairs = copies.Select(copy => Ends(tee).SelectMany(c => c.AllRefs.Cast<Connector>().Where(r => r.Owner.Id == copy.Id).Select(r => (Own: c, Other: r))).FirstOrDefault()).ToList();
            if (pairs.Any(p => p.Own == null))
            {
                throw new MepJoiner.NotJoined("it needs a transition, which only a square tee gets");
            }

            var connectors = pairs.Select(p => p.Own.Id).ToArray();
            pairs.ForEach(p => p.Own.DisconnectFrom(p.Other));
            _doc.Delete(copies.Select(c => c.Id).ToList());
            _doc.Regenerate();
            return tee.IsValidObject ? (tee, connectors) : throw new MepJoiner.NotJoined("Revit deleted it with the copies");
        }

        // ---- what turns the branch ----

        /// <summary>Measures the tee as it is and with every angle of its family that turns the branch, in every way round in which its sizes fit.</summary>
        private List<Way> Ways(FamilyInstance tee, int[] connectors, List<MepAxis> axes, Vec at, IReadOnlyList<int[]> orders)
        {
            var ways = new List<Way>();
            double Measure(MepAngle? angle, double value)
            {
                var now = Now(tee, connectors);
                foreach (var order in orders)
                {
                    var ordered = order.Select(i => now[i]).ToList();
                    if (MepSkew.Seat(ordered, axes, at) is { } seat)
                    {
                        var way = new Way(order, seat, MepSkew.Takes(ordered), angle, value);
                        ways.Add(way);
                        Log("way " + (ways.Count - 1) + ": " + (angle == null ? "as made" : "'" + angle.Name + "' " + MepUnits.Degrees(angle.Value / Degree) + " -> " + Fine(value / Degree)) + (order[0] == 0 ? string.Empty : ", turned round")
                            + "; off the runs " + string.Join("/", seat.Kinks.Select(Fine)) + " degrees; takes " + string.Join("/", way.Takes.Select(_units.Num)));
                    }
                }

                return (now[0].At - now[1].At).AngleTo(now[2].Away);
            }

            var square = Measure(null, 0);
            var off = MepSkew.Off(axes);
            if (off <= 0)
            {
                return ways;
            }

            foreach (var angle in Angles(tee, connectors))
            {
                var turned = false;
                foreach (var value in new[] { angle.Value - (off * Degree), angle.Value + (off * Degree) })
                {
                    using (var trial = ModelEdit.Attempt(_doc))
                    {
                        try
                        {
                            if (Set(tee, connectors[2], angle, value))
                            {
                                _doc.Regenerate();
                                turned |= Math.Abs(Measure(angle, value) - square) > off / 2;
                            }
                        }
                        catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                        {
                            Log("'" + angle.Name + "' does not take " + Fine(value / Degree) + " degrees: " + ModelEdit.Reason(ex));
                        }

                        trial.RollBack();
                    }
                }

                if (turned)
                {
                    break;
                }
            }

            return ways;
        }

        /// <summary>The angles of the tee that can be set: first those that its family gives to a connector, last the one of the connector itself.</summary>
        private List<MepAngle> Angles(FamilyInstance tee, int[] connectors)
        {
            var linked = new HashSet<ElementId>();
            foreach (var c in Ends(tee))
            {
                try
                {
                    if ((c.GetMEPConnectorInfo() as MEPFamilyConnectorInfo)?.GetAssociateFamilyParameterId(new ElementId(BuiltInParameter.CONNECTOR_ANGLE)) is { } id && id != ElementId.InvalidElementId)
                    {
                        linked.Add(id);
                    }
                }
                catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                {
                    Log("connector " + c.Id + " tells no parameter for its angle: " + ModelEdit.Reason(ex));
                }
            }

            var angles = tee.Parameters.Cast<Parameter>().Where(p => !p.IsReadOnly && p.StorageType == StorageType.Double && p.Definition.GetDataType() == SpecTypeId.Angle)
                .OrderByDescending(p => linked.Contains(p.Id)).ThenBy(p => p.Definition.Name, StringComparer.Ordinal).Select(p => new MepAngle(p.Id, p.Definition.Name, p.AsDouble())).ToList();
            try
            {
                angles.Add(new MepAngle(null, "angle of the connector", Of(tee, connectors[2]).Angle));
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                Log("the connector of the branch has no angle: " + ModelEdit.Reason(ex));
            }

            Log("angles of '" + Find.TypeName(tee.Symbol) + "' that can be set: " + string.Join(", ", angles.Select(a => "'" + a.Name + "' " + MepUnits.Degrees(a.Value / Degree) + (a.Id != null && linked.Contains(a.Id) ? " (of a connector)" : string.Empty))));
            return angles;
        }

        private static bool Set(FamilyInstance tee, int branch, MepAngle angle, double value)
        {
            if (angle.Id != null)
            {
                return tee.Parameters.Cast<Parameter>().First(p => p.Id == angle.Id).Set(value);
            }

            Of(tee, branch).Angle = value;
            return true;
        }

        private static Connector Of(FamilyInstance tee, int connector) => Ends(tee).First(c => c.Id == connector);

        private static List<MepAxis> Now(FamilyInstance tee, int[] connectors) => connectors.Select(id => Of(tee, id)).Select(c => new MepAxis(V(c.Origin), V(c.CoordinateSystem.BasisZ))).ToList();

        // ---- into place ----

        private void Lay(FamilyInstance tee, int[] connectors, Way way)
        {
            var first = connectors[way.Order[0]];
            foreach (var (axis, angle) in new[] { way.Seat.Turn, way.Seat.Twist })
            {
                if (Math.Abs(angle) > 1e-7)
                {
                    ElementTransformUtils.RotateElement(_doc, tee.Id, Line.CreateUnbound(Of(tee, first).Origin, P(axis)), angle);
                    _doc.Regenerate();
                }
            }

            ElementTransformUtils.MoveElement(_doc, tee.Id, P(way.Seat.Points[0]) - Of(tee, first).Origin);
            _doc.Regenerate();
            var beside = way.Order.Select((c, i) => MepSkew.Moved(V(Of(tee, connectors[c]).Origin), way.Seat.Points[i])).Max();
            if (beside != null)
            {
                throw new MepJoiner.NotJoined("Revit did not let it be turned into place: a connector is " + _units.Num(beside.Value) + " beside its run");
            }
        }

        private void Connect(IReadOnlyList<(MEPCurve Run, XYZ End, XYZ Far)> runs, Vec at, FamilyInstance tee, int[] connectors, Way way)
        {
            var lengths = runs.Select(r => (V(r.Far) - at).Dot(V(r.Far - r.End).Unit)).ToList();
            var takes = runs.Select((r, i) => (way.Seat.Points[i] - at).Dot(V(r.Far - r.End).Unit)).ToList();
            if (MepFit.Short(MepFitting.Tee, runs.Select(r => Ids.Of(r.Run.Id)).ToList(), lengths, takes, CreateModelKinds.MinLength, _units) is { } tight)
            {
                throw new MepJoiner.NotJoined(tight);
            }

            for (var i = 0; i < runs.Count; i++)
            {
                var (run, _, far) = runs[i];
                var near = P(way.Seat.Points[i]);
                ((LocationCurve)run.Location).Curve = Axis(run).GetEndPoint(0).DistanceTo(far) < Axis(run).GetEndPoint(1).DistanceTo(far) ? Line.CreateBound(far, near) : Line.CreateBound(near, far);
            }

            _doc.Regenerate();
            for (var i = 0; i < runs.Count; i++)
            {
                EndAt(runs[i].Run, P(way.Seat.Points[i])).ConnectTo(Of(tee, connectors[way.Order[i]]));
            }

            _doc.Regenerate();
        }

        /// <summary>Everything is connected, and no run was turned or moved aside for it: Revit may do that when it connects.</summary>
        private void Check(IReadOnlyList<(MEPCurve Run, XYZ End, XYZ Far)> runs, FamilyInstance tee, int[] connectors, Way way)
        {
            for (var i = 0; i < runs.Count; i++)
            {
                var (run, _, far) = runs[i];
                var id = Ids.Of(run.Id);
                if (!JoinedTo(run).Contains(tee.Id) || !Of(tee, connectors[way.Order[i]]).IsConnected)
                {
                    throw new MepJoiner.NotJoined("Revit did not connect run " + id + " to it");
                }

                // Both ends lay on its old axis when they were set.
                var ends = new[] { 0, 1 }.Select(e => V(Axis(run).GetEndPoint(e))).ToList();
                var aside = new[] { V(far), way.Seat.Points[i] }.Select(p => MepSkew.Moved(ends.OrderBy(e => e.To(p)).First(), p)).Max();
                if (aside != null)
                {
                    throw new MepJoiner.NotJoined("Revit moved run " + id + " " + _units.Num(aside.Value) + " when it was connected");
                }
            }

            Log("made " + Ids.Of(tee.Id) + ": all three connected, the runs stayed on their axes");
        }

        private void Tell(IReadOnlyList<(MEPCurve Run, XYZ End, XYZ Far)> runs, FamilyInstance tee, Way way, int? side)
        {
            var id = Ids.Of(tee.Id);
            if (way.Angle != null)
            {
                Notes.Add("Revit makes this tee only square, so it was made square and its '" + way.Angle.Name + "' set to " + MepUnits.Degrees(way.Value / Degree) + " degrees.");
            }

            var kinks = way.Seat.Kinks.Select((k, i) => (Run: Ids.Of(runs[i].Run.Id), Kink: k)).Where(k => k.Kink > MepSkew.Straight).ToList();
            if (kinks.Count > 0)
            {
                Notes.Add("tee " + id + " is connected at a small angle: " + string.Join(", ", kinks.Select(k => MepUnits.Degrees(k.Kink) + " degrees to run " + k.Run)) + ". No run was moved; draw them square to each other if it must be exact.");
            }

            if (way.Bends is not { } bends)
            {
                return;
            }

            if (side == null)
            {
                Bend = (id, Ids.Of(runs[bends].Run.Id));
            }
            else if (bends != side)
            {
                Notes.Add("the longer side of tee " + id + " is at run " + Ids.Of(runs[bends].Run.Id) + ", not at " + Ids.Of(runs[side.Value].Run.Id) + " as it should: its family takes this angle only that way round.");
            }
        }

        private static string Fine(double angle) => Math.Round(angle, 2).ToString(CultureInfo.InvariantCulture);

        private void Log(string text) => _log?.Info("tee at an angle: " + text);

        /// <summary>Something that may turn the branch: a parameter, or without an id the angle of the connector. Radians.</summary>
        private sealed class MepAngle
        {
            public MepAngle(ElementId? id, string name, double value)
            {
                Id = id;
                Name = name;
                Value = value;
            }

            public ElementId? Id { get; }

            public string Name { get; }

            public double Value { get; }
        }

        /// <summary>One way to put the tee in, as it was measured.</summary>
        private sealed class Way
        {
            public Way(int[] order, MepSeat seat, IReadOnlyList<double> takes, MepAngle? angle, double value)
            {
                Order = order;
                Seat = seat;
                Takes = takes;
                Angle = angle;
                Value = value;
            }

            /// <summary>For each run the connector of the tee, as an index.</summary>
            public int[] Order { get; }

            public MepSeat Seat { get; }

            public IReadOnlyList<double> Takes { get; }

            /// <summary>The angle that was set to <see cref="Value"/>; null for the tee as it was made.</summary>
            public MepAngle? Angle { get; }

            public double Value { get; }

            /// <summary>The run of the main at the longer side.</summary>
            public int? Bends => MepFit.Bends(Takes);
        }
    }
}
