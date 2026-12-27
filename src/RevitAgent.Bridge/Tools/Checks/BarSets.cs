namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>One set of reinforcing bars: its box, and the centre line of each of its bars once somebody asks.</summary>
    internal sealed class BarSet
    {
        private readonly ModelSource _source;
        private List<List<P3>>? _bars;

        public BarSet(ModelSource source, Element element, Box box) => (_source, Element, Box) = (source, element, box);

        public Element Element { get; }

        public Box Box { get; }

        /// <summary>Why Revit does not give the lines; null when it does.</summary>
        public string? Unread { get; private set; }

        /// <summary>The bars that exist, each as straight pieces.</summary>
        public List<List<P3>> Bars => _bars ??= Read();

        public static List<BarSet> Of(ModelSource source) => new FilteredElementCollector(source.Doc)
            .WherePasses(new LogicalOrFilter(new List<ElementFilter> { new ElementClassFilter(typeof(Rebar)), new ElementClassFilter(typeof(RebarInSystem)), new ElementClassFilter(typeof(RebarContainer)) }))
            .Where(ModelSource.IsBuilt).Select(b => (Element: b, Box: source.BoxOf(b))).Where(b => b.Box != null).Select(b => new BarSet(source, b.Element, b.Box!.Value)).ToList();

        private List<List<P3>> Read()
        {
            try
            {
                return Lines().Select(Joined).Where(l => l.Count > 1).ToList();
            }
            catch (RevitException ex)
            {
                Unread = Attempt.Why(ex);
                return new List<List<P3>>();
            }
        }

        private IEnumerable<IEnumerable<Curve>> Lines()
        {
            const MultiplanarOption All = MultiplanarOption.IncludeAllMultiplanarCurves;
            switch (Element)
            {
                case Rebar bar:
                    return Positions(bar.NumberOfBarPositions, bar.DoesBarExistAtPosition).Select(i => bar.GetTransformedCenterlineCurves(false, false, false, All, i));
                case RebarInSystem bar:
                    return Positions(bar.NumberOfBarPositions, bar.DoesBarExistAtPosition).Select(i => bar.GetTransformedCenterlineCurves(false, false, false, i));
                case RebarContainer bars:
                    return Enumerable.Range(0, bars.ItemsCount).Select(bars.GetItem).SelectMany(item =>
                        Positions(item.NumberOfBarPositions, item.DoesBarExistAtPosition).Select(i => item.GetCenterlineCurves(false, false, false, All).Select(c => c.CreateTransformed(item.GetBarPositionTransform(i)))));
                default:
                    return Enumerable.Empty<IEnumerable<Curve>>();
            }
        }

        private static IEnumerable<int> Positions(int count, Func<int, bool> exists) => Enumerable.Range(0, count).Where(exists);

        private List<P3> Joined(IEnumerable<Curve> curves)
        {
            var points = new List<P3>();
            foreach (var p in curves.SelectMany(c => c.Tessellate()).Select(_source.Point))
            {
                if (points.Count == 0 || points[points.Count - 1].DistanceTo(p) > 1e-6)
                {
                    points.Add(p);
                }
            }

            return points;
        }
    }
}
