namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.Creation;
    using Autodesk.Revit.DB;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.ShopDrawing;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using Document = Autodesk.Revit.DB.Document;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Cuts openings and measures each one on the faces of its host. The API does not say how it reads the profile of an opening in a slope or in
    /// a beam, so the possible ways are tried in turn, and the first that gives the asked hole stays.
    /// </summary>
    internal sealed class HoleCutter
    {
        private readonly Document _doc;
        private readonly CheckUnit _unit;
        private readonly Dictionary<ElementId, List<HostFace>> _faces = new Dictionary<ElementId, List<HostFace>>();

        public HoleCutter(Document doc, CheckUnit unit)
        {
            _doc = doc;
            _unit = unit;
            Source = ModelSource.Own(doc);
        }

        public ModelSource Source { get; }

        /// <summary>Why Revit cannot cut an opening into this element; null when it can.</summary>
        public static string? Refuses(Element host) => host switch
        {
            Wall { WallType: { Kind: WallKind.Curtain } } => "a curtain wall has no opening: change its panels",
            Wall { Location: LocationCurve { Curve: Line _ } } => null,
            Wall _ => "only straight walls can be cut and measured: draw this opening by hand",
            Floor _ => null,
            RoofBase _ => null,
            Ceiling _ => null,
            FamilyInstance f when CheckRun.Is(f, BuiltInCategory.OST_StructuralFraming) || CheckRun.Is(f, BuiltInCategory.OST_StructuralColumns) => null,
            _ => "Revit cuts openings into walls, floors, roofs, ceilings, beams, braces and structural columns, not into " + (host.Category?.Name ?? "this"),
        };

        /// <summary>A round hole in a wall: Revit has only rectangular openings there, so the profile of the wall gets a circle.</summary>
        public static bool NeedsProfile(Element host, Hole hole) => host is Wall && hole.Round;

        public List<HostFace> FacesOf(Element host) => _faces.TryGetValue(host.Id, out var faces) ? faces : Read(host);

        /// <summary>The faces as they are now, after a change.</summary>
        public List<HostFace> Read(Element host) => _faces[host.Id] = HostSolids.Faces(Source, host);

        /// <summary>Cuts all holes; one that does not become what was asked is taken away again and gets its <see cref="Hole.Why"/>.</summary>
        public Dictionary<Hole, Opening> Cut(List<(Element Host, Hole Hole)> holes, Action stopWhenLate)
        {
            // All at once with the usual way: Revit computes the model once instead of once per hole.
            var made = new Dictionary<Hole, Opening>();
            foreach (var (host, hole) in holes)
            {
                stopWhenLate();
                try
                {
                    made[hole] = Ways(host, hole).First()();
                }
                catch (RevitException)
                {
                    // tried again below, where the reason is kept
                }
            }

            _doc.Regenerate();
            _faces.Clear();
            var wrong = holes.Where(h => !made.ContainsKey(h.Hole) || HoleMeasure.Wrong(FacesOf(h.Host), h.Hole, _unit) != null).ToList();
            var gone = wrong.Where(h => made.ContainsKey(h.Hole)).Select(h => made[h.Hole].Id).ToList();
            if (gone.Count > 0)
            {
                _doc.Delete(gone);
            }

            foreach (var (host, hole) in wrong)
            {
                stopWhenLate();
                made.Remove(hole);
                if (TryWays(host, hole) is { } opening)
                {
                    made[hole] = opening;
                }

                _faces.Remove(host.Id);
            }

            return made;
        }

        /// <summary>
        /// Cuts round holes into walls through their profiles. Runs outside a transaction: a sketch is edited in a mode of its own. Each wall is one
        /// step that is rolled back when a hole in it is not as asked.
        /// </summary>
        /// <param name="mustWork">An error ends the call; otherwise it becomes the <see cref="Hole.Why"/> of the holes in that wall.</param>
        /// <param name="stopWhenLate">Asked before each wall. What it throws ends the call and is no reason of one wall.</param>
        public void CutProfiles(List<(Element Host, Hole Hole)> holes, ModelEdit.FailureCollector failures, bool mustWork, Action stopWhenLate)
        {
            foreach (var ofWall in holes.GroupBy(h => h.Host.Id))
            {
                stopWhenLate();
                var (wall, circles) = ((Wall)_doc.GetElement(ofWall.Key), ofWall.Select(h => h.Hole).ToList());
                using (var group = new TransactionGroup(_doc, "RevitAgent: round openings"))
                {
                    group.Start();
                    try
                    {
                        EditProfile(wall, circles, failures);
                        var faces = Read(wall);
                        if (circles.Select(c => HoleMeasure.Wrong(faces, c, _unit)).FirstOrDefault(w => w != null) is { } wrong)
                        {
                            throw new BridgeToolException(GatewayErrorCodes.Conflict, "the round opening did not become what was asked: " + wrong);
                        }

                        ModelEdit.End(_doc, group.Assimilate);
                    }
                    catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
                    {
                        ModelEdit.End(_doc, group.RollBack);
                        _faces.Remove(wall.Id);
                        var reason = ModelEdit.Reason(ex).TrimEnd('.') + ". A round hole goes into the profile of its wall; that works in other walls, but Revit refuses it in this one. A rectangular opening needs no profile";
                        if (mustWork)
                        {
                            throw new BridgeToolException(GatewayErrorCodes.Conflict, "wall " + Ids.Of(wall.Id) + ": " + reason + ".");
                        }

                        circles.ForEach(c => c.Why = reason);
                    }
                }
            }
        }

        /// <summary>The outline of a hole around <paramref name="center"/>, in the coordinates of the model or in those behind <paramref name="local"/>.</summary>
        public static CurveArray Profile(Hole hole, P3 center, Transform? local = null)
        {
            var by = center - hole.Center;
            var curves = hole.Round
                ? Circle(hole, CreateSleeveKind.ToXyz(center))
                : hole.Corners.Select((c, i) => (Curve)Line.CreateBound(CreateSleeveKind.ToXyz(c + by), CreateSleeveKind.ToXyz(hole.Corners[(i + 1) % 4] + by)));
            return CreateOpeningKind.Curves(local == null ? curves : curves.Select(c => c.CreateTransformed(local)));
        }

        private static IEnumerable<Curve> Circle(Hole hole, XYZ center)
        {
            var (u, v) = (CreateSleeveKind.ToXyz(hole.Frame.U), CreateSleeveKind.ToXyz(hole.Frame.V));
            return new Curve[] { Arc.Create(center, hole.Width / 2, 0, Math.PI, u, v), Arc.Create(center, hole.Width / 2, Math.PI, 2 * Math.PI, u, v) };
        }

        private Opening? TryWays(Element host, Hole hole)
        {
            string? why = null;
            foreach (var way in Ways(host, hole))
            {
                using (var attempt = ModelEdit.Attempt(_doc))
                {
                    string? wrong;
                    try
                    {
                        var opening = way();
                        _doc.Regenerate();
                        wrong = HoleMeasure.Wrong(Read(host), hole, _unit);
                        if (wrong == null)
                        {
                            attempt.Commit();
                            return opening;
                        }
                    }
                    catch (RevitException ex)
                    {
                        wrong = "Revit refuses it: " + ModelEdit.Reason(ex);
                    }

                    attempt.RollBack();
                    why ??= wrong;
                }
            }

            hole.Why = why ?? "Revit has no way to cut it";
            return null;
        }

        /// <summary>The calls that can mean this hole, the likely one first.</summary>
        private IEnumerable<Func<Opening>> Ways(Element host, Hole hole)
        {
            var create = _doc.Create;
            if (host is Wall wall)
            {
                yield return () => create.NewOpening(wall, CreateSleeveKind.ToXyz(hole.Corners[0]), CreateSleeveKind.ToXyz(hole.Corners[2]));
                yield break;
            }

            if (host is FamilyInstance member)
            {
                var back = member.GetTransform().Inverse;
                var cut = back.OfVector(CreateSleeveKind.ToXyz(hole.Frame.Cut));
                var upright = Math.Abs(cut.Z) > Math.Abs(cut.Y);
                foreach (var face in new[] { upright ? eRefFace.CenterZ : eRefFace.CenterY, upright ? eRefFace.CenterY : eRefFace.CenterZ, eRefFace.CenterX })
                {
                    yield return () => create.NewOpening(member, Profile(hole, hole.Center), face);
                    yield return () => create.NewOpening(member, Profile(hole, hole.Center, back), face);
                }

                yield break;
            }

            var square = Math.Abs(hole.Frame.Cut.Z) < 0.9999; // to the face; else plumb
            yield return () => create.NewOpening(host, Profile(hole, hole.Center), square);
            var top = host.get_BoundingBox(null)?.Max.Z ?? hole.Center.Z;
            yield return () => create.NewOpening(host, Profile(hole, hole.Center + (hole.Frame.Cut * ((top - hole.Center.Z) / hole.Frame.Cut.Z))), square);
            yield return () => create.NewOpening(host, Profile(hole, hole.Center), !square);
        }

        private void EditProfile(Wall wall, List<Hole> circles, ModelEdit.FailureCollector failures)
        {
            if (!wall.CanHaveProfileSketch())
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "the profile of this wall cannot be edited (tapered, or a part of another wall)");
            }

            if (wall.SketchId == ElementId.InvalidElementId)
            {
                ModelEdit.InTransaction(_doc, "wall profile", () => wall.CreateProfileSketch(), failures);
            }

            using (var scope = new SketchEditScope(_doc, "RevitAgent: round openings"))
            {
                scope.Start(wall.SketchId);
                try
                {
                    ModelEdit.InTransaction(
                        _doc,
                        "round openings",
                        () =>
                        {
                            var plane = ((Sketch)_doc.GetElement(wall.SketchId)).SketchPlane;
                            var (origin, normal) = (plane.GetPlane().Origin, plane.GetPlane().Normal);
                            foreach (var circle in circles)
                            {
                                var center = CreateSleeveKind.ToXyz(circle.Center);
                                foreach (var arc in Circle(circle, center - normal.Multiply((center - origin).DotProduct(normal))))
                                {
                                    _doc.Create.NewModelCurve(arc, plane);
                                }
                            }
                        },
                        failures);
                    scope.Commit(failures);
                }
                finally
                {
                    if (scope.IsActive)
                    {
                        scope.Cancel(); // an open edit mode would block the rollback of the group, and every later command
                    }
                }
            }
        }
    }
}
