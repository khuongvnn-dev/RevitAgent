namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Concurrent;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Electrical;
    using RevitAgent.Contracts.Bridge.Mep;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Keeps every tool from asking for a value that Revit calculates for a pipe or duct network (<see cref="MepCalculated"/>) while it calculates, and
    /// from starting a change then. A read that may still wait for the end ends here with <see cref="NotQuietException"/> and runs again afterwards
    /// (<see cref="QuietWork{TApp}"/>). Only used on Revit's thread.
    /// </summary>
    internal static class NetworkCalculation
    {
        private static readonly ConcurrentDictionary<BuiltInParameter, bool> Known = new ConcurrentDictionary<BuiltInParameter, bool>();
        private static readonly HashSet<long> Categories = new HashSet<long>(MepCalculated.Categories.Select(c => Enum.TryParse(c, out BuiltInCategory known) ? (long)known : 0));

        // Of the running call, by document.
        private static readonly Dictionary<int, bool> Calculating = new Dictionary<int, bool>();
        private static readonly HashSet<int> Changed = new HashSet<int>();
        private static readonly HashSet<int> Begun = new HashSet<int>();
        private static int _writing;
        private static int? _waitsFor;

        /// <summary>Whether the running call came to a value that it should wait for; some code goes on after any exception, so it is remembered.</summary>
        public static bool WasNotQuiet { get; private set; }

        /// <summary>Every category of <see cref="MepCalculated.Categories"/> that this Revit has.</summary>
        public static IEnumerable<BuiltInCategory> NetworkCategories => Categories.Where(c => c != 0).Select(c => (BuiltInCategory)c);

        /// <summary>Before each call of a tool: whether Revit calculates is asked once, however long the call runs.</summary>
        /// <param name="waitsFor">The call can be ended at a calculated value of this document and run again after the calculation; null: it cannot. The end is
        /// asked of this one alone, so for a linked or just opened one the call would come again for ever.</param>
        public static void BeginCall(Document? waitsFor)
        {
            Calculating.Clear();
            Changed.Clear();
            Begun.Clear();
            QuietParameters.Forget();
            _waitsFor = waitsFor?.GetHashCode();
            WasNotQuiet = false;
        }

        /// <summary>What Revit says itself: it calculates the document in the background now. It answers at once.</summary>
        public static bool Calculates(Document doc)
        {
            try
            {
                return doc.IsBackgroundCalculationInProgress();
            }
            catch (RevitException)
            {
                return false; // a document that cannot be calculated
            }
        }

        /// <summary>The same for the document that a call names.</summary>
        public static bool Calculates(ToolContext ctx) => ctx.DocumentOrNull() is { } doc && Calculates(doc);

        /// <summary>After each transaction of the Bridge, also one that was rolled back (<see cref="ModelEdit.End"/>).</summary>
        /// <param name="onlyViews">It touched no element of the model. After any other one Revit calculates now or will soon.</param>
        public static void Edited(Document doc, bool onlyViews)
        {
            var key = doc.GetHashCode();
            Begun.Add(key);
            Calculating.Remove(key);
            if (!onlyViews)
            {
                Changed.Add(key);
            }
        }

        /// <summary>
        /// Whether a tool that is no edit must do without the transaction that it wants, such as one for a temporary view, because Revit calculates. Only
        /// asked before its first one: a call that has begun goes on.
        /// </summary>
        public static bool RefusesChange(Document doc) => !Begun.Contains(doc.GetHashCode()) && Calculates(doc) && (MayWait(doc) ? throw Wait() : true);

        /// <summary>The same for a tool that cannot do without.</summary>
        /// <param name="what">What needs the transaction.</param>
        public static void NeedsQuiet(Document doc, string what = "the temporary view that this needs")
        {
            if (RefusesChange(doc))
            {
                throw new BridgeToolException(GatewayErrorCodes.Busy, "Revit is still calculating pipe and duct networks, and " + what + " can hang it for good now. Try again in a minute.");
            }
        }

        /// <summary>For the time of a transaction of a tool that changes the model: what it writes it has to fetch, and nothing was calculating when it began.</summary>
        public static IDisposable Writing()
        {
            _writing++;
            return new Written();
        }

        /// <summary>Whether Revit calculates the document, or may be about to after a change of the call itself. Only to choose a way: what does without a value asks <see cref="WhyNot"/>, so that the call waits if it can.</summary>
        public static bool IsLate(Document? doc)
        {
            if (doc == null)
            {
                return false;
            }

            var key = doc.GetHashCode();
            if (!Calculating.TryGetValue(key, out var calculating))
            {
                Calculating[key] = calculating = Calculates(doc);
            }

            return calculating || Changed.Contains(key) || doc.IsModifiable;
        }

        /// <summary>Why no calculated value of the document may be asked for now, as a sentence; null when it is safe.</summary>
        public static string? WhyNot(Document? doc) => Refuses(doc) ? MepCalculated.Reason : null;

        /// <summary>The same in a few words.</summary>
        public static string? Short(Document? doc) => Refuses(doc) ? MepCalculated.Short : null;

        /// <summary>The same for one parameter; null for every parameter that is no result of the calculation.</summary>
        public static string? Short(Parameter p) => IsResult(p) ? Short(p.Element?.Document) : null;

        /// <summary>
        /// Whether the calculated parameters of the element must not even be fetched now: get_Parameter already waits for the calculation, before
        /// anybody asks for the value, and so may everything that goes through all parameters. See <see cref="QuietParameters"/>.
        /// </summary>
        public static bool Avoids(Element e) => _writing == 0 && IsLate(e.Document) && IsNetwork(e);

        /// <summary>The error of a call that is worth nothing without a calculated value, to be thrown when <see cref="IsLate"/>.</summary>
        public static Exception NotNow(Document doc, string what) => MayWait(doc) ? Wait() : new BridgeToolException(GatewayErrorCodes.Busy, what + " " + MepCalculated.Reason);

        public static bool IsResult(Parameter p) => p.Definition is InternalDefinition { BuiltInParameter: var name } && IsResult(name);

        public static bool IsResult(BuiltInParameter name) => Known.GetOrAdd(name, n => MepCalculated.IsParameter(n.ToString()));

        /// <summary>A pipe, duct, fitting, terminal, piece of equipment, insulation or system; told without any parameter.</summary>
        public static bool IsNetwork(Element e) => !(e is ElementType) && !(e is ElectricalSystem)
            && (e is MEPSystem || IsNetwork(e.Category)
                || (e is FamilyInstance && MepElements.ManagerOf(e)?.Connectors is { } ends && ends.Cast<Connector>().Any(c => c.Domain is Domain.DomainHvac or Domain.DomainPiping)));

        public static bool IsNetwork(Category? category) => category != null && Categories.Contains(Ids.Of(category.Id));

        /// <summary>Waiting helps against a change that was there before the call, not against one of its own or an open transaction.</summary>
        private static bool Refuses(Document? doc) =>
            IsLate(doc) && (MayWait(doc!) && !doc!.IsModifiable && !Changed.Contains(doc.GetHashCode()) ? throw Wait() : true);

        private static bool MayWait(Document doc) => _waitsFor == doc.GetHashCode();

        private static NotQuietException Wait()
        {
            WasNotQuiet = true;
            return new NotQuietException();
        }

        private sealed class Written : IDisposable
        {
            public void Dispose() => _writing--;
        }
    }
}
