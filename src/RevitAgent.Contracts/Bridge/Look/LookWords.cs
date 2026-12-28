namespace RevitAgent.Contracts.Bridge.Look
{
    using System;
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>
    /// The fixed words of a close look (view_export_image with ids or points). The gateway checks a call with them and the Bridge reads it
    /// with them. Compiled into the Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    public static class LookWords
    {
        public const string Plan = "plan";
        public const string Top = "top";
        public const string ThreeD = "3d";
        public const string Section = "section";
        public const string Across = "across";
        public const string Along = "along";

        /// <summary>
        /// Values of <c>from</c>: plan is cut like a floor plan, top looks down on the elements; front looks north (+y), back south, left
        /// east (+x), right west; 3d from the south-east above; section cuts through the first element.
        /// </summary>
        public static readonly string[] From = { Plan, Top, "front", "back", "left", "right", ThreeD, Section };

        public static readonly string[] Details = { "coarse", "medium", "fine" };

        /// <summary>Arguments that only a close look has.</summary>
        public static readonly string[] Arguments = { "ids", "points", "from", "look", "margin", "units", "detail", "style", "links", "highlight", "annotations" };

        /// <summary>
        /// The way out for a model that is not a sandbox copy: an original never gets a transaction, not even one that is rolled back.
        /// Said by the gateway and by the Bridge.
        /// </summary>
        public const string WayOut = "Copy the model with sandbox_copy_model and open the copy with doc_open, or export an existing view (view_id or name, without ids and points).";

        /// <summary>The visual styles that draw the edges of the elements; without edges nothing shows the colour of the highlight.</summary>
        private static readonly string[] WithEdges = { "Wireframe", "HLR", "ShadingWithEdges", "RealisticWithEdges" };

        /// <summary>The word of <paramref name="words"/> that is meant, in any case; null when there is none.</summary>
        public static string? Word(IEnumerable<string> words, string? given)
        {
            var plain = (given ?? string.Empty).Trim().Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty);
            return words.FirstOrDefault(w => string.Equals(w, plain, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The style (name in the API) of a look that names none: lines for drawings, shades where the depth has to be seen.</summary>
        public static string DefaultStyle(string from) => from == ThreeD ? "ShadingWithEdges" : "HLR";

        public static bool DrawsEdges(string style) => WithEdges.Contains(style);
    }
}
