namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using Autodesk.Revit.DB;
    using Autodesk.Revit.DB.Structure;
    using RevitAgent.Bridge.Tools.Checks;
    using RevitAgent.Contracts.Bridge.AlongRuns;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;
    using RevitException = Autodesk.Revit.Exceptions.ApplicationException;

    /// <summary>
    /// Places many instances of one family at an exact place in an exact direction. Families differ in where their insertion point is, so
    /// nothing is assumed: the body is measured by its geometry, and an instance is moved until the measured body is right.
    /// </summary>
    internal sealed class FamilyPlacer
    {
        private const double Millimeter = 1 / 304.8;
        private const int MaxTries = 40;

        /// <summary>They move an instance and never change its size.</summary>
        private static readonly HashSet<BuiltInParameter> Offsets = new HashSet<BuiltInParameter>
        {
            BuiltInParameter.INSTANCE_ELEVATION_PARAM, BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM, BuiltInParameter.INSTANCE_HEAD_HEIGHT_PARAM,
        };

        private readonly CreateItem _item;
        private readonly Document _doc;
        private readonly FamilySymbol _symbol;
        private readonly Dictionary<string, FamilySymbol> _types = new Dictionary<string, FamilySymbol>(StringComparer.Ordinal);

        public FamilyPlacer(CreateItem item, string what)
            : this(item, (FamilySymbol)Find.Type(item.Doc, item.ReqKey("type"), "family type", typeClass: typeof(FamilySymbol)), what)
        {
        }

        public FamilyPlacer(CreateItem item, FamilySymbol symbol, string what = "hanger")
        {
            (_item, _doc, _symbol) = (item, item.Doc, symbol);
            var placement = _symbol.Family.FamilyPlacementType;
            if (placement != FamilyPlacementType.OneLevelBased && placement != FamilyPlacementType.WorkPlaneBased)
            {
                throw ToolArgs.Invalid("'" + Find.TypeName(_symbol) + "' cannot be a " + what + ": its placement type is " + placement
                    + ". Pass a type that stands freely on a level or is placed on a work plane; find one with family_search.");
            }

            OnPlane = placement == FamilyPlacementType.WorkPlaneBased;
            if (!_symbol.IsActive)
            {
                _symbol.Activate();
                _doc.Regenerate();
            }
        }

        /// <summary>It can take any direction; otherwise it turns around the vertical only.</summary>
        public bool OnPlane { get; }

        public string TypeName => Find.TypeName(_symbol);

        public string TypeId => _symbol.UniqueId;

        public string FamilyName => _symbol.FamilyName;

        /// <summary>An instance of the same family; each size may have a type of its own.</summary>
        public bool IsSame(Element e) => (e as FamilyInstance)?.Symbol.Family.Id == _symbol.Family.Id;

        public bool IsType(FamilySymbol type) => type.Id == _symbol.Id;

        public bool IsOfFamily(FamilySymbol type) => type.Family.Id == _symbol.Family.Id;

        /// <summary>An instance of exactly this type.</summary>
        public bool IsSameType(Element e) => (e as FamilyInstance)?.Symbol.Id == _symbol.Id;

        /// <summary>
        /// Places one instance for a moment and changes its length parameters one after the other. Everything is undone, only what was
        /// measured stays.
        /// </summary>
        /// <param name="wanted">The parameters the caller named; when <paramref name="all"/> is false only these are tried.</param>
        /// <param name="hanger">Measure in the directions of the model and look for a ring.</param>
        public (FamilyShape Body, List<ParameterTry> Tries) Probe(XYZ at, Level level, ICollection<string> wanted, bool all, bool hanger, bool turnedOver = false)
        {
            using (var attempt = ModelEdit.Attempt(_doc))
            {
                try
                {
                    var type = (FamilySymbol)_symbol.Duplicate(FreeName(_symbol.Name + " probe")); // so that a try with a type parameter leaves other instances alone
                    var probe = Create(type, at, turnedOver ? XYZ.BasisZ.Negate() : XYZ.BasisZ, XYZ.BasisX, level);
                    _doc.Regenerate();
                    var body = Measure(probe, hanger) ?? throw ToolArgs.Invalid("'" + TypeName + "' has no solid body, so its place and size cannot be measured. Pass another type.");
                    var tries = new List<ParameterTry>();
                    foreach (var (owner, onType) in new[] { ((Element)probe, false), (type, true) })
                    {
                        var candidates = owner.Parameters.Cast<Parameter>()
                            .Where(p => p.StorageType == StorageType.Double && !p.IsReadOnly && ParameterWriter.IsLength(p) && !Offsets.Contains((p.Definition as InternalDefinition)?.BuiltInParameter ?? BuiltInParameter.INVALID))
                            .Where(p => all || wanted.Any(w => string.Equals(w, p.Definition.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                            .OrderByDescending(p => wanted.Contains(p.Definition.Name)).ThenBy(p => p.Definition.Name, StringComparer.Ordinal).ToList();
                        tries.AddRange(candidates.Take(MaxTries - tries.Count).Select(p => Try(probe, p, onType, body, hanger)));
                    }

                    return (body, tries);
                }
                catch (RevitException ex)
                {
                    throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit cannot place '" + TypeName + "': " + ModelEdit.Reason(ex));
                }
                finally
                {
                    attempt.RollBack();
                }
            }
        }

        /// <summary>
        /// A new instance at <paramref name="at"/>. A family on a level is turned around the vertical until its x axis is <paramref name="x"/>;
        /// another one lies on a plane square to <paramref name="normal"/>.
        /// </summary>
        /// <param name="sizes">Values of type parameters: each combination has a type of its own.</param>
        public FamilyInstance Place(XYZ at, XYZ normal, XYZ x, Level level, IEnumerable<(FoundParameter Parameter, double Value)> sizes)
        {
            var values = sizes.ToList();
            var instance = Create(TypeFor(values.Where(v => v.Parameter.OnType).ToList()), at, normal, x, level);
            try
            {
                foreach (var (parameter, value) in values.Where(v => !v.Parameter.OnType))
                {
                    Set(instance, parameter, value);
                }
            }
            catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
            {
                _doc.Delete(instance.Id); // the caller reports this place as empty, so nothing may stay there
                throw;
            }

            return instance;
        }

        /// <summary>The parameter whose effect was measured, on an instance or a type.</summary>
        public static Parameter? Target(Element owner, FoundParameter parameter) => ParameterWriter.Target(owner, parameter.Name, parameter.Id);

        public static void Set(Element owner, FoundParameter parameter, double value)
        {
            var p = Target(owner, parameter);
            if (p == null || p.IsReadOnly || !p.Set(value))
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not accept the value for '" + parameter.Name + "'");
            }
        }

        /// <summary>Moves an instance; one on a plane leaves it only by its offset.</summary>
        public static void Move(FamilyInstance instance, XYZ by)
        {
            var doc = instance.Document;
            var before = instance.GetTransform().Origin;
            ElementTransformUtils.MoveElement(doc, instance.Id, by);
            if (instance.Symbol.Family.FamilyPlacementType != FamilyPlacementType.WorkPlaneBased)
            {
                return;
            }

            doc.Regenerate();
            var normal = instance.GetTransform().BasisZ;
            var left = (by - (instance.GetTransform().Origin - before)).DotProduct(normal);
            if (Math.Abs(left) > Millimeter / 100 && instance.get_Parameter(BuiltInParameter.INSTANCE_FREE_HOST_OFFSET_PARAM) is { IsReadOnly: false } offset)
            {
                offset.Set(offset.AsDouble() + left);
            }
        }

        /// <summary>
        /// The body of an instance, for a sleeve in the coordinates of the family, for a hanger in those of the model; null when it has no solid.
        /// </summary>
        public static FamilyShape? Measure(FamilyInstance instance, bool hanger) => Measure(instance, hanger ? Transform.Identity : instance.GetTransform().Inverse, hanger);

        /// <summary>A hanger of any kind in the coordinates of the model.</summary>
        public static HangerShape? MeasureHanger(Element e) => HangerShape.Of(Measure(e, Transform.Identity, hanger: true));

        private static FamilyShape? Measure(Element e, Transform toFrame, bool hanger)
        {
            try
            {
                return Read(e, toFrame, hanger);
            }
            catch (RevitException)
            {
                return null; // a face that Revit cannot read: a body that is known only in part must not be judged
            }
        }

        private static FamilyShape? Read(Element e, Transform toFrame, bool hanger)
        {
            P3 Point(XYZ p) => ModelSource.Of(toFrame.OfPoint(p));
            var (round, points, shelves) = (new List<RoundFace>(), new List<P3>(), new List<Shelf>());
            foreach (var face in HostSolids.Solids(e).SelectMany(s => s.Faces.Cast<Face>()))
            {
                var edges = face.EdgeLoops.Cast<EdgeArray>().SelectMany(l => l.Cast<Edge>()).SelectMany(l => l.Tessellate()).Select(Point).ToList();
                points.AddRange(edges);
                if (face is CylindricalFace tube)
                {
                    round.Add(new RoundFace(Point(tube.Origin), ModelSource.Of(toFrame.OfVector(tube.Axis)), tube.get_Radius(0).GetLength(), edges));
                }
                else if (face is PlanarFace flat && toFrame.OfVector(flat.FaceNormal).Z > 0.999)
                {
                    shelves.Add(new Shelf(Point(flat.Origin).Z, flat.Area));
                }
            }

            return FamilyShape.Of(round, points, shelves, hanger);
        }

        private ParameterTry Try(FamilyInstance probe, Parameter parameter, bool onType, FamilyShape before, bool hanger)
        {
            var (name, value) = (parameter.Definition.Name, parameter.AsDouble());
            var changed = value + (value > 0 ? Math.Max(10 * Millimeter, value / 5) : 50 * Millimeter);
            FamilyShape? after = null;
            using (var attempt = new SubTransaction(_doc))
            {
                attempt.Start();
                try
                {
                    if (parameter.Set(changed))
                    {
                        _doc.Regenerate();
                        after = probe.IsValidObject ? Measure(probe, hanger) : null;
                    }
                    else
                    {
                        after = before;
                    }
                }
                catch (RevitException)
                {
                    // the family cannot take this value: the try says that it leaves no body
                }

                attempt.RollBack();
            }

            return new ParameterTry(name, onType, value, changed, before, after, Ids.Of(parameter.Id));
        }

        private FamilyInstance Create(FamilySymbol type, XYZ at, XYZ normal, XYZ x, Level level)
        {
            if (!type.IsActive)
            {
                type.Activate();
                _doc.Regenerate();
            }

            FamilyInstance? instance;
            if (OnPlane)
            {
                var plane = SketchPlane.Create(_doc, Plane.CreateByNormalAndOrigin(normal, at)); // shows nothing in a view, unlike a reference plane
                instance = _doc.Create.NewFamilyInstance(plane.GetPlaneReference(), at, x, type);
                if (instance != null)
                {
                    CreateModelKinds.TrySet(instance, BuiltInParameter.INSTANCE_SCHEDULE_ONLY_LEVEL_PARAM, level.Id);
                }
            }
            else
            {
                instance = _doc.Create.NewFamilyInstance(CreateModelKinds.At(at, at.Z - level.ProjectElevation), type, level, StructuralType.NonStructural);
                var turn = Math.Atan2(x.Y, x.X);
                if (instance != null && Math.Abs(turn) > 1e-9)
                {
                    ElementTransformUtils.RotateElement(_doc, instance.Id, Line.CreateBound(at, at + XYZ.BasisZ), turn);
                }
            }

            return instance ?? throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not place '" + TypeName + "' and gave no reason");
        }

        private FamilySymbol TypeFor(List<(FoundParameter Parameter, double Value)> values)
        {
            if (values.Count == 0)
            {
                return _symbol;
            }

            var key = string.Join("|", values.Select(v => v.Parameter.Name + "#" + v.Parameter.Id + "=" + Math.Round(v.Value / Millimeter, 1)));
            if (_types.TryGetValue(key, out var known))
            {
                return known;
            }

            bool Has(FamilySymbol t) => values.All(v => Target(t, v.Parameter) is { StorageType: StorageType.Double } p && Math.Abs(p.AsDouble() - v.Value) < Millimeter / 20);
            var type = Has(_symbol) ? _symbol : _symbol.Family.GetFamilySymbolIds().Select(id => (FamilySymbol)_doc.GetElement(id)).FirstOrDefault(Has);
            if (type == null)
            {
                type = (FamilySymbol)_symbol.Duplicate(FreeName(_symbol.Name + " " + string.Join(" x ", values.Select(v => CreateModelKinds.Num(_item, v.Value)))));
                try
                {
                    foreach (var (parameter, value) in values)
                    {
                        Set(type, parameter, value);
                    }

                    _doc.Regenerate();
                }
                catch (Exception ex) when (ex is RevitException || ex is BridgeToolException)
                {
                    _doc.Delete(type.Id);
                    throw;
                }

                _item.Notes.Add("made the type '" + type.Name + "', because " + string.Join(" and ", values.Select(v => "'" + v.Parameter.Name + "'")) + " belongs to the type.");
            }

            return _types[key] = type;
        }

        private string FreeName(string name)
        {
            var taken = new HashSet<string>(_symbol.Family.GetFamilySymbolIds().Select(id => _doc.GetElement(id).Name), StringComparer.OrdinalIgnoreCase);
            return taken.Contains(name) ? Enumerable.Range(2, 1000).Select(i => name + " " + i).First(n => !taken.Contains(n)) : name;
        }
    }
}
