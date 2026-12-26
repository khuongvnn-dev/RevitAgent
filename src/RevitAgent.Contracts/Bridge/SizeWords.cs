namespace RevitAgent.Contracts.Bridge
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Text;
    using System.Text.RegularExpressions;

    /// <summary>
    /// What width and height are called in the languages Revit is translated into, plus Vietnamese. A whole name must be equal, so "Rough Width"
    /// is another parameter. Plain C# for net48 and net8+.
    /// </summary>
    public static class SizeWords
    {
        public const string Width = "Width, Breite, Largeur, Larghezza, Anchura, Ancho, Largura, Szerokość, Šířka, Ширина, 幅, 폭, 너비, 宽度, 寬度, 宽, 寬, Chiều rộng, Rộng, b, w";
        public const string Height = "Height, Höhe, Hauteur, Altezza, Altura, Wysokość, Výška, Высота, 高さ, 높이, 高度, Chiều cao, Cao, h";

        private static readonly HashSet<string> Widths = new HashSet<string>(Split(Width));
        private static readonly HashSet<string> Heights = new HashSet<string>(Split(Height));

        public static bool IsWidth(string? name) => name != null && Widths.Contains(Plain(name));

        public static bool IsHeight(string? name) => name != null && Heights.Contains(Plain(name));

        public static IEnumerable<string> Split(string names) => names.Split(',').Select(Plain).Distinct();

        /// <summary>Full-width and half-width letters, spaces, hyphens and the case do not count.</summary>
        public static string Plain(string name) => Regex.Replace(name.Normalize(NormalizationForm.FormKC), @"[\s_\-]+", string.Empty).ToLowerInvariant();
    }
}
