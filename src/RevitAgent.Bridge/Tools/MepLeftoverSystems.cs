namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Mep;
    using static RevitAgent.Bridge.Tools.MepElements;

    /// <summary>
    /// Finds the systems that joining two networks leaves behind (<see cref="MepLeftover"/>), and deletes them before the commit when that gives
    /// the taps the system of their network. What stays is told in the notes. Reads connections and systems, nothing that Revit calculates.
    /// </summary>
    internal static class MepLeftoverSystems
    {
        private const int MostElements = 5000;

        private static readonly string[] Joining = { "fitting", "pipe", "duct", "inline_part", "cap" };

        /// <summary>Inside the transaction, when all items are made. A try that does not help is undone.</summary>
        public static void Clear(Document doc, IReadOnlyList<CreateTools.Made> created)
        {
            foreach (var (item, network) in Networks(doc, created).ToList())
            {
                item.Pieces.Taps |= network.Any(c => c.IsTap);
                foreach (var left in MepLeftover.Find(network))
                {
                    if (!(doc.GetElement(Ids.Make(left.System)) is MEPSystem { BaseEquipment: null } system) || !system.Elements.IsEmpty)
                    {
                        continue; // a terminal or a machine still belongs to it
                    }

                    if (system.GetDependentElements(null).Select(id => doc.GetElement(id)).Any(e => e?.Category != null && !(e is MEPSystem)))
                    {
                        continue; // something that a user can see would go with it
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
                return Networks(doc, created).SelectMany(n => MepLeftover.Find(n.Connectors)).GroupBy(l => l.System).Select(g => g.First())
                    .Select(l => MepLeftover.Note(NameOf(doc, l.System), l.System, NameOf(doc, l.Now), l.Elements)).ToList();
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                return new[] { "The elements are made, but their systems could not be read: " + ModelEdit.Reason(ex) };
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
    }
}
