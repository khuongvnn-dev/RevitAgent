namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using static MepElements;

    /// <summary>
    /// What a call knows about the flow in the networks it changes. The one file of the Bridge that may name a value which Revit calculates for
    /// a network (a test looks for them in all others): asked for one inside a transaction, after the network has changed, Revit 2024 can wait
    /// for its own calculation for ever, and everything that is not saved is lost. So it is read before the first change, or not at all.
    /// </summary>
    internal sealed class MepFlowReader
    {
        private const int MostElements = 5000;

        /// <summary>
        /// Whether the direction that Revit calculated is read too, once for the runs of a call and before it changes anything. Off until such a
        /// read has proved safe in Revit; everything else here is what families and connections say, which needs no calculation.
        /// </summary>
        private static readonly bool ReadsCalculatedDirection = false;

        private static readonly string[] Joining = { "fitting", "pipe", "duct" };

        private static readonly BuiltInCategory[] Terminals = { BuiltInCategory.OST_DuctTerminal, BuiltInCategory.OST_Sprinklers, BuiltInCategory.OST_PlumbingFixtures };

        /// <summary>The parameters that are results of the calculation, not what somebody has set.</summary>
        private static readonly HashSet<BuiltInParameter> Results = new HashSet<BuiltInParameter>
        {
            BuiltInParameter.RBS_PIPE_FLOW_PARAM, BuiltInParameter.RBS_PIPE_VELOCITY_PARAM, BuiltInParameter.RBS_PIPE_PRESSUREDROP_PARAM, BuiltInParameter.RBS_PIPE_FRICTION_PARAM,
            BuiltInParameter.RBS_PIPE_REYNOLDS_NUMBER_PARAM, BuiltInParameter.RBS_PIPE_FLOW_STATE_PARAM, BuiltInParameter.RBS_PIPE_FIXTURE_UNITS_PARAM,
            BuiltInParameter.RBS_PIPE_STATIC_PRESSURE, BuiltInParameter.RBS_DUCT_FLOW_PARAM, BuiltInParameter.RBS_DUCT_PRESSURE_DROP, BuiltInParameter.RBS_DUCT_STATIC_PRESSURE,
            BuiltInParameter.RBS_VELOCITY, BuiltInParameter.RBS_VELOCITY_PRESSURE, BuiltInParameter.RBS_PRESSURE_DROP, BuiltInParameter.RBS_FRICTION, BuiltInParameter.RBS_REYNOLDSNUMBER_PARAM,
            BuiltInParameter.RBS_LOSS_COEFFICIENT, BuiltInParameter.RBS_MAX_FLOW, BuiltInParameter.RBS_MIN_FLOW,
#if !REVIT2024_OR_GREATER
            BuiltInParameter.RBS_PIPE_FRICTION_FACTOR_PARAM,
#endif
        };

        private readonly Dictionary<(long Element, int Connector), MepRole> _roles = new Dictionary<(long Element, int Connector), MepRole>();
        private readonly Dictionary<long, Vec> _directions = new Dictionary<long, Vec>();

        private MepFlowReader()
        {
        }

        /// <summary>
        /// Whether reading the parameter now could wait for Revit's calculation: a result, asked for while a transaction is open. Such a value is
        /// left out; it would be the one from before the change at best.
        /// </summary>
        public static bool MustWait(Parameter p) => p.Definition is InternalDefinition { BuiltInParameter: var name } && Results.Contains(name) && p.Element?.Document.IsModifiable == true;

        /// <summary>Reads what the equipment and terminals on the networks of the items do, before the call changes anything. An item with 'toward' needs none of it.</summary>
        public static MepFlowReader Before(ToolContext ctx, Document doc, IEnumerable<object?> items)
        {
            var reader = new MepFlowReader();
            var named = items.OfType<WireObject>().Where(i => i["toward"] == null && Joining.Contains(WireValues.AsString(i["kind"])?.Trim().ToLowerInvariant())).SelectMany(Named).Distinct().ToList();
            if (named.Count == 0 || doc.IsModifiable)
            {
                return reader;
            }

            var watch = Stopwatch.StartNew();
            try
            {
                var looked = reader.ReadRoles(doc, named);
                if (ReadsCalculatedDirection)
                {
                    reader.ReadDirections(doc, named);
                }

                ctx.Runtime.Log?.Info("flow: " + looked + " elements looked at before the change, " + reader._roles.Count + " connectors of equipment and terminals, " + reader._directions.Count + " calculated directions, " + watch.ElapsedMilliseconds + " ms");
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                ctx.Runtime.Log?.Error("flow", ex); // a tee whose side stays open gets a note, nothing else depends on it
            }

            return reader;
        }

        /// <summary>The side of the main (0 or 1) to which the branch of a tee bends by what is connected now; see <see cref="MepFlow"/>. Reads connections only.</summary>
        /// <param name="members">The two runs of the main and the branch, each with the place of its end at the tee.</param>
        public int? Side(Document doc, IReadOnlyList<(ElementId Id, XYZ At)> members)
        {
            if (_roles.Count == 0 || members.Count != 3)
            {
                return null;
            }

            var ends = members.Select(m => (Ids.Of(m.Id), V(m.At))).ToList();
            var (classification, name) = SystemOf(doc.GetElement(members[0].Id));
            return MepFlow.Side(
                id => doc.GetElement(Ids.Make(id)) is { } e && Passes(e) ? Joints(e).SelectMany(Links).ToList() : null,
                (id, connector) => _roles.TryGetValue((id, connector), out var role) ? role : MepRole.Unknown,
                MepFlow.Supplies(classification, name),
                ends[0],
                ends[1],
                ends[2]);
        }

        /// <summary>The direction of the flow in a run as Revit had calculated it before the call; null when it was not read.</summary>
        public Vec? Direction(long run) => _directions.TryGetValue(run, out var way) ? way : default(Vec?);

        private static IEnumerable<long> Named(WireObject item)
        {
            try
            {
                return new ToolArgs(item).IdList("element");
            }
            catch (BridgeToolException)
            {
                return new long[0]; // the handler of the item says what is wrong with it
            }
        }

        private int ReadRoles(Document doc, IEnumerable<long> from)
        {
            var next = new Queue<long>(from);
            var seen = new HashSet<long>(next);
            var looked = 0;
            for (; next.Count > 0 && looked < MostElements; looked++)
            {
                if (!(doc.GetElement(Ids.Make(next.Dequeue())) is { } e))
                {
                    continue;
                }

                if (Passes(e))
                {
                    foreach (var link in Joints(e).SelectMany(Links).Where(l => l.To is { } to && seen.Add(to)))
                    {
                        next.Enqueue(link.To!.Value);
                    }

                    continue;
                }

                var isTerminal = e.Category is { } category && Terminals.Any(t => Ids.Of(category.Id) == (long)t);
                foreach (var c in Joints(e))
                {
                    var system = c.MEPSystem;
                    var classification = MepElements.SystemOf(c) ?? (doc.GetElement(system?.GetTypeId() ?? ElementId.InvalidElementId) as MEPSystemType)?.SystemClassification.ToString();
                    _roles[(Ids.Of(e.Id), c.Id)] = MepFlow.Role(Assigned(c), system?.BaseEquipment?.Id == e.Id, isTerminal, MepFlow.Supplies(classification));
                }
            }

            return looked;
        }

        private void ReadDirections(Document doc, IEnumerable<long> runs)
        {
            foreach (var run in runs.Select(id => doc.GetElement(Ids.Make(id))).Where(IsRun))
            {
                try
                {
                    var ends = Ends(run);
                    var (into, outOf) = (ends.FirstOrDefault(c => c.Direction == FlowDirectionType.In), ends.FirstOrDefault(c => c.Direction == FlowDirectionType.Out));
                    if (into != null && outOf != null)
                    {
                        _directions[Ids.Of(run.Id)] = V(outOf.Origin - into.Origin);
                    }
                }
                catch (Autodesk.Revit.Exceptions.InvalidOperationException)
                {
                    // a tray or conduit, or a system without a calculation
                }
            }
        }

        /// <summary>What the family says; it is no result of a calculation.</summary>
        private static string? Assigned(Connector c)
        {
            try
            {
                return c.AssignedFlowDirection.ToString();
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                return null;
            }
        }

        /// <summary>Whether the flow only passes the element; else the network ends there.</summary>
        private static bool Passes(Element e) => e is MEPCurve || IsFitting(e);

        /// <summary>The connectors for pipes and ducts, with those of the taps that sit on a run.</summary>
        private static IEnumerable<Connector> Joints(Element e) => ManagerOf(e)?.Connectors.Cast<Connector>().Where(c => c.ConnectorType != ConnectorType.Logical && c.Domain is Domain.DomainHvac or Domain.DomainPiping) ?? new Connector[0];

        private static IEnumerable<MepLink> Links(Connector c)
        {
            var joined = c.IsConnected ? c.AllRefs.Cast<Connector>().Where(r => r.ConnectorType != ConnectorType.Logical && r.Owner.Id != c.Owner.Id).Select(r => new MepLink(V(c.Origin), Ids.Of(r.Owner.Id), r.Id)).ToList() : new List<MepLink>();
            return joined.Count > 0 || c.ConnectorType != ConnectorType.End ? joined : new List<MepLink> { new MepLink(V(c.Origin)) };
        }

        private static (string? Classification, string Name) SystemOf(Element run) =>
            (run.get_Parameter(BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM) ?? run.get_Parameter(BuiltInParameter.RBS_DUCT_SYSTEM_TYPE_PARAM))?.AsElementId() is { } id && run.Document.GetElement(id) is MEPSystemType type
                ? (type.SystemClassification.ToString(), type.Name)
                : (null, string.Empty);
    }
}
