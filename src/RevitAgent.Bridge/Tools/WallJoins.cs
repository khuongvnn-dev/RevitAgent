namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// The ends of new walls. Revit joins an end that lies in another wall, draws it to the middle line of that one, and drags the outline of a wall
    /// that was drawn by its corners along. So such a wall is made with free ends, and Revit joins them in a step of its own, which is undone when
    /// the outline did not stay (<see cref="OutlineMatch"/> judges). 'join': false keeps the ends of any wall free.
    /// </summary>
    internal static class WallJoins
    {
        private const string Join = "join";
        private const string Step = "wall joins";

        /// <summary>Whether a wall item gives the corners of one face, so that its joins are tried after the commit.</summary>
        public static bool IsOutline(WireObject item)
        {
            try
            {
                return WallOutline.IsOne(Points.List(item["points"], LengthUnit.Feet, "points").Select(p => new[] { p.X, p.Y, p.Z }).ToList());
            }
            catch (BridgeToolException)
            {
                return false; // the handler says what is wrong with the points
            }
        }

        /// <summary>
        /// Does what 'join' says to a new route: its two ends stay free. The corners between its own walls are joined as always, else they would have a notch.
        /// Called before Revit computes the walls.
        /// </summary>
        /// <param name="line">The middle line that the walls were made on.</param>
        public static void Free(CreateItem item, IReadOnlyList<Wall> walls, IReadOnlyList<XYZ> line)
        {
            if (!item.Has(Join) || item.Flag(Join))
            {
                return;
            }

            if (line.Count > 2 && InPlan(line[0], line[line.Count - 1]) < Comparison.LengthTolerance)
            {
                item.Leave(Join, "the route is closed, so it has no end that could stay free.");
                return;
            }

            Disallow(item, walls[0], EndAt(walls[0], line[0]));
            Disallow(item, walls[walls.Count - 1], EndAt(walls[walls.Count - 1], line[line.Count - 1]));
            item.Place.NoJoin = true;
        }

        /// <summary>Puts the free ends of a route back to their points, if Revit had joined them before it was told not to.</summary>
        public static void Settle(CreateItem item, IReadOnlyList<Wall> walls, IReadOnlyList<XYZ> line)
        {
            if (item.Place.NoJoin && (PutBack(walls[0], line[0]) | PutBack(walls[walls.Count - 1], line[line.Count - 1])))
            {
                item.Doc.Regenerate();
            }
        }

        /// <summary>Frees both ends of a new wall with an outline before Revit computes it, whatever 'join' says.</summary>
        public static void FreeOutline(CreateItem item, Wall wall)
        {
            item.Place.NoJoin = item.Has(Join) && !item.Flag(Join);
            Disallow(item, wall, 0);
            Disallow(item, wall, 1);
        }

        /// <summary>Puts the outline back, if Revit had joined the wall before it was told not to: by its line, and if that is not enough as a whole.</summary>
        public static void SettleOutline(CreateItem item, Wall wall)
        {
            var corners = item.Place.Loops![0];
            var outline = OutlineOf(corners);
            if (Measure(wall, outline, false, Comparison.LengthTolerance) is { IsThere: false })
            {
                var ends = corners.OrderBy(p => outline.On(Numbers(p))[0]).ToList();
                if (PutBack(wall, ends[0]) | PutBack(wall, ends[ends.Count - 1]))
                {
                    item.Doc.Regenerate();
                }

                if (Measure(wall, outline, false, Comparison.LengthTolerance)?.Moved is { } by)
                {
                    ElementTransformUtils.MoveElement(item.Doc, wall.Id, new XYZ(-by * outline.Way[0], -by * outline.Way[1], 0));
                    item.Doc.Regenerate();
                }
            }
        }

        /// <summary>
        /// Lets Revit join the new walls with an outline, which it does when it commits. What moves an outline is undone, with all that it did to the walls
        /// around, and those ends stay free. Runs outside a transaction, after everything else of the call is made.
        /// </summary>
        public static void Try(Document doc, IEnumerable<CreateTools.Made> made, ModelEdit.FailureCollector failures)
        {
            var walls = made.Where(m => m.Asked.Place.Outside != null && !m.Asked.Place.NoJoin && m.Ids.Count > 0)
                .Select(m => (m.Asked, Id: m.Ids[0])).Where(w => doc.GetElement(w.Id) is Wall wall && IsFree(wall, 0) && IsFree(wall, 1))
                .Where(w => IsThere(doc, w)).ToList(); // one that is off already is told by the comparison
            string? refusal = null;
            if (walls.Count == 0 || Joined(doc, walls, failures, out refusal))
            {
                return;
            }

            foreach (var one in walls)
            {
                if (walls.Count > 1 && Joined(doc, new[] { one }, failures, out refusal))
                {
                    continue;
                }

                one.Asked.Notes.Add(OutlineMatch.FreeEnds(refusal));
            }
        }

        /// <summary>Compares the outline of a wall with its body as it is now, or with its sketch when it has no body (a curtain wall). Null when Revit gives neither.</summary>
        /// <param name="anyHeight">A value of 'set' decides the height, so only the shape and the place along the wall count.</param>
        public static OutlineMatch? Measure(Wall wall, WallOutline outline, bool anyHeight, double tolerance)
        {
            var (low, high) = (0.0, 0.0);
            var body = HostSolids.Solids(wall).SelectMany(s => s.Edges.Cast<Edge>()).SelectMany(e => Pieces(e.Tessellate(), outline)).ToList();
            if (body.Count == 0)
            {
                body = ((wall.Document.GetElement(wall.SketchId) as Sketch)?.Profile.Cast<CurveArray>() ?? Enumerable.Empty<CurveArray>())
                    .SelectMany(l => l.Cast<Curve>()).SelectMany(l => Pieces(l.Tessellate(), outline)).ToList();
            }
            else if (wall.Location is LocationCurve axis)
            {
                (low, high) = (Give(wall, axis, 0), Give(wall, axis, 1));
                (low, high) = outline.On(Numbers(axis.Curve.GetEndPoint(0)))[0] < outline.On(Numbers(axis.Curve.GetEndPoint(1)))[0] ? (low, high) : (high, low);
            }

            if (body.Count == 0)
            {
                return null;
            }

            var rise = anyHeight ? body.Min(e => Math.Min(e.From[1], e.To[1])) - outline.Face.Min(p => p[1]) : 0;
            return OutlineMatch.Of(outline.Face.Select(p => new[] { p[0], p[1] + rise }).ToList(), body, low, high, tolerance);
        }

        public static WallOutline OutlineOf(IEnumerable<XYZ> corners) => new WallOutline(corners.Select(Numbers).ToList());

        /// <summary>How far a join may move this end along the wall, or cut the body there: the thickness of the wall it is joined to; 0 when there is none.</summary>
        public static double Give(Wall wall, LocationCurve axis, int end) =>
            JoinedAt(wall, axis, end).OfType<Wall>().Where(w => w.WallType.Kind != WallKind.Curtain).Select(w => w.Width).DefaultIfEmpty(0).Max();

        public static IEnumerable<Element> JoinedAt(Wall wall, LocationCurve axis, int end) =>
            axis.get_ElementsAtJoin(end).Cast<Element>().Where(e => e != null && e.Id != wall.Id);

        /// <summary>Whether the end at this point is as free as 'join': false asked.</summary>
        public static void Compare(Comparison check, Wall wall, XYZ at)
        {
            var isFree = IsFree(wall, EndAt(wall, at));
            check.Value(Join, isFree, false, !isFree);
        }

        private static bool IsThere(Document doc, (CreateItem Asked, ElementId Id) made) =>
            doc.GetElement(made.Id) is Wall wall
            && Measure(wall, OutlineOf(made.Asked.Place.Loops![0]), made.Asked.Values.Any(v => Comparison.MovesUpOrDown(v.Value.BuiltIn)), Comparison.LengthTolerance) is { IsThere: true };

        /// <summary>Joins the ends of these walls and commits; undone, with everything it did to other walls, when one of the outlines moved.</summary>
        /// <param name="refusal">Why Revit did not do it; null when it did.</param>
        private static bool Joined(Document doc, IReadOnlyCollection<(CreateItem Asked, ElementId Id)> walls, ModelEdit.FailureCollector failures, out string? refusal)
        {
            refusal = null;
            using (var group = new TransactionGroup(doc, "RevitAgent: " + Step))
            {
                group.Start();
                var stays = false;
                var own = new ModelEdit.FailureCollector();
                try
                {
                    ModelEdit.InTransaction(
                        doc,
                        Step,
                        () =>
                        {
                            foreach (var wall in walls.Select(w => (Wall)doc.GetElement(w.Id)))
                            {
                                WallUtils.AllowWallJoinAtEnd(wall, 0);
                                WallUtils.AllowWallJoinAtEnd(wall, 1);
                            }
                        },
                        own);
                    stays = walls.All(w => IsThere(doc, w));
                }
                catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
                {
                    refusal = ModelEdit.Reason(ex); // the walls stay as they are
                }

                if (!stays)
                {
                    ModelEdit.End(doc, group.RollBack);
                    return false;
                }

                if (ModelEdit.End(doc, group.Assimilate) != TransactionStatus.Committed)
                {
                    refusal = "it did not finish the step and rolled it back";
                    return false;
                }

                failures.Add(own);
                return true;
            }
        }

        private static void Disallow(CreateItem item, Wall wall, int end)
        {
            try
            {
                WallUtils.DisallowWallJoinAtEnd(wall, end);
            }
            catch (RevitException ex)
            {
                if (item.Has(Join) && !item.Flag(Join))
                {
                    throw ToolArgs.Invalid("'join': false does not work for a wall of the type '" + Find.TypeName(wall.WallType) + "': " + ModelEdit.Reason(ex));
                }
            }
        }

        private static bool IsFree(Wall wall, int end) => !WallUtils.IsWallJoinAllowedAtEnd(wall, end);

        private static int EndAt(Wall wall, XYZ at) =>
            wall.Location is LocationCurve { Curve: { } line } && InPlan(line.GetEndPoint(1), at) < InPlan(line.GetEndPoint(0), at) ? 1 : 0;

        /// <summary>Draws the end of a straight wall that is nearest to the point back to it. False when it is there.</summary>
        private static bool PutBack(Wall wall, XYZ at)
        {
            var end = EndAt(wall, at);
            if (!(wall.Location is LocationCurve { Curve: Line line } axis) || InPlan(line.GetEndPoint(end), at) <= Comparison.LengthTolerance)
            {
                return false;
            }

            var (point, other) = (CreateModelKinds.At(at, line.GetEndPoint(end).Z), line.GetEndPoint(1 - end));
            axis.Curve = end == 0 ? Line.CreateBound(point, other) : Line.CreateBound(other, point);
            return true;
        }

        private static IEnumerable<(double[] From, double[] To)> Pieces(IList<XYZ> points, WallOutline outline)
        {
            var on = points.Select(p => outline.On(Numbers(p))).ToList();
            return on.Skip(1).Select((p, i) => (on[i], p));
        }

        private static double InPlan(XYZ a, XYZ b) => PlanGeometry.Distance(ReadBack.Flat(a), ReadBack.Flat(b));

        private static double[] Numbers(XYZ p) => new[] { p.X, p.Y, p.Z };
    }
}
