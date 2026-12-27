namespace RevitAgent.Contracts.Bridge.Views
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// The short words of view_change for settings that Revit keeps as parameters, the same in every language of Revit. Compiled into the
    /// Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    internal static class ViewWords
    {
        /// <summary>Copies the settings of a template once, without the lock that <c>template</c> gives.</summary>
        public const string ApplyTemplate = "apply_template";

        public const string Template = "VIEW_TEMPLATE";

        /// <summary>Whole classes of categories, as the boxes "Show ... categories in this view" on the tabs of Visibility/Graphics.</summary>
        public static readonly string[] Classes = { "annotations", "imports", "model", "analytical" };

        /// <summary>What lies around a building or marks a place: it does not count for a crop that is to fit the building.</summary>
        public static readonly string[] NotBuilding =
        {
            "OST_Cameras", "OST_ProjectBasePoint", "OST_SharedBasePoint", "OST_BasePointAxisX", "OST_CoordinateSystem", "OST_SectionBox", "OST_VolumeOfInterest", "OST_SitePoint",
            "OST_Topography", "OST_Toposolid", "OST_Site", "OST_SiteProperty", "OST_Planting", "OST_Entourage", "OST_Parking", "OST_Lines", "OST_SunPath", "OST_IOS_GeoSite",
        };

        /// <summary>So many views are named in a note, the rest is counted.</summary>
        private const int NamedViews = 5;

        private static readonly string[] DetailLevels = { "coarse", "medium", "fine" };

        private static readonly Dictionary<string, string> Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "scale", "VIEW_SCALE" }, { "viewscale", "VIEW_SCALE" },
            { "detaillevel", "VIEW_DETAIL_LEVEL" },
            { "visualstyle", "MODEL_GRAPHICS_STYLE" },
            { "template", Template }, { "viewtemplate", Template },
            { "underlay", "VIEW_UNDERLAY_BOTTOM_ID" },
            { "scopebox", "VIEWER_VOLUME_OF_INTEREST_CROP" },
            { "cropvisible", "VIEWER_CROP_REGION_VISIBLE" },
            { "farclip", "VIEWER_BOUND_OFFSET_FAR" },
            { "name", "Name" },
        };

        /// <summary>The parameter a key of <c>set</c> means; a key that is no short word is the name of a parameter itself.</summary>
        public static string Parameter(string key) => Parameters.TryGetValue(Plain(key), out var name) ? name : key.Trim();

        /// <summary>The value for that parameter: coarse, medium and fine are 1, 2 and 3 in every language.</summary>
        public static object? Value(string key, object? value) =>
            Parameter(key) == "VIEW_DETAIL_LEVEL" && Array.IndexOf(DetailLevels, Plain(WireValues.AsString(value))) is var level && level >= 0 ? (long)(level + 1) : value;

        /// <summary>The keys in the order they are written: a template first, because it locks others or frees them.</summary>
        public static IEnumerable<string> InOrder(IEnumerable<string> keys) => keys.OrderBy(k => Parameter(k) == Template ? 0 : IsApplyTemplate(k) ? 1 : 2);

        public static bool IsApplyTemplate(string key) => Plain(key) == Plain(ApplyTemplate);

        /// <summary>The class of categories a word of <c>hide</c> or <c>show</c> means, with or without the s; null for a category or an id.</summary>
        public static string? Class(string word)
        {
            var plain = Plain(word);
            return Classes.FirstOrDefault(c => plain == c || plain + "s" == c);
        }

        /// <summary>
        /// What a change of a view template means, in words: it reaches every view that uses it. Somebody who named it as a view, which it is
        /// not, has to see that most of all.
        /// </summary>
        /// <param name="views">The names of the views that use it.</param>
        /// <param name="takenForView">It was found by a name that no view has.</param>
        public static string TemplateNote(IReadOnlyCollection<string> views, bool takenForView)
        {
            var names = string.Join(", ", views.OrderBy(v => v, StringComparer.OrdinalIgnoreCase).Take(NamedViews).Select(v => "'" + v + "'")) + (views.Count > NamedViews ? ", ..." : string.Empty);
            return (takenForView ? "no view has this name, it is a view template" : "it is a view template") +
                (views.Count == 0 ? "; no view uses it, so no view has changed"
                    : ", and what it controls has changed in " + (views.Count == 1 ? "the 1 view that uses it" : "all " + views.Count + " views that use it") + " (" + names + ")") +
                (takenForView ? "; if a view was meant, change it back and pass its exact name or id" : string.Empty);
        }

        private static string Plain(string? word) => (word ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant();
    }
}
