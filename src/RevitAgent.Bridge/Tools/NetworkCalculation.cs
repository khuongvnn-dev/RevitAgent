namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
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
        private static readonly HashSet<long> Categories = new HashSet<long>(MepCalculated.Categories.Select(c => Enum.TryParse(c, out BuiltInCategory known) ? (long)known : 0));
        private static int _writing;

        /// <summary>Every category of <see cref="MepCalculated.Categories"/> that this Revit has.</summary>
        public static IEnumerable<BuiltInCategory> NetworkCategories => Categories.Where(c => c != 0).Select(c => (BuiltInCategory)c);

        /// <summary>Before each call of a tool: what it may ask for is decided once, however long it runs.</summary>
        public static void BeginCall()
        {
            Clock.BeginCall();
            QuietParameters.Forget();
        }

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

        /// <summary>For the time of a transaction of a tool that changes the model: what it writes it has to fetch, and the calculation is paused (<see cref="NetworkPause"/>).</summary>
        public static IDisposable Writing()
        {
            _writing++;
            return new Written();
        }

        /// <summary>Why no calculated value of the document may be asked for now, as a sentence; null when it is safe.</summary>
        public static string? WhyNot(Document? doc) => MepCalculated.Reason(Since(doc));

        /// <summary>The same in a few words.</summary>
        public static string? Short(Document? doc) => MepCalculated.Short(Since(doc));

        /// <summary>The same for one parameter; null for every parameter that is no result of the calculation.</summary>
        public static string? Short(Parameter p) => IsResult(p) ? Short(p.Element?.Document) : null;

        /// <summary>
        /// Whether the calculated parameters of the element must not even be fetched now: get_Parameter already waits for the calculation, before
        /// anybody asks for the value, and so may everything that goes through all parameters. See <see cref="QuietParameters"/>.
        /// </summary>
        public static bool Avoids(Element e) => _writing == 0 && Short(e.Document) != null && IsNetwork(e);

        public static bool IsResult(Parameter p) => p.Definition is InternalDefinition { BuiltInParameter: var name } && IsResult(name);

        public static bool IsResult(BuiltInParameter name) => Known.GetOrAdd(name, n => MepCalculated.IsParameter(n.ToString()));

        /// <summary>A pipe, duct, fitting, terminal, piece of equipment, insulation or system; told without any parameter.</summary>
        public static bool IsNetwork(Element e) => !(e is ElementType) && !(e is ElectricalSystem)
            && (e is MEPSystem || IsNetwork(e.Category)
                || (e is FamilyInstance && MepElements.ManagerOf(e)?.Connectors is { } ends && ends.Cast<Connector>().Any(c => c.Domain is Domain.DomainHvac or Domain.DomainPiping)));

        public static bool IsNetwork(Category? category) => category != null && Categories.Contains(Ids.Of(category.Id));

        private static double? Since(Document? doc) => doc == null ? (double?)null : doc.IsModifiable ? 0 : Clock.Since(doc.GetHashCode());

        private sealed class Written : IDisposable
        {
            public void Dispose() => _writing--;
        }
    }
}
