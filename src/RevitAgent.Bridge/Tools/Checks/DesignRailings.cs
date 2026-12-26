namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Railings in the check of a design: along a path, or on the sides of a stair or ramp. Revit says only by the shape of the top rail how high
    /// a railing really is, so that is measured.
    /// </summary>
    internal static class DesignRailings
    {
        private const int Sides = 2;

        /// <summary>The railings that stand on one of the <paramref name="hosts"/>.</summary>
        public static List<Railing> On(Document doc, ICollection<long> hosts) => hosts.Count == 0 ? new List<Railing>()
            : new FilteredElementCollector(doc).OfClass(typeof(Railing)).Cast<Railing>().Where(r => r.HasHost && hosts.Contains(Ids.Of(r.HostId))).OrderBy(r => Ids.Of(r.Id)).ToList();

        /// <summary>
        /// Whether an element is a railing that comes with something in the design: with a stair, which Revit builds with its railings, or on the host
        /// of an item that asks for railings on all its sides.
        /// </summary>
        public static Func<DesignThing, bool> OfHosts(Document doc, IEnumerable<DesignItem> items, IReadOnlyDictionary<long, List<long>> answers)
        {
            var hosts = new HashSet<long>(items.SelectMany(i => i.Kind == CreateRoofStairKinds.Stair ? answers[i.Index] : IsOnSides(i) ? i.Asked.IdList("element") : new List<long>()));
            var railings = new HashSet<long>(On(doc, hosts).Select(r => Ids.Of(r.Id)));
            return t => railings.Contains(t.Id);
        }

        public static bool IsOnSides(DesignItem item) => item.Kind == CreateRailingKind.Kind && item.NotJudged == null && item.Lacks == null && item.Parts.Count == 0;

        /// <summary>Path, height, level and host of the railings that answer together for an item with points.</summary>
        public static void Compare(ReadBack.Case c, DesignItem item, List<Railing> railings, double? topRail)
        {
            var (check, points) = (c.Design!, c.Place.Points!);
            DesignPath.Compare(check, points.Select(ModelSource.Of).ToList(), railings.Select(r => (IReadOnlyList<P3>)DesignThings.PathOf(r)).ToList());
            var hosts = c.Item.IdList("element");
            foreach (var railing in railings)
            {
                if (hosts.Count > 0)
                {
                    var asked = "element " + hosts[0];
                    check.Text("host", asked, !railing.HasHost ? "none" : hosts.Contains(Ids.Of(railing.HostId)) ? asked : "element " + Ids.Of(railing.HostId));
                }
                else
                {
                    item.Gaps.Add("what it names is not in the model", "element_items");
                }

                if (hosts.Count > 0 || railing.HasHost)
                {
                    item.Gaps.Add("its host carries it up and down", "elevation", DesignGaps.Z);
                }
                else if (!c.SetMovesIt)
                {
                    check.Length("base (z)", points[0].Z, DesignThings.HeightOf(railing));
                }

                ReadBack.LevelOf(c, check, railing);
                TopRail(check, item, railing, topRail);
            }
        }

        /// <summary>The railings on both sides of the host of an item without points.</summary>
        public static DesignVerdict OnSides(DesignItem item, Document doc, Comparison check, Func<Railing, bool> isFree, Action<Railing> compare)
        {
            var hosts = item.Asked.IdList("element");
            var railings = On(doc, hosts).Where(isFree).ToList();
            if (railings.Count == 0)
            {
                return new DesignVerdict(DesignReport.Missing) { Because = hosts.Count == 0 ? "what it stands on is not in the model" : "no railing stands on element " + string.Join(", ", hosts) };
            }

            check.Quantity("sides with a railing", Sides, Math.Min(Sides, railings.Count), 0, null); // one side can have several
            item.Gaps.Add("a railing on the sides of its host stands where the host does", "level", "elevation");
            railings.ForEach(compare);
            return DesignVerdict.Of(check, 0, railings.Select(r => Ids.Of(r.Id)));
        }

        /// <summary>The height that a railing type gives its top rail; null when it has none.</summary>
        public static double? HeightOf(ElementType? type) =>
            type is RailingType railing && railing.get_Parameter(BuiltInParameter.RAILING_SYSTEM_HAS_TOP_RAIL)?.AsInteger() != 0 ? railing.TopRailHeight : (double?)null;

        /// <param name="asked">As the item or its type says; null when neither does.</param>
        private static void TopRail(Comparison check, DesignItem item, Railing railing, double? asked)
        {
            if (asked == null || railing.HasHost)
            {
                return; // on a host it goes up and down, so there is no one height
            }

            var top = railing.Document.GetElement(railing.TopRail)?.get_BoundingBox(null)?.Max.Z;
            if (top - DesignThings.HeightOf(railing) is { } measured)
            {
                check.Length("top rail above the path", asked.Value, measured);
            }
            else
            {
                item.Gaps.Add("railing " + Ids.Of(railing.Id) + " has no top rail that could be measured");
            }
        }
    }
}
