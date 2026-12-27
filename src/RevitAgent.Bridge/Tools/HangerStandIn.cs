namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.AlongRuns;

    /// <summary>
    /// What a stand-in of the kind hanger is besides its shape: its category, a material, its level and the marks by which it is known again. It
    /// stays a plain solid, and model_check lod says so.
    /// </summary>
    internal static class HangerStandIn
    {
        private const string OwnMaterial = "STAND-IN steel";

        /// <summary>Hangers of pipes and ducts are their accessories; those of trays and conduits have no such category.</summary>
        private static readonly Dictionary<BuiltInCategory, BuiltInCategory> Usual = new Dictionary<BuiltInCategory, BuiltInCategory>
        {
            { BuiltInCategory.OST_PipeCurves, BuiltInCategory.OST_PipeAccessory },
            { BuiltInCategory.OST_DuctCurves, BuiltInCategory.OST_DuctAccessory },
        };

        /// <summary>For a level that Revit shows; which of them such an element has depends on its category and the year.</summary>
        private static readonly BuiltInParameter[] LevelParameters =
        {
            BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, BuiltInParameter.SCHEDULE_LEVEL_PARAM, BuiltInParameter.FAMILY_LEVEL_PARAM, BuiltInParameter.INSTANCE_REFERENCE_LEVEL_PARAM,
        };

        /// <summary>Every category a stand-in can be in; the first builds made them in Generic Models.</summary>
        public static readonly List<ElementId> Categories =
            Usual.Values.Concat(new[] { BuiltInCategory.OST_SpecialityEquipment, BuiltInCategory.OST_GenericModel }).Select(c => new ElementId(c)).ToList();

        public static bool Is(Element e) => e is DirectShape && e.Name == HangerNames.StandIn;

        /// <summary>The category for the hangers of a run: the first one that Revit allows for a solid.</summary>
        public static BuiltInCategory CategoryFor(Document doc, Element run)
        {
            var usual = Usual.TryGetValue((BuiltInCategory)Ids.Of(run.Category.Id), out var own) ? own : BuiltInCategory.OST_SpecialityEquipment;
            return new[] { usual, BuiltInCategory.OST_SpecialityEquipment }.Where(c => DirectShape.IsValidCategoryId(new ElementId(c), doc)).DefaultIfEmpty(BuiltInCategory.OST_GenericModel).First();
        }

        /// <summary>The material the caller names, else a steel of the model, else a new one.</summary>
        public static Material MaterialFor(CreateItem item)
        {
            var all = new FilteredElementCollector(item.Doc).OfClass(typeof(Material)).Cast<Material>().ToList();
            if (item.Key("material") is { } asked)
            {
                return Find.One(all, asked, "material", m => m.Name);
            }

            if (HangerNames.Steel(all.Select(m => m.Name)) is { } steel)
            {
                item.Notes.Add("material not given: used '" + steel + "'.");
                return all.First(m => m.Name == steel);
            }

            var material = (Material)item.Doc.GetElement(Material.Create(item.Doc, OwnMaterial));
            material.MaterialClass = "Metal";
            material.Color = new Color(150, 155, 160);
            item.Notes.Add("material not given and the model has no steel: made the material '" + OwnMaterial + "'.");
            return material;
        }

        /// <summary>Ties it to its level and run. Where Revit has no level for such an element, the level is in its comments and in a mark of its own.</summary>
        /// <param name="type">The unique id of the family type it stands for; null when a stand-in was asked for.</param>
        public static void Tie(DirectShape hanger, Level level, Element run, string? type)
        {
            (hanger.ApplicationId, hanger.ApplicationDataId) = (HangerNames.Application, HangerNames.Mark(level.UniqueId, run.UniqueId, type));
            if (!LevelParameters.Any(p => CreateModelKinds.TrySet(hanger, p, level.Id)) && hanger.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS) is { IsReadOnly: false } comments)
            {
                comments.Set(HangerNames.StandIn + " for " + Ids.Of(run.Id) + ", level " + level.Name);
            }
        }

        /// <summary>The level in the mark of a stand-in; null for everything else.</summary>
        public static Level? LevelOf(Element e) =>
            e is DirectShape shape && HangerNames.LevelIn(shape.ApplicationId, shape.ApplicationDataId) is { } level ? e.Document.GetElement(level) as Level : null;

        /// <summary>The unique id of the family type that a stand-in stands for; null for everything else.</summary>
        public static string? TypeFor(Element e) => e is DirectShape shape ? HangerNames.TypeIn(shape.ApplicationId, shape.ApplicationDataId) : null;

        /// <summary>The faces of a solid have a material; Revit does not list it for every category.</summary>
        public static bool HasMaterial(Element e) =>
            e is DirectShape && HostSolids.Solids(e).SelectMany(s => s.Faces.Cast<Face>()).Any(f => f.MaterialElementId != ElementId.InvalidElementId);
    }
}
