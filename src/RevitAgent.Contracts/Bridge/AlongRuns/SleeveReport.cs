namespace RevitAgent.Contracts.Bridge.AlongRuns
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using RevitAgent.Contracts.Bridge.Checks;

    /// <summary>What the kind sleeve tells about all its places together, so that nobody has to count rows.</summary>
    public static class SleeveReport
    {
        private const double Thin = 40 / 304.8; // no wall or slab: the web of a steel beam
        private const string But = ", but ";

        /// <summary>Why a place needs no new sleeve.</summary>
        /// <param name="link">The name of the link it is in; null in the model itself.</param>
        /// <param name="wrong">What is wrong with it all the same.</param>
        public static string Taken(bool sleeve, long id, string? type, string? link, ICollection<string> wrong) =>
            (sleeve ? "has the sleeve " : "goes through the door or window ") + id + (type == null ? string.Empty : " (" + type + ")")
            + (link == null ? string.Empty : " in the link '" + link + "'") + " already" + (wrong.Count == 0 ? string.Empty : But + string.Join("; ", wrong));

        /// <summary>The order of the rows: what somebody has to look at comes first, because a long list is cut at its end.</summary>
        public static int Order(SleevePlace place) =>
            place.HasOne ? (place.Why!.Contains(But) ? 2 : 4)
            : place.CannotTurn ? 1
            : place.Why != null ? 0
            : place.NeedsLook || place.Close.Count > 0 ? 2 : 3;

        /// <param name="places">After placing: what has no <see cref="SleevePlace.Why"/> has its new sleeve.</param>
        /// <param name="hostKind">The category of the host in words.</param>
        public static List<string> Notes(ICollection<SleevePlace> places, SleeveRule rule, SleevePose pose, CheckUnit unit, Func<SleevePlace, string> hostKind)
        {
            var made = places.Where(p => p.Why == null).ToList();
            var turned = places.Where(p => p.CannotTurn).ToList();
            var had = places.Count(p => p.HasOne);
            var other = places.Count - made.Count - turned.Count - had;
            var cannot = pose == SleevePose.Level ? "stand up" : "lie down";
            var notes = new List<string>
            {
                made.Count + " sleeve(s) placed and measured at " + places.Count + " place(s); " + had + " had one or a door already; "
                + (turned.Count == 0 ? string.Empty : turned.Count + " got none because this family cannot " + cannot + "; ") + other + " got none for another reason (why_not in 'rows').",
            };
            if (turned.Count > 0)
            {
                var kinds = string.Join(", ", turned.GroupBy(hostKind).OrderByDescending(g => g.Count()).Select(g => g.Key + " " + g.Count()));
                notes.Add("still without a sleeve: " + turned.Count + " penetration(s) (" + kinds + "). Report this number, or close them: family_search with words [\"sleeve\", \""
                    + (pose == SleevePose.Level ? "floor sleeve" : "wall sleeve") + "\"], also in the language of the project, for a type that is placed on a work plane or that "
                    + (pose == SleevePose.Level ? "stands upright" : "lies level") + " on a level, and send this item again with it.");
            }

            var thin = made.Where(p => p.Length < Thin).Select(p => p.Length).ToList();
            if (thin.Count > 0 && !rule.HasLengths)
            {
                double Stock(double millimeters) => unit.Length(millimeters / 304.8);
                notes.Add(thin.Count + " sleeve(s) are only " + (unit.Text(thin.Min()) == unit.Text(thin.Max()) ? string.Empty : unit.Text(thin.Min()) + " to ") + unit.Text(thin.Max())
                    + " long, as thin as their host (the web of a steel beam?). For longer ones, centred on the host, add stock lengths, rule.lengths ["
                    + Text(Stock(300)) + ", " + Text(Stock(600)) + "], or one fixed length, rule.lengths " + Text(Stock(300)) + ".");
            }

            return notes;
        }

        private static string Text(double value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }
}
