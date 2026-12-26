using System.Reflection;
using MemberPathFakes.DB;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge
{
    /// <summary>
    /// Read-only member paths for model_query_elements (ADR-008): the parser, the allowlist policy and the walker, against
    /// fake API types in an injected namespace (the Revit API is not loaded in tests). The safety tests check that a refused
    /// member is never invoked, not only that it is reported.
    /// </summary>
    public class MemberPathTests
    {
        private static readonly MemberReadPolicy Policy = new(ns => ns == "MemberPathFakes.DB");

        [Theory]
        [InlineData("@x", true)]
        [InlineData("  @GetBoxCenter", true)]
        [InlineData(ElementSource.Key, false)] // the source of sizes, which no member has
        [InlineData("Name", false)]
        [InlineData("Sheet Number", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void IsMemberPath_OnlyAtPrefixedFields(string? field, bool expected) =>
            Assert.Equal(expected, MemberPath.IsMemberPath(field));

        [Fact]
        public void TryParse_Star_ListsTheRootMembers()
        {
            var path = MemberPath.TryParse("@*", out var error);

            Assert.Null(error);
            Assert.True(path!.ListMembers);
            Assert.Empty(path.Segments);
        }

        [Fact]
        public void TryParse_DottedPath_SplitsSegmentsAndKeepsText()
        {
            var path = MemberPath.TryParse("  @ ViewId . CropBox ", out var error);

            Assert.Null(error);
            Assert.False(path!.ListMembers);
            Assert.Equal(new[] { "ViewId", "CropBox" }, path.Segments.Select(s => s.Name));
            Assert.All(path.Segments, s => Assert.Null(s.Argument));
            Assert.Equal("@ ViewId . CropBox", path.Text);
        }

        [Fact]
        public void TryParse_TrailingStar_ListsANestedObject()
        {
            var path = MemberPath.TryParse("@ViewId.*", out _);

            Assert.True(path!.ListMembers);
            Assert.Equal("ViewId", Assert.Single(path.Segments).Name);
        }

        [Theory]
        [InlineData("@BoundingBox", null)]
        [InlineData("@BoundingBox()", null)]
        [InlineData("@boundingbox(OWNER)", "owner")]
        [InlineData("@BoundingBox( active )", "active")]
        public void TryParse_BoundingBox_IsTheOnlyMemberWithAnArgument(string text, string? argument)
        {
            var path = MemberPath.TryParse(text, out var error);

            Assert.Null(error);
            var segment = Assert.Single(path!.Segments);
            Assert.Equal(MemberPath.BoundingBoxDescriptor, segment.Name);
            Assert.Equal(argument, segment.Argument);
        }

        [Theory]
        [InlineData("@")]
        [InlineData("@ ")]
        [InlineData("@.")]
        [InlineData("@ViewId.")]
        [InlineData("@A..B")]
        [InlineData("@*.Name")]
        [InlineData("@ViewId.*.Scale")]
        [InlineData("@GetBoxCenter()")]
        [InlineData("@GetCount(1)")]
        [InlineData("@BoundingBox(foo)")]
        [InlineData("@BoundingBox(1)")]
        [InlineData("@A-B")]
        [InlineData("@1A")]
        [InlineData("@A B")]
        [InlineData("@A.B.C.D.E.F.G")]
        [InlineData("GetBoxCenter")]
        public void TryParse_Malformed_ReturnsAnActionableError(string text)
        {
            var path = MemberPath.TryParse(text, out var error);

            Assert.Null(path);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }

        [Theory]
        [InlineData("@A.B.C.D.E.F")]
        [InlineData("@A.B.C.D.E.F.*")]
        public void TryParse_SixSegments_IsTheLimit(string text) =>
            Assert.NotNull(MemberPath.TryParse(text, out _));

        [Theory]
        [InlineData("Autodesk.Revit.DB", true)]
        [InlineData("Autodesk.Revit.DB.Architecture", true)]
        [InlineData("Autodesk.Revit.DB.Structure", true)]
        [InlineData("Autodesk.Revit.DBX", false)]
        [InlineData("Autodesk.Revit.UI", false)]
        [InlineData("Autodesk.Revit.ApplicationServices", false)]
        [InlineData("System", false)]
        [InlineData(null, false)]
        public void IsRevitDbNamespace_AcceptsDbAndItsSubNamespacesOnly(string? ns, bool expected) =>
            Assert.Equal(expected, MemberReadPolicy.IsRevitDbNamespace(ns));

        [Fact]
        public void RevitPolicy_RefusesMembersOfNonRevitTypes()
        {
            var lookup = MemberReadPolicy.Revit.Find(typeof(FakeElement), "Name");

            Assert.False(lookup.Found);
            Assert.True(lookup.Exists);
            Assert.Contains("not on a Revit DB type", lookup.Refusal);
        }

        [Theory]
        [InlineData("Name")]
        [InlineData("ViewId")]
        [InlineData("Settings")]       // "Set" + lower-case: not the Set verb
        [InlineData("CreatedPhaseId")] // "Create" + lower-case
        [InlineData("AdditionalInfo")] // "Add" + lower-case
        [InlineData("GetBoxCenter")]
        [InlineData("IsHidden")]
        [InlineData("HasValue")]
        [InlineData("CanEdit")]
        [InlineData("getboxcenter")]   // case-insensitive
        public void Find_AllowsGettersAndQueryMethods(string name) =>
            Assert.True(Policy.Find(typeof(FakeElement), name).Found, name);

        [Theory]
        [InlineData("Close", "starts with 'Close'")]
        [InlineData("GetNothing", "returns nothing")]
        [InlineData("CloseDocument", "starts with 'Close'")]
        [InlineData("DeleteCount", "starts with 'Delete'")]
        [InlineData("StartPoint", "starts with 'Start'")]
        [InlineData("SetName", "starts with 'Set'")]
        [InlineData("SaveAs", "starts with 'Save'")]
        [InlineData("GetCount", "takes arguments")]
        [InlineData("GetOld", "[Obsolete]")]
        [InlineData("Item", "indexed property")]
        [InlineData("GetGeneric", "generic")]
        [InlineData("GetSolid", "geometry")]
        [InlineData("GetSolids", "geometry")]
        [InlineData("GetFace", "geometry")]
        [InlineData("Body", "geometry")]
        [InlineData("CancelCount", "Get*/Is*/Has*/Can*")]
        [InlineData("Island", "Get*/Is*/Has*/Can*")]
        [InlineData("Refresh", "Get*/Is*/Has*/Can*")]
        [InlineData("WriteOnly", "no public getter")]
        [InlineData("get_Name", "accessor")]
        [InlineData("GetType", "System.Object")]
        [InlineData("GetHashCode", "System.Object")]
        [InlineData("ToString", "System.Object")]
        public void Find_RefusesEverythingOutsideTheAllowlist(string name, string reason)
        {
            var lookup = Policy.Find(typeof(FakeElement), name);

            Assert.False(lookup.Found, name);
            Assert.True(lookup.Exists, name);
            Assert.Contains(reason, lookup.Refusal);
        }

        [Fact]
        public void RefusalReason_StaticMethod_IsRefused() =>
            Assert.Contains("static", Policy.RefusalReason(typeof(FakeElement).GetMethod(nameof(FakeElement.GetStatic))!));

        [Fact]
        public void Find_UnknownName_IsNotFound()
        {
            var lookup = Policy.Find(typeof(FakeElement), "NoSuchMember");

            Assert.False(lookup.Exists);
        }

        [Fact]
        public void Find_HiddenMember_PrefersTheMostDerivedDeclaration()
        {
            var lookup = Policy.Find(typeof(DerivedElement), "Name");

            Assert.Equal(typeof(DerivedElement), lookup.Member!.DeclaringType);
        }

        [Theory]
        [InlineData("Name")]
        [InlineData("name")]
        [InlineData("Mark")]
        public void Find_SetterOnlyRedeclaration_FallsBackToTheBaseGetter(string name)
        {
            // Revit's ElementType redeclares Name with only a setter; GridType.Name must still read Element.Name.
            var lookup = Policy.Find(typeof(FakeGridType), name);

            var property = Assert.IsAssignableFrom<PropertyInfo>(lookup.Member);
            Assert.Equal(typeof(FakeNamedElement), property.DeclaringType);
            Assert.NotNull(property.GetGetMethod(false));
        }

        [Fact]
        public void Find_SetterOnlyRedeclaration_OverABaseOutsideTheAllowlist_StaysRefused()
        {
            var lookup = Policy.Find(typeof(HidesForeignTitle), "Title");

            Assert.False(lookup.Found);
            Assert.True(lookup.Exists);
            Assert.Contains("no public getter", lookup.Refusal);
        }

        [Fact]
        public void Read_SetterOnlyRedeclaration_ReadsTheBaseGetterAndNeverASetter()
        {
            var type = new FakeGridType();
            var reader = Reader();

            Assert.Equal("Grid 1", reader.Read(type, "@Name")["value"]);
            Assert.Equal("A1", reader.Read(type, "@Mark")["value"]);
            Assert.Equal("String", reader.Read(type, "@Name")["type"]);

            Assert.Empty(type.SideEffects);
        }

        [Fact]
        public void Read_TypeIdThenName_ReadsTheTypesName()
        {
            var result = Reader().Read(new FakeElement(), "@GetTypeId.Name");

            Assert.Null(result["error"]);
            Assert.Equal("Grid 1", result["value"]);
        }

        [Fact]
        public void ReadableMembers_SetterOnlyRedeclaration_ListsTheBaseGetterOnce()
        {
            var names = Policy.ReadableMembers(typeof(FakeGridType)).Select(m => m.Name).ToList();

            Assert.Single(names, n => n == "Name");
            Assert.Single(names, n => n == "Mark");
        }

        [Fact]
        public void ReadableMembers_ListsOnlyAllowedMembers_SortedByName()
        {
            var names = Policy.ReadableMembers(typeof(FakeElement)).Select(m => m.Name).ToList();

            Assert.Contains("Name", names);
            Assert.Contains("GetBoxCenter", names);
            Assert.DoesNotContain("Close", names);
            Assert.DoesNotContain("DeleteCount", names);
            Assert.DoesNotContain("GetType", names);
            Assert.DoesNotContain("get_Name", names);
            Assert.Equal(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase), names);
        }

        [Fact]
        public void Read_Method_ReturnsTheHostConvertedValueAndType()
        {
            var result = Reader().Read(new FakeElement(), "@GetBoxCenter");

            var value = Assert.IsType<WireObject>(result["value"]);
            Assert.Equal(1.5, value["x"]);
            Assert.Equal("FakeXyz", result["type"]);
        }

        [Fact]
        public void Read_IdInTheMiddle_ResolvesToItsElement()
        {
            var result = Reader().Read(new FakeElement(), "@ViewId.Scale");

            Assert.Equal(100, result["value"]);
            Assert.Equal("Int32", result["type"]);
        }

        [Fact]
        public void Read_IdAtTheEnd_IsConvertedNotResolved()
        {
            var result = Reader().Read(new FakeElement(), "@ViewId");

            Assert.Equal(7L, Assert.IsType<WireObject>(result["value"])["id"]);
        }

        [Fact]
        public void Read_IdNotInTheDocument_IsANullError() =>
            Assert.Equal(MemberPathErrors.Null, Code(Reader().Read(new FakeElement(), "@MissingId.Scale")));

        [Fact]
        public void Read_RefusedMembers_AreNeverInvoked()
        {
            var element = new FakeElement();
            var reader = Reader();

            Assert.Equal(MemberPathErrors.NotAllowed, Code(reader.Read(element, "@Close")));
            Assert.Equal(MemberPathErrors.NotAllowed, Code(reader.Read(element, "@CloseDocument")));
            Assert.Equal(MemberPathErrors.NotAllowed, Code(reader.Read(element, "@DeleteCount")));
            Assert.Equal(MemberPathErrors.NotAllowed, Code(reader.Read(element, "@SetName")));
            Assert.Equal(MemberPathErrors.NotAllowed, Code(reader.Read(element, "@Refresh")));
            Assert.Equal(MemberPathErrors.NotAllowed, Code(reader.Read(element, "@GetNothing")));
            Assert.Equal(MemberPathErrors.NotAllowed, Code(reader.Read(element, "@StartPoint")));
            Assert.Equal(MemberPathErrors.NotAllowed, Code(reader.Read(element, "@Self.Close")));

            Assert.Empty(element.SideEffects);
        }

        [Fact]
        public void Read_MemberOfAForeignType_IsRefused()
        {
            var result = Reader().Read(new FakeElement(), "@Other.GetValue");

            Assert.Equal(MemberPathErrors.NotAllowed, Code(result));
            Assert.Contains("MemberPathFakes.Other.Foreign", Message(result));
        }

        [Fact]
        public void Read_UnknownMember_IsNotFoundWithAListingHint()
        {
            var result = Reader().Read(new FakeElement(), "@ViewId.Nope");

            Assert.Equal(MemberPathErrors.NotFound, Code(result));
            Assert.Contains("@ViewId.*", Message(result));
        }

        [Fact]
        public void Read_GetterThatThrows_IsAThrewErrorWithTheException()
        {
            var result = Reader().Read(new FakeElement(), "@GetThrows");

            Assert.Equal(MemberPathErrors.Threw, Code(result));
            Assert.Contains("InvalidOperationException", Message(result));
            Assert.Contains("model is busy", Message(result));
        }

        [Theory]
        [InlineData("@Nothing")]
        [InlineData("@Nothing.Name")]
        public void Read_NullValue_IsANullError(string text) =>
            Assert.Equal(MemberPathErrors.Null, Code(Reader().Read(new FakeElement(), text)));

        [Fact]
        public void Read_InvalidSyntax_IsAnInvalidPathError() =>
            Assert.Equal(MemberPathErrors.InvalidPath, Code(Reader().Read(new FakeElement(), "@ViewId..Scale")));

        [Fact]
        public void Read_Star_ListsDescriptorsAndAllowedMembers()
        {
            var result = Reader().Read(new FakeElement(), "@*");

            Assert.Equal("FakeElement", result["class"]);
            var members = Assert.IsType<List<object?>>(result["members"]).Cast<WireObject>().ToList();
            Assert.Equal("descriptor", members.Single(m => (string?)m["name"] == "BoundingBox")["kind"]);
            Assert.Equal("method", members.Single(m => (string?)m["name"] == "GetBoxCenter")["kind"]);
            Assert.Equal("property", members.Single(m => (string?)m["name"] == "ViewId")["kind"]);
            Assert.Equal("FakeXyz", members.Single(m => (string?)m["name"] == "GetBoxCenter")["type"]);
            Assert.DoesNotContain(members, m => (string?)m["name"] == "Close");
            Assert.Equal(members.Count, result["total"]);
            Assert.Equal(false, result["truncated"]);
        }

        [Fact]
        public void Read_NestedStar_ListsTheResolvedElementsMembers()
        {
            var result = Reader().Read(new FakeElement(), "@ViewId.*");

            Assert.Equal("FakeView", result["class"]);
            Assert.Contains(Assert.IsType<List<object?>>(result["members"]).Cast<WireObject>(), m => (string?)m["name"] == "Scale");
        }

        [Fact]
        public void Read_Descriptor_GoesToTheHost()
        {
            var result = Reader().Read(new FakeElement(), "@BoundingBox(owner)");

            Assert.Equal("bbox:owner", result["value"]);
        }

        [Fact]
        public void Read_DescriptorArgumentOnANonElement_IsNotFound() =>
            Assert.Equal(MemberPathErrors.NotFound, Code(Reader().Read(new FakeElement(), "@Other.BoundingBox(owner)")));

        [Fact]
        public void Read_Collection_KeepsTheFirst50Items()
        {
            var result = Reader().Read(new FakeElement(), "@GetNumbers");

            var value = Assert.IsType<WireObject>(result["value"]);
            Assert.Equal(MemberPathReader.MaxItems, Assert.IsType<List<object?>>(value["items"]).Count);
            Assert.Equal(120, value["count"]);
            Assert.Equal(true, value["truncated"]);
        }

        [Fact]
        public void Read_ASetOfTheApi_IsCounted_AlsoBeyondTheListedItems()
        {
            // ConnectorSet is IEnumerable with a Size, not an ICollection.
            var value = Assert.IsType<WireObject>(Reader().Read(new FakeCurve(), "@ConnectorManager.Connectors")["value"]);

            Assert.Equal(MemberPathReader.MaxItems, Assert.IsType<List<object?>>(value["items"]).Count);
            Assert.Equal(60, value["count"]);
            Assert.Equal(true, value["truncated"]);
        }

        [Fact]
        public void Read_TheSizeOfASet_IsOneNumber()
        {
            Assert.Equal(1, Reader().Read(new FakeCurve(), "@ConnectorManager.UnusedConnectors.Size")["value"]);
        }

        [Theory]
        [InlineData("@ConnectorManager.Connectors.Clear")]
        [InlineData("@ConnectorManager.Connectors.Erase")]
        [InlineData("@ConnectorManager.Connectors.ForwardIterator")]
        [InlineData("@ConnectorManager.Dispose")]
        [InlineData("@DisconnectAll")]
        [InlineData("@Update")]
        public void Read_MembersThatDisconnectOrChange_AreNeverInvoked(string path)
        {
            var curve = new FakeCurve();

            Assert.Equal(MemberPathErrors.NotAllowed, Code(Reader().Read(curve, path)));
            Assert.Empty(curve.SideEffects);
        }

        [Fact]
        public void Read_APlainNumber_SaysThatItsUnitIsInternal()
        {
            Assert.Equal(QueryValue.Internal, Reader().Read(new FakeCurve(), "@Diameter")["unit"]);
            Assert.False(Reader().Read(new FakeElement(), "@ViewId.Scale").ContainsKey("unit"));
        }

        [Fact]
        public void Read_NestedCollections_AreDepthLimited()
        {
            var result = Reader().Read(new FakeElement(), "@Deep");

            var level1 = Assert.IsType<WireObject>(result["value"]);
            var level2 = Assert.IsType<WireObject>(Assert.Single(Assert.IsType<List<object?>>(level1["items"])));
            var level3 = Assert.IsType<WireObject>(Assert.Single(Assert.IsType<List<object?>>(level2["items"])));
            var tooDeep = Assert.IsType<WireObject>(Assert.Single(Assert.IsType<List<object?>>(level3["items"])));
            Assert.NotNull(tooDeep["hint"]);
            Assert.Null(tooDeep["items"]);
        }

        [Fact]
        public void Read_Enum_IsItsName() =>
            Assert.Equal("Sheet", Reader().Read(new FakeElement(), "@Kind")["value"]);

        [Fact]
        public void Read_UnknownObject_HasAClassAndAListingHint()
        {
            var value = Assert.IsType<WireObject>(Reader().Read(new FakeElement(), "@Other")["value"]);

            Assert.Equal("Foreign", value["class"]);
            Assert.Contains(".*", (string?)value["hint"]);
        }

        [Fact]
        public void Read_SpentBudget_IsABudgetError()
        {
            var reader = new MemberPathReader(Policy, new FakeHost(), new MemberPathBudget(TimeSpan.Zero));

            var result = reader.Read(new FakeElement(), "@GetBoxCenter");

            Assert.Equal(MemberPathErrors.BudgetExceeded, Code(result));
        }

        [Fact]
        public void Read_BudgetIsCheckedBetweenEvaluations()
        {
            var ticks = 0;
            var budget = new MemberPathBudget(TimeSpan.FromSeconds(2), () => TimeSpan.FromSeconds(ticks++));
            var reader = new MemberPathReader(Policy, new FakeHost(), budget);

            var first = reader.Read(new FakeElement(), "@Name");     // checks at 0 s and 1 s
            var second = reader.Read(new FakeElement(), "@Name");    // first check at 2 s: spent

            Assert.Equal("element", first["value"]);
            Assert.Equal(MemberPathErrors.BudgetExceeded, Code(second));
        }

        [Theory]
        [InlineData(1.0, 304.8)]
        [InlineData(-0.5, -152.4)]
        [InlineData(0.0032808398950131233, 1.0)]
        public void Mm_ConvertsFeetToMillimetres(double feet, double mm) =>
            Assert.Equal(mm, MemberUnits.Mm(feet));

        [Theory]
        [InlineData(1, 0, 0)]
        [InlineData(0, 1, 90)]
        [InlineData(-1, 0, 180)]
        [InlineData(-1, -1e-12, 180)]
        [InlineData(0, -1, -90)]
        public void RotationDeg_IsTheAngleFromTheXAxis(double x, double y, double degrees) =>
            Assert.Equal(degrees, MemberUnits.RotationDeg(x, y));

        [Theory]
        [InlineData(typeof(List<int>), "List<Int32>")]
        [InlineData(typeof(int?), "Int32?")]
        [InlineData(typeof(string[]), "String[]")]
        [InlineData(typeof(Dictionary<string, List<long>>), "Dictionary<String, List<Int64>>")]
        public void TypeName_IsShortAndReadable(Type type, string expected) =>
            Assert.Equal(expected, MemberReadPolicy.TypeName(type));

        private static MemberPathReader Reader() =>
            new(Policy, new FakeHost(), new MemberPathBudget(TimeSpan.FromMinutes(5)));

        private static string? Code(WireObject result) => (string?)(result["error"] as WireObject)?["code"];

        private static string Message(WireObject result) => (string?)(result["error"] as WireObject)?["message"] ?? string.Empty;

        /// <summary>A stand-in for the Revit host: ids resolve through a table, FakeXyz/FakeId have converters.</summary>
        private sealed class FakeHost : MemberHost
        {
            private readonly Dictionary<long, object> _elements = new() { { 7, new FakeView() }, { 8, new FakeGridType() } };

            public override bool TryDescriptor(object target, MemberSegment segment, out object? value)
            {
                value = null;
                if (target is not FakeElement || segment.Name != MemberPath.BoundingBoxDescriptor)
                {
                    return false;
                }

                value = "bbox:" + (segment.Argument ?? "model");
                return true;
            }

            public override IEnumerable<MemberEntry> Descriptors(object target) =>
                target is FakeElement ? new[] { new MemberEntry("BoundingBox", "descriptor", "FakeBox") } : Array.Empty<MemberEntry>();

            public override bool TryResolveId(object value, out object? resolved)
            {
                resolved = null;
                if (value is not FakeId id)
                {
                    return false;
                }

                resolved = _elements.TryGetValue(id.Value, out var e) ? e : null;
                return true;
            }

            public override bool TryConvert(object value, MemberPathReader reader, int depth, out object? converted)
            {
                converted = value switch
                {
                    FakeXyz p => new WireObject { { "x", p.X }, { "y", p.Y }, { "z", p.Z } },
                    FakeId id => new WireObject { { "id", id.Value } },
                    _ => null,
                };
                return converted != null;
            }
        }
    }
}

namespace MemberPathFakes.DB
{
    public enum FakeKind
    {
        Model,
        Sheet,
    }

    public sealed class FakeId
    {
        public FakeId(long value) => Value = value;

        public long Value { get; }
    }

    public sealed class FakeXyz
    {
        public double X => 1.5;

        public double Y => 2.5;

        public double Z => 0;
    }

    public class Solid
    {
    }

    public class Face
    {
    }

    public sealed class PlanarFace : Face
    {
    }

    public sealed class FakeView
    {
        public int Scale => 100;

        public string Name => "Level 1";
    }

    /// <summary>Members that must be refused record a side effect when invoked; tests assert none happened.</summary>
    public class FakeElement
    {
        public List<string> SideEffects { get; } = new();

        public string Name => "element";

        public FakeId ViewId => new(7);

        public FakeId MissingId => new(99);

        public string Settings => "settings";

        public int CreatedPhaseId => 3;

        public string AdditionalInfo => "info";

        public FakeKind Kind => FakeKind.Sheet;

        public object? Nothing => null;

        public FakeElement Self => this;

        public MemberPathFakes.Other.Foreign Other => new();

        public List<List<List<List<int>>>> Deep => new() { new() { new() { new() { 1 } } } };

        public int DeleteCount
        {
            get
            {
                SideEffects.Add("DeleteCount");
                return 1;
            }
        }

        public FakeXyz StartPoint
        {
            get
            {
                SideEffects.Add("StartPoint");
                return new FakeXyz();
            }
        }

        public Solid Body => new();

        public int WriteOnly
        {
            set => SideEffects.Add("WriteOnly");
        }

        public int this[int i] => i;

        public static int GetStatic() => 1;

        public FakeXyz GetBoxCenter() => new();

        public FakeId GetTypeId() => new(8);

        public bool IsHidden() => false;

        public bool HasValue() => true;

        public bool CanEdit() => true;

        public List<int> GetNumbers() => Enumerable.Range(0, 120).ToList();

        public int GetThrows() => throw new InvalidOperationException("The model is busy.");

        public int GetCount(int x) => x;

        [Obsolete("Use GetBoxCenter.")]
        public int GetOld() => 0;

        public T? GetGeneric<T>() => default;

        public Solid GetSolid() => new();

        public List<Solid> GetSolids() => new();

        public PlanarFace GetFace() => new();

        public int CancelCount() => 0;

        public bool Island() => true;

        public void Close() => SideEffects.Add("Close");

        public void GetNothing() => SideEffects.Add("GetNothing");

        public bool CloseDocument()
        {
            SideEffects.Add("CloseDocument");
            return true;
        }

        public bool SetName()
        {
            SideEffects.Add("SetName");
            return true;
        }

        public bool SaveAs()
        {
            SideEffects.Add("SaveAs");
            return true;
        }

        public int Refresh()
        {
            SideEffects.Add("Refresh");
            return 1;
        }
    }

    /// <summary>Like a pipe: its connectors come in a set that is no ICollection and that can be emptied.</summary>
    public sealed class FakeCurve
    {
        public FakeCurve() => ConnectorManager = new FakeConnectorManager(SideEffects);

        public List<string> SideEffects { get; } = new();

        public FakeConnectorManager ConnectorManager { get; }

        public double Diameter => 0.328084;

        public bool DisconnectAll()
        {
            SideEffects.Add("DisconnectAll");
            return true;
        }

        public bool Update()
        {
            SideEffects.Add("Update");
            return true;
        }
    }

    public sealed class FakeConnectorManager(List<string> sideEffects)
    {
        public FakeConnectorSet Connectors => new(60, sideEffects);

        public FakeConnectorSet UnusedConnectors => new(1, sideEffects);

        public void Dispose() => sideEffects.Add("Dispose");
    }

    public sealed class FakeConnectorSet(int size, List<string> sideEffects) : System.Collections.IEnumerable
    {
        public int Size => size;

        public bool Clear()
        {
            sideEffects.Add("Clear");
            return true;
        }

        public int Erase()
        {
            sideEffects.Add("Erase");
            return 1;
        }

        public object ForwardIterator()
        {
            sideEffects.Add("ForwardIterator");
            return this;
        }

        public System.Collections.IEnumerator GetEnumerator() => Enumerable.Range(0, size).GetEnumerator();
    }

    public sealed class DerivedElement : FakeElement
    {
        public new string Name => "derived";
    }

    /// <summary>Like Element: Name and Mark have a getter and a setter. Setters record a side effect.</summary>
    public class FakeNamedElement
    {
        public List<string> SideEffects { get; } = new();

        public string Name
        {
            get => "Grid 1";
            set => SideEffects.Add("set_Name");
        }

        public virtual string Mark
        {
            get => "A1";
            set => SideEffects.Add("set_Mark");
        }
    }

    /// <summary>Like ElementType: Name redeclared with only a setter (hides the base), Mark overridden with only a setter.</summary>
    public class FakeElementType : FakeNamedElement
    {
        public new string Name
        {
            set => SideEffects.Add("ElementType.set_Name");
        }

        public override string Mark
        {
            set => SideEffects.Add("ElementType.set_Mark");
        }
    }

    /// <summary>Like GridType: declares nothing about Name itself.</summary>
    public sealed class FakeGridType : FakeElementType
    {
    }

    /// <summary>A setter-only redeclaration whose base getter is outside the allowlist.</summary>
    public sealed class HidesForeignTitle : MemberPathFakes.Other.ForeignNamed
    {
        public new string Title
        {
            set => SideEffects.Add("set_Title");
        }
    }
}

namespace MemberPathFakes.Other
{
    public sealed class Foreign
    {
        public int GetValue() => 42;
    }

    public class ForeignNamed
    {
        public List<string> SideEffects { get; } = new();

        public string Title => "foreign";
    }
}
