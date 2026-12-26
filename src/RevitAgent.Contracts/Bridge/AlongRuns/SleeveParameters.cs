namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// Which parameters of a sleeve family set its diameter (or width and height) and its length. Their names differ per family and language,
    /// so each one is judged by what it did to the body when it was changed; a name given by the caller wins, and a name like "Length" only
    /// decides between parameters of a box that do the same in different directions.
    /// </summary>
    public sealed class SleeveParameters
    {
        private const double Moves = 0.05; // a smaller factor is rounding of the tessellated faces

        private static readonly Dictionary<string, string[]> Words = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            { "length", new[] { "length", "長さ", "延長", "länge", "longueur", "longitud", "lunghezza", "comprimento", "chiều dài", "dài", "长度", "길이", "длина", "thickness", "厚" } },
            { "width", new[] { "width", "幅", "breite", "largeur", "ancho", "larghezza", "largura", "chiều rộng", "rộng", "宽", "너비", "ширина" } },
            { "height", new[] { "height", "高さ", "höhe", "hauteur", "alto", "altura", "altezza", "chiều cao", "cao", "高", "높이", "высота" } },
        };

        private SleeveParameters(bool round, P3 axis, P3 across)
        {
            (IsRound, Axis, Across) = (round, axis, across);
        }

        public bool IsRound { get; }

        /// <summary>The direction of the sleeve in the coordinates of the family, length 1.</summary>
        public P3 Axis { get; }

        /// <summary>The direction of its width there.</summary>
        public P3 Across { get; }

        /// <summary>Of a round sleeve.</summary>
        public FoundParameter? Diameter { get; private set; }

        public FoundParameter? Width { get; private set; }

        public FoundParameter? Height { get; private set; }

        public FoundParameter Length { get; private set; } = null!;

        /// <summary>
        /// How much narrower a tube is inside than its diameter parameter says, both walls together: above 0 when the parameter is the outside.
        /// </summary>
        public double Wall => Diameter is { Offset: < 0 } d ? -d.Offset : 0;

        private bool ShowsWall { get; set; }

        /// <summary>The value of the diameter parameter is the outside diameter that the body really has.</summary>
        private bool IsOutside { get; set; }

        /// <summary>What size and clearance are counted to; null when the parameter is the inside and nothing has to be told.</summary>
        public string? WallNote(CheckUnit unit)
        {
            if (Wall > 0)
            {
                return (IsOutside ? "'" + Diameter!.Name + "' is the outside of the tube, which is " + unit.Text(Wall) + " narrower inside" : "The tube is " + unit.Text(Wall) + " narrower inside than '" + Diameter!.Name + "' says")
                    + ": size and clearance are judged by the inside.";
            }

            var more = Diameter?.Offset ?? Math.Min(Width!.Offset, Height!.Offset);
            return more > 0 ? "The body measures " + unit.Text(more) + " more than its size parameter (the wall)."
                : ShowsWall ? null
                : "The wall of this " + (IsRound ? "sleeve" : "box") + " is not known (" + (IsRound ? "its body is drawn full" : "only the outside of a box is measured") + "): clearance counts to its outside, so the free space is smaller by the wall.";
        }

        /// <summary>The diameter of a built tube as its parameter counts it, nearest to <paramref name="wanted"/>.</summary>
        public double SizeOf(FamilyShape built, double wanted)
        {
            var offset = IsOutside ? 0 : Diameter!.Offset; // the wall of another size can be thicker, so the outside is read itself
            return built.Diameters.Select(d => d - offset).OrderBy(d => Math.Abs(d - wanted)).First();
        }

        /// <summary>The free diameter of a built tube with this size.</summary>
        public double InsideOf(FamilyShape built, double size) => Math.Min(size, built.Diameter);

        /// <summary>What was found, for the notes: "diameter = 'スリーブ径', length = '長さ'".</summary>
        public string Text => string.Join(", ", new[] { ("diameter", Diameter), ("width", Width), ("height", Height), ("length", Length) }.Where(p => p.Item2 != null)
            .Select(p => p.Item1 + " = '" + p.Item2!.Name + "'" + (p.Item2.OnType ? " of the type" : string.Empty)));

        /// <summary>Null, with the reason in <paramref name="why"/>, when a size of the sleeve cannot be set or two parameters compete for it.</summary>
        /// <param name="names">The parameters the caller named, by what they mean.</param>
        public static SleeveParameters? Find(FamilyShape body, IReadOnlyList<ParameterTry> tries, IReadOnlyDictionary<string, string> names, out string why)
        {
            why = string.Empty;
            var missing = names.Where(n => !tries.Any(t => Same(t.Name, n.Value))).ToList();
            if (missing.Count > 0)
            {
                why = "'" + string.Join("', '", missing.Select(m => m.Value)) + "' is no length parameter of this family that can be changed. " + Effects(body, tries);
                return null;
            }

            if (names.ContainsKey(body.IsRound ? "width" : "diameter") || (body.IsRound && names.ContainsKey("height")))
            {
                why = body.IsRound ? "this family is round: name diameter and length in rule.params, not width and height." : "this family is a box: name width, height and length in rule.params, not diameter.";
                return null;
            }

            var found = body.IsRound ? Round(body, tries, names, out why) : BoxLike(body, tries, names, out why);
            if (found == null)
            {
                why += " " + Effects(body, tries) + " Name them, e.g. \"params\": {" + (body.IsRound ? "\"diameter\"" : "\"width\": \"...\", \"height\"") + ": \"...\", \"length\": \"...\"}.";
            }

            return found;
        }

        /// <summary>What each parameter did to the body, in words.</summary>
        internal static string Effects(FamilyShape body, IReadOnlyList<ParameterTry> tries)
        {
            var effects = tries.Select(t => "'" + t.Name + "' " + Effect(body, t)).ToList();
            return effects.Count == 0
                ? "The family has no length parameter that can be changed."
                : "Found by trying: " + string.Join("; ", effects.OrderBy(e => e.EndsWith("nothing", StringComparison.Ordinal)).Take(12)) + ".";
        }

        private static string Effect(FamilyShape body, ParameterTry t)
        {
            if (t.After == null)
            {
                return "leaves no body";
            }

            var parts = new List<string>();
            if (body.IsRound)
            {
                Add(Math.Abs(t.Factor(Outer)) > Moves, "the diameter");
                Add(Math.Abs(t.Factor(s => s.Length)) > Moves, "the length");
            }
            else
            {
                for (var i = 0; i < 3; i++)
                {
                    var axis = i;
                    Add(Math.Abs(t.Factor(s => s.Size(axis))) > Moves, "the size along " + "xyz"[i] + " of the family");
                }
            }

            return parts.Count == 0 ? "changes nothing" : "changes " + string.Join(" and ", parts);

            void Add(bool moves, string what)
            {
                if (moves)
                {
                    parts.Add(what);
                }
            }
        }

        private static SleeveParameters? Round(FamilyShape body, IReadOnlyList<ParameterTry> tries, IReadOnlyDictionary<string, string> names, out string why)
        {
            var result = new SleeveParameters(true, body.Axis, body.Axis.AnySquare());
            var diameter = Pick("diameter", s => s.Diameter, s => s.Length, body.Diameters, out why);
            var length = diameter == null ? null : Pick("length", s => s.Length, Outer, new[] { body.Length }, out why);
            if (diameter == null || length == null)
            {
                return null;
            }

            (result.Diameter, result.Length, result.ShowsWall) = (diameter, length, body.IsHollow);
            result.IsOutside = result.Wall > 0 && body.Diameters.Any(d => Math.Abs(d - (body.Diameter - diameter.Offset)) < 0.5 / 304.8);
            return result;

            FoundParameter? Pick(string role, Func<FamilyShape, double> measure, Func<FamilyShape, double> other, IReadOnlyList<double> sizes, out string reason)
            {
                reason = string.Empty;
                var able = tries.Where(t => t.After is { IsRound: true } && Math.Abs(t.Factor(measure)) > Moves).ToList();
                var pick = names.TryGetValue(role, out var name) ? able.Where(t => Same(t.Name, name)).ToList() : able.Where(t => Math.Abs(t.Factor(other)) <= Moves).ToList();
                if (pick.Count == 0)
                {
                    reason = name == null ? "No parameter changes the " + role + " of this family alone." : "'" + name + "' does not change the " + role + " of this family.";
                    return null;
                }

                // Of several (sleeve and flange) the one whose value is a size of the body, then an instance parameter before one of the type.
                var best = pick.OrderBy(t => sizes.Min(s => Math.Abs(s - (t.Factor(measure) * t.Value))) > 0.5 / 304.8).ThenBy(t => t.OnType).ToList();
                return new FoundParameter(best[0], Rounded(best[0].Factor(measure)), measure(best[0].Before));
            }
        }

        private static SleeveParameters? BoxLike(FamilyShape body, IReadOnlyList<ParameterTry> tries, IReadOnlyDictionary<string, string> names, out string why)
        {
            why = string.Empty;
            var able = tries.Where(t => t.After != null && Axes(t).Count > 0).ToList();
            var roles = new Dictionary<string, ParameterTry>(StringComparer.Ordinal);
            foreach (var role in new[] { "length", "width", "height" })
            {
                if (names.TryGetValue(role, out var name))
                {
                    if (able.FirstOrDefault(t => Same(t.Name, name)) is { } named)
                    {
                        roles[role] = named;
                    }
                    else
                    {
                        why = "'" + name + "' does not change the size of this family.";
                        return null;
                    }
                }
                else if (able.Where(t => Axes(t).Count == 1 && Words[role].Any(w => t.Name.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).ToList() is { Count: 1 } like)
                {
                    roles[role] = like[0];
                }
            }

            // What is left when all but one are known is the last one.
            var open = new[] { "length", "width", "height" }.Where(r => !roles.ContainsKey(r)).ToList();
            var rest = able.Where(t => Axes(t).Count == 1 && !roles.Values.Any(r => Axes(r).Contains(Axes(t)[0]))).ToList();
            if (open.Count == 1 && rest.Count == 1)
            {
                roles[open[0]] = rest[0];
            }
            else if (open.Count > 0)
            {
                why = "It is not clear which parameter is the " + string.Join(" and which the ", open) + " of this box.";
                return null;
            }

            var along = Axes(roles["length"]);
            var wide = Axes(roles["width"]).Where(a => !along.Contains(a)).ToList();
            var high = Axes(roles["height"]).Where(a => !along.Contains(a)).ToList();
            if (along.Count != 1 || wide.Count == 0 || high.Count == 0 || wide.Concat(high).Distinct().Count() != 2)
            {
                why = "The parameters for length, width and height do not change three different directions.";
                return null;
            }

            var (w, h) = wide.Count == 1 ? (wide[0], 3 - along[0] - wide[0]) : (3 - along[0] - high[0], high[0]);
            if (wide.Count > 1 && high.Count > 1)
            {
                h = high.Max(); // one parameter for both: a square sleeve
                w = 3 - along[0] - h;
            }

            return new SleeveParameters(false, Direction(along[0]), Direction(w))
            {
                Length = Made(roles["length"], along[0]),
                Width = Made(roles["width"], w),
                Height = Made(roles["height"], h),
            };

            FoundParameter Made(ParameterTry t, int axis) => new FoundParameter(t, Rounded(t.Factor(s => s.Size(axis))), body.Size(axis));
            static P3 Direction(int axis) => new P3(axis == 0 ? 1 : 0, axis == 1 ? 1 : 0, axis == 2 ? 1 : 0);
            static List<int> Axes(ParameterTry t) => Enumerable.Range(0, 3).Where(a => Math.Abs(t.Factor(s => s.Size(a))) > Moves).ToList();
        }

        private static double Outer(FamilyShape s) => s.Diameters.Count == 0 ? 0 : s.Diameters[s.Diameters.Count - 1];

        /// <summary>1, 2 or a half when the measured factor is that but for the tessellation.</summary>
        internal static double Rounded(double factor) => Math.Abs((factor * 2) - Math.Round(factor * 2)) < 0.02 ? Math.Round(factor * 2) / 2 : factor;

        internal static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
