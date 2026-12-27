namespace RevitAgent.Contracts.Bridge.Mep
{
    using System;
    using System.Collections.Generic;

    /// <summary>What a tool of the Bridge does while Revit may still be calculating pipe and duct networks.</summary>
    public enum QuietNeed
    {
        /// <summary>It has nothing to do with networks and never waits.</summary>
        None = 0,

        /// <summary>It changes the model. It waits for the end of the calculation and does not start without it: a change that starts meanwhile can hang Revit for good.</summary>
        Must = 1,

        /// <summary>It makes Revit show, write or close what is calculated. It waits, and goes on when the calculation does not end: it must stay possible.</summary>
        Before = 2,

        /// <summary>It reads. It waits when it comes to a calculated value; when the calculation does not end, that value is not read and a note says so.</summary>
        OnDemand = 3,
    }

    /// <summary>
    /// Which tools wait until Revit has finished calculating (<see cref="QuietWork{TApp}"/>), and for how long. Shared with the gateway, which gives
    /// these tools more time. A new tool has to be named here or in the test that lists the others.
    /// </summary>
    public static class QuietRules
    {
        /// <summary>No call waits longer than this.</summary>
        public const int MostSeconds = 90;

        private static readonly Dictionary<string, QuietNeed> Needs = new Dictionary<string, QuietNeed>(StringComparer.Ordinal)
        {
            [BridgeToolNames.ModelSetValues] = QuietNeed.Must,
            [BridgeToolNames.ModelCreateElements] = QuietNeed.Must,
            [BridgeToolNames.ModelTransformElements] = QuietNeed.Must,
            [BridgeToolNames.ScheduleCreate] = QuietNeed.Must,
            [BridgeToolNames.ProjectSetPosition] = QuietNeed.Must,
            [BridgeToolNames.ViewChange] = QuietNeed.Must,
            [BridgeToolNames.DocSave] = QuietNeed.Before,
            [BridgeToolNames.DocClose] = QuietNeed.Before,
            [BridgeToolNames.DocExport] = QuietNeed.Before,
            [BridgeToolNames.ViewActivate] = QuietNeed.Before,
            [BridgeToolNames.ViewExportImage] = QuietNeed.Before,
            [BridgeToolNames.SelectionSet] = QuietNeed.Before,
            [BridgeToolNames.ModelQueryElements] = QuietNeed.OnDemand,
            [BridgeToolNames.ModelGetElement] = QuietNeed.OnDemand,
            [BridgeToolNames.ModelCheck] = QuietNeed.OnDemand,
            [BridgeToolNames.ScheduleRead] = QuietNeed.OnDemand,
            [BridgeToolNames.FamilyRead] = QuietNeed.OnDemand,
        };

        public static QuietNeed Of(string tool) => Needs.TryGetValue(tool, out var need) ? need : QuietNeed.None;

        /// <summary>What the gateway adds to the time of a tool, so that the wait takes nothing from the work.</summary>
        public static int ExtraSeconds(string tool) => Of(tool) == QuietNeed.None ? 0 : MostSeconds;

        /// <summary>How long a call may wait. A caller that gives it less time than usual still gets an answer in time.</summary>
        public static double Most(TimeSpan timeout) => Math.Min(MostSeconds, timeout.TotalSeconds * 2 / 3);
    }
}
