namespace RevitAgent.Contracts.Bridge.Look
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// Where a picture is seen from: the direction of the look and what is right and up in the picture, each of length 1. Compiled into the
    /// Bridge as linked source; plain C# for net48 and net8+.
    /// </summary>
    public readonly struct Eye
    {
        private const double Level = 1e-6;

        private Eye(P3 look, P3 up)
        {
            Look = look.Unit();
            Right = Look.Cross(up).Unit();
            Up = Right.Cross(Look);
        }

        public P3 Look { get; }

        public P3 Right { get; }

        public P3 Up { get; }

        /// <summary>The eye of a word of <see cref="LookWords.From"/>, except section, which has a direction of its own (<see cref="Along"/>).</summary>
        public static Eye Of(string from)
        {
            switch (from)
            {
                case LookWords.Plan:
                case LookWords.Top: return new Eye(new P3(0, 0, -1), new P3(0, 1, 0));
                case "front": return Along(new P3(0, 1, 0));
                case "back": return Along(new P3(0, -1, 0));
                case "left": return Along(new P3(1, 0, 0));
                case "right": return Along(new P3(-1, 0, 0));
                case LookWords.ThreeD: return Along(new P3(-1, 1, -1));
                default: throw new FormatException("from must be one of " + string.Join(", ", LookWords.From));
            }
        }

        /// <summary>A look in this direction with the vertical upright.</summary>
        public static Eye Along(P3 look) => new Eye(look, new P3(0, 0, 1));

        /// <summary>
        /// The level direction a section looks in. FormatException, with what to pass instead, when the words do not fit the elements.
        /// </summary>
        /// <param name="word">across (also for null) or along the run; ignored when <paramref name="given"/> is there.</param>
        /// <param name="given">The direction the caller named himself.</param>
        /// <param name="axes">The directions of the elements, in the order of the call; null for one without.</param>
        public static P3 SectionLook(string? word, P3? given, IEnumerable<P3?> axes)
        {
            if (given is { } own)
            {
                var flat = new P3(own.X, own.Y, 0);
                return flat.Length > Level ? flat.Unit() : throw new FormatException("look must have a length in x or y: a section is a vertical cut, so [0,1] looks north and [1,0] east");
            }

            var along = word == LookWords.Along;
            var run = axes.FirstOrDefault(a => a.HasValue);
            if (run is not { } axis)
            {
                return along ? throw new FormatException("none of the elements runs in a direction, so look along has no meaning: pass look as [x,y]") : new P3(0, 1, 0);
            }

            var level = new P3(axis.X, axis.Y, 0);
            if (level.Length < 0.02 * axis.Length)
            {
                return along ? throw new FormatException("the element is vertical and a section cannot look along it: use from top or plan") : new P3(0, 1, 0);
            }

            // Along looks north or east; across has the run drawn from left to right as in a drawing: to the east, or to the north.
            level = level.Unit();
            if (along)
            {
                return level.Y > Level || (level.Y > -Level && level.X > 0) ? level : level * -1;
            }

            level = level.X > Level || (level.X > -Level && level.Y > 0) ? level : level * -1;
            return new P3(-level.Y, level.X, 0);
        }
    }
}
