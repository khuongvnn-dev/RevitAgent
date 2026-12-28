namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The balusters and posts that Revit keeps for its railing types: instances without level, host and body that nobody placed and nobody can
    /// see. <see cref="Placing.IsKeptForARailing"/> decides; a baluster that stands somewhere in the model is not one of them.
    /// </summary>
    internal sealed class RailingParts
    {
        private readonly Document _doc;
        private HashSet<ElementId>? _symbols;
        private HashSet<ElementId>? _children;

        public RailingParts(Document doc) => _doc = doc;

        public bool IsKept(Element e)
        {
            if (!(e is FamilyInstance { Host: null, SuperComponent: null } f) || LevelReader.LevelOf(f) != null)
            {
                return false;
            }

            Read();
            return Placing.IsKeptForARailing(
                ofRailing: _symbols!.Contains(f.GetTypeId()) || CheckRun.Is(f, BuiltInCategory.OST_StairsRailingBaluster),
                child: _children!.Contains(f.Id),
                invisible: f.Invisible,
                hasBody: () => f.get_BoundingBox(null) != null && HostSolids.Solids(f).Count > 0);
        }

        private void Read()
        {
            if (_symbols != null)
            {
                return;
            }

            (_symbols, _children) = (new HashSet<ElementId>(), new HashSet<ElementId>());
            var instances = new ElementClassFilter(typeof(FamilyInstance));
            foreach (var type in new FilteredElementCollector(_doc).OfClass(typeof(RailingType)).Cast<RailingType>())
            {
                try
                {
                    _children.UnionWith(type.GetDependentElements(instances));
                    var (balusters, posts) = (type.BalusterPlacement.BalusterPattern, type.BalusterPlacement.PostPattern);
                    _symbols.UnionWith(Enumerable.Range(0, balusters.GetBalusterCount()).Select(i => balusters.GetBaluster(i).BalusterFamilyId));
                    _symbols.UnionWith(new[] { posts.StartPost, posts.CornerPost, posts.EndPost }.Select(p => p.BalusterFamilyId));
                    _symbols.Add(type.BalusterPlacement.BalusterPerTreadFamilyId);
                }
                catch (RevitException)
                {
                    // a type without balusters; what belongs to it is still known by its category
                }
            }

            _symbols.Remove(ElementId.InvalidElementId);
        }
    }
}
