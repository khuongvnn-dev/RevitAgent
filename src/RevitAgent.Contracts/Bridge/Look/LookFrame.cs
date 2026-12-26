namespace RevitAgent.Contracts.Bridge.Look
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// The piece of the model a picture shows: a rectangle square to the look, with a depth. Lengths in feet. Compiled into the Bridge as
    /// linked source; plain C# for net48 and net8+.
    /// </summary>
    public sealed class LookFrame
    {
        private const double Millimeter = 1 / 304.8;
        private const double Narrowest = 1 / 3.0; // of the longer side: a run alone would be a strip without anything around it
        private const double Smallest = 100 * Millimeter;

        /// <summary>How near to the elements everything before them is cut away, so that nothing stands in front of them.</summary>
        public const double Gap = 30 * Millimeter;

        private LookFrame(Eye eye, P3 middle, double width, double height, double depth, Box? room)
        {
            Eye = eye;
            Middle = middle;
            Width = width;
            Height = height;
            Depth = depth;
            Room = room;
        }

        public Eye Eye { get; }

        /// <summary>The middle of the rectangle; it lies in the plane where the picture begins.</summary>
        public P3 Middle { get; }

        public double Width { get; }

        public double Height { get; }

        /// <summary>From <see cref="Middle"/> in the direction of the look.</summary>
        public double Depth { get; }

        /// <summary>The section box of a 3D view; null for the others.</summary>
        public Box? Room { get; }

        /// <summary>The box along the axes of the model around everything the picture can show; <paramref name="cut"/> gives the heights of a plan.</summary>
        public Box Region(PlanCut? cut = null)
        {
            var region = Room ?? Box.Around(new[] { -0.5, 0.5 }.SelectMany(u => new[] { -0.5, 0.5 }.SelectMany(v => new[] { 0.0, 1 }.Select(w =>
                Middle + (Eye.Right * (u * Width)) + (Eye.Up * (v * Height)) + (Eye.Look * (w * Depth))))))!.Value;
            return cut == null ? region : new Box(new P3(region.Min.X, region.Min.Y, cut.Bottom), new P3(region.Max.X, region.Max.Y, cut.Top));
        }

        /// <summary>A tenth of the longest side of what is asked for, but enough to see what is around a small thing.</summary>
        public static double DefaultMargin(IReadOnlyList<Box> asked)
        {
            var all = All(asked);
            var size = all.Max - all.Min;
            return Math.Max(500 * Millimeter, 0.1 * Math.Max(size.X, Math.Max(size.Y, size.Z)));
        }

        /// <summary>The rectangle around the elements, seen from the outside: nothing of them is cut.</summary>
        public static LookFrame Around(Eye eye, IReadOnlyList<Box> asked, double margin) => Flat(eye, asked, margin, null);

        /// <summary>The same, cut through <paramref name="at"/>; what is nearer than the cut is not seen.</summary>
        public static LookFrame Cut(Eye eye, IReadOnlyList<Box> asked, double margin, P3 at) => Flat(eye, asked, margin, at);

        /// <summary>
        /// The section box and the rectangle of a 3D view. The sides of the box that the eye looks through lie close to the elements,
        /// because a wall in front would hide them; the margin is behind and beside them.
        /// </summary>
        public static LookFrame Solid(Eye eye, IReadOnlyList<Box> asked, double margin)
        {
            var all = All(asked);
            var (x0, x1) = Side(eye.Look.X, all.Min.X, all.Max.X, margin);
            var (y0, y1) = Side(eye.Look.Y, all.Min.Y, all.Max.Y, margin);
            var (z0, z1) = Side(eye.Look.Z, all.Min.Z, all.Max.Z, margin);
            var room = new Box(new P3(x0, y0, z0), new P3(x1, y1, z1));
            var flat = Flat(eye, new[] { room }, 0, null);
            var along = new[] { eye.Look.X, eye.Look.Y, eye.Look.Z }.Count(v => Math.Abs(v) > 1e-6) == 1;
            if (along)
            {
                // Seen square to the box: it fills the picture, also where the rectangle was made wider than the elements need.
                var corners = new[] { -1.0, 1 }.SelectMany(u => new[] { -1.0, 1 }.Select(v => flat.Middle + (eye.Right * (u * flat.Width / 2)) + (eye.Up * (v * flat.Height / 2))));
                room = Box.Around(room.Corners().Concat(corners.Select(c => Between(c, room, eye.Look))))!.Value;
            }

            var air = along ? 1 : 1.04; // the corner of a box must not touch the border of the picture
            return new LookFrame(eye, flat.Middle, flat.Width * air, flat.Height * air, flat.Depth, room);
        }

        /// <summary>Where a box of the model lies in a rectangle that starts at <paramref name="corner"/> (left, below): u to the right, v up.</summary>
        public static (double U0, double V0, double U1, double V1) InPicture(Box box, P3 corner, P3 right, P3 up)
        {
            var points = box.Corners().Select(p => p - corner).ToList();
            return (points.Min(p => p.Dot(right)), points.Min(p => p.Dot(up)), points.Max(p => p.Dot(right)), points.Max(p => p.Dot(up)));
        }

        private static LookFrame Flat(Eye eye, IReadOnlyList<Box> asked, double margin, P3? cut)
        {
            var corners = asked.SelectMany(b => b.Corners()).ToList();
            var (u0, u1) = Range(corners, eye.Right);
            var (v0, v1) = Range(corners, eye.Up);
            var (w0, w1) = Range(corners, eye.Look);
            var width = Math.Max(u1 - u0 + (2 * margin), Smallest);
            var height = Math.Max(v1 - v0 + (2 * margin), Smallest);
            width = Math.Max(width, height * Narrowest);
            height = Math.Max(height, width * Narrowest);
            var start = cut?.Dot(eye.Look) ?? w0 - Gap;
            var middle = (eye.Right * ((u0 + u1) / 2)) + (eye.Up * ((v0 + v1) / 2)) + (eye.Look * start);
            return new LookFrame(eye, middle, width, height, Math.Max(w1 - start, 0) + Math.Max(margin, Smallest), null);
        }

        private static (double, double) Side(double look, double min, double max, double margin) =>
            Math.Abs(look) < 1e-6 ? (min - margin, max + margin) : look > 0 ? (min - Gap, max + margin) : (min - margin, max + Gap);

        /// <summary>The point moved along the axis of the look into the box, so that the box grows only beside the elements.</summary>
        private static P3 Between(P3 p, Box room, P3 look) => new P3(
            Math.Abs(look.X) > 0.5 ? room.Middle.X : p.X, Math.Abs(look.Y) > 0.5 ? room.Middle.Y : p.Y, Math.Abs(look.Z) > 0.5 ? room.Middle.Z : p.Z);

        private static (double Low, double High) Range(IEnumerable<P3> points, P3 direction)
        {
            var values = points.Select(p => p.Dot(direction)).ToList();
            return (values.Min(), values.Max());
        }

        private static Box All(IEnumerable<Box> boxes) => Box.Around(boxes.SelectMany(b => new[] { b.Min, b.Max })) ?? throw new FormatException("there is nothing to look at");
    }
}
