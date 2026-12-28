namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Mep;

    /// <summary>
    /// The fittings that stand first in the types of pipes and ducts for the moment, so that Revit takes them. Revit computes every run of
    /// a type again when its rules change, half a second each time in a model with a thousand pipes; so a fitting stays first for all joints
    /// of a call that want it, and the types get their own rules back when another one is wanted or the call ends.
    /// </summary>
    internal sealed class MepFront
    {
        private readonly Dictionary<(long Type, string Group), (ElementId Part, Action GiveBack, Func<MepRoutingWord, double, List<FamilySymbol>> Own)> _first =
            new Dictionary<(long Type, string Group), (ElementId Part, Action GiveBack, Func<MepRoutingWord, double, List<FamilySymbol>> Own)>();

        /// <summary>What the own rules of a type have for a joint of this size, also while another fitting stands before them.</summary>
        public List<FamilySymbol> Choices(MEPCurveType type, MepRoutingWord word, string group, double size) =>
            (_first.TryGetValue((Ids.Of(type.Id), group), out var now) ? now.Own : MepCatalog.Written(type, group))(word, size);

        /// <summary>Puts a fitting first in these types. Not inside a sub-transaction that may be rolled back: this object would not know.</summary>
        public void Put(Document doc, IReadOnlyList<MEPCurveType> types, MepRoutingWord word, string group, FamilySymbol part)
        {
            foreach (var type in types)
            {
                var key = (Ids.Of(type.Id), group);
                if (_first.TryGetValue(key, out var now) && now.Part == part.Id)
                {
                    continue;
                }

                GiveBack(k => k == key);
                using (var attempt = ModelEdit.Attempt(doc))
                {
                    if (!part.IsActive)
                    {
                        part.Activate();
                    }

                    var own = MepCatalog.Written(type, group);
                    var giveBack = MepCatalog.PutFirst(type, word, group, part);
                    attempt.Commit();
                    _first[key] = (part.Id, giveBack, own);
                }
            }
        }

        /// <summary>Gives these types their own rules back.</summary>
        public void GiveBack(IEnumerable<MEPCurveType> types)
        {
            var ids = new HashSet<long>(types.Select(t => Ids.Of(t.Id)));
            GiveBack(k => ids.Contains(k.Type));
        }

        public void GiveBackAll() => GiveBack(_ => true);

        private void GiveBack(Func<(long Type, string Group), bool> which)
        {
            foreach (var key in _first.Keys.Where(which).ToList())
            {
                _first[key].GiveBack();
                _first.Remove(key);
            }
        }
    }
}
