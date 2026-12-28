namespace RevitAgent.Bridge.Tools.Checks
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Part of hosts_levels: beams whose end shows in the outer face of an outer wall, because Revit made them longer when it joined them to the
    /// wall or because they are too long. <see cref="OuterFaces"/> decides; which side is outside is told by the plan (<see cref="WallPlan"/>).
    /// </summary>
    internal static class OuterFaceCheck
    {
        private const double Near = 15 / 304.8;

        private static readonly BuiltInCategory[] Members =
        {
            BuiltInCategory.OST_StructuralFraming, BuiltInCategory.OST_StructuralColumns, BuiltInCategory.OST_Columns, BuiltInCategory.OST_Walls, BuiltInCategory.OST_StructuralFoundation, BuiltInCategory.OST_Stairs,
        };

        private static readonly BuiltInCategory[] Slabs = { BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs, BuiltInCategory.OST_Ceilings };

        public static List<(Element Member, bool AtStart, double By, List<(string Name, object? Value)> Facts)> Run(CheckRun run, IEnumerable<double> levels, CheckResult result)
        {
            var found = new List<(Element Member, bool AtStart, double By, List<(string Name, object? Value)> Facts)>();
            var source = run.Sources[0];
            var scope = new HashSet<long>(run.Elements.Select(e => Ids.Of(e.Id)));
            IEnumerable<Element> Framing() => run.Elements.OfType<Wall>().Any()
                ? new FilteredElementCollector(run.Doc).OfCategory(BuiltInCategory.OST_StructuralFraming).WhereElementIsNotElementType().Where(ModelSource.IsBuilt) // a beam can come out of a wall of the scope
                : run.Elements.Where(e => CheckRun.Is(e, BuiltInCategory.OST_StructuralFraming));
            var beams = Framing().OfType<FamilyInstance>().Select(e => (Beam: e, Box: source.BoxOf(e))).Where(b => b.Box != null).Select(b => (b.Beam, Box: b.Box!.Value)).OrderBy(b => Ids.Of(b.Beam.Id)).ToList();
            if (beams.Count == 0)
            {
                return found;
            }

            var walls = StandingWall.Of(source).Where(w => w.IsStraight && w.Wall.WallType.Kind != WallKind.Curtain && IsUpright(w.Wall)).ToList();
            var boxes = walls.Select(w => new Box(new P3(w.Edges[0].Extent.Min.X, w.Edges[0].Extent.Min.Y, w.Low), new P3(w.Edges[0].Extent.Max.X, w.Edges[0].Extent.Max.Y, w.High))).ToList();
            var notJudged = new SortedDictionary<string, int>(StringComparer.Ordinal);
            void Not(string why) => notJudged[why] = notJudged.TryGetValue(why, out var n) ? n + 1 : 1;

            // First only by place: a beam that ends in one face of a wall, whichever side that is.
            var ends = new List<(int Beam, int Wall, string Side, P3 Outside, FaceEnd End)>();
            var bodies = new Dictionary<int, (List<P3> Points, P3 From, P3 To)?>();
            BoxPairs.Between(beams.Select(b => b.Box).ToList(), boxes, Near, (b, w) =>
            {
                if (scope.Contains(Ids.Of(beams[b].Beam.Id)) || scope.Contains(Ids.Of(walls[w].Wall.Id)))
                {
                    result.Try<RevitException>("looking whether it comes out of a wall", Ids.Of(beams[b].Beam.Id), () => Look(b, w));
                }

                return !result.StopIfOver(run.Clock);
            });
            if (result.Stopped)
            {
                return found;
            }

            void Look(int b, int w)
            {
                if (!bodies.TryGetValue(b, out var body))
                {
                    bodies[b] = body = BodyOf(source, beams[b].Beam, Not);
                }

                if (body is { } beam)
                {
                    var edge = walls[w].Edges[0];
                    var along = (edge.To - edge.From).Unit();
                    var left = new P3(-along.Y, along.X, 0);
                    foreach (var (side, outside) in new[] { (OuterSide.Left, left), (OuterSide.Right, left * -1) })
                    {
                        if (OuterFaces.Of(beam.Points, beam.From, beam.To, edge, walls[w].Low, walls[w].High, outside) is { } end)
                        {
                            ends.Add((b, w, side, outside, end));
                        }
                    }
                }
            }

            // A gable or a low wall under the roof is not cut by the plan of a storey: the wall in its line tells for it.
            var touched = ends.Select(e => e.Wall).Distinct().ToList();
            var inLine = touched.ToDictionary(w => w, w => Enumerable.Range(0, walls.Count).Where(o => o != w).Select(o => (Wall: o, Way: OuterFaces.InLine(walls[w].Edges[0], walls[o].Edges[0]))).Where(o => o.Way != 0).ToList());
            var sides = touched.Count == 0 ? new Dictionary<long, List<OuterSide>>()
                : OuterSideCheck.Sides(run, touched.Concat(inLine.Values.SelectMany(o => o.Select(x => x.Wall))).Distinct().Select(w => walls[w].Wall).ToList(), levels, result, out _);
            if (result.Stopped)
            {
                return found;
            }

            OuterSide Own(int wall) => sides.TryGetValue(Ids.Of(walls[wall].Wall.Id), out var all) ? OuterSide.Together(all) : OuterSide.Unknown(OuterSideCheck.NotCut);
            OuterSide SideOf(int wall)
            {
                var own = Own(wall);
                return own.Side != null || (own.Why != OuterSideCheck.NotCut && own.Why != OuterSide.BothOpen) ? own
                    : inLine[wall].Select(o => (o.Way, Own(o.Wall).Side)).Where(o => o.Side != null).Select(o => OuterSide.On(o.Way > 0 ? o.Side! : o.Side == OuterSide.Left ? OuterSide.Right : OuterSide.Left)).DefaultIfEmpty(own).First();
            }

            var outer = new List<(int Beam, int Wall, string Side, P3 Outside, FaceEnd End)>();
            foreach (var end in ends)
            {
                var side = SideOf(end.Wall);
                if (side.Side == end.Side)
                {
                    outer.Add(end);
                }
                else if (side.Side == null && side.Why != OuterSide.BothClosed) // a wall inside has no outer face
                {
                    Not("the outer side of the wall is not known: " + side.Why);
                }
            }

            // Of walls on top of each other the one that the beam lies in.
            var slabs = new Dictionary<ElementId, IReadOnlyList<HostFace>>(); // one slab lies around many ends
            foreach (var end in outer.GroupBy(e => (e.Beam, e.End.AtStart)).Select(g => g.OrderByDescending(e => e.End.Overlap).ThenBy(e => Ids.Of(walls[e.Wall].Wall.Id)).First()))
            {
                if (result.StopIfOver(run.Clock))
                {
                    break; // what was found until now stays true
                }

                var (beam, wall) = (beams[end.Beam].Beam, walls[end.Wall]);
                string? why = null;
                if (!result.Try<RevitException>("looking what is outside the wall", Ids.Of(beam.Id), () => why =
                    end.End.IsFlush && IsBare(source, beam, wall.Wall, end.End, end.Outside) ? OuterFaces.Bare
                    : OuterFaces.IsHidden(end.End, end.Outside, walls.Where(w => w != wall).Select(w => (w.Edges[0], w.Low, w.High))) ? OuterFaces.Hidden
                    : Why(source, beam, wall.Wall, end.End, end.Outside, slabs)))
                {
                    continue;
                }

                if (why != null)
                {
                    Not(why);
                    continue;
                }

                found.Add((beam, end.End.AtStart, end.End.By, new List<(string Name, object? Value)>
                {
                    ("wall", Ids.Of(wall.Wall.Id)), ("wall_type", wall.Wall.WallType.Name), ("side", OuterSideText.Direction(end.Outside.X, end.Outside.Y)), ("end", end.End.AtStart ? "start" : "end"), ("at", run.Unit.Point(end.End.At)),
                }));
            }

            if (notJudged.Count > 0)
            {
                var reasons = new WireObject();
                foreach (var entry in notJudged.OrderByDescending(n => n.Value))
                {
                    reasons[entry.Key] = entry.Value;
                }

                result.Summary["beam_ends_not_judged"] = reasons;
            }

            if (found.Count > 0)
            {
                result.Notes.Add(OuterFaces.Problem + ": the body of the beam ends in the outer face of the wall ('by' 0) or comes out of it by 'by', so it shows in the facade. Revit makes a beam longer when it joins it to the wall: "
                    + "compare its body with its points, end it before the outer layers or take the join of that end away.");
            }

            return found;
        }

        private static (List<P3> Points, P3 From, P3 To)? BodyOf(ModelSource source, FamilyInstance beam, Action<string> not)
        {
            if (!(beam.Location is LocationCurve { Curve: Line { IsBound: true } line }))
            {
                not(OuterFaces.Curved);
                return null;
            }

            var (from, to) = (ModelSource.Of(line.GetEndPoint(0)), ModelSource.Of(line.GetEndPoint(1)));
            if (!OuterFaces.IsLevel(from, to))
            {
                not(OuterFaces.Sloping);
                return null;
            }

            return (HostSolids.Solids(source, beam).SelectMany(HostSolids.Corners).Select(source.Point).ToList(), from, to);
        }

        /// <summary>Why the end is no fault: a slab hides it, or it carries something outside; null when nothing speaks for it.</summary>
        private static string? Why(ModelSource source, Element beam, Element wall, FaceEnd end, P3 outside, Dictionary<ElementId, IReadOnlyList<HostFace>> known)
        {
            IReadOnlyList<HostFace> FacesOf(Element slab) => known.TryGetValue(slab.Id, out var faces) ? faces : known[slab.Id] = HostSolids.Faces(source, slab);
            List<Element> Close(BuiltInCategory[] categories, Box box) =>
                source.Near(categories.Select(c => new ElementId(c)).ToList(), box).Where(e => e.Id != beam.Id && e.Id != wall.Id && !(e is Wall { IsStackedWall: true })).ToList();
            var reach = new Box(end.Beyond.Min, end.Beyond.Max + new P3(0, 0, 1)).Grown(Near); // the slab above
            var slabs = Close(Slabs, reach).Select(FacesOf).ToList();
            return OuterFaces.IsCovered(end, outside, slabs) ? OuterFaces.Hidden
                : end.IsFar && OuterFaces.CarriesSomething(end, Close(Members, end.Beyond.Grown(Near)).Select(source.BoxOf).Where(b => b != null).Select(b => b!.Value), slabs.SelectMany(s => s)) ? OuterFaces.Carries
                : null;
        }

        /// <summary>Whether the beam ends in bare concrete, by the layers of the wall at the height of the end.</summary>
        private static bool IsBare(ModelSource source, FamilyInstance beam, Wall wall, FaceEnd end, P3 outside)
        {
            double Off(Wall part) => source.BoxOf(part) is { } box ? Math.Max(0, Math.Max(box.Min.Z - end.At.Z, end.At.Z - box.Max.Z)) : double.MaxValue;
            var at = wall.IsStackedWall ? wall.GetStackedWallMemberIds().Select(id => wall.Document.GetElement(id)).OfType<Wall>().OrderBy(Off).FirstOrDefault() : wall;
            var layers = new List<(double Width, bool IsStructure, bool? IsConcrete)>();
            if (at?.WallType.GetCompoundStructure() is { } structure)
            {
                layers = structure.GetLayers().Select((l, i) => (l.Width, l.Function == MaterialFunctionAssignment.Structure && structure.IsCoreLayer(i), IsConcrete(wall.Document, l.MaterialId))).ToList();
            }

            if (source.Vector(wall.Orientation).Dot(outside) < 0)
            {
                layers.Reverse(); // it stands inside out
            }

            return OuterFaces.IsBare(layers, IsConcrete(beam));
        }

        /// <summary>By the material that the family says it behaves like, else by its structural material.</summary>
        private static bool? IsConcrete(FamilyInstance beam)
        {
            bool? behaves = beam.StructuralMaterialType switch
            {
                StructuralMaterialType.Concrete or StructuralMaterialType.PrecastConcrete => true,
                StructuralMaterialType.Steel or StructuralMaterialType.Wood or StructuralMaterialType.Aluminum => false,
                _ => null,
            };
            return behaves == true ? true : IsConcrete(beam.Document, beam.StructuralMaterialId) ?? behaves;
        }

        internal static bool? IsConcrete(Document doc, ElementId id) =>
            doc.GetElement(id) is Material material
                ? OuterFaces.IsConcrete(material.MaterialClass, (doc.GetElement(material.StructuralAssetId) as PropertySetElement)?.GetStructuralAsset()?.StructuralAssetClass.ToString(), material.Name) : null;

        private static bool IsUpright(Wall wall)
        {
            try
            {
                return wall.IsStackedWall || wall.CrossSection == WallCrossSection.Vertical;
            }
            catch (RevitException)
            {
                return true;
            }
        }
    }
}
