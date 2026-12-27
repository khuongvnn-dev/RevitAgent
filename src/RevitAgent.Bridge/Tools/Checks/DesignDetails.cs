namespace RevitAgent.Bridge.Tools.Checks
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Architecture;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// What an item of a design can ask and the read-back of model_create_elements has no need to look at, because it was just made that way:
    /// the levels of a stair, the holes of a roof, the material of a solid, the type that another one is a copy of.
    /// </summary>
    internal static class DesignDetails
    {
        public static void StairLevels(ReadBack.Case c, Stairs stairs)
        {
            Level? At(BuiltInParameter name) => c.Doc.GetElement(stairs.get_Parameter(name)?.AsElementId() ?? ElementId.InvalidElementId) as Level;
            var (check, place) = (c.Design!, c.Place);
            if (!(At(BuiltInParameter.STAIRS_BASE_LEVEL_PARAM) is { } foot))
            {
                c.Gaps?.Add("Revit gives this stair no base level", "level", "elevation", DesignGaps.Z, "top_level");
                return;
            }

            var from = foot.ProjectElevation + (ReadBack.Number(stairs, BuiltInParameter.STAIRS_BASE_OFFSET) ?? 0);
            if (c.Item.Has("level"))
            {
                check.Text("level", Find.Level(c.Doc, c.Item.Key("level")).Name, foot.Name);
            }

            if (!c.SetMovesIt)
            {
                check.Length("base (z)", place.Points![0].Z, from);
            }

            var asked = Find.Level(c.Doc, c.Item.Key("top_level"));
            if (!check.Text("top_level", asked.Name, At(BuiltInParameter.STAIRS_TOP_LEVEL_PARAM)?.Name ?? "unconnected"))
            {
                check.Length("top (z)", asked.ProjectElevation, from + (stairs.ActualRisersNumber * stairs.ActualRiserHeight));
            }
        }

        /// <summary>A hole can be drawn in the footprint, or be an opening or a shaft of its own; only the first kind is compared.</summary>
        public static void RoofHoles(ReadBack.Case c, FootPrintRoof? roof)
        {
            if (roof == null || !c.Item.Has("holes"))
            {
                return;
            }

            var check = c.Design!;
            var asked = c.Place.Loops!.Skip(1).Select(l => PlanGeometry.Extents(l.Select(Flat).ToList())).ToList();
            var drawn = roof.GetProfiles().Cast<ModelCurveArray>().Select(l => PlanGeometry.Extents(l.Cast<ModelCurve>().SelectMany(m => m.GeometryCurve.Tessellate()).Select(Flat).ToList()))
                .OrderByDescending(b => (b.High[0] - b.Low[0]) * (b.High[1] - b.Low[1])).Skip(1).ToList();
            if (drawn.Count < asked.Count && new FilteredElementCollector(c.Doc).OfClass(typeof(Opening)).Cast<Opening>().Any(o => o.Host == null || o.Host.Id == roof.Id))
            {
                c.Gaps?.Add("its footprint has " + drawn.Count + " of them; the others can be openings or shafts, which are not measured", "holes");
                return;
            }

            check.Quantity("holes", asked.Count, drawn.Count, 0, null);
            foreach (var hole in asked.Where(_ => drawn.Count > 0))
            {
                var near = drawn.OrderBy(d => PlanGeometry.Distance(d.Low, hole.Low) + PlanGeometry.Distance(d.High, hole.High)).First();
                check.Point("hole: smallest x, y", hole.Low, near.Low);
                check.Point("hole: largest x, y", hole.High, near.High);
            }
        }

        public static void Materials(ReadBack.Case c, DesignItem item, Element solid)
        {
            var parts = (item.Raw["parts"] as List<object?> ?? new List<object?>()).OfType<WireObject>().Select(p => p["material"]).ToList();
            var asked = parts.Concat(parts.All(p => p != null) && parts.Count > 0 ? new object?[0] : new[] { item.Raw["material"] }).Where(m => m != null).Select(WireValues.AsString).Distinct().ToList();
            var got = solid.GetMaterialIds(false).Select(c.Doc.GetElement).OfType<Material>().ToList();
            if (asked.Count > 0 && got.Count == 0)
            {
                c.Gaps?.Add("Revit names no material of this solid", parts.Any(p => p != null) ? new[] { "material", "parts" } : new[] { "material" });
                return;
            }

            foreach (var name in asked)
            {
                var isThere = got.Any(m => DesignNames.Same(name, m.Name) || name == WireValues.AsString(Ids.Of(m.Id)));
                c.Design!.Text("material", name, isThere ? name : string.Join(", ", got.Select(m => m.Name)));
            }
        }

        /// <summary>
        /// The 'type' of a type is the one it was copied from: it must be of the same family, and without layers of its own have those of that type.
        /// </summary>
        public static void CopyOf(Comparison check, DesignItem item, ElementType made, LengthUnit unit)
        {
            if (item.Raw["type"] == null)
            {
                return;
            }

            var text = WireValues.AsString(item.Raw["type"]);
            if (Find.Types(made.Document).Any(t => t.FamilyName == made.FamilyName && DesignNames.Answers(text, t.FamilyName, t.Name, Ids.Of(t.Id))))
            {
                check.Text("family", made.FamilyName, made.FamilyName);
            }
            else if (item.Type != null)
            {
                check.Text("family", item.Type.FamilyName, made.FamilyName);
                return;
            }
            else
            {
                item.Gaps.Add("the model does not have the type it is a copy of", "type");
                return;
            }

            if (!LayerWords.AreGiven(item.Raw["layers"]) && Layers(item.Type, unit) is { } asked && item.Type!.FamilyName == made.FamilyName)
            {
                check.Text("layers", asked, Layers(made, unit));
            }
        }

        private static string? Layers(ElementType? type, LengthUnit unit) => (type as HostObjAttributes)?.GetCompoundStructure() is { } structure
            ? string.Join(", ", CreateResourceKinds.LayersOf(type!.Document, structure.GetLayers(), unit)) : null;

        private static double[] Flat(XYZ p) => new[] { p.X, p.Y };
    }
}
