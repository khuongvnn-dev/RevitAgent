namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>
    /// model_transform_elements: moves, copies, rotates, flips or deletes elements, or attaches walls, all or nothing. Positions and
    /// attachments are read back from the model; elements Revit held back without an error (constrained, hosted, connected) are named
    /// in <c>notes</c>.
    /// </summary>
    internal static class TransformTools
    {
        private const string Tool = "model_transform_elements";
        private const int MaxElements = 1000;
        private const int MaxShown = 50;
        private const int MaxListed = 30;
        private const int MaxErrors = 10;
        private const int MaxSearchMs = 10000;
        private const double Tolerance = 1e-5; // feet

        public static object? Transform(ToolContext ctx)
        {
            var doc = ModelEdit.TargetDocument(ctx, Tool);
            var args = ctx.Args;
            var action = args.ReqStr("action").ToLowerInvariant();
            if (Array.IndexOf(EditVocabulary.TransformActions, action) < 0)
            {
                throw ToolArgs.Invalid("Unknown action '" + action + "'. Use one of: " + string.Join(", ", EditVocabulary.TransformActions) + ".");
            }

            var ids = ExistingIds(doc, args);
            var unit = LengthUnit.Parse(args);
            switch (action)
            {
                case "delete":
                    return Delete(doc, ids);
                case "copy":
                    return Copy(doc, ids, Vector(args, action, unit), unit!);
                case "move":
                    var vector = Vector(args, action, unit);
                    return Change(doc, ids, action, set => ElementTransformUtils.MoveElements(doc, set, vector), vector, unit!, _ => Autodesk.Revit.DB.Transform.CreateTranslation(vector));
                case "flip_facing":
                case "flip_hand":
                    return Flip(doc, ids, action);
                case "attach_top":
                case "attach_base":
                case "detach":
                    return Attach(doc, ids, action, args.Long("target"));
                default:
                    var radians = Degrees(args) * Math.PI / 180;
                    var center = args.Has("center") ? Points.Parse(args.Raw["center"], unit ?? throw LengthUnit.Missing("'center'"), "center") : null;
                    return Change(doc, ids, action, set => Rotate(doc, set, radians, center), null, unit ?? LengthUnit.Feet, e => Autodesk.Revit.DB.Transform.CreateRotationAtPoint(Up(doc, e), radians, center ?? Middle(doc, e)));
            }
        }

        // ---- arguments ----

        /// <summary>The element ids of <c>ids</c>, each once; one NOT_FOUND names every id the model does not have.</summary>
        private static List<ElementId> ExistingIds(Document doc, ToolArgs args)
        {
            var asked = args.IdList("ids").Distinct().ToList();
            if (asked.Count == 0 || asked.Count > MaxElements)
            {
                throw ToolArgs.Invalid("'ids' must list 1 to " + MaxElements + " element ids (got " + asked.Count + ").");
            }

            var unknown = asked.Where(id => doc.GetElement(Ids.Make(id)) == null).ToList();
            return unknown.Count == 0
                ? asked.Select(Ids.Make).ToList()
                : throw new BridgeToolException(
                    GatewayErrorCodes.NotFound,
                    "No element with id " + string.Join(", ", unknown) + " in '" + doc.Title + "'; nothing was changed. Find ids with model_query_elements.");
        }

        private static XYZ Vector(ToolArgs args, string action, LengthUnit? unit) =>
            args.Has("vector")
                ? Points.Parse(args.Raw["vector"], unit ?? throw LengthUnit.Missing("'vector'"), "vector")
                : throw ToolArgs.Invalid("'" + action + "' needs 'vector' [dx, dy, dz] and 'units'.");

        private static double Degrees(ToolArgs args)
        {
            try
            {
                return WireValues.AsDouble(args.Raw["angle"]) ?? throw new FormatException();
            }
            catch (FormatException)
            {
                throw ToolArgs.Invalid("'rotate' needs 'angle': a number of degrees, positive = counter-clockwise seen from above.");
            }
        }

        // ---- actions ----

        private static WireObject Delete(Document doc, List<ElementId> ids)
        {
            var also = new WireObject();
            var total = 0;
            return ModelEdit.Run(
                doc,
                Tool,
                () =>
                {
                    // Only a real delete tells what goes along: the first one is undone, so that those elements can still be described.
                    ICollection<ElementId> gone = ids;
                    Apply(doc, ids, "delete", set => gone = doc.Delete(set), keep: false);
                    foreach (var kind in gone.Except(ids).Select(id => doc.GetElement(id)).GroupBy(Kind).OrderByDescending(g => g.Count()))
                    {
                        also[kind.Key] = kind.Count();
                    }

                    total = doc.Delete(ids).Count;
                },
                () => new WireObject { { "action", "delete" }, { "requested", ids.Count }, { "deleted", total }, { "also_deleted", also } },
                Pause(doc, ids));
        }

        /// <summary>The calculation of the networks that the elements belong to stands still while they are changed; null when there are none.</summary>
        private static NetworkPause? Pause(Document doc, IEnumerable<ElementId> ids) => NetworkPause.For(doc, ids.Select(id => doc.GetElement(id)));

        private static string Kind(Element? e) => e?.Category?.Name ?? e?.GetType().Name ?? "internal";

        private static WireObject Copy(Document doc, List<ElementId> ids, XYZ vector, LengthUnit unit)
        {
            // Doors and other hosted families need the overload that looks for a host at the new place, unless their host is copied
            // too. That overload does not take view-owned elements.
            var elements = ids.Select(id => doc.GetElement(id)).ToList();
            var rehost = elements.All(e => !e.ViewSpecific) && elements.Any(e => NeedsHost(e) && !((e as FamilyInstance)?.Host is { } host && ids.Contains(host.Id)));
            ICollection<ElementId> copies = ids;
            var check = new TransformCheck(doc, ids, _ => Autodesk.Revit.DB.Transform.CreateTranslation(vector), copy: true);
            return ModelEdit.Run(
                doc,
                Tool,
                () => Apply(doc, ids, "copy", set => copies = rehost
                    ? ElementTransformUtils.CopyElements(doc, set, doc, Autodesk.Revit.DB.Transform.CreateTranslation(vector), null)
                    : ElementTransformUtils.CopyElements(doc, set, vector)),
                () =>
                {
                    var made = copies.Where(id => doc.GetElement(id) != null).ToList();
                    if (made.Count == 0)
                    {
                        // Revit copies a door into nothing and deletes the copy again while it commits.
                        throw new BridgeToolException(GatewayErrorCodes.Conflict, "Nothing was copied: Revit cannot keep the copies at the new place (a door or window needs a wall there).");
                    }

                    var notes = new List<string>();
                    var result = Result(doc, "copy", made, unit, notes);
                    NewElements.AddCopies(result, notes, made.Select(Ids.Of).ToList());
                    ReadBack.Try(result, () => check.AddTo(result, made, unit));
                    var loose = made.Where(id => doc.GetElement(id) is FamilyInstance { Host: null } f && NeedsHost(f)).Select(id => Label(doc, id)).ToList();
                    if (loose.Count > 0)
                    {
                        notes.Add("Copies without a host at the new place: " + Listed(loose) + ".");
                    }

                    return NewElements.WithNotes(result, notes);
                },
                Pause(doc, ids));
        }

        /// <summary>True for doors, windows and other families that stand on a level and in a host.</summary>
        private static bool NeedsHost(Element e) => (e as FamilyInstance)?.Symbol?.Family?.FamilyPlacementType == FamilyPlacementType.OneLevelBasedHosted;

        /// <summary>Moves (by <paramref name="vector"/>) or rotates (<paramref name="vector"/> null) with <paramref name="call"/> and compares the positions before and after.</summary>
        private static WireObject Change(Document doc, List<ElementId> ids, string action, Action<ICollection<ElementId>> call, XYZ? vector, LengthUnit unit, Func<Element, Transform> asked)
        {
            var pinned = ids.Where(id => doc.GetElement(id).Pinned).ToList();
            if (pinned.Count > 0)
            {
                throw new BridgeToolException(
                    GatewayErrorCodes.Conflict,
                    "Revit does not " + action + " pinned elements: " + Listed(pinned.Select(id => Label(doc, id)).ToList()) +
                    ". Unpin them first: model_set_values {\"changes\":[{\"ids\":[" + string.Join(",", pinned.Select(Ids.Of)) + "],\"set\":{\"Pinned\":false}}]}.");
            }

            var before = ids.ToDictionary(id => id, id => Pose(doc, doc.GetElement(id)));
            var check = new TransformCheck(doc, ids, asked);
            return ModelEdit.Run(
                doc,
                Tool,
                () => Apply(doc, ids, action, call),
                () =>
                {
                    var notes = new List<string>();
                    var result = Result(doc, action, ids, unit, notes);
                    ReadBack.Try(result, () => check.AddTo(result, unit));
                    var held = HeldBack(doc, before, vector, unit);
                    if (held.Count > 0)
                    {
                        notes.Add(held.Count + " of " + ids.Count + (vector == null
                            ? " elements look the same as before (symmetric, constrained, hosted or connected to others): "
                            : " elements did not move by the vector (constrained, hosted or connected to others): ") + Listed(held) + ".");
                    }

                    return NewElements.WithNotes(result, notes);
                },
                Pause(doc, ids));
        }

        /// <summary>
        /// Turns the elements together around <paramref name="center"/>, or each around its own middle: counter-clockwise seen from
        /// above, for elements drawn in a view counter-clockwise on the screen.
        /// </summary>
        private static void Rotate(Document doc, ICollection<ElementId> ids, double radians, XYZ? center)
        {
            var elements = ids.Select(id => doc.GetElement(id)).ToList();
            var turns = center == null
                ? elements.Select(e => (Axis: Axis(Middle(doc, e), Up(doc, e)), Ids: new List<ElementId> { e.Id })).ToList()
                : elements.GroupBy(e => Direction(Up(doc, e))).Select(g => (Axis: Axis(center, Up(doc, g.First())), Ids: g.Select(e => e.Id).ToList())).ToList();
            foreach (var turn in turns)
            {
                ElementTransformUtils.RotateElements(doc, turn.Ids, turn.Axis, radians);
            }
        }

        /// <summary>What the flip arrows of a door, a window or another family do, and of a wall: its outer side.</summary>
        private static WireObject Flip(Document doc, List<ElementId> ids, string action)
        {
            var facing = action == "flip_facing";
            bool Can(ElementId id) => doc.GetElement(id) is FamilyInstance f ? (facing ? f.CanFlipFacing : f.CanFlipHand) : facing && doc.GetElement(id) is Wall;
            bool Side(ElementId id) => doc.GetElement(id) is FamilyInstance f ? (facing ? f.FacingFlipped : f.HandFlipped) : doc.GetElement(id) is Wall { Flipped: true };
            var fixedOnes = ids.Where(id => !Can(id)).Select(id => Label(doc, id)).ToList();
            if (fixedOnes.Count > 0)
            {
                throw ToolArgs.Invalid("Nothing was changed. Without the flip arrow for '" + action + "': " + Listed(fixedOnes) + ".");
            }

            var before = ids.ToDictionary(id => id, Side);
            var walls = ids.Select(id => doc.GetElement(id)).OfType<Wall>().Select(w => (w.Id, Turn: new WallTurn(w))).ToList();
            return ModelEdit.Run(
                doc,
                Tool,
                () => Apply(doc, ids, action.Replace('_', ' '), set =>
                {
                    foreach (var e in set.Select(id => doc.GetElement(id)))
                    {
                        if (e is Wall wall)
                        {
                            WallTurn.Turn(wall);
                        }
                        else if (facing)
                        {
                            ((FamilyInstance)e).flipFacing();
                        }
                        else
                        {
                            ((FamilyInstance)e).flipHand();
                        }
                    }
                }),
                () =>
                {
                    var notes = new List<string>();
                    NoteShown(notes, ids.Count);
                    var held = ids.Where(id => Side(id) == before[id]).Select(id => Label(doc, id)).ToList();
                    if (held.Count > 0)
                    {
                        notes.Add("Revit gave no error but did not " + action.Replace('_', ' ') + ": " + Listed(held) + ".");
                    }

                    notes.AddRange(walls.Select(w => (w.Id, Moved: w.Turn.Moved(doc))).Where(w => w.Moved != null).GroupBy(w => w.Moved, w => Label(doc, w.Id)).Select(g => "Wall " + Listed(g.ToList()) + ": " + g.Key + "."));
                    var inserts = walls.SelectMany(w => w.Turn.Turned(doc)).Where(id => !ids.Contains(Ids.Make(id))).ToList();
                    if (inserts.Count > 0)
                    {
                        notes.Add("Doors and windows that turned with their wall: " + string.Join(", ", inserts.Take(MaxShown)) + (inserts.Count > MaxShown ? " (+" + (inserts.Count - MaxShown) + " more)" : string.Empty) + ". Pass those that must open as before to " + action + ".");
                    }

                    return NewElements.WithNotes(
                        new WireObject
                        {
                            { "action", action },
                            { "count", ids.Count },
                            { "elements", ids.Take(MaxShown).Select(id => Row(doc.GetElement(id), Side(id))).ToList() },
                        },
                        notes);
                },
                Pause(doc, ids));
        }

        private static WireObject Row(Element e, bool flipped)
        {
            var row = new WireObject { { "id", Ids.Of(e.Id) }, { "name", Describe.SafeName(e) }, { "flipped", flipped } };
            WallSides.Describe(e, row);
            return row;
        }

        private static Line Axis(XYZ at, XYZ up) => Line.CreateBound(at, at + up);

        private static XYZ Up(Document doc, Element e) =>
            e.ViewSpecific && doc.GetElement(e.OwnerViewId) is View view ? view.RightDirection.CrossProduct(view.UpDirection) : XYZ.BasisZ;

        private static (double X, double Y, double Z) Direction(XYZ v) => (Describe.Round(v.X), Describe.Round(v.Y), Describe.Round(v.Z));

#if REVIT2026_OR_GREATER
        /// <summary>
        /// Attaches the top or the base of walls to <paramref name="target"/>, or detaches both ends from it (without a target from
        /// everything). A wall that is attached there already keeps its attachment.
        /// </summary>
        private static WireObject Attach(Document doc, List<ElementId> ids, string action, long? target)
        {
            var others = ids.Where(id => !(doc.GetElement(id) is Wall)).Select(id => Label(doc, id)).ToList();
            if (others.Count > 0)
            {
                throw ToolArgs.Invalid("Only walls can be attached. Not a wall: " + Listed(others) + ".");
            }

            var to = target.HasValue ? Find.ById(doc, target.Value, "target").Id : null;
            var detach = action == "detach";
            if (!detach && (to == null || !Wall.IsValidTargetAttachment(doc, to)))
            {
                throw ToolArgs.Invalid("'" + action + "' needs as 'target' a roof, floor, ceiling, toposolid or another wall" + (to == null ? string.Empty : "; got " + Label(doc, to) + " (" + Kind(doc.GetElement(to)) + ")") + ".");
            }

            bool Has(ElementId wall, AttachmentLocation end) => ((Wall)doc.GetElement(wall)).GetAttachmentIds(end) is { Count: > 0 } now && (to == null || now.Contains(to));
            var side = action == "attach_base" ? AttachmentLocation.Base : AttachmentLocation.Top;
            bool Done(ElementId wall) => detach ? !Has(wall, AttachmentLocation.Top) && !Has(wall, AttachmentLocation.Base) : Has(wall, side);
            var before = ids.Where(Done).ToList();
            var open = ids.Except(before).ToList();
            return ModelEdit.Run(
                doc,
                Tool,
                () =>
                {
                    if (open.Count > 0)
                    {
                        Apply(doc, open, action.Replace('_', ' '), set =>
                        {
                            foreach (var wall in set.Select(id => (Wall)doc.GetElement(id)))
                            {
                                if (!detach)
                                {
                                    wall.AddAttachment(to!, side);
                                    continue;
                                }

                                var from = to != null ? new[] { to } : wall.GetAttachmentIds(AttachmentLocation.Top).Concat(wall.GetAttachmentIds(AttachmentLocation.Base)).Distinct().ToArray();
                                foreach (var id in from)
                                {
                                    wall.RemoveAttachment(id);
                                }
                            }
                        });
                    }
                },
                () =>
                {
                    var notes = new List<string>();
                    if (before.Count > 0)
                    {
                        notes.Add((detach ? "Not attached before: " : "Attached there before: ") + Listed(before.Select(id => Label(doc, id)).ToList()) + ".");
                    }

                    var refused = open.Where(id => !Done(id)).Select(id => Label(doc, id)).ToList();
                    if (refused.Count > 0)
                    {
                        notes.Add("Revit gave no error but did not " + action.Replace('_', ' ') + ": " + Listed(refused) + ".");
                    }

                    NoteShown(notes, ids.Count);
                    return NewElements.WithNotes(
                        new WireObject { { "action", action }, { "count", ids.Count }, { "elements", ids.Take(MaxShown).Select(id => Attachments((Wall)doc.GetElement(id))).ToList() } },
                        notes);
                });
        }

        /// <summary>A wall with the elements its top and its base are attached to.</summary>
        private static WireObject Attachments(Wall wall) => new WireObject
        {
            { "id", Ids.Of(wall.Id) },
            { "name", Describe.SafeName(wall) },
            { "top", wall.GetAttachmentIds(AttachmentLocation.Top).Select(Ids.Of).ToList() },
            { "base", wall.GetAttachmentIds(AttachmentLocation.Base).Select(Ids.Of).ToList() },
        };
#else
        private static WireObject Attach(Document doc, List<ElementId> ids, string action, long? target) => throw ToolArgs.Invalid(
            "'" + action + "' needs Revit 2026 or later; the API of Revit " + doc.Application.VersionNumber + " cannot attach or detach walls. Nothing was changed. " +
            "Set the heights of the walls instead (model_set_values with Top Offset, Unconnected Height or Base Offset), or make a gable wall from the corners of its face (model_create_elements, kind wall, 'points').");
#endif

        /// <summary>
        /// Runs <paramref name="call"/> on all elements. When Revit refuses, tries them one by one (each undone again), so that the
        /// error names the elements in the way. With <paramref name="keep"/> false a successful call is undone as well.
        /// </summary>
        private static void Apply(Document doc, List<ElementId> ids, string action, Action<ICollection<ElementId>> call, bool keep = true)
        {
            var reason = Try(doc, ids, call, keep);
            if (reason == null)
            {
                return;
            }

            var refused = new List<string>();
            var clock = Stopwatch.StartNew();
            foreach (var id in ids.TakeWhile(_ => refused.Count < MaxErrors && clock.ElapsedMilliseconds < MaxSearchMs))
            {
                if (Try(doc, new List<ElementId> { id }, call, keep: false) is { } why)
                {
                    refused.Add(Label(doc, id) + ": " + why);
                }
            }

            throw new BridgeToolException(
                GatewayErrorCodes.Conflict,
                "Nothing was changed. Revit cannot " + action + " " + (refused.Count > 0 ? string.Join(" | ", refused) : "these " + ids.Count + " elements together: " + reason) +
                (action == "delete" ? " (The active view cannot be deleted: open another one with view_activate. Built-in elements never can.)" : string.Empty));
        }

        /// <summary>Runs <paramref name="call"/> in a sub-transaction. Returns why Revit refused it (nothing of it remains), else null.</summary>
        private static string? Try(Document doc, ICollection<ElementId> ids, Action<ICollection<ElementId>> call, bool keep)
        {
            using (var part = new SubTransaction(doc))
            {
                part.Start();
                string? reason = null;
                try
                {
                    call(ids);
                }
                catch (Exception ex) when (ex is Autodesk.Revit.Exceptions.ApplicationException || ex is BridgeToolException)
                {
                    reason = ModelEdit.Reason(ex);
                }

                if (keep && reason == null)
                {
                    part.Commit();
                }
                else
                {
                    part.RollBack();
                }

                return reason;
            }
        }

        // ---- results ----

        private static WireObject Result(Document doc, string action, ICollection<ElementId> ids, LengthUnit unit, List<string> notes)
        {
            NoteShown(notes, ids.Count);
            return new WireObject
            {
                { "action", action },
                { "count", ids.Count },
                { "elements", ids.Take(MaxShown).Select(id => doc.GetElement(id)).Where(e => e != null).Select(e => Position(doc, e, unit, action == "rotate")).ToList() },
                { "units", unit.Name },
            };
        }

        private static void NoteShown(List<string> notes, int count)
        {
            if (count > MaxShown)
            {
                notes.Add("'elements' shows the first " + MaxShown + " of " + count + "; read others with model_get_element.");
            }
        }

        private static WireObject Position(Document doc, Element e, LengthUnit unit, bool withRotation)
        {
            var place = Place(doc, e);
            var o = new WireObject
            {
                { "id", Ids.Of(e.Id) },
                { "name", Describe.SafeName(e) },
                { "location", place.Count == 1 ? Points.Wire(place[0], unit) : place.Count == 0 ? null : place.Select(p => Points.Wire(p, unit)).ToList() },
            };
            if (withRotation && Read(() => (e.Location as LocationPoint)?.Rotation as object) is double rotation)
            {
                o["rotation"] = Describe.Round(rotation * 180 / Math.PI);
            }

            return o;
        }

        /// <summary>The elements whose positions do not show the move by <paramref name="vector"/> (null: any turn), after a move with the way they went instead.</summary>
        private static List<string> HeldBack(Document doc, Dictionary<ElementId, List<XYZ>> before, XYZ? vector, LengthUnit unit)
        {
            var held = new List<string>();
            foreach (var pair in before)
            {
                var e = doc.GetElement(pair.Key);
                var steps = e == null ? new List<XYZ>() : pair.Value.Zip(Pose(doc, e), (was, now) => now - was).ToList();
                if (steps.Count > 0 && !steps.Any(s => vector == null ? s.GetLength() > Tolerance : s.DistanceTo(vector) < Tolerance))
                {
                    held.Add(Ids.Of(pair.Key) + (vector == null ? string.Empty : " moved " + WireJson.Serialize(Points.Wire(steps[0], unit))));
                }
            }

            return held;
        }

        // ---- positions ----

        /// <summary>Points that show whether an element moved or turned: its place, the axes of an instance and its bounding box.</summary>
        private static List<XYZ> Pose(Document doc, Element e)
        {
            var pose = Place(doc, e);
            if (Read(() => (e as Instance)?.GetTransform()) is { } transform)
            {
                pose.Add(transform.BasisX);
                pose.Add(transform.BasisY);
            }

            if (Box(doc, e) is { } box)
            {
                pose.Add(box.Min);
                pose.Add(box.Max);
            }

            return pose;
        }

        /// <summary>Where an element is: both ends of its curve, or one point (else the middle of its bounding box). Empty when Revit knows no place.</summary>
        private static List<XYZ> Place(Document doc, Element e)
        {
            if (BoundCurve(e) is { } curve)
            {
                return new List<XYZ> { curve.GetEndPoint(0), curve.GetEndPoint(1) };
            }

            var point = Read(() => (e.Location as LocationPoint)?.Point ?? (e as Instance)?.GetTransform().Origin ?? (e as IndependentTag)?.TagHeadPosition ?? (e as TextElement)?.Coord)
                ?? (e is Level level ? new XYZ(0, 0, level.ProjectElevation) : null)
                ?? (Box(doc, e) is { } box ? (box.Min + box.Max) / 2 : null);
            return point == null ? new List<XYZ>() : new List<XYZ> { point };
        }

        private static XYZ Middle(Document doc, Element e) =>
            BoundCurve(e)?.Evaluate(0.5, true) ?? Place(doc, e).FirstOrDefault() ?? throw ToolArgs.Invalid("it has no location to turn around; pass 'center'.");

        private static Curve? BoundCurve(Element e)
        {
            var curve = Read(() => e is Grid grid ? grid.Curve : (e.Location as LocationCurve)?.Curve);
            return curve != null && curve.IsBound ? curve : null;
        }

        private static BoundingBoxXYZ? Box(Document doc, Element e) =>
            Read(() => e.get_BoundingBox(e.ViewSpecific ? doc.GetElement(e.OwnerViewId) as View : null));

        /// <summary>Null when the element does not support what <paramref name="read"/> asks for: reading a position never fails the call.</summary>
        private static T? Read<T>(Func<T?> read)
            where T : class
        {
            try
            {
                return read();
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                return null;
            }
        }

        // ---- texts ----

        private static string Label(Document doc, ElementId id) => Ids.Of(id) + " '" + Describe.SafeName(doc.GetElement(id)) + "'";

        private static string Listed(List<string> items) =>
            string.Join(", ", items.Take(MaxListed)) + (items.Count > MaxListed ? " (+" + (items.Count - MaxListed) + " more)" : string.Empty);
    }
}
