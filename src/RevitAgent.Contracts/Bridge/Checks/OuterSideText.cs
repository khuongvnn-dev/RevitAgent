namespace RevitAgent.Contracts.Bridge.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Globalization;
    using System.Linq;

    /// <summary>What is said about the outer side of walls, and for which wall types it matters.</summary>
    internal static class OuterSideText
    {
        /// <summary>Problem of model_check hosts_levels.</summary>
        public const string Inside = "outer_side_inside";

        private const int MaxDirections = 8;
        private const int MaxIds = 5;
        private const double Moves = 1 / 304.8;
        private static readonly string[] Winds = { "east", "north-east", "north", "north-west", "west", "south-west", "south", "south-east" };

        /// <summary>Whether a wall looks the same from both sides: one layer, or layers that read the same from outside and from inside.</summary>
        public static bool IsSame(IReadOnlyList<(string Function, double Width, long Material)> layers) =>
            layers.Zip(layers.Reverse(), (a, b) => a.Function == b.Function && a.Material == b.Material && Math.Abs(a.Width - b.Width) < 1e-6).All(same => same);

        /// <summary>"north [0, 1]"; north is +y of the model.</summary>
        public static string Direction(double x, double y) =>
            Winds[(((int)Math.Round(Math.Atan2(y, x) / (Math.PI / 4)) % 8) + 8) % 8] + " [" + Number(x) + ", " + Number(y) + "]";

        /// <summary>The numbers of a direction as they stand in an answer.</summary>
        public static List<object?> Pair(double x, double y) => new List<object?> { Round(x), Round(y) };

        /// <summary>One note for all walls whose outer side the call turned itself, and one for all where nothing told it.</summary>
        /// <param name="walls">Items without "flip"; Faces is null for a route of several walls.</param>
        public static IEnumerable<string> Notes(IReadOnlyList<(int Item, bool Turned, string? Faces)> walls)
        {
            var turned = walls.Where(w => w.Turned).Select(w => w.Item).ToList();
            if (turned.Count > 0)
            {
                yield return "walls items[" + ReadBackReport.Numbers(turned) + "]: outer side turned to the outside of the closed outline; pass flip to choose.";
            }

            var open = walls.Where(w => !w.Turned).ToList();
            if (open.Count > 0)
            {
                var groups = open.GroupBy(w => w.Faces ?? "left of its route", w => w.Item).ToList();
                yield return "walls: no closed outline tells the outer side, so it is on the left of start->end: "
                    + string.Join("; ", groups.Take(MaxDirections).Select(g => "items[" + ReadBackReport.Numbers(g) + "] " + (g.Key.StartsWith("left", StringComparison.Ordinal) ? g.Key : "faces " + g.Key)))
                    + (groups.Count > MaxDirections ? "; and " + (groups.Count - MaxDirections) + " more directions" : string.Empty) + ". Pass flip to choose.";
            }
        }

        /// <summary>
        /// Why a wall of this function is not judged; null for the one that is. The outer side of a lining is its board and faces the room: only a
        /// type that says Exterior promises that its outer side belongs outside.
        /// </summary>
        /// <param name="function">Name of the WallFunction of Revit.</param>
        public static string? NotForOutside(string function) =>
            function == "Exterior" ? null
            : function == "Retaining" || function == "Foundation" ? "the type is meant for the ground (Function " + function + ")"
            : "the type is meant for inside (Function " + function + ")";

        /// <summary>The note about walls that stand between the open side and a closed face without a room; null when there are none.</summary>
        public static string? WithoutRoom(IReadOnlyList<long> walls) => walls.Count == 0 ? null
            : walls.Count + (walls.Count == 1 ? " wall of a closed outline has no room behind it, so its" : " walls of a closed outline have no room behind them, so their")
                + " outer side was not judged: place the rooms and check again (" + string.Join(", ", walls.Take(MaxIds)) + (walls.Count > MaxIds ? ", ..." : string.Empty) + ").";

        /// <summary>What a turned wall did not keep in its place, in feet; null when body and core stand where they stood.</summary>
        /// <param name="core">Null when the type has no core that can be told.</param>
        public static string? Moved(double body, double? core)
        {
            string Text(double by) => (Math.Round(Math.Abs(by) * 304.8, 1) + 0.0).ToString(CultureInfo.InvariantCulture) + " mm";
            var (bodyMoved, coreMoved) = (Math.Abs(body) > Moves, core is { } c && Math.Abs(c) > Moves);
            return !bodyMoved && !coreMoved ? null
                : !bodyMoved ? "the body stays where it was, the core inside it moved " + Text(core!.Value) + ", because the layers on its two sides are not equally thick"
                : core != null && !coreMoved ? "the core stays where it was, because the Location Line belongs to it; the faces moved " + Text(body)
                : "Revit moved the body " + Text(body) + (core == null ? string.Empty : " and the core " + Text(core.Value)) + ": move the wall back if it has to stand where it stood";
        }

        private static double Round(double value) => Math.Round(value, 3) + 0.0; // no "-0"

        private static string Number(double value) => Round(value).ToString(CultureInfo.InvariantCulture);
    }
}
