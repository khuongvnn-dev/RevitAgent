namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;

    /// <summary>What is a hanger by its name, and the marks of a stand-in.</summary>
    public static class HangerNames
    {
        /// <summary>The name of every stand-in, by which the owner and the next call know it.</summary>
        public const string StandIn = "STAND-IN hanger";

        /// <summary>DirectShape.ApplicationId of what the tool drew itself.</summary>
        public const string Application = "RevitAgent";

        /// <summary>Concrete in the names of materials, for a regular expression.</summary>
        internal const string ConcreteWords = "concrete|bê ?tông|beton|béton";

        private const string Data = "hanger";
        private const int ShownIds = 10;

        // Words of hanger families in the languages of common libraries. A name decides only together with a shape that holds the run.
        private static readonly Regex Words = Of(
            @"hanger|clevis|trapeze|\bsuspension|giá[ _-]*treo|\bty[ _-]*treo|(ab|auf)h(ä|ae)ng|\bsuspente|\bcolgante|\bcolgador|吊");

        // Supports may hang or stand, and one in a wall is a sleeve with a grand name: a sleeve word beside these wins.
        private static readonly Regex Supports = Of(@"(pipe|duct|tray|conduit|cable)[ _-]*supports?\b|giá[ _-]*đỡ|(rohr|kanal)(schelle|halter)");

        private static readonly Regex SleeveWords = Of(@"sleeve|スリーブ|套管|\bfourreau|hülse|huelse|\bpasamuro|\bpasatubo|ống[ _-]*(lót|chờ|lồng)");

        private static readonly Regex SteelWords = Of(@"steel|galvani|\bthép|stahl|verzinkt|\bacier|\bacero");
        private static readonly Regex Coated = Of(@"galvani|verzinkt|mạ kẽm");
        private static readonly Regex Concrete = Of(ConcreteWords + "|reinforc|rebar|cốt|bewehr");

        public static bool IsHanger(string? family, string? type)
        {
            bool Says(Regex words) => new[] { family, type }.Any(n => n != null && words.IsMatch(Composed(n)));
            return Says(Words) || (Says(Supports) && !IsSleeve(family, type)); // "Clevis Hanger with Insulation Sleeve" is a hanger
        }

        /// <summary>A sleeve goes around a run too, and one near a slab reaches up to it like a hanger does.</summary>
        /// <param name="names">Of the family, the type and the category.</param>
        public static bool IsSleeve(params string?[] names) => names.Any(n => n != null && SleeveWords.IsMatch(Composed(n)));

        /// <summary>Why a hanger is not replaced, for its row and a note.</summary>
        /// <param name="runs">Ids of what lies between its outermost parts and gets no hanger from the item.</param>
        public static string AlsoHolds(IReadOnlyCollection<string> runs) =>
            "it also holds " + string.Join(", ", runs.Take(5)) + (runs.Count > 5 ? " (+" + (runs.Count - 5) + " more)" : string.Empty)
            + ", or that only passes between its rods; this item gives it no hanger (add it to 'element' if it is in this model)";

        /// <summary>
        /// Why a hanger is not replaced, whatever hangs in it: what a person made of it would be lost with it, and the new one would not have it.
        /// Null when nothing of this kind holds it.
        /// </summary>
        /// <param name="certain">Its name says that it is a hanger.</param>
        /// <param name="inOption">Also in the primary option of a set: the new one would stand outside the options.</param>
        public static string? Keeps(bool certain, bool pinned, bool inGroup, bool inAssembly, bool inOption) =>
            !certain ? "its name does not say that it is a hanger"
            : pinned ? "it is pinned"
            : inGroup ? "it is part of a group"
            : inAssembly ? "it is part of an assembly"
            : inOption ? "it belongs to a design option"
            : null;

        /// <summary>Why a hanger that <see cref="GivesWay"/> is false for stays.</summary>
        public const string HoldsAll = "it holds all the runs that lie side by side here, which the type asked for cannot";

        /// <summary>
        /// Whether rule.replace may take away a hanger of another type that holds all runs of a row: for the type that was asked for, yes. When that is
        /// too narrow and something else is made in its place, a real hanger that does the work is worth more than a stand-in.
        /// </summary>
        /// <param name="madeIsAsked">What is made in this row is the type of the item.</param>
        /// <param name="standIn">The one that stands there is a stand-in.</param>
        public static bool GivesWay(bool madeIsAsked, bool standIn) => madeIsAsked || standIn;

        /// <summary>What a stand-in keeps of its level and run: Revit has no level for such an element. Unique ids, which stay when ids are given anew.</summary>
        /// <param name="type">The family type it stands for, when that was asked for and is too narrow; null when a stand-in was asked for.</param>
        public static string Mark(string level, string run, string? type = null) => Data + "|level=" + level + "|run=" + run + (type == null ? string.Empty : "|for=" + type);

        /// <summary>The unique id of the level in <see cref="Mark"/>; null for anything else.</summary>
        public static string? LevelIn(string? application, string? data) => PartIn(application, data, "level=");

        /// <summary>The unique id of the type that a stand-in stands for; null for one that was asked for, and for anything else.</summary>
        public static string? TypeIn(string? application, string? data) => PartIn(application, data, "for=");

        private static string? PartIn(string? application, string? data, string key)
        {
            var parts = application == Application ? data?.Split('|') : null;
            return parts?[0] == Data ? parts.Where(p => p.StartsWith(key, StringComparison.Ordinal)).Select(p => p.Substring(key.Length)).FirstOrDefault(p => p.Length > 0) : null;
        }

        /// <summary>A steel among the materials of the model by its name, galvanized first; null when no name says so.</summary>
        public static string? Steel(IEnumerable<string> materials) =>
            materials.Where(m => SteelWords.IsMatch(Composed(m)) && !Concrete.IsMatch(Composed(m)))
                .OrderByDescending(m => Coated.IsMatch(Composed(m))).ThenBy(m => m.Length).ThenBy(m => m, StringComparer.Ordinal).FirstOrDefault();

        /// <summary>Which hangers of another type keep places from this one; null when there are none.</summary>
        /// <param name="others">Type and id of the hanger at each place left out.</param>
        public static string? LeftOutFor(IEnumerable<(string Type, long Id)> others, bool canReplace)
        {
            var groups = others.GroupBy(o => o.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).ToList();
            return groups.Count == 0 ? null
                : groups.Sum(g => g.Count()) + " place(s) left out, because a hanger of another type stands there: "
                    + string.Join("; ", groups.Select(g => "'" + g.Key + "' at " + g.Count() + ", " + Ids(g.Select(o => o.Id))))
                    + (canReplace ? ". rule.replace true deletes these hangers and puts the new type there." : ".");
        }

        /// <summary>Why a hanger still stands where it reaches into something. Only a search that failed may say that there is no other place.</summary>
        /// <param name="besideSame">The search failed for another hanger of the run because of the same element, and was not repeated.</param>
        /// <param name="chain">It is the one hanger of a chain of short pieces.</param>
        public static string WhyStill(bool moved, bool searched, bool besideSame, bool chain) =>
            searched ? "no other place on the run is clear and keeps the spacing"
            : besideSame ? "not moved: another hanger of this run found no clear place beside the same element"
            : moved ? "it was moved along the run and still reaches into it"
            : chain ? "not moved: it is the one hanger of a chain of short pieces"
            : "not moved: no other place was looked for";

        /// <summary>Like "ids 1, 2, 3 (+68 more)".</summary>
        public static string Ids(IEnumerable<long> ids)
        {
            var all = ids.Distinct().OrderBy(i => i).ToList();
            return "ids " + string.Join(", ", all.Take(ShownIds)) + (all.Count > ShownIds ? " (+" + (all.Count - ShownIds) + " more)" : string.Empty);
        }

        private static Regex Of(string words) => new Regex(words.Normalize(NormalizationForm.FormC), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>Accents written as marks of their own become part of their letter.</summary>
        private static string Composed(string name) => name.Normalize(NormalizationForm.FormC);
    }
}
