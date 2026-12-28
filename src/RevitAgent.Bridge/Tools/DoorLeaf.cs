namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;

    /// <summary>
    /// The opening side of one new door or window: turns it as <c>opens_to</c> and <c>hinge_at</c> of the item ask, and tells how it opens.
    /// What decides is the swing the family draws in plan (<see cref="DoorSwing"/>), not the name of a flip arrow.
    /// </summary>
    internal sealed class DoorLeaf
    {
        private const int MaxOthers = 6; // instances of the same type to look at
        private const int MaxCuts = 6; // heights at which one plan is cut
        private const double AboveSill = 100 * CreateModelKinds.Millimeter;

        private const double OnTheLine = CreateModelKinds.Millimeter; // a point nearer to the wall line or to the middle of the door says nothing

        private readonly CreateItem _item;
        private readonly FamilyInstance _door;
        private readonly Level _level;
        private readonly double _wall;
        private readonly double[]? _opensTo;
        private readonly double[]? _hingeAt;
        private DoorSwing? _swing;
        private bool _onlyLooked; // nothing is made for it, so a swing can be there that no plan shows
        private string? _noSwing; // why none was found

        public DoorLeaf(CreateItem item, FamilyInstance door, Level level, Wall? wall)
        {
            _item = item;
            _door = door;
            _level = level;
            _wall = wall?.Width ?? 1;
            _opensTo = PointOf(item, "opens_to");
            _hingeAt = PointOf(item, "hinge_at");
        }

        /// <summary>
        /// Turns the doors and windows of all items at once, because reading a swing needs the model computed and a plan to read it in.
        /// Returns what is wrong with the points of an item.
        /// </summary>
        public static List<string> Settle(Document doc, IReadOnlyList<CreateTools.Made> made)
        {
            var leaves = made.Where(m => m.Asked.Door != null).Select(m => (m.Item, m.Kind, Leaf: m.Asked.Door!)).ToList();
            if (leaves.Count == 0)
            {
                return new List<string>();
            }

            doc.Regenerate();
            var problems = leaves.Select(l => (l.Item, l.Kind, Problem: l.Leaf.Problem())).Where(p => p.Problem != null)
                .Select(p => "items[" + p.Item + "] (" + p.Kind + "): " + p.Problem).ToList();
            if (problems.Count > 0)
            {
                return problems;
            }

            try
            {
                Measure(doc, leaves.Select(l => l.Leaf).ToList());
                for (var round = 0; round < 2; round++) // the second one corrects a family whose flips do more than their name says
                {
                    var turned = leaves.Select(l => l.Leaf).Where(l => l.Turn()).ToList();
                    if (turned.Count == 0)
                    {
                        break;
                    }

                    doc.Regenerate();
                    Measure(doc, turned);
                }
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException ex)
            {
                leaves.ForEach(l => l.Leaf._item.Notes.Add("its opening side could not be read or changed: " + ModelEdit.Reason(ex)));
                return problems;
            }

            foreach (var (_, _, leaf) in leaves)
            {
                leaf.Note();
            }

            return problems;
        }

        /// <summary>
        /// Reads how a door that is in the model opens, without changing anything: in the plans of its level, else as another instance of its type
        /// is drawn in one, else in a plan made for it and undone again, else among everything the family contains.
        /// </summary>
        /// <param name="plans">The plans of a level.</param>
        /// <param name="known">The swings found so far, by type.</param>
        /// <param name="ownPlan">Adds to <paramref name="known"/> what a plan made for this door shows, and says why there is no swing when there is none.</param>
        public static DoorLeaf Look(CreateItem item, FamilyInstance door, Level level, Wall? wall, Func<ElementId, IReadOnlyList<ViewPlan>> plans, Dictionary<ElementId, DoorSwing> known, Func<DoorLeaf, string> ownPlan)
        {
            var leaf = new DoorLeaf(item, door, level, wall) { _onlyLooked = true };
            if (!(door.Location is LocationPoint) || leaf.ReadIn(plans(level.Id)))
            {
                return leaf;
            }

            if (!known.TryGetValue(door.Symbol.Id, out var swing))
            {
                known[door.Symbol.Id] = swing = new FilteredElementCollector(door.Document).WherePasses(new FamilyInstanceFilter(door.Document, door.Symbol.Id)).Cast<FamilyInstance>()
                    .Where(d => d.Id != door.Id && d.Location is LocationPoint).GroupBy(d => d.LevelId).Where(g => plans(g.Key).Count > 0).SelectMany(g => g.Take(2)).Take(MaxOthers)
                    .Select(d => new DoorLeaf(item, d, level, d.Host as Wall)).FirstOrDefault(l => l.ReadIn(plans(l._door.LevelId)))?._swing ?? Nothing;
            }

            if (swing.Leaves == 0)
            {
                leaf._noSwing = ownPlan(leaf);
                swing = known[door.Symbol.Id];
            }

            if (swing.Leaves > 0)
            {
                leaf._swing = swing.For(leaf.At, Flat(door.FacingOrientation), Flat(door.HandOrientation));
            }
            else
            {
                leaf.ReadIn(new Options { IncludeNonVisibleObjects = true });
            }

            return leaf;
        }

        /// <summary>The points of the item say a side, and the model has one.</summary>
        public bool CanCompare => _swing != null && Problem() == null;

        /// <summary>Tells what the item asks about the opening side and cannot be seen in the model.</summary>
        public void Tell(DesignGaps gaps)
        {
            if (_swing == null || Problem() != null)
            {
                gaps.Add(_swing == null ? "Revit gives this family no point" : Problem()!, DoorSwing.OpensTo, DoorSwing.HingeAt);
                return;
            }

            foreach (var (why, properties) in _swing.NotSeen(_noSwing ?? DoorSwing.NoPlanShowsIt(_level.Name)))
            {
                gaps.Add(why, properties);
            }
        }

        public FamilyInstance Door => _door;

        public Level Level => _level;

        /// <summary>One more instance, of any type and level, to see how it opens.</summary>
        public DoorLeaf Like(FamilyInstance door, Level level) => new DoorLeaf(_item, door, level, door.Host as Wall);

        public DoorSwing? Swing => _swing;

        /// <summary>Adds to the row of the door in the answer how it stands and opens.</summary>
        public void Describe(WireObject row)
        {
            row["facing"] = Comparison.Direction(Flat(_door.FacingOrientation));
            row["hand"] = Comparison.Direction(Flat(_door.HandOrientation));
            if (_swing is not { Leaves: > 0 } swing)
            {
                return; // nothing is drawn: the row must not claim to know
            }

            row["opens_toward"] = swing.Side == 0 ? "both sides" : Comparison.Direction(Toward(swing.Side));
            if (swing.HingePoint is { } hinge)
            {
                row["hinge_at"] = hinge.Select(v => (object?)Unit.FromFeet(v)).ToList();
            }
        }

        public void Compare(Comparison check)
        {
            if (_swing is not { } swing)
            {
                return;
            }

            if (_opensTo != null && Wanted(_opensTo, _door.FacingOrientation) is var side && (swing.Leaves == 0 ? !_onlyLooked : swing.Side != 0))
            {
                check.Side("opens_to", Toward(side), Toward(swing.Leaves == 0 ? 1 : swing.Side));
            }

            if (_hingeAt != null && swing.Hinge != 0)
            {
                check.End("hinge_at", Wanted(_hingeAt, _door.HandOrientation) == swing.Hinge, _hingeAt, swing.HingePoint);
            }
        }

        private LengthUnit Unit => _item.Unit ?? LengthUnit.Feet;

        /// <summary>A window mostly draws no swing, and nobody misses it; for a door or an asked side it is worth a plan made for the purpose.</summary>
        private bool Matters => _opensTo != null || _hingeAt != null || (_door.Category != null && Ids.Of(_door.Category.Id) == (long)BuiltInCategory.OST_Doors);

        private double[] At => Flat(((LocationPoint)_door.Location).Point);

        private string? Problem()
        {
            if (!(_door.Location is LocationPoint))
            {
                return _opensTo == null && _hingeAt == null ? null : "Revit gives this family no point, so opens_to and hinge_at cannot be used. Leave them out.";
            }

            return _opensTo != null && Wanted(_opensTo, _door.FacingOrientation) == 0
                ? "'opens_to' lies on the line of the wall. Pass a point in the room the leaf opens into."
                : _hingeAt != null && Wanted(_hingeAt, _door.HandOrientation) == 0
                    ? "'hinge_at' is in the middle of the opening. Pass a point at the jamb with the hinge."
                    : null;
        }

        /// <summary>Flips what is not as asked; false when there is nothing to flip.</summary>
        private bool Turn()
        {
            var (facing, hand) = _swing!.Flips(
                _opensTo == null ? 0 : Wanted(_opensTo, _door.FacingOrientation),
                _hingeAt == null ? 0 : Wanted(_hingeAt, _door.HandOrientation));
            var turned = facing && _door.CanFlipFacing && _door.flipFacing();
            return (hand && _door.CanFlipHand && _door.flipHand()) || turned;
        }

        private void Note()
        {
            var swing = _swing!;
            var (facing, hand) = swing.Leaves == 0 && !(_door.Location is LocationPoint) ? (false, false) : swing.Flips(
                _opensTo == null ? 0 : Wanted(_opensTo, _door.FacingOrientation),
                _hingeAt == null ? 0 : Wanted(_hingeAt, _door.HandOrientation));
            if ((facing && !_door.CanFlipFacing) || (hand && !_door.CanFlipHand))
            {
                _item.Notes.Add("this family has no flip arrow for the asked opening side; use another family or type.");
            }

            if (_opensTo != null && swing.Leaves == 0)
            {
                _item.Notes.Add("the family draws no swing in plan: opens_to was used for the side it faces.");
            }
            else if (_opensTo != null && swing.Side == 0)
            {
                _item.Notes.Add("opens_to not used: the family opens to both sides.");
            }

            if (_hingeAt != null && swing.Hinge == 0 && swing.Leaves > 0)
            {
                _item.Notes.Add("hinge_at not used: the family has hinges at both ends."); // so also where it was asked
            }
            else if (_hingeAt != null && swing.Hinge == 0)
            {
                _item.Leave("hinge_at", "the family draws no swing in plan, so nothing tells where its hinge is.");
            }

            // The directions are in the row of the element, so that one text can stand for all doors of the call.
            if (Matters && _opensTo == null)
            {
                _item.Notes.Add(swing.Leaves > 0
                    ? "opens_to not given: opens_toward and hinge_at in 'elements' say how it opens now."
                    : "opens_to not given, and the family draws no swing in plan: only its facing is known, see 'elements'.");
            }
            else if (_opensTo != null && _hingeAt == null && swing.Leaves == 1)
            {
                _item.Notes.Add("hinge_at not given: hinge_at in 'elements' says where the hinge is now.");
            }
        }

        private int Wanted(double[] point, XYZ direction) => DoorSwing.SideOf(point, At, Flat(direction), OnTheLine);

        private double[] Toward(int side) => Flat(_door.FacingOrientation).Select(v => v * side).ToArray();

        // ---- the swing ----

        /// <summary>
        /// Reads the arcs in a plan of the level, else in a plan made for it and undone again, else among everything the family contains.
        /// The last one also finds lines the family hides, so it comes last.
        /// </summary>
        private static void Measure(Document doc, List<DoorLeaf> leaves)
        {
            foreach (var level in leaves.Where(l => l._door.Location is LocationPoint).GroupBy(l => l._level.Id))
            {
                var open = level.ToList();
                var plan = new FilteredElementCollector(doc).OfClass(typeof(ViewPlan)).Cast<ViewPlan>()
                    .FirstOrDefault(v => !v.IsTemplate && v.ViewType == ViewType.FloorPlan && v.GenLevel?.Id == level.Key);
                open = open.Where(l => !(plan != null && l.ReadIn(new Options { View = plan })) && l.Matters).ToList();

                if (open.Count > 0)
                {
                    using (var attempt = ModelEdit.Attempt(doc))
                    {
                        try
                        {
                            ReadInNewPlan(doc, open[0]._level, open);
                            open = open.Where(l => l._swing is not { Leaves: > 0 }).ToList();
                        }
                        catch (Autodesk.Revit.Exceptions.ApplicationException)
                        {
                            // this model allows no such plan; the family itself is read below
                        }

                        attempt.RollBack();
                    }
                }

                foreach (var leaf in open)
                {
                    leaf.ReadIn(new Options { IncludeNonVisibleObjects = true });
                }
            }

            foreach (var leaf in leaves.Where(l => l._swing == null))
            {
                leaf._swing = Nothing;
            }
        }

        /// <summary>
        /// Reads swings in a new plan of the level that shows as many as it can: detail level Fine, doors and windows on, no crop, and cut through the
        /// openings that the usual height misses. The caller undoes the plan.
        /// </summary>
        /// <param name="perType">So many instances of a type are read, and only those that the plan shows; null: every leaf for itself.</param>
        /// <returns>The types that the plan shows without a swing; one whose instances are all hidden in it is not among them. Null when this document has no type of floor plan.</returns>
        internal static List<ElementId>? ReadInNewPlan(Document doc, Level level, IReadOnlyCollection<DoorLeaf> leaves, int? perType = null)
        {
            var type = TemporaryView.TypeOf(doc, ViewFamily.FloorPlan, ElementTypeGroup.ViewTypeFloorPlan);
            if (type == null)
            {
                return null;
            }

            var plan = ViewPlan.Create(doc, type, level.Id);
            TemporaryView.Plain(plan, ViewDetailLevel.Fine);
            foreach (var category in new[] { BuiltInCategory.OST_Doors, BuiltInCategory.OST_Windows })
            {
                Show(plan, Category.GetCategory(doc, category));
            }

            TemporaryView.Try(() => plan.CropBoxActive = false);
            doc.Regenerate();

            var sample = new SwingSample(leaves.Select(l => (Ids.Of(l._door.Id), Ids.Of(perType == null ? l._door.Id : l._door.Symbol.Id), l.JustAboveSill())), perType ?? 1, MaxCuts);
            void Read(double? cut)
            {
                var shown = perType == null ? null : new HashSet<ElementId>(new FilteredElementCollector(doc, plan.Id).OfClass(typeof(FamilyInstance)).ToElementIds());
                foreach (var leaf in leaves)
                {
                    var id = Ids.Of(leaf._door.Id);
                    if (sample.Wants(id, shown == null || shown.Contains(leaf._door.Id)))
                    {
                        sample.Read(id, cut, leaf.ReadIn(new Options { View = plan }));
                    }
                }
            }

            Read(null);
            while (sample.NextCut() is { } height)
            {
                TemporaryView.SetRange(plan, level, height + 1, height, Math.Min(level.ProjectElevation, height));
                doc.Regenerate();
                Read(height);
            }

            return sample.WithoutSwing.Select(Ids.Make).ToList();
        }

        /// <summary>With its subcategories: the swing often has one of its own, which the template of new plans can hide.</summary>
        private static void Show(View plan, Category? category)
        {
            if (category != null)
            {
                foreach (var c in new[] { category }.Concat(category.SubCategories.Cast<Category>()).ToList())
                {
                    TemporaryView.Try(() => plan.SetCategoryHidden(c.Id, false));
                }
            }
        }

        private double? JustAboveSill() =>
            ReadBack.Above(_door, _door.LevelId, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM) is { } sill ? Math.Round(sill + AboveSill, 1) : (double?)null;

        private static DoorSwing Nothing => DoorSwing.Read(new double[2], new double[] { 0, 1 }, new double[] { 1, 0 }, 0, Enumerable.Empty<DoorSwing.Arc>());

        private bool ReadIn(IEnumerable<ViewPlan> plans) => plans.Any(p => ReadIn(new Options { View = p }));

        /// <summary>True when a swing was found.</summary>
        private bool ReadIn(Options options)
        {
            _swing = DoorSwing.Read(At, Flat(_door.FacingOrientation), Flat(_door.HandOrientation), _wall, Arcs(_door.get_Geometry(options)).ToList());
            return _swing.Leaves > 0;
        }

        private static IEnumerable<DoorSwing.Arc> Arcs(GeometryElement? geometry)
        {
            foreach (var part in geometry ?? Enumerable.Empty<GeometryObject>())
            {
                if (part is GeometryInstance nested)
                {
                    foreach (var arc in Arcs(nested.GetInstanceGeometry()))
                    {
                        yield return arc;
                    }
                }
                else if (part is Arc { IsBound: true } arc && Math.Abs(arc.Normal.Z) > 0.999)
                {
                    yield return new DoorSwing.Arc(
                        Flat(arc.Center),
                        arc.Radius,
                        arc.Length / arc.Radius * 180 / Math.PI,
                        new[] { 0, 0.25, 0.5, 0.75, 1 }.Select(t => Flat(arc.Evaluate(t, true))).ToArray());
                }
            }
        }

        private static double[] Flat(XYZ v) => new[] { v.X, v.Y };

        private static double[]? PointOf(CreateItem item, string name)
        {
            var value = item.Key(name);
            return value == null ? null : Flat(Points.Parse(value, item.Unit ?? throw LengthUnit.Missing("'" + name + "'"), name));
        }
    }
}
