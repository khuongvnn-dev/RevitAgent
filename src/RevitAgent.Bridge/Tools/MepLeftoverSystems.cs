namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Mechanical;
    using Autodesk.Revit.DB.Plumbing;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Mep;
    using static RevitAgent.Bridge.Tools.MepElements;

    /// <summary>
    /// Finds the systems that joining two networks leaves behind (<see cref="MepLeftover"/>), and deletes them before the commit when that gives
    /// the taps the system of their network and nothing else in the document belongs to them. What stays is told in the notes. Reads connections and systems, nothing that Revit calculates.
    /// </summary>
    internal static class MepLeftoverSystems
    {
        private const int MostElements = 5000;
        private const double MostSeconds = 10; // for the look through the whole document

        private static readonly string[] Joining = { "fitting", "pipe", "duct", "inline_part", "cap" };

        /// <summary>Inside the transaction, when all items are made. A try that does not help is undone.</summary>
        public static void Clear(Document doc, IReadOnlyList<CreateTools.Made> created)
        {
            Carriers? carriers = null; // read once, and only when the lists of a system itself name nothing
            foreach (var (item, network) in Networks(doc, created).ToList())
            {
                item.Pieces.Taps |= network.Any(c => c.IsTap);
                foreach (var left in MepLeftover.Find(network))
                {
                    if (!(doc.GetElement(Ids.Make(left.System)) is MEPSystem system))
                    {
                        continue;
                    }

                    var kept = Kept(doc, system, left.Elements, network, () => carriers ??= new Carriers(doc, item.Context.Clock));
                    item.Pieces.KeptSystems[left.System] = kept;
                    if (kept != null)
                    {
                        continue; // the note after the commit tells why
                    }

                    var name = system.Name;
                    using (var attempt = ModelEdit.Attempt(doc))
                    {
                        try
                        {
                            doc.Delete(system.Id);
                            doc.Regenerate();
                            if (MepLeftover.IsClean(network, Network(doc, Ids.Make(left.Elements[0]), new HashSet<ElementId>())))
                            {
                                attempt.Commit();
                                item.Notes.Add("deleted system '" + name + "' (id " + left.System + "): after the networks were joined only the tap connection of " + string.Join(", ", left.Elements.Take(10)) + " still belonged to it; now all belong to '" + NameOf(doc, left.Now) + "'.");
                                continue;
                            }
                        }
                        catch (Autodesk.Revit.Exceptions.ApplicationException ex)
                        {
                            item.Context.Runtime.Log?.Error("system " + left.System + " that a joint left behind", ex); // the note after the commit tells it
                        }

                        attempt.RollBack();
                    }
                }
            }
        }

        /// <summary>After the commit: the systems that are left behind all the same.</summary>
        public static IEnumerable<string> Notes(Document doc, IReadOnlyList<CreateTools.Made> created)
        {
            if (!created.Any(m => m.Asked.Pieces.Taps))
            {
                return new string[0];
            }

            try
            {
                return Networks(doc, created).SelectMany(n => MepLeftover.Find(n.Connectors).Select(l => (Left: l, n.Item.Pieces))).GroupBy(l => l.Left.System).Select(g => g.First())
                    .Select(l => MepLeftover.Note(NameOf(doc, l.Left.System), l.Left.System, NameOf(doc, l.Left.Now), l.Left.Elements,
                        l.Pieces.KeptSystems.TryGetValue(l.Left.System, out var kept) ? kept : "it was found only after the elements were saved in the model")).ToList();
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                return new[] { "The elements are made, but their systems could not be read: " + ModelEdit.Reason(ex) };
            }
        }

        /// <summary>
        /// Why a system must stay, or null: anything but the two sides of the taps belongs to it, also in a network that is not connected with
        /// this one, or a person wrote on it. What cannot be read is a reason too.
        /// </summary>
        private static string? Kept(Document doc, MEPSystem system, IReadOnlyList<long> taps, IReadOnlyList<(long Element, long? System, bool IsTap)> network, Func<Carriers> carriers)
        {
            try
            {
                var runs = system switch
                {
                    PipingSystem piping => piping.PipingNetwork,
                    MechanicalSystem mechanical => mechanical.DuctNetwork,
                    _ => null,
                };
                if (runs == null)
                {
                    return "it is no piping or duct system";
                }

                // MEPSystem.Elements has the terminals only: neither the equipment nor the runs.
                var own = system.Elements.Cast<Element>().Concat(runs.Cast<Element>()).Concat(new Element?[] { system.BaseEquipment }).Where(e => e != null).Select(e => Ids.Of(e!.Id));
                var visible = system.GetDependentElements(null).Select(id => doc.GetElement(id)).Where(e => e?.Category != null && !(e is MEPSystem)).Select(e => Ids.Of(e.Id));
                var inside = network.Select(c => c.Element).ToList();
                return MepLeftover.Kept(taps, inside, own.Concat(visible), new long[0])
                    ?? (string.IsNullOrWhiteSpace(system.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString()) ? null : "it has a comment")
                    ?? MepLeftover.Kept(taps, inside, carriers().Of(system), carriers().Named(system.Name), carriers().Whole);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                return "what belongs to it could not be read (" + ModelEdit.Reason(ex).TrimEnd('.') + ")";
            }
        }

        /// <summary>Every connected network that the items made or joined, once, with the first item on it.</summary>
        private static IEnumerable<(CreateItem Item, List<(long Element, long? System, bool IsTap)> Connectors)> Networks(Document doc, IReadOnlyList<CreateTools.Made> created)
        {
            var seen = new HashSet<ElementId>();
            foreach (var made in created.Where(m => Joining.Contains(m.Kind)))
            {
                foreach (var id in made.Ids.Concat(made.Asked.Around))
                {
                    if (!seen.Contains(id) && Passes(doc.GetElement(id)) && Network(doc, id, seen) is { Count: > 0 } network)
                    {
                        yield return (made.Asked, network);
                    }
                }
            }
        }

        /// <summary>The connectors of everything that is connected to an element through runs and fittings; none when that is too much to read.</summary>
        private static List<(long Element, long? System, bool IsTap)> Network(Document doc, ElementId from, HashSet<ElementId> seen)
        {
            var found = new List<(long Element, long? System, bool IsTap)>();
            var next = new Queue<ElementId>(new[] { from });
            seen.Add(from);
            var looked = 0;
            for (; next.Count > 0 && looked < MostElements; looked++)
            {
                var e = doc.GetElement(next.Dequeue());
                foreach (var c in ManagerOf(e)?.Connectors.Cast<Connector>().Where(c => c.ConnectorType != ConnectorType.Logical && c.Domain is Domain.DomainHvac or Domain.DomainPiping) ?? new Connector[0])
                {
                    var others = c.IsConnected ? c.AllRefs.Cast<Connector>().Where(r => r.ConnectorType != ConnectorType.Logical && r.Owner.Id != e.Id).ToList() : new List<Connector>();
                    if (c.ConnectorType != ConnectorType.End && others.Count == 0)
                    {
                        continue;
                    }

                    found.Add((Ids.Of(e.Id), c.MEPSystem is { } system ? Ids.Of(system.Id) : default(long?), c.ConnectorType == ConnectorType.Curve || others.Any(r => r.ConnectorType == ConnectorType.Curve)));
                    foreach (var other in others.Select(r => r.Owner).Where(o => Passes(o) && seen.Add(o.Id)))
                    {
                        next.Enqueue(other.Id);
                    }
                }
            }

            return next.Count > 0 ? new List<(long Element, long? System, bool IsTap)>() : found;
        }

        private static bool Passes(Element? e) => (e is MEPCurve && !(e is InsulationLiningBase)) || IsFitting(e);

        private static string NameOf(Document doc, long id) => doc.GetElement(Ids.Make(id))?.Name ?? id.ToString(System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>Which elements of the whole document belong to which system. Read only when a system could be deleted.</summary>
        private sealed class Carriers
        {
            /// <summary>What a model has most of and what no pipe or duct is connected to. A list of what to leave out, so that no odd category with a connector is missed.</summary>
            private static readonly BuiltInCategory[] Without =
            {
                BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows, BuiltInCategory.OST_CurtainWallPanels, BuiltInCategory.OST_CurtainWallMullions, BuiltInCategory.OST_Columns,
                BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralFoundation, BuiltInCategory.OST_Furniture, BuiltInCategory.OST_FurnitureSystems,
                BuiltInCategory.OST_Planting, BuiltInCategory.OST_Entourage, BuiltInCategory.OST_Parking, BuiltInCategory.OST_TitleBlocks, BuiltInCategory.OST_DetailComponents,
                BuiltInCategory.OST_GenericAnnotation, BuiltInCategory.OST_CableTray, BuiltInCategory.OST_CableTrayFitting, BuiltInCategory.OST_Conduit, BuiltInCategory.OST_ConduitFitting,
            };

            private readonly Dictionary<ElementId, HashSet<long>> _systems = new Dictionary<ElementId, HashSet<long>>();
            private readonly List<(long Run, string Name)> _names = new List<(long Run, string Name)>();

            public Carriers(Document doc, CheckClock call)
            {
                var clock = new CheckClock(MostSeconds);
                var kinds = new ElementMulticlassFilter(new List<Type> { typeof(MEPCurve), typeof(FamilyInstance), typeof(FabricationPart) });
                foreach (var e in new FilteredElementCollector(doc).WherePasses(kinds).WherePasses(new ElementMulticategoryFilter(Without, inverted: true)).WhereElementIsNotElementType())
                {
                    if (clock.IsOver || call.IsOver)
                    {
                        return;
                    }

                    if (e is MEPCurve run)
                    {
                        Add(run.MEPSystem, e); // insulation and lining too, which have no connectors
                        if (e.get_Parameter(BuiltInParameter.RBS_SYSTEM_NAME_PARAM)?.AsString() is { Length: > 0 } name)
                        {
                            _names.Add((Ids.Of(e.Id), name));
                        }
                    }

                    foreach (var c in ManagerOf(e)?.Connectors.Cast<Connector>().Where(c => c.Domain is Domain.DomainHvac or Domain.DomainPiping) ?? new Connector[0])
                    {
                        Add(c.MEPSystem, e);
                    }
                }

                Whole = true;
            }

            /// <summary>Whether the time was enough for all elements; when not, no system may be deleted.</summary>
            public bool Whole { get; }

            public IEnumerable<long> Of(MEPSystem system) => _systems.TryGetValue(system.Id, out var found) ? found : Enumerable.Empty<long>();

            public IEnumerable<long> Named(string system) => _names.Where(n => MepLeftover.HasName(n.Name, system)).Select(n => n.Run);

            private void Add(MEPSystem? system, Element e)
            {
                if (system == null)
                {
                    return;
                }

                if (!_systems.TryGetValue(system.Id, out var found))
                {
                    _systems[system.Id] = found = new HashSet<long>();
                }

                found.Add(Ids.Of(e.Id));
            }
        }
    }
}
