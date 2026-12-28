namespace RevitAgent.Contracts.Bridge.Mep
{
    using System.Collections.Generic;
    using System.Linq;

    /// <summary>One end of an element that nothing is connected to.</summary>
    internal sealed class MepEnd
    {
        public MepEnd(long element, Vec at, Vec outward, MepProfile profile, bool isRun, string? system = null)
        {
            Element = element;
            At = at;
            Out = outward.Unit;
            Profile = profile;
            IsRun = isRun;
            System = system;
        }

        public long Element { get; }

        public Vec At { get; }

        /// <summary>The direction away from its element, length 1.</summary>
        public Vec Out { get; }

        public MepProfile Profile { get; }

        /// <summary>True for the end of a straight pipe, duct, tray or conduit, which can be made longer or shorter; a connector of equipment or of a fitting stays where it is.</summary>
        public bool IsRun { get; }

        /// <summary>The system classification (SupplyAir, Sanitary...); null when any fits.</summary>
        public string? System { get; }
    }

    /// <summary>One element to join: a straight run with its axis, or equipment and fittings, of which only the connectors matter.</summary>
    internal sealed class MepPart
    {
        public MepPart(long id, string domain, IEnumerable<MepEnd> free, Vec? start = null, Vec? end = null, bool prefersTap = false, string? system = null)
        {
            Id = id;
            Domain = domain;
            Free = free.ToList();
            IsRun = start != null && end != null;
            Start = start ?? default;
            End = end ?? default;
            PrefersTap = prefersTap;
            System = system;
        }

        public long Id { get; }

        /// <summary>What it is made for, as the messages say it: "pipe", "duct", "cable tray or conduit".</summary>
        public string Domain { get; }

        public bool IsRun { get; }

        public Vec Start { get; }

        public Vec End { get; }

        /// <summary>The type of this run asks for taps, not tees, where a branch leaves it.</summary>
        public bool PrefersTap { get; }

        public string? System { get; }

        public IReadOnlyList<MepEnd> Free { get; }
    }
}
