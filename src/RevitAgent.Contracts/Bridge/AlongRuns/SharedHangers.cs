namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// Runs that lie so close side by side that hangers of their own hit each other or the next run: they need one wider hanger for all of them. Feet.
    /// </summary>
    public sealed class SharedHangers
    {
        private const double SameDirection = 3; // degrees
        private const double SameHeight = 2 / 304.8;
        private const double Margin = 50 / 304.8;

        private SharedHangers(List<HangerRun> runs)
        {
            Runs = runs.Select(r => r.Id).ToList();
            var first = runs[0].Body;
            var along = new P3(first.Along.X, first.Along.Y, 0).Unit();
            var across = along.Cross(new P3(0, 0, 1));
            var sides = runs.Select(r => (At: (r.Body.From - first.From).Dot(across), Half: HangerShape.Level(r.Body) / 2)).OrderBy(s => s.At).ToList();
            var (low, high) = (sides.Min(s => s.At - s.Half), sides.Max(s => s.At + s.Half));
            Width = high - low + (2 * Margin);
            Clear = sides.Skip(1).Zip(sides, (b, a) => b.At - b.Half - a.At - a.Half).DefaultIfEmpty(0).Min();

            // Heights are compared in the middle of the stretch along which all of them lie side by side, because runs may have a fall.
            var ends = runs.Select(r => new[] { r.Body.From, r.Body.To }.Select(p => (p - first.From).Dot(along)).OrderBy(d => d).ToList()).ToList();
            var at = first.From + (along * ((ends.Max(e => e[0]) + ends.Min(e => e[1])) / 2));
            var heights = runs.Select(r => UnderAt(r.Body, at)).ToList();
            Step = heights.Max() - heights.Min();
        }

        public List<long> Runs { get; }

        /// <summary>The least width of a hanger for all of them, with room for its rods.</summary>
        public double Width { get; }

        /// <summary>The least free distance between two of them.</summary>
        public double Clear { get; }

        /// <summary>How far their undersides differ in height.</summary>
        public double Step { get; }

        /// <summary>They go in the same direction beside each other, so a hanger of one that hits the other does so all along. Not one above the other.</summary>
        public static bool AreSideBySide(RunBody a, RunBody b)
        {
            var across = new P3(a.Along.X, a.Along.Y, 0).Unit().Cross(new P3(0, 0, 1));
            return a.Along.Cross(b.Along).Length < Math.Sin(SameDirection * Math.PI / 180)
                && Math.Abs((b.From - a.From).Dot(across)) > ((HangerShape.Level(a) + HangerShape.Level(b)) / 2) - SameHeight;
        }

        /// <param name="pairs">Runs whose hangers do not fit beside each other.</param>
        public static List<SharedHangers> Of(IEnumerable<(HangerRun A, HangerRun B)> pairs)
        {
            var groups = new List<Dictionary<long, HangerRun>>();
            foreach (var (a, b) in pairs.Where(p => p.A.Id != p.B.Id && AreSideBySide(p.A.Body, p.B.Body)))
            {
                var both = groups.Where(g => g.ContainsKey(a.Id) || g.ContainsKey(b.Id)).ToList();
                var group = new Dictionary<long, HangerRun> { [a.Id] = a, [b.Id] = b };
                foreach (var run in both.SelectMany(g => g.Values))
                {
                    group[run.Id] = run;
                }

                groups.RemoveAll(both.Contains);
                groups.Add(group);
            }

            return groups.Select(g => new SharedHangers(g.Values.OrderBy(r => r.Id).ToList())).ToList();
        }

        public string Text(CheckUnit unit) =>
            "the runs " + string.Join(", ", Runs) + " lie side by side with " + (Clear > 0 ? "only " + unit.Text(Clear) : "nothing") + " between them, so hangers of their own do not fit there. They need shared hangers at least "
            + unit.Text(Width) + " wide, with their middle between the outer runs"
            + (Step > SameHeight ? "; the undersides of the runs differ by " + unit.Text(Step) + ", so the higher one needs a packer" : string.Empty)
            + ". This tool makes none: place them with kind family_instance and delete the hangers that hit.";

        private static double UnderAt(RunBody run, P3 p)
        {
            var level = new P3(run.Along.X, run.Along.Y, 0);
            var share = level.Dot(level) < 1e-9 ? 0 : new P3(p.X - run.From.X, p.Y - run.From.Y, 0).Dot(level) / level.Dot(level);
            return run.From.Z + (run.Along.Z * share) - HangerShape.Below(run);
        }
    }
}
