namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Concurrent;
    using System.Diagnostics;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Events;
    using RevitAgent.Contracts.Bridge.Mep;

    /// <summary>
    /// Keeps every tool from asking for a value that Revit calculates for a pipe or duct network while it may be calculating: inside a
    /// transaction, and for a minute after a change by anybody (<see cref="MepCalculated"/>). Only used on Revit's thread.
    /// </summary>
    internal static class NetworkCalculation
    {
        private const int MostLookedAt = 100;

        private static readonly Stopwatch Watch = Stopwatch.StartNew();
        private static readonly ChangeClock Clock = new ChangeClock(() => Watch.Elapsed.TotalSeconds);
        private static readonly ConcurrentDictionary<BuiltInParameter, bool> Known = new ConcurrentDictionary<BuiltInParameter, bool>();

        /// <summary>Every change counts that is not only one of notes, tags, dimensions and views: what a deleted element was cannot be told any more.</summary>
        public static void OnDocumentChanged(object? sender, DocumentChangedEventArgs e)
        {
            try
            {
                var doc = e.GetDocument();
                var touched = e.GetAddedElementIds().Concat(e.GetModifiedElementIds()).Take(MostLookedAt + 1).ToList();
                if (e.GetDeletedElementIds().Count > 0 || touched.Count > MostLookedAt || touched.Any(id => !(doc.GetElement(id) is { } x && (x.ViewSpecific || x is View))))
                {
                    Touch(doc);
                }
            }
            catch (Exception)
            {
                // an event of Revit must not end in an error; without knowing the document nothing can be remembered
            }
        }

        /// <summary>Also for a change that was rolled back, of which Revit tells nobody.</summary>
        public static void Touch(Document doc) => Clock.Touch(doc.GetHashCode());

        /// <summary>Why no calculated value of the document may be asked for now, as a sentence; null when it is safe.</summary>
        public static string? WhyNot(Document? doc) => MepCalculated.Reason(Since(doc));

        /// <summary>The same for one parameter, in a few words; null for every parameter that is no result of the calculation.</summary>
        public static string? Short(Parameter p) => IsResult(p) ? MepCalculated.Short(Since(p.Element?.Document)) : null;

        public static bool IsResult(Parameter p) => p.Definition is InternalDefinition { BuiltInParameter: var name } && IsResult(name);

        public static bool IsResult(BuiltInParameter name) => Known.GetOrAdd(name, n => MepCalculated.IsParameter(n.ToString()));

        private static double? Since(Document? doc) => doc == null ? (double?)null : doc.IsModifiable ? 0 : Clock.Since(doc.GetHashCode());
    }
}
