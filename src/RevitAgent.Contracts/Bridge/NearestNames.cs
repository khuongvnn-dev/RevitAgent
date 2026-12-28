namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text.RegularExpressions;

    /// <summary>
    /// The names somebody may have meant who wrote one that the model does not have: a drawing says "PH WT-OUT-L1", the type is
    /// "WT-OUT-L1 Outside wall, ground floor". Compared word by word; a word with a number in it, a code or a size, counts twice.
    /// </summary>
    internal static class NearestNames
    {
        private const double Enough = 0.6; // of the words of one of both names
        private const int Most = 3;

        /// <param name="names">Also as "Family: Type"; the family does not count.</param>
        /// <returns>Those that share the most, when that is enough; mostly one.</returns>
        public static List<string> Of(string asked, IEnumerable<string> names)
        {
            var words = Words(asked);
            var near = names.Select(n => (Name: n, Share: Share(words, Words(n)))).Where(n => n.Share >= Enough).ToList();
            var best = near.Select(n => n.Share).DefaultIfEmpty(0).Max();
            return near.Where(n => n.Share > best - 1e-9).Select(n => n.Name).OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal).Take(Most).ToList();
        }

        /// <summary>How much of the name with fewer words is in the other one: 0 to 1. One common word says nothing, "wall" is in half of the names, unless it is a code.</summary>
        private static double Share(List<string> asked, List<string> name)
        {
            var common = asked.Where(a => name.Any(n => IsSame(a, n))).ToList();
            return common.Count < 2 && !common.Any(w => char.IsLetter(w[0]) && HasNumber(w)) ? 0 : common.Sum(Weight) / Math.Min(asked.Sum(Weight), Math.Max(name.Sum(Weight), 1));
        }

        private static double Weight(string word) => HasNumber(word) ? 2 : 1;

        private static bool HasNumber(string word) => word.Any(char.IsDigit);

        /// <summary>"200" and "200mm" are the same.</summary>
        private static bool IsSame(string a, string b) => a == b || (Number(a) is { Length: > 0 } n && n == Number(b) && (a == n || b == n));

        private static string Number(string word) => Regex.Match(word, "^[0-9]+").Value;

        private static List<string> Words(string name)
        {
            var type = name.LastIndexOf(": ", StringComparison.Ordinal) is var i && i >= 0 ? name.Substring(i + 2) : name;
            return Regex.Split(type.ToLowerInvariant(), "[^\\p{L}\\p{Nd}]+").Where(w => w.Length > 0).Distinct().ToList();
        }
    }
}
