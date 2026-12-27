namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// How a wall lies to the points of the caller: which line of it they are (<c>location_line</c>), on which side its outer face is
    /// (<c>flip</c>) and where it ends (<c>top_level</c>, <c>top_offset</c>). Its base is <c>elevation</c>, all else a value of <c>set</c>.
    /// </summary>
    internal sealed class WallPlacement
    {
        private readonly CreateItem _item;
        private readonly double _left;

        public WallPlacement(CreateItem item, WallType type)
        {
            _item = item;
            Outside = item.Has("flip") || type.Kind == WallKind.Curtain ? null : item.Outside?.Invoke();
            Flip = Outside == null ? YesNo(item, "flip") : Outside.Value.Side == OuterSide.Right;
            Line = LineOf(item);
            var (outer, core, inner) = Line == WallLine.Center ? (0, type.Kind == WallKind.Basic ? type.Width : 0, 0) : Layers(type);
            Depth = WallLine.Depth(Line, outer, core, inner);
            Width = outer + core + inner;
            _left = WallLine.CenterToLeft(Line, outer, core, inner, Flip);
            Top = item.Has("top_level") ? Find.Level(item.Doc, item.Key("top_level")) : null;
            TopOffset = item.Length("top_offset") ?? 0;
        }

        /// <summary>One of <see cref="WallLine.Names"/>.</summary>
        public string Line { get; }

        /// <summary>Where the walls around it say that the outside is; null when the caller chose the side with "flip", and for a curtain wall.</summary>
        public OuterSide? Outside { get; }

        /// <summary>The outer face is on the right of the direction of the points instead of on the left.</summary>
        public bool Flip { get; }

        public double Width { get; }

        /// <summary>How far the line lies behind the outer face.</summary>
        public double Depth { get; }

        /// <summary>The level the caller wants the walls to end at; null when not given.</summary>
        public Level? Top { get; }

        public double TopOffset { get; }

        /// <summary>The middle line of the walls whose <see cref="Line"/> runs through <paramref name="points"/>.</summary>
        public List<XYZ> Centers(List<XYZ> points)
        {
            try
            {
                return PlanGeometry.Shifted(points.Select(p => new[] { p.X, p.Y, p.Z }).ToList(), _left).Select(p => new XYZ(p[0], p[1], p[2])).ToList();
            }
            catch (FormatException ex)
            {
                throw ToolArgs.Invalid("location_line '" + Line + "': " + ex.Message + ". Use " + WallLine.Center + " here, or one item per wall.");
            }
        }

        /// <summary>The corners of the face of one wall, moved to its middle; <paramref name="outside"/> points to its outer side.</summary>
        public XYZ CenterOf(XYZ corner, XYZ outside) => corner + outside.Multiply(Flip ? -_left : _left);

        /// <summary>The height of a wall that starts at <paramref name="z"/> and ends at <see cref="Top"/>, or at <paramref name="above"/> when the caller named no level.</summary>
        public (Level? Top, double Height) HeightFrom(double z, Func<Level?> above, bool heightIsSet, double standard)
        {
            if (heightIsSet)
            {
                return Top == null && !_item.Has("top_offset") ? ((Level?)null, standard) : throw ToolArgs.Invalid("Give the height either in 'set' or with top_level and top_offset, not both.");
            }

            if (Top == null && TopOffset != 0)
            {
                throw ToolArgs.Invalid("'top_offset' counts from 'top_level', which is missing: pass 'top_level' too, or for a height of its own leave out 'top_offset' and pass 'set' {\"WALL_USER_HEIGHT_PARAM\": height}.");
            }

            var top = Top ?? above();
            if (top == null)
            {
                return ((Level?)null, standard);
            }

            var height = top.ProjectElevation + TopOffset - z;
            return height > CreateModelKinds.Millimeter
                ? (top, height)
                : throw ToolArgs.Invalid("The wall would end " + CreateModelKinds.Num(_item, -height) + " below its base: level '" + top.Name + "' is at z = "
                    + CreateModelKinds.Num(_item, top.ProjectElevation) + ", the base at z = " + CreateModelKinds.Num(_item, z) + ". Pass a higher 'top_level' or 'top_offset'.");
        }

        /// <summary>Shows the asked line as Location Line, so that a later change of the type keeps it where it is.</summary>
        public void Show(IEnumerable<Wall> walls)
        {
            foreach (var wall in walls.Where(_ => Line != WallLine.Center))
            {
                if (!(CreateModelKinds.Writable(wall, BuiltInParameter.WALL_KEY_REF_PARAM) is { } line && line.Set(Array.IndexOf(WallLine.Names, Line))))
                {
                    _item.Notes.Add("the wall stands as asked, but Revit did not take '" + Line + "' as its Location Line.");
                }
            }
        }

        private static string LineOf(CreateItem item)
        {
            var name = item.Str("location_line")?.ToLowerInvariant();
            return name == null ? WallLine.Center
                : WallLine.Names.Contains(name) ? name
                : throw ToolArgs.Invalid("Unknown location_line '" + name + "'. Use one of: " + string.Join(", ", WallLine.Names) + ".");
        }

        internal static (double Outer, double Core, double Inner) Layers(WallType type)
        {
            var layers = type.GetCompoundStructure();
            if (layers == null || !layers.IsVerticallyHomogeneous())
            {
                throw ToolArgs.Invalid("'" + Find.TypeName(type) + "' has no layers that are the same over its whole height, so only location_line '" + WallLine.Center + "' is possible.");
            }

            var widths = layers.GetLayers().Select(l => l.Width).ToList();
            var (first, last) = (layers.GetFirstCoreLayerIndex(), layers.GetLastCoreLayerIndex());
            return first < 0 || last < first
                ? (0, widths.Sum(), 0)
                : (widths.Take(first).Sum(), widths.Skip(first).Take(last - first + 1).Sum(), widths.Skip(last + 1).Sum());
        }

        private static bool YesNo(CreateItem item, string name)
        {
            try
            {
                return RevitAgent.Contracts.Bridge.Wire.WireValues.AsBool(item.Key(name)) ?? false;
            }
            catch (FormatException)
            {
                throw ToolArgs.Invalid("'" + name + "' must be true or false.");
            }
        }
    }
}
