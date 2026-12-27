namespace RevitAgent.Contracts.Bridge.Views
{
    using System.Collections.Generic;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// The checks of view_change and of the kind schedule that need no Revit, for the gateway: every problem at once, in the words of the
    /// caller. The Bridge reads the same input with the same code.
    /// </summary>
    public static class ViewInput
    {
        public const string ChangeExample = "[{\"views\":[\"Level 1\"],\"crop\":{\"fit\":[\"OST_Walls\"],\"margin\":1000},\"hide\":[\"OST_Grids\"],\"set\":{\"scale\":50}}]";

        /// <summary>What is wrong with the list <c>changes</c>; empty when Revit can be asked.</summary>
        /// <param name="lengths">Whether there is a length in it, so that the call needs units.</param>
        public static List<string> ChangeProblems(string json, out bool lengths)
        {
            var problems = new List<string>();
            lengths = false;
            var changes = WireJson.Parse(json) as List<object?> ?? new List<object?>();
            for (var i = 0; i < changes.Count; i++)
            {
                ViewChange.Read(changes[i], "changes[" + i + "]", 1, problems, ref lengths);
            }

            return problems;
        }

        /// <summary>What is wrong with one item of the kind schedule.</summary>
        public static List<string> ScheduleProblems(string json)
        {
            var problems = new List<string>();
            var item = WireJson.ParseObject(json);
            ScheduleSpec.Read(name => item[name], problems);
            return problems;
        }
    }
}
