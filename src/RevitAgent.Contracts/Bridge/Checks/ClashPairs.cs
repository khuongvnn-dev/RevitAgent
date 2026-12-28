namespace RevitAgent.Contracts.Bridge.Checks
{
    /// <summary>
    /// What a clash check without any tested pair means: a scope that stands free is clean, one that only touches its own host was never compared.
    /// </summary>
    internal static class ClashPairs
    {
        /// <param name="scope">Elements in the scope.</param>
        /// <param name="hosted">Those of them that are hosted by something they touch.</param>
        /// <param name="near">Pairs whose boxes come near each other.</param>
        /// <param name="tested">Those of them whose solids were compared.</param>
        /// <param name="ways">Pairs of a run and a wall, floor or roof that were left to the check penetrations.</param>
        /// <returns>True when nothing could be compared, and what to tell; no note when something was.</returns>
        public static (bool Nothing, string? Note) Judge(int scope, int hosted, int near, int tested, int ways = 0)
        {
            if (tested > 0)
            {
                return (false, null);
            }

            return near == 0 && ways > 0 ? (false, "No solids were compared: the " + ways + " pairs that come near each other are runs at walls, floors and roofs. Whether these are cut there is for the check penetrations.")
                : near == 0 ? (false, "No two boxes came near each other, so there were no solids to compare.")
                : hosted == scope ? (true, "Everything in the scope only touches its own host (a door its wall), and that is never compared.")
                : (false, "The " + near + " pairs that come near each other are all connected, joined or hosted, so no solids were compared.");
        }
    }
}
