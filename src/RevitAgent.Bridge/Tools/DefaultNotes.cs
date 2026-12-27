namespace RevitAgent.Bridge.Tools
{
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// Names what model_create_elements or Revit chose because the caller did not say it, where the handler of the kind does not do so
    /// itself. A size nobody asked for must never look like one from a drawing. The texts have no numbers of a single item, so that the
    /// answer can tell each once for all items.
    /// </summary>
    internal static class DefaultNotes
    {
        private static readonly BuiltInParameter[] Sizes =
        {
            BuiltInParameter.RBS_PIPE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_DIAMETER_PARAM, BuiltInParameter.RBS_CURVE_WIDTH_PARAM, BuiltInParameter.RBS_CURVE_HEIGHT_PARAM,
            BuiltInParameter.RBS_CABLETRAY_WIDTH_PARAM, BuiltInParameter.RBS_CABLETRAY_HEIGHT_PARAM, BuiltInParameter.RBS_CONDUIT_DIAMETER_PARAM,
        };

        /// <summary>To call when the unread properties of the item are known: this reads some to see that they are missing.</summary>
        public static void Add(CreateItem item, string kind, IReadOnlyList<Element> elements)
        {
            void Without(string name, string used)
            {
                if (!item.Has(name))
                {
                    item.Notes.Add(name + " not given: " + used);
                }
            }

            switch (kind)
            {
                case "wall":
                    Without("location_line", "the points are the middle line of the wall.");
                    if (!CreateModelKinds.Sets(item, BuiltInParameter.WALL_STRUCTURAL_SIGNIFICANT))
                    {
                        item.Notes.Add("the wall is not structural; for a bearing one: set {\"WALL_STRUCTURAL_SIGNIFICANT\": true}.");
                    }

                    break;
                case "floor":
                    if (!CreateModelKinds.Sets(item, BuiltInParameter.FLOOR_PARAM_IS_STRUCTURAL))
                    {
                        item.Notes.Add("the floor is not structural; for a bearing one: set {\"FLOOR_PARAM_IS_STRUCTURAL\": true}.");
                    }

                    break;
                case "pipe":
                case "duct":
                case "cable_tray":
                case "conduit":
                    if (!item.Has("sizes") && !Sizes.Any(s => CreateModelKinds.Sets(item, s)))
                    {
                        item.Notes.Add("no size in 'sizes' or 'set': Revit used the default size of the type.");
                    }

                    break;
                case "level":
                case "grid":
                    Without("name", "Revit chose the name in 'elements'.");
                    break;
                case "view":
                    Without("name", "Revit chose the name in 'elements'.");
                    if (elements.FirstOrDefault() is View view && !CreateModelKinds.Sets(item, BuiltInParameter.VIEW_SCALE))
                    {
                        item.Notes.Add("scale not set: it is 1:" + view.Scale + ".");
                    }

                    break;
                case "sheet":
                    Without("name", "the sheet has the name in 'elements'.");
                    break;
                case "roof":
                    Without("overhang", "the roof ends at the points.");
                    break;
                case CreateRoofStairKinds.Stair:
                    item.Notes.Add("the points are the middle line of the run.");
                    break;
                case "tag":
                    item.Notes.Add("the tags have no leader.");
                    break;
                case "layered_type":
                    if ((item.Key("layers") as List<object?>)?.OfType<WireObject>().Any(l => l["function"] == null) == true)
                    {
                        item.Notes.Add("layers without a function are structure.");
                    }

                    break;
                case "solid":
                    if (!item.Has("material") && (item.Key("parts") as List<object?>)?.OfType<WireObject>().Any(p => p["material"] == null) == true)
                    {
                        item.Notes.Add("material not given: those parts have the material of the category.");
                    }

                    break;
                case "family_instance":
                    if (item.Place.Turn == null && elements.FirstOrDefault() is FamilyInstance { Host: null, ViewSpecific: false, Location: LocationPoint })
                    {
                        item.Notes.Add("rotation not given: it stands as the family is drawn, not turned.");
                    }

                    if (elements.FirstOrDefault() is FamilyInstance made && OpeningSizer.Untold(item, made) is { } size)
                    {
                        item.Notes.Add(size);
                    }

                    break;
            }
        }
    }
}
