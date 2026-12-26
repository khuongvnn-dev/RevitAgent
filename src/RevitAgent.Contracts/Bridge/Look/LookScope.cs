namespace RevitAgent.Contracts.Bridge.Look
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>
    /// What a close look has to show: the asked elements and the area of the points, always both. Compiled into the Bridge as linked source;
    /// plain C# for net48 and net8+.
    /// </summary>
    public sealed class LookScope
    {
        private readonly IReadOnlyList<(long Id, Box Box)> _asked;
        private readonly Box? _area;

        public LookScope(IReadOnlyList<(long Id, Box Box)> asked, Box? area)
        {
            _asked = asked;
            _area = area;
        }

        /// <summary>Everything the frame goes around.</summary>
        public IReadOnlyList<Box> Boxes => _asked.Select(a => a.Box).Concat(_area is { } area ? new[] { area } : new Box[0]).ToList();

        /// <summary>False when the cut takes the whole area of the points away.</summary>
        public bool ShowsArea(LookFrame frame, PlanCut? cut) => !(_area is { } area) || LeftOut(area, frame, cut) == null;

        /// <summary>
        /// What the caller has to know about the points beside the ids: they are cut away, or the ids need so wide a picture that the points
        /// make it no closer. Null when the picture is what one expects.
        /// </summary>
        /// <param name="length">Writes a length (feet) in the units of the call.</param>
        public string? Note(LookFrame frame, PlanCut? cut, double margin, Func<double, string> length)
        {
            if (!(_area is { } area) || _asked.Count == 0)
            {
                return null;
            }

            if (LeftOut(area, frame, cut) is { } reason)
            {
                return "the area of the points is not in the picture: " + reason;
            }

            var ids = LookFrame.Around(frame.Eye, _asked.Select(a => a.Box).ToList(), margin);
            var corner = ids.Middle - (ids.Eye.Right * (ids.Width / 2)) - (ids.Eye.Up * (ids.Height / 2));
            var (u0, v0, u1, v1) = LookFrame.InPicture(area, corner, ids.Eye.Right, ids.Eye.Up);
            if (u0 < 0 || v0 < 0 || u1 > ids.Width || v1 > ids.Height || Math.Max((u1 - u0) / ids.Width, (v1 - v0) / ids.Height) > 0.5)
            {
                return null;
            }

            var (id, size) = _asked.Select(a => (a.Id, Size: Longer(LookFrame.InPicture(a.Box, corner, ids.Eye.Right, ids.Eye.Up)))).OrderByDescending(a => a.Size).First();
            return "the picture holds the ids and the points, and the points lie inside what the ids need (element " + id + " alone is " + length(size) +
                " long here), so they make it no closer. For their area alone pass points without ids";
        }

        private static double Longer((double U0, double V0, double U1, double V1) r) => Math.Max(r.U1 - r.U0, r.V1 - r.V0);

        private static string? LeftOut(Box area, LookFrame frame, PlanCut? cut)
        {
            if (cut != null)
            {
                return area.Min.Z >= cut.Cut ? "it lies above the cut of the plan. Use from top, or pass points without ids" : null;
            }

            return area.Corners().Max(p => (p - frame.Middle).Dot(frame.Eye.Look)) <= 0
                ? "it lies in front of the cut, which goes through the first of the ids. Pass look in the opposite direction, or points without ids"
                : null;
        }
    }
}
