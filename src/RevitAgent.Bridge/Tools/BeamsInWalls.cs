namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Which beams lie in which walls, by their bodies as they are now. Revit does not join every beam to the wall around it, and then both have a body in
    /// the same place. One object for one look at the model: each body is read once.
    /// </summary>
    internal sealed class BeamsInWalls
    {
        private readonly Document _doc;
        private readonly Dictionary<ElementId, List<Solid>> _bodies = new Dictionary<ElementId, List<Solid>>();
        private readonly HashSet<string> _unread = new HashSet<string>();

        public BeamsInWalls(Document doc) => _doc = doc;

        /// <summary>The note about pairs whose bodies Revit could not compare; null when there are none.</summary>
        public string? Unread => _unread.Count == 0 ? null : "Revit could not compare the bodies of " + string.Join(", ", _unread.Take(5)) + (_unread.Count > 5 ? " (+" + (_unread.Count - 5) + " more)" : string.Empty) + ", so whether one lies in the other is not known.";

        /// <summary>The walls that a beam lies in, or the beams that lie in a wall, joined or not, with the volume that both hold.</summary>
        public IEnumerable<(ElementId Id, double Volume)> Around(Element e)
        {
            if (!(e.get_BoundingBox(null) is { } box))
            {
                yield break;
            }

            var others = new FilteredElementCollector(_doc).OfCategory(e is Wall ? BuiltInCategory.OST_StructuralFraming : BuiltInCategory.OST_Walls).WhereElementIsNotElementType()
                .WherePasses(new BoundingBoxIntersectsFilter(new Outline(box.Min, box.Max))).Where(o => (o is Wall || JoinOrders.IsBeam(o)) && JoinOrders.HasBody(o)).ToList();
            foreach (var other in others)
            {
                if (Common(e, other) is { } volume && volume > JoinOrder.Shared)
                {
                    yield return (other.Id, volume);
                }
            }
        }

        private double? Common(Element a, Element b)
        {
            try
            {
                return Body(a).Sum(p => Body(b).Sum(q => BooleanOperationsUtils.ExecuteBooleanOperation(p, q, BooleanOperationsType.Intersect)?.Volume ?? 0));
            }
            catch (RevitException)
            {
                _unread.Add(Ids.Of(a.Id) < Ids.Of(b.Id) ? Ids.Of(a.Id) + " with " + Ids.Of(b.Id) : Ids.Of(b.Id) + " with " + Ids.Of(a.Id));
                return null;
            }
        }

        private List<Solid> Body(Element e)
        {
            if (!_bodies.TryGetValue(e.Id, out var body))
            {
                _bodies[e.Id] = body = HostSolids.Solids(e);
            }

            return body;
        }
    }
}
