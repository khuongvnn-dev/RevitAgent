namespace RevitAgent.Contracts.Bridge
{
    /// <summary>
    /// The fixed words of the model-changing tools (model_set_values, model_create_elements, model_transform_elements,
    /// project_set_position, doc_save, doc_export): the gateway writes them into the tool schemas and the Bridge accepts exactly
    /// them. Shared (linked source) by the gateway and the Bridge. Plain C# for net48 and net8+.
    /// </summary>
    public static class EditVocabulary
    {
        /// <summary>Values of <c>units</c>: the unit of every coordinate and length in one call.</summary>
        public static readonly string[] LengthUnits = { "mm", "cm", "m", "in", "ft" };

        /// <summary>Values of <c>kind</c> in model_create_elements.</summary>
        public static readonly string[] CreateKinds =
        {
            "wall", "pipe", "duct", "cable_tray", "conduit", "level", "grid", "family_instance",
            "view", "sheet", "viewport", "tag", "text",
            "floor", "ceiling", "ground", "roof", "stair", "material", "layered_type", "family", "family_type", "solid",
            "fitting", "inline_part", "insulation", "cap", "mep_type",
            "sleeve", "hanger", "opening", "dimension", "room", "space", "room_separation", "railing", "schedule", "circuit", "distribution_system",
        };

        /// <summary>Values of <c>junction</c>: what a branch gets where it meets the middle of a run.</summary>
        public static readonly string[] Junctions = { "tee", "takeoff" };

        /// <summary>Values of <c>view_type</c> for kind view; the duplicate_* ones copy the view named by <c>view</c>.</summary>
        public static readonly string[] CreateViewTypes =
        {
            "floor_plan", "ceiling_plan", "structural_plan", "3d", "section", "drafting",
            "duplicate", "duplicate_with_detailing", "duplicate_as_dependent",
        };

        /// <summary>
        /// Values of <c>location_line</c> for kind wall: the line of the wall that <c>points</c> follow. The order is that of Revit's
        /// WallLocationLine, so the index is the value of the parameter Location Line.
        /// </summary>
        public static readonly string[] LocationLines = { "center", "core_center", "exterior", "interior", "core_exterior", "core_interior" };

        /// <summary>Values of <c>action</c> in model_transform_elements.</summary>
        public static readonly string[] TransformActions = { "move", "copy", "rotate", "delete", "flip_facing", "flip_hand", "attach_top", "attach_base", "detach", "join", "unjoin", "cut_joined" };

        /// <summary>
        /// The visual styles of a view: the word in Revit's interface, where "with Edges" is the box Show Edges beside the style, and the
        /// name in the API (DisplayStyle). Textures came with Revit 2024.
        /// </summary>
        public static readonly (string Word, string Style)[] VisualStyles =
        {
            ("Wireframe", "Wireframe"), ("Hidden Line", "HLR"), ("Shaded", "Shading"), ("Shaded with Edges", "ShadingWithEdges"),
            ("Consistent Colors", "FlatColors"), ("Textures", "Textures"), ("Realistic", "Realistic"), ("Realistic with Edges", "RealisticWithEdges"),
        };

        /// <summary>Values of <c>format</c> in doc_export.</summary>
        public static readonly string[] ExportFormats = { "pdf", "dwg", "ifc" };

        /// <summary>The format that Revit writes only inside a transaction, so only for a sandbox copy: an original gets none, not even one that is rolled back.</summary>
        public const string Ifc = "ifc";

        public const string IfcNeeds = "needs a transaction in the model";
        public const string IfcWayOut = "Copy the model with sandbox_copy_model, open the copy with doc_open and export that; pdf and dwg work from every model.";

        /// <summary>The API name of the visual style that <paramref name="word"/> means, in any spelling of case, spaces and dashes; null when there is none.</summary>
        public static string? VisualStyle(string? word)
        {
            string Plain(string? s) => (s ?? string.Empty).Replace(" ", string.Empty).Replace("-", string.Empty).Replace("_", string.Empty).ToLowerInvariant().Replace("colour", "color");
            foreach (var (name, style) in VisualStyles)
            {
                if (Plain(word) == Plain(name) || Plain(word) == Plain(style))
                {
                    return style;
                }
            }

            return null;
        }

        /// <summary>Feet (Revit's internal length unit) in one <paramref name="unit"/>; null for an unknown unit.</summary>
        public static double? FeetPer(string? unit)
        {
            switch (unit?.Trim().ToLowerInvariant())
            {
                case "mm": return 1 / 304.8;
                case "cm": return 1 / 30.48;
                case "m": return 1 / 0.3048;
                case "in": return 1 / 12.0;
                case "ft": return 1;
                default: return null;
            }
        }
    }
}
