namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Where the outside is for the walls of one call that do not say it themselves. All its walls are read before the first one is asked about,
    /// because the last one closes the outline; the walls that stand in the model already count too. The decision is in <see cref="WallPlan"/>.
    /// </summary>
    internal sealed class WallSides
    {
        private const double OnTop = 50 / 304.8;
        private const double Rounding = 0.01; // of the height of a cut, by which walls are taken together

        private readonly Document _doc;
        private readonly Func<int, CreateItem?> _read;
        private readonly Others _others;
        private readonly SortedDictionary<int, Asked?> _asked = new SortedDictionary<int, Asked?>(); // null: could not be read yet
        private readonly Dictionary<int, List<OuterSide>> _sides = new Dictionary<int, List<OuterSide>>(); // one per wall of the route
        private List<StandingWall>? _standing;

        /// <param name="items">The items of the call; only those of kind wall count.</param>
        /// <param name="read">The item with this index, new and only for reading; null when it cannot be read.</param>
        public WallSides(Document doc, List<object?> items, Func<int, CreateItem?> read, Others others)
        {
            (_doc, _read, _others) = (doc, read, others);
            for (var i = 0; i < items.Count; i++)
            {
                if (items[i] is WireObject raw && string.Equals(WireValues.AsString(raw["kind"])?.Trim(), "wall", StringComparison.OrdinalIgnoreCase))
                {
                    _asked[i] = null;
                }
            }
        }

        /// <summary>Which walls count beside those of the items.</summary>
        internal enum Others
        {
            None,
            Model,

            /// <summary>The walls of the model, among which those of the items may stand already.</summary>
            BuiltModel,
        }

        /// <summary>The walls of model_create_elements.</summary>
        public static WallSides OfCall(ToolContext ctx, Document doc, LengthUnit? unit, List<object?> items) =>
            new WallSides(doc, items, i => new CreateItem(ctx, doc, (WireObject)items[i]!, unit), Others.Model);

        /// <summary>Where the outside is for the wall or the route of the item, seen along its points.</summary>
        public OuterSide Of(int index) => OuterSide.OfRoute(Each(index));

        /// <summary>The same for every wall of the route.</summary>
        public IReadOnlyList<OuterSide> Each(int index)
        {
            if (!_sides.ContainsKey(index))
            {
                Look(); // an item whose level or type is made in the same call can be read only now
            }

            return _sides.TryGetValue(index, out var sides) ? sides : new List<OuterSide>();
        }

        // ---- what is said about it ----

        /// <summary>The notes of a call about the outer sides it chose, and about those that nothing told.</summary>
        public static IEnumerable<string> Notes(Document doc, IEnumerable<(int Item, CreateItem Asked, IReadOnlyList<ElementId> Ids)> items)
        {
            var told = new List<(int Item, bool Turned, string? Faces)>();
            foreach (var (item, asked, ids) in items)
            {
                if (asked.Place.Wall is not { Outside: { } outside } placement || outside.Why == OuterSide.Part || ids.Select(id => doc.GetElement(id)).OfType<Wall>().ToList() is not { Count: > 0 } walls)
                {
                    continue;
                }

                // Of a single layer nobody sees the sides; but with a face as its line the turn decides where the wall stands.
                var type = walls[0].WallType;
                var turned = placement.Flip;
                var shows = Matters(type) && !(IsSame(type) && type.GetCompoundStructure() is not { LayerCount: > 1 });
                if (turned ? shows || Math.Abs((2 * placement.Depth) - placement.Width) > CreateModelKinds.Millimeter : outside.Side == null && shows)
                {
                    told.Add((item, turned, turned || walls.Count > 1 ? null : OuterSideText.Direction(walls[0].Orientation.X, walls[0].Orientation.Y)));
                }
            }

            return OuterSideText.Notes(told);
        }

        /// <summary>Adds to the row of a wall where its outer side is now, when one can see which side that is.</summary>
        public static void Describe(Element e, WireObject row)
        {
            if (e is Wall wall && IsLayered(wall))
            {
                row["outer_side"] = OuterSideText.Pair(wall.Orientation.X, wall.Orientation.Y);
            }
        }

        /// <summary>Whether one can see, or the type says, which side of the wall is the outer one.</summary>
        public static bool Matters(WallType type) => type.Kind != WallKind.Curtain && (type.Function == WallFunction.Exterior || !IsSame(type));

        /// <summary>The same for a wall that is there: a stacked one is asked for the types of its parts.</summary>
        public static bool Matters(Wall wall) => wall.IsStackedWall ? wall.WallType.Function == WallFunction.Exterior || IsLayered(wall) : Matters(wall.WallType);

        /// <summary>Whether one can see from which side one looks at the wall.</summary>
        public static bool IsLayered(Wall wall) =>
            wall.IsStackedWall ? wall.GetStackedWallMemberIds().Select(id => wall.Document.GetElement(id)).OfType<Wall>().Any(w => !IsSame(w.WallType)) : !IsSame(wall.WallType);

        /// <summary>Whether the layers are the same from both sides. A stacked wall has several types, which only its elements tell: taken as different.</summary>
        public static bool IsSame(WallType type) =>
            type.Kind == WallKind.Curtain || (type.Kind != WallKind.Stacked && (!(type.GetCompoundStructure() is { } layers)
                || (layers.IsVerticallyHomogeneous() && OuterSideText.IsSame(layers.GetLayers().Select(l => (l.Function.ToString(), l.Width, Ids.Of(l.MaterialId))).ToList()))));

        // ---- the plans ----

        private void Look()
        {
            var fresh = new List<(int Index, Asked Wall)>();
            foreach (var index in _asked.Where(a => a.Value == null).Select(a => a.Key).ToList())
            {
                if (Read(index) is { } wall)
                {
                    _asked[index] = wall;
                    fresh.Add((index, wall));
                }
            }

            _standing ??= _others == Others.None ? new List<StandingWall>() : ModelSource.All(_doc, new List<RevitLinkInstance>()).SelectMany(StandingWall.Of).ToList();

            foreach (var slice in fresh.GroupBy(f => (Height: Math.Round(f.Wall.Slice, 2), f.Wall.OnTop)))
            {
                var z = slice.Key.Height;
                var spare = slice.Key.OnTop ? OnTop : Rounding;
                var edges = new List<RoomEdge>();
                var tops = new List<double>();
                var places = new Dictionary<int, (int First, int Count)>();
                foreach (var (index, wall) in _asked.Where(a => a.Value is { } w && w.Low - spare <= z && w.High + spare >= z).Select(a => (a.Key, a.Value!)))
                {
                    places[index] = (edges.Count, wall.Edges.Count);
                    edges.AddRange(wall.Edges);
                    tops.AddRange(wall.Edges.Select(_ => wall.High));
                }

                var asked = edges.Count;
                foreach (var wall in _standing.Where(w => w.Low - spare <= z && w.High + spare >= z))
                {
                    edges.AddRange(wall.Edges);
                    tops.AddRange(wall.Edges.Select(_ => wall.High));
                }

                var plan = new WallPlan(edges, RoomGaps.Hairline);
                foreach (var (index, wall) in slice)
                {
                    var (first, count) = places[index];
                    _sides[index] = Enumerable.Range(first, count).Select(i =>
                        plan.Of(i, whole => tops[whole] <= wall.Low + OnTop || (_others == Others.BuiltModel && whole >= asked))).ToList();
                }
            }
        }

        private Asked? Read(int index)
        {
            try
            {
                if (_read(index) is not { } item)
                {
                    return null;
                }

                var outside = CreateModelKinds.ReadWall(item, TypeOf(item));
                var (placement, points) = (item.Place.Wall!, item.Place.Points!);
                var low = points.Min(p => p.Z);
                if (outside != null)
                {
                    // The corners of a face: its foot, drawn so that its outer side is on the left.
                    var along = new XYZ(outside.Y, -outside.X, 0);
                    double At(XYZ p) => (p - points[0]).DotProduct(along);
                    var (from, to) = (points.OrderBy(At).First(), points.OrderBy(At).Last());
                    return new Asked(new List<RoomEdge> { Edge(from, to, 2 * Math.Max(placement.Depth, placement.Width - placement.Depth)) }, low, points.Max(p => p.Z), low, onTop: true);
                }

                var level = item.Place.Level!;
                var height = placement.HeightFrom(low, () => CreateModelKinds.LevelAbove(item, level, low), CreateModelKinds.Sets(item, BuiltInParameter.WALL_USER_HEIGHT_PARAM), CreateModelKinds.DefaultHeight).Height;

                // As long as nobody knows the outer side, a line that is not the middle has the body on either side.
                var known = item.Has("flip");
                var line = known ? placement.Centers(points) : points;
                var width = known ? placement.Width : 2 * Math.Max(placement.Depth, placement.Width - placement.Depth);
                return new Asked(Enumerable.Range(1, line.Count - 1).Select(i => Edge(line[i - 1], line[i], width)).ToList(), low, low + height, low + Math.Min(WallPlan.CutAbove, height / 2), onTop: false);
            }
            catch (Exception ex) when (ex is BridgeToolException || ex is RevitException || ex is FormatException)
            {
                return null; // told when the item itself is made
            }

            static RoomEdge Edge(XYZ a, XYZ b, double width) => new RoomEdge(0, "wall", ModelSource.Of(a), ModelSource.Of(b), width);
        }

        private WallType TypeOf(CreateItem item)
        {
            try
            {
                return CreateModelKinds.TypeOf<WallType>(item, ElementTypeGroup.WallType);
            }
            catch (BridgeToolException)
            {
                return Find.Types(_doc, typeClass: typeof(WallType)).Cast<WallType>().First(t => t.Kind == WallKind.Basic); // made later in this call: only its thickness is missing
            }
        }

        /// <summary>A wall of the call: its lines in the plan, from where to where it reaches and the height at which the plan is cut for it.</summary>
        private sealed class Asked
        {
            public Asked(List<RoomEdge> edges, double low, double high, double slice, bool onTop) => (Edges, Low, High, Slice, OnTop) = (edges, low, high, slice, onTop);

            public List<RoomEdge> Edges { get; }

            public double Low { get; }

            public double High { get; }

            public double Slice { get; }

            /// <summary>A gable: the walls it stands on tell its outer side.</summary>
            public bool OnTop { get; }
        }
    }

    /// <summary>A wall of the model or of a link as it stands in the plan. The parts of a stacked wall are left out, the wall itself counts.</summary>
    internal sealed class StandingWall
    {
        private StandingWall(ModelSource source, Wall wall, Curve axis, Box box)
        {
            (Source, Wall, IsStraight, Low, High) = (source, wall, axis is Line, box.Min.Z, box.Max.Z);
            var points = axis is Line ? new[] { axis.GetEndPoint(0), axis.GetEndPoint(1) } : axis.Tessellate().ToArray();
            var width = wall.WallType.Kind == WallKind.Curtain ? 0 : wall.Width;
            Edges = Enumerable.Range(1, points.Length - 1).Select(i => new RoomEdge(Ids.Of(wall.Id), "wall", source.Point(points[i - 1]), source.Point(points[i]), width)).ToList();
        }

        public ModelSource Source { get; }

        public Wall Wall { get; }

        public bool IsStraight { get; }

        public double Low { get; }

        public double High { get; }

        public List<RoomEdge> Edges { get; }

        public static IEnumerable<StandingWall> Of(ModelSource source) =>
            new FilteredElementCollector(source.Doc).OfClass(typeof(Wall)).Cast<Wall>().Where(w => ModelSource.IsBuilt(w) && !w.IsStackedWallMember)
                .Select(w => w.Location is LocationCurve { Curve: { IsBound: true } axis } && source.BoxOf(w) is { } box ? new StandingWall(source, w, axis, box) : null)
                .Where(w => w != null).Select(w => w!);
    }
}
