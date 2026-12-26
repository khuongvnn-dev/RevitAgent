namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;

    /// <summary>
    /// The space that has to stay free around a thing (to open a door, to work at it). Many families draw it as a solid, so that it looks to a
    /// clash check like a part of the thing. It is known by the name of its sub-category, or by a parameter for clearance that fits its place
    /// and thickness.
    /// </summary>
    public static class FreeZones
    {
        /// <summary>A thing stands in the free zone of another one.</summary>
        public const string Blocked = "blocked";

        /// <summary>Only the free zones of the two share space, which is allowed in most cases.</summary>
        public const string Overlap = "overlap";

        private const double Same = 0.5 / 304.8;

        /// <summary>A thing thinner than this is a handle or a lamp, no space for a person or a door.</summary>
        private const double Thin = 50 / 304.8;

        /// <summary>Names that say "space", in the languages of Revit and in Vietnamese.</summary>
        private static readonly Regex Space = Words(
            "clearance|keep ?out|(clear|free) ?(space|zone|area)|(access|service|working|work|maintenance) ?(space|zone|area)|^access$|swing( ?(space|zone|area))?$",
            "クリアランス|スペース|空間|離隔|(点検|保守|作業|操作|開閉)(エリア|範囲|領域)|軌跡",
            "간격|이격|(작업|서비스|유지 ?보수|점검|여유) ?(공간|구역)",
            "间隙|間隙|净空|净距|淨空|淨距|(检修|維修|檢修|维修|维护|維護|操作|工作|服务|服務)(空间|区|區)",
            "freiraum|freifläche|schwenkbereich|(bedien|bedienungs|arbeits|wartungs) ?(raum|bereich|fläche)",
            "d[ée]gagement|d[ée]battement|(espace|espacio|spazio|espa[çc]o|zone|zona|[áa]rea) (d[ei] |d ?['’] ?)?(libre|libero|livre|service|servi[cz]io|servi[çc]o|travail|trabajo|lavoro|trabalho|entretien|maintenance|mantenimiento|manutenzione|manuten[çc][ãa]o)",
            "(зона|пространство) (обслуживания|доступа|открывания)|(свободн|рабоч)(ая|ое) (зона|пространство)|зазор",
            "(strefa|przestrzeń) (serwisowa|obsługi|wolna|robocza)|(servisní|volný|pracovní|manipulační) prostor",
            "khoảng (hở|trống)|(không gian|vùng) (bảo trì|bảo dưỡng|thao tác|làm việc|trống)");

        /// <summary>Names of upkeep: space for it, unless they name a <see cref="Hatch"/> too.</summary>
        private static readonly Regex Upkeep = Words(
            "maintenance|メンテ|点検|保守|유지 ?보수|점검|检修|檢修|维修|維修|维护|維護|wartung|entretien|mantenimiento|manutenzione|manuten[çc][ãa]o|обслуживани|konserwacj|údržb|bảo trì|bảo dưỡng");

        /// <summary>What a person opens or stands on for the upkeep is a part of the thing.</summary>
        private static readonly Regex Hatch = Words(
            "door|hatch|panel|cover|ladder|platform|口|扉|蓋|ドア|ハッチ|パネル|カバー|구$|문$|커버|门|門|孔|盖|板|klappe|tür|deckel|öffnung|porte|trappe|panneau|puerta|tapa|portello|sportello|porta|tampa|люк|двер|крышк|drzwi|klapa|właz|dveř|dvířk|poklop|cửa|nắp");

        /// <summary>The name of a sub-category or a parameter is one for space to keep free.</summary>
        public static bool IsName(string? name)
        {
            // Form KC makes one form of half and full width letters and of composed accents.
            var plain = Regex.Replace((name ?? string.Empty).Normalize(NormalizationForm.FormKC), @"[\s_\-]+", " ").Trim();
            return Space.IsMatch(plain) || (Upkeep.IsMatch(plain) && !Hatch.IsMatch(plain));
        }

        /// <summary>
        /// The solids that may be free zones though no name and no parameter says so: a sub-category of its own, wholly beside all the rest of the
        /// thing, touching it. A pump on its base looks the same, so this is a hint for the reader and never takes a clash away.
        /// </summary>
        /// <param name="solids">In the axes of the family, with the sub-category (null: none).</param>
        public static bool[] MayBe(IReadOnlyList<(Box Box, string? Part)> solids) => solids.Select(s =>
            s.Part != null && Box.Around(solids.Where(o => o.Part != s.Part).SelectMany(o => new[] { o.Box.Min, o.Box.Max })) is { } rest && Touches(s.Box, rest)).ToArray();

        /// <summary>
        /// The parameter that makes a solid a free zone, for each solid of a family; null for a part of the thing itself. A solid is a zone when it
        /// is as thick as the clearance and lies at the outside with the rest of the family wholly beside it, or when it goes round other solids
        /// and is larger than these by clearances only (one solid may hold the space at two sides, and that in front be another one). That a solid just has the size of a clearance is not enough: a board 700 wide may ask for 700 in
        /// front of it.
        /// </summary>
        /// <param name="solids">In the axes of the family.</param>
        /// <param name="clearances">The parameters for clearance with their length.</param>
        public static string?[] Find(IReadOnlyList<Box> solids, IReadOnlyList<(string Name, double Length)> clearances)
        {
            var result = new string?[solids.Count];
            var wanted = clearances.Where(c => c.Length > Same).ToList();
            for (var i = 0; i < solids.Count && wanted.Count > 0 && solids.Count > 1; i++)
            {
                var rest = solids.Where((_, k) => k != i).ToList();
                var all = Box.Around(rest.SelectMany(b => new[] { b.Min, b.Max }))!.Value;
                result[i] = AtTheSide(solids[i], rest, all, wanted) ?? Around(solids[i], rest, wanted);
            }

            return result;
        }

        private static string? AtTheSide(Box solid, List<Box> rest, Box all, List<(string Name, double Length)> clearances)
        {
            for (var axis = 0; axis < 3; axis++)
            {
                var (from, to) = (At(solid.Min, axis), At(solid.Max, axis));
                var outside = from <= At(all.Min, axis) + Same || to >= At(all.Max, axis) - Same;
                var beside = rest.Any(b => At(b.Min, axis) >= to - Same || At(b.Max, axis) <= from + Same);
                if (outside && beside && clearances.FirstOrDefault(c => Math.Abs(c.Length - (to - from)) <= Same).Name is { } name)
                {
                    return name;
                }
            }

            return null;
        }

        private static string? Around(Box solid, List<Box> rest, List<(string Name, double Length)> clearances)
        {
            var grown = solid.Grown(Same);
            if (!(Box.Around(rest.Where(b => grown.Contains(b.Min) && grown.Contains(b.Max)).SelectMany(b => new[] { b.Min, b.Max })) is { } all))
            {
                return null;
            }

            string? first = null;
            for (var axis = 0; axis < 3; axis++)
            {
                foreach (var more in new[] { At(all.Min, axis) - At(solid.Min, axis), At(solid.Max, axis) - At(all.Max, axis) })
                {
                    if (Math.Abs(more) <= Same)
                    {
                        continue;
                    }

                    if (!(clearances.FirstOrDefault(c => Math.Abs(c.Length - more) <= Same).Name is { } name))
                    {
                        return null;
                    }

                    first ??= name;
                }
            }

            return first;
        }

        private static bool Touches(Box solid, Box rest) => Enumerable.Range(0, 3).Any(axis =>
            At(solid.Max, axis) - At(solid.Min, axis) >= Thin
            && (Math.Abs(At(solid.Min, axis) - At(rest.Max, axis)) <= Same || Math.Abs(At(solid.Max, axis) - At(rest.Min, axis)) <= Same)
            && Enumerable.Range(0, 3).All(other => other == axis || Math.Min(At(solid.Max, other), At(rest.Max, other)) - Math.Max(At(solid.Min, other), At(rest.Min, other)) > Same));

        private static Regex Words(params string[] languages) => new Regex(string.Join("|", languages), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        private static double At(P3 p, int axis) => axis == 0 ? p.X : axis == 1 ? p.Y : p.Z;
    }
}
