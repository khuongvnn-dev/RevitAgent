namespace RevitAgent.Bridge.Tools
{
    using System;
    using System.Collections.Generic;
    using System.IO;
    using System.Linq;
    using Autodesk.Revit.DB;
    using RevitAgent.Contracts.Bridge;
    using RevitAgent.Contracts.Bridge.Checks;
    using RevitAgent.Contracts.Bridge.Wire;
    using RevitAgent.Contracts.Protocol;

    /// <summary>The kinds of model_create_elements that later items use by name: material, layered_type, family and family_type.</summary>
    internal static class CreateResourceKinds
    {
        public static readonly Dictionary<string, Func<CreateItem, IEnumerable<Element>>> Handlers = new Dictionary<string, Func<CreateItem, IEnumerable<Element>>>
        {
            { "material", MakeMaterial },
            { "layered_type", MakeLayeredType },
            { "family", LoadFamily },
            { "family_type", MakeFamilyType },
        };

        private const int MaxTypeNames = 20;

        private static readonly string[] LayerKeys = { "material", "thickness", "function" };

        private static readonly Dictionary<string, MaterialFunctionAssignment> Functions = new Dictionary<string, MaterialFunctionAssignment>(StringComparer.OrdinalIgnoreCase)
        {
            { "structure", MaterialFunctionAssignment.Structure },
            { "substrate", MaterialFunctionAssignment.Substrate },
            { "insulation", MaterialFunctionAssignment.Insulation },
            { "finish1", MaterialFunctionAssignment.Finish1 },
            { "finish2", MaterialFunctionAssignment.Finish2 },
            { "membrane", MaterialFunctionAssignment.Membrane },
        };

        internal static readonly Type[] LayeredClasses =
        {
            typeof(WallType),
            typeof(FloorType),
            typeof(RoofType),
            typeof(CeilingType),
#if REVIT2024_OR_GREATER
            typeof(ToposolidType),
#endif
        };

        private static IEnumerable<Element> MakeMaterial(CreateItem item)
        {
            var doc = item.Doc;
            var name = NewName(item, typeof(Material));
            var color = item.Has("color") ? ColorOf(item.Key("color")) : null;
            var transparency = item.Has("transparency") ? Whole(item.Key("transparency"), "'transparency'", 100) : (int?)null;
            var material = (Material)doc.GetElement(Material.Create(doc, name));
            material.UseRenderAppearanceForShading = false;
            if (transparency.HasValue)
            {
                material.Transparency = transparency.Value;
            }

            if (color == null)
            {
                item.Notes.Add("color not given: the material keeps the colour Revit gives a new one, without fill patterns.");
            }
            else
            {
                var solid = SolidFill(doc);
                material.Color = color;
                material.SurfaceForegroundPatternId = solid;
                material.SurfaceForegroundPatternColor = color;
                material.CutForegroundPatternId = solid;
                material.CutForegroundPatternColor = color;
            }

            item.Notes.Add("no rendering appearance was set: shaded views and plans use the colour of the material, realistic and rendered views may show Revit's default appearance.");
            return new[] { material };
        }

        private static Color ColorOf(object? value)
        {
            if (!(value is List<object?> list) || list.Count != 3)
            {
                throw ToolArgs.Invalid("'color' must be [red, green, blue], each 0 to 255.");
            }

            var parts = list.Select((v, i) => (byte)Whole(v, "color[" + i + "]", 255)).ToList();
            return new Color(parts[0], parts[1], parts[2]);
        }

        private static int Whole(object? value, string what, int max)
        {
            long? number = null;
            try
            {
                number = WireValues.AsLong(value);
            }
            catch (FormatException)
            {
                // answered below, like a number out of range
            }

            return number >= 0 && number <= max ? (int)number.Value : throw ToolArgs.Invalid(what + " must be a whole number from 0 to " + max + ".");
        }

        /// <summary>The solid fill pattern, whose name depends on the language of the template.</summary>
        private static ElementId SolidFill(Document doc) =>
            new FilteredElementCollector(doc).OfClass(typeof(FillPatternElement)).Cast<FillPatternElement>().FirstOrDefault(p => p.GetFillPattern().IsSolidFill)?.Id
                ?? throw new BridgeToolException(GatewayErrorCodes.NotFound, "The model has no solid fill pattern, which 'color' needs. Leave out 'color'.");

        private static IEnumerable<Element> MakeLayeredType(CreateItem item)
        {
            var source = SourceType(item);
            var name = NewName(item, source.GetType());
            if (!NamesLayers(item))
            {
                var own = source.GetCompoundStructure();
                (item.Place.Width, item.Place.Count) = (own?.GetWidth(), own?.LayerCount);
                var copy = source.Duplicate(name);
                item.Doc.Regenerate(); // later items of the same call build with this type
                item.Notes.Add(Copied(item, source));
                return new[] { copy };
            }

            var layers = Layers(item);
            var first = layers.FindIndex(l => l.Function == MaterialFunctionAssignment.Structure);
            var last = layers.FindLastIndex(l => l.Function == MaterialFunctionAssignment.Structure);
            if (first < 0)
            {
                throw ToolArgs.Invalid("At least one of 'layers' must have the function structure: it is the core of the type.");
            }

            // The structure of the source, not a new one: it keeps the wrapping at ends and openings, which walls need and floors must not have.
            var structure = source.GetCompoundStructure();
            if (structure.VariableLayerIndex >= 0)
            {
                item.Notes.Add("the copied type has a layer of variable thickness; the new layers all have a fixed thickness.");
            }

            structure.SetLayers(layers); // makes all of them core layers
            structure.SetNumberOfShellLayers(ShellLayerType.Exterior, first);
            structure.SetNumberOfShellLayers(ShellLayerType.Interior, layers.Count - 1 - last);
            if (structure.CanLayerBeStructuralMaterial(first))
            {
                structure.StructuralMaterialIndex = first;
            }

            NeedValid(item, structure);
            if (LayerWords.Replaced(Find.TypeName(source), Words(item, source.GetCompoundStructure().GetLayers()), Words(item, layers)) is { } replaced)
            {
                item.Notes.Add(replaced);
            }

            (item.Place.Width, item.Place.Count) = (layers.Sum(l => l.Width), layers.Count);
            var type = (HostObjAttributes)source.Duplicate(name);
            type.SetCompoundStructure(structure);
            item.Doc.Regenerate(); // later items of the same call build with this type
            item.Notes.Add("copied '" + Find.TypeName(source) + "'; total thickness " + CreateModelKinds.Num(item, layers.Sum(l => l.Width))
                + ", core from layers[" + first + "] to layers[" + last + "].");
            return new[] { type };
        }

        /// <summary>The type to copy, by name among all categories that have layers.</summary>
        private static HostObjAttributes SourceType(CreateItem item)
        {
            var types = LayeredClasses.SelectMany(c => Find.Types(item.Doc, typeClass: c)).ToList();
            var type = Find.OneType(types, item.ReqKey("type"), "layered type");
            if (HasLayers(type) || !NamesLayers(item))
            {
                return (HostObjAttributes)type;
            }

            var what = type switch
            {
                WallType { Kind: WallKind.Curtain } => "a curtain wall",
                WallType { Kind: WallKind.Stacked } => "a stacked wall, made of other wall types",
                RoofType => "sloped glazing",
                _ => "a type without layers",
            };
            var other = types.FirstOrDefault(t => t.GetType() == type.GetType() && HasLayers(t));
            throw ToolArgs.Invalid("'" + Find.TypeName(type) + "' is " + what + " and cannot get 'layers'. "
                + (other == null ? "The model has no type of this category with layers." : "Pass a type with layers, e.g. '" + Find.TypeName(other) + "'."));
        }

        private static string Copied(CreateItem item, ElementType source) => (source as HostObjAttributes)?.GetCompoundStructure() is { } structure
            ? LayerWords.Copied(Find.TypeName(source), Words(item, structure.GetLayers()))
            : "copied '" + Find.TypeName(source) + "'.";

        /// <summary>"Cedar 18 mm" for every layer, in the unit of the call.</summary>
        private static List<string> Words(CreateItem item, IEnumerable<CompoundStructureLayer> layers) => LayersOf(item.Doc, layers, item.Unit ?? LengthUnit.Millimeters);

        internal static List<string> LayersOf(Document doc, IEnumerable<CompoundStructureLayer> layers, LengthUnit unit) =>
            layers.Select(l => (doc.GetElement(l.MaterialId)?.Name ?? "by category") + " " + WireValues.AsString(unit.FromFeet(l.Width)) + " " + unit.Name).ToList();

        internal static bool IsFunction(string word, MaterialFunctionAssignment function) => Functions.TryGetValue(Plain(word), out var known) && known == function;

        private static string Plain(string word) => word.Replace(" ", string.Empty).Replace("_", string.Empty).Replace("-", string.Empty);

        /// <summary>Without layers of its own the new type gets those of the copied one.</summary>
        private static bool NamesLayers(CreateItem item) => LayerWords.AreGiven(item.Key("layers"));

        private static bool HasLayers(ElementType type) =>
            !(type is WallType { Kind: WallKind.Curtain or WallKind.Stacked }) && ((HostObjAttributes)type).GetCompoundStructure() != null;

        private static List<CompoundStructureLayer> Layers(CreateItem item)
        {
            var value = item.ReqKey("layers");
            var list = value as List<object?> ?? new List<object?> { value };
            var materials = new FilteredElementCollector(item.Doc).OfClass(typeof(Material)).Cast<Material>().ToList();
            return list.Select((layer, i) => Layer(item, layer, "layers[" + i + "]", materials)).ToList();
        }

        private static CompoundStructureLayer Layer(CreateItem item, object? value, string what, List<Material> materials)
        {
            var raw = value as WireObject ?? throw ToolArgs.Invalid(what + " must be an object {material, thickness, function}.");
            var unread = raw.Keys.Except(LayerKeys).ToList();
            if (unread.Count > 0)
            {
                item.Notes.Add(what + " ignored, not used for a layer: '" + string.Join("', '", unread) + "'.");
                item.LeftOut.AddRange(unread.Select(n => new LeftOut(what + "." + n, raw[n], "ignored: a layer has no use for it")));
            }

            var word = new ToolArgs(raw).Str("function") ?? "structure";
            if (!Functions.TryGetValue(Plain(word), out var function))
            {
                throw ToolArgs.Invalid("Unknown function '" + word + "' in " + what + ". Use one of: " + string.Join(", ", Functions.Keys) + ".");
            }

            var material = Find.One(materials, raw["material"], "material of " + what, m => m.Name);
            return new CompoundStructureLayer(Thickness(item, raw["thickness"], what, function), function, material.Id);
        }

        /// <summary>The thickness of a layer in feet, from the units of the call.</summary>
        private static double Thickness(CreateItem item, object? value, string what, MaterialFunctionAssignment function)
        {
            double? given;
            try
            {
                given = WireValues.AsDouble(value);
            }
            catch (FormatException)
            {
                throw ToolArgs.Invalid("The thickness of " + what + " must be a number.");
            }

            if (function == MaterialFunctionAssignment.Membrane)
            {
                return (given ?? 0) == 0 ? 0 : throw ToolArgs.Invalid(what + " is a membrane: pass thickness 0, or another function for a layer with a thickness.");
            }

            return given > 0
                ? (item.Unit ?? throw LengthUnit.Missing("the thickness of 'layers'")).ToFeet(given.Value)
                : throw ToolArgs.Invalid(what + " needs a thickness above 0; only a membrane has thickness 0.");
        }

        private static void NeedValid(CreateItem item, CompoundStructure structure)
        {
            if (!structure.IsValid(item.Doc, out var errors, out _))
            {
                throw ToolArgs.Invalid("Revit does not accept these 'layers': "
                    + string.Join("; ", errors.Select(e => (e.Key < 0 ? string.Empty : "layers[" + e.Key + "]: ") + Explain(item, e.Value))) + ".");
            }
        }

        private static string Explain(CreateItem item, CompoundStructureError error) => error switch
        {
            CompoundStructureError.BadShellOrder => "wrong order, from the core to each face the functions must follow structure, substrate, insulation, finish1, finish2",
            CompoundStructureError.CoreTooThin => "the core, from the first to the last structure layer, is too thin or contains a membrane",
            CompoundStructureError.NonmembraneTooThin => "too thin, the minimum is " + CreateModelKinds.Num(item, CompoundStructure.GetMinimumLayerThickness()),
            CompoundStructureError.ThinOuterLayer => "the layer on a face is too thin; a membrane cannot be the outermost layer",
            CompoundStructureError.MembraneTooThick => "a membrane must have thickness 0",
            _ => error.ToString(),
        };

        private static IEnumerable<Element> LoadFamily(CreateItem item)
        {
            var path = FamilyFile(item);
            var name = Path.GetFileNameWithoutExtension(path);
            var family = new FilteredElementCollector(item.Doc).OfClass(typeof(Family)).Cast<Family>()
                .FirstOrDefault(f => !f.IsInPlace && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));
            if (family != null)
            {
                item.Notes.Add("family '" + family.Name + "' is already in the model: it was left as it is and the file was not read.");
            }
            else
            {
                var options = new KeepModel();
                if (!item.Doc.LoadFamily(path, options, out family) || family == null)
                {
                    throw new BridgeToolException(GatewayErrorCodes.Conflict, "Revit did not load '" + path + "'. Check that this Revit can open the file as a loadable family.");
                }

                if (options.Kept.Count > 0)
                {
                    item.Notes.Add("nested shared families that are already in the model and differ from the file were left as they are: '" + string.Join("', '", options.Kept) + "'.");
                }
            }

            NoteTypes(item, family);
            return new[] { family };
        }

        private static string FamilyFile(CreateItem item)
        {
            var path = item.ReqStr("path");
            if (!IsFullPath(path) || !path.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
            {
                throw ToolArgs.Invalid("'path' must be the full path of an .rfa file, e.g. C:\\Families\\Chair.rfa; got '" + path + "'.");
            }

            if (!File.Exists(path))
            {
                throw ToolArgs.Invalid("There is no file '" + path + "' that Revit can read. Check the path.");
            }

            if (NewerFormat(path) is { } format)
            {
                throw ToolArgs.Invalid("'" + path + "' was saved by Revit " + format + ", newer than this Revit " + item.Context.Runtime.RevitVersionNumber + ". Pass a file of this version or an older one.");
            }

            return path;
        }

        /// <summary>A drive or server path; Path.IsPathRooted also accepts \folder and C:file, which depend on the current directory.</summary>
        private static bool IsFullPath(string path) =>
            path.StartsWith("\\\\", StringComparison.Ordinal) || (path.Length > 2 && path[1] == ':' && path[2] is '\\' or '/');

        /// <summary>The Revit version that saved the file when it is newer than this one, else null.</summary>
        private static string? NewerFormat(string path)
        {
            try
            {
                var info = BasicFileInfo.Extract(path);
                return info.IsSavedInLaterVersion ? info.Format : null;
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                return null; // very old files have no such header; LoadFamily reports real problems
            }
        }

        private static void NoteTypes(CreateItem item, Family family)
        {
            var names = family.GetFamilySymbolIds().Select(id => item.Doc.GetElement(id)).OfType<ElementType>().Select(Find.TypeName).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            item.Notes.Add(names.Count == 0
                ? "the family has no types."
                : "types: '" + string.Join("', '", names.Take(MaxTypeNames)) + "'" + (names.Count > MaxTypeNames ? " (+" + (names.Count - MaxTypeNames) + " more)" : string.Empty) + ".");
        }

        /// <summary>
        /// A copy of a type under a new name in the same family; types of system families (curtain walls, railings, top rails) are copied, too. The
        /// dispatcher then writes <c>set</c> to it. A type that has the name and the values already is used as it is, so that a repeated call does no harm.
        /// </summary>
        private static IEnumerable<Element> MakeFamilyType(CreateItem item)
        {
            var doc = item.Doc;
            var source = TypeToCopy(item);
            var name = item.ReqStr("name");
            item.SetNeedsUnits = true;
            var others = source is FamilySymbol symbol ? symbol.Family.GetFamilySymbolIds().Select(id => (ElementType)doc.GetElement(id)) 
                : Find.Types(doc).Where(t => t.GetType() == source.GetType() && t.FamilyName == source.FamilyName && t.Category?.Id == source.Category?.Id);
            var type = others.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));
            if (type == null)
            {
                type = source.Duplicate(name);
                doc.Regenerate(); // later items of the same call place this type
                item.Notes.Add(Copied(item, source));
                return new[] { type };
            }

            var different = item.Key("set") is WireObject set ? ParameterWriter.Differences(doc, type, set, item.SetToFeet) : new List<string>();
            if (different.Count > 0)
            {
                throw new BridgeToolException(GatewayErrorCodes.Conflict, "'" + Find.TypeName(type) + "' (id " + Ids.Of(type.Id) + ") exists with other values: " + string.Join("; ", different)
                    + ". Pass another 'name', or change that type with model_set_values.");
            }

            item.Notes.Add("'" + Find.TypeName(type) + "' is already in the model with these values: it is used as it is.");
            return new[] { type };
        }

        private static ElementType TypeToCopy(CreateItem item)
        {
            var key = item.ReqKey("type");
            try
            {
                return Find.Type(item.Doc, key, "family type", typeClass: typeof(FamilySymbol));
            }
            catch (BridgeToolException ex) when (ex.Code == GatewayErrorCodes.NotFound)
            {
                return SystemType(item.Doc, key);
            }
        }

        /// <summary>A type that belongs to no loadable family: of a curtain wall, a railing, a top rail, a stair. Railings come first, their names are often those of others.</summary>
        internal static ElementType SystemType(Document doc, object? key) =>
            CreateRailingKind.TypeNamed(doc, key) ?? Find.OneType(Find.Types(doc).Where(t => !(t is FamilySymbol) && t.CanBeCopied && !string.IsNullOrEmpty(t.Name)), key, "type");

        /// <summary>The item's <c>name</c>, which must be given and free.</summary>
        private static string NewName(CreateItem item, Type type) =>
            CreateModelKinds.FreeName(item, type) ?? throw ToolArgs.Invalid("Missing 'name' of the new " + item.ReqStr("kind") + ".");

        /// <summary>Loads a new family only: whatever the model already has stays unchanged.</summary>
        private sealed class KeepModel : IFamilyLoadOptions
        {
            public List<string> Kept { get; } = new List<string>();

            public bool OnFamilyFound(bool familyInUse, out bool overwriteParameterValues)
            {
                overwriteParameterValues = false;
                return false;
            }

            public bool OnSharedFamilyFound(Family sharedFamily, bool familyInUse, out FamilySource source, out bool overwriteParameterValues)
            {
                source = FamilySource.Project;
                overwriteParameterValues = false;
                Kept.Add(sharedFamily.Name);
                return true;
            }
        }
    }
}
