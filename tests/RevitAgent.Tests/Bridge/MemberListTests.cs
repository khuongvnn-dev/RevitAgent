using MemberListFakes.DB;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge
{
    /// <summary>
    /// Live finding of 2026-12-27: the layers of a wall type could not be read. A path goes through a list of plain API objects and gives
    /// the value of each item, in the order of the list and with a place for each item.
    /// </summary>
    public class MemberListTests
    {
        private const string Layers = "@GetTypeId.GetCompoundStructure.GetLayers";

        [Fact]
        public void TheLayers_AreReadByMember()
        {
            Assert.Equal(
                Json(new WireObject { { "value", new List<object?> { 20 / 304.8, 115 / 304.8, 15 / 304.8 } }, { "type", "List<Double>" }, { "unit", QueryValue.Internal }, { "mm", new List<object?> { 20d, 115d, 15d } } }),
                Json(Read(Layers + ".Width")));
            Assert.Equal("""{"value":["Finish1","Structure","Finish2"],"type":"List<FakeFunction>"}""", Json(Read(Layers + ".Function")));
            Assert.Equal("""{"value":[{"id":70,"name":"Plaster"},{"id":71,"name":"Brick"},{"id":-1,"name":null}],"type":"List<FakeId>"}""", Json(Read(Layers + ".MaterialId")));
        }

        [Fact]
        public void InATable_EachIsOneCell()
        {
            Assert.Equal(
                """{"columns":["id","name","L.Function","L.MaterialId","L.Width [mm]"],"rows":[[1,"W",["Finish1","Structure","Finish2"],["Plaster","Brick",null],[20,115,15]]]}""".Replace("L.", Layers + "."),
                Table(new FakeWall(), Layers + ".Function", Layers + ".MaterialId", Layers + ".Width"));
        }

        [Fact]
        public void ThePath_GoesOnBehindTheList()
        {
            // The third layer has no material: its place stays.
            Assert.Equal("""{"value":["Plaster","Brick",null],"type":"List<String>"}""", Json(Read(Layers + ".MaterialId.Name")));
            Assert.Equal("""{"value":[[1,2],[1,2]],"type":"List<List<Int32>>"}""", Json(Read("@Runs.Steps.Number")));
        }

        [Fact]
        public void ALengthThatIsKnown_IsAlsoInMillimetres_OthersAreNot()
        {
            Assert.Equal("""{"value":0.6561679790026247,"type":"Double","unit":"internal (ft, ft2, ft3, rad)","mm":200}""", Json(Reader().Read(new Wall(), "@Width")));
            Assert.Equal("""{"value":[0.5,0.5],"type":"List<Double>","unit":"internal (ft, ft2, ft3, rad)"}""", Json(Read("@Runs.Ratio")));
            Assert.Equal("""{"columns":["id","name","@Width [mm]","@Width2 [internal (ft, ft2, ft3, rad)]"],"rows":[[1,"W",200,0.65]]}""", Table(new Wall(), "@Width", "@Width2"));
        }

        [Fact]
        public void PointsAndDirections_InAList_KeepTheirMeaning()
        {
            Assert.Equal("""{"value":[{"x":1,"mm":304.8},{"x":1,"mm":304.8}],"type":"List<FakePoint>"}""", Json(Read("@Runs.Origin")));
        }

        [Fact]
        public void WithoutAStructure_TheCellIsEmpty()
        {
            Assert.Equal(MemberPathErrors.Null, Code(Reader().Read(new FakeWall { TypeId = 9 }, Layers + ".Width")));
            Assert.Contains("[[1,\"W\",null]]", Table(new FakeWall { TypeId = 9 }, Layers + ".Width"));
            Assert.Equal("""{"value":[],"type":"List"}""", Json(Read("@NoRuns.Ratio")));
        }

        [Fact]
        public void AMemberThatNoItemHas_IsOneError_WithTheWayToTheRightOnes()
        {
            var read = Read(Layers + ".Widht");

            Assert.Equal(MemberPathErrors.NotFound, Code(read));
            Assert.Contains("CompoundStructureLayer has no member 'Widht'", Message(read));
            Assert.Contains("'" + Layers + ".*'", Message(read));
            var listing = Read(Layers + ".*");
            Assert.Equal("CompoundStructureLayer", listing["class"]);
            Assert.Equal(["Function", "MaterialId", "Width"], ((List<object?>)listing["members"]!).Select(m => (string?)((WireObject)m!)["name"]));
        }

        [Fact]
        public void AnItemThatThrows_IsAnErrorInItsPlace()
        {
            var read = Read("@Mixed.Radius");
            var values = Assert.IsType<List<object?>>(read["value"]);

            Assert.Equal(1.5, values[0]);
            Assert.Equal(MemberPathErrors.Threw, Code((WireObject)values[1]!));
            var table = Table(new FakeWall(), "@Mixed.Radius");
            Assert.Contains("[1.5,\"error: threw\"]", table);
            Assert.Equal(MemberPathErrors.Threw, Code(Read("@AllBad.Radius"))); // no value at all: one error
        }

        [Theory]
        [InlineData("@Runs.DeleteAll")]
        [InlineData("@Runs.Update")]
        [InlineData("@Runs.Steps.DeleteAll")]
        [InlineData("@Mixed.DeleteAll")]
        public void ItemsFollowTheSamePolicy_AndNothingIsInvoked(string path)
        {
            FakeRun.SideEffects = 0;

            Assert.Equal(MemberPathErrors.NotAllowed, Code(Read(path)));
            Assert.Equal(0, FakeRun.SideEffects);
        }

        [Fact]
        public void AMemberOfTheListItself_ComesFirst()
        {
            Assert.Equal(60, Read("@Many.Size")["value"]);
            Assert.Equal(MemberPathErrors.NotAllowed, Code(Read("@Many.Clear")));
        }

        [Fact]
        public void OnlyTheFirstItemsAreRead_AndThatIsSaid()
        {
            FakeRun.Reads = 0;
            var read = Read("@Many.Ratio");

            Assert.Equal(MemberPathReader.MaxItems, Assert.IsType<List<object?>>(read["value"]).Count);
            Assert.Equal(60, read["count"]);
            Assert.Equal(true, read["truncated"]);
            Assert.Equal(MemberPathReader.MaxItems, FakeRun.Reads);
            var table = QueryTable.For("table", ["@Many.Ratio"])!;
            table.Add(1, "W", _ => null, p => Read(p));
            Assert.Contains("only the first 50 items", Assert.Single(table.Notes(0)));
        }

        [Fact]
        public void TheTimeLimit_StopsInsideAList()
        {
            var ticks = 0;
            var reader = new MemberPathReader(Policy, new Host(), new MemberPathBudget(TimeSpan.FromSeconds(10), () => TimeSpan.FromSeconds(ticks++)));

            Assert.Equal(MemberPathErrors.BudgetExceeded, Code(reader.Read(new FakeWall(), "@Many.Ratio")));
        }

        [Theory]
        [InlineData("@ElementIds.Name")]
        [InlineData("@Elements.Name")]
        [InlineData("@NoElementIds.Name")]
        public void ElementsAreQueriedOnTheirOwn(string path) => Assert.Equal(MemberPathErrors.NotFound, Code(Read(path)));

        [Fact]
        public void AListIsAKey_NotANumber()
        {
            var totals = new QueryTotals(["w"], ["w"]);
            totals.Add(1, [QueryValue.OfRead(Read(Layers + ".Width"))], [QueryValue.OfRead(Read(Layers + ".Width"))]);
            totals.Add(2, [QueryValue.OfRead(Read(Layers + ".Width"))], [QueryValue.OfRead(Read(Layers + ".Width"))]);

            var o = totals.ToWire();
            var group = Assert.IsType<WireObject>(Assert.Single((List<object?>)o["groups"]!));
            Assert.Equal("""{"w":{"mm":[20,115,15]}}""", Json(group["key"]));
            Assert.Equal(2, group["elements"]);
            var total = (WireObject)((WireObject)o["totals"]!)["w"]!;
            Assert.Null(total["sum"]);
            Assert.Equal(2, total["not_a_number"]);
            Assert.Equal(QueryKind.Number, QueryValue.OfRead(Reader().Read(new Wall(), "@Width")).Kind);
        }

        private static readonly MemberReadPolicy Policy = new(ns => ns == "MemberListFakes.DB");

        private static MemberPathReader Reader() => new(Policy, new Host(), new MemberPathBudget(TimeSpan.FromMinutes(5)));

        private static WireObject Read(string path) => Reader().Read(new FakeWall(), path);

        private static string Json(object? value) => WireJson.Serialize(value);

        private static string? Code(WireObject read) => (read["error"] as WireObject)?["code"] as string;

        private static string Message(WireObject read) => (read["error"] as WireObject)?["message"] as string ?? string.Empty;

        private static string Table(object element, params string[] paths)
        {
            var table = QueryTable.For("table", paths)!;
            table.Add(1, "W", _ => null, p => Reader().Read(element, p));
            var o = new WireObject();
            table.WriteTo(o);
            return Json(new WireObject { { "columns", o["columns"] }, { "rows", o["rows"] } });
        }

        private sealed class Host : MemberHost
        {
            private static readonly Dictionary<long, object> Elements = new()
            {
                [5] = new FakeWallType(true), [9] = new FakeWallType(false), [70] = new FakeMaterial("Plaster"), [71] = new FakeMaterial("Brick"),
            };

            public override bool IsElement(Type type) => type == typeof(FakeId) || type == typeof(FakeMaterial);

            public override bool TryResolveId(object value, out object? resolved)
            {
                resolved = value is FakeId id && Elements.TryGetValue(id.Value, out var e) ? e : null;
                return value is FakeId;
            }

            public override bool TryConvert(object value, MemberPathReader reader, int depth, out object? converted)
            {
                converted = value switch
                {
                    FakeId id => new WireObject { { "id", id.Value }, { "name", Elements.TryGetValue(id.Value, out var e) ? ((FakeMaterial)e).Name : null } },
                    FakePoint => new WireObject { { "x", 1d }, { "mm", 304.8 } },
                    _ => null,
                };
                return converted is not null;
            }
        }
    }
}

namespace MemberListFakes.DB
{
    public enum FakeFunction
    {
        Structure,
        Finish1,
        Finish2,
    }

    public sealed record FakeId(long Value);

    public sealed class FakePoint
    {
    }

    public sealed record FakeMaterial(string Name);

    public sealed class FakeWall
    {
        public long TypeId { get; init; } = 5;

        public IList<FakeRun> Runs => [new(), new()];

        public IList<FakeRun> NoRuns => [];

        public IList<object> Mixed => [new FakeRound(1.5), new FakeRound(-1)];

        public IList<object> AllBad => [new FakeRound(-1), new FakeRound(-1)];

        public FakeRunSet Many => new();

        public ICollection<FakeId> ElementIds => [new(70), new(71)];

        public ICollection<FakeId> NoElementIds => [];

        public ICollection<FakeMaterial> Elements => [new("Plaster")];

        public FakeId GetTypeId() => new(TypeId);
    }

    /// <summary>Named as in the API: its Width is known to be a length.</summary>
    public sealed class Wall
    {
        public double Width => 200 / 304.8;

        public double Width2 => 0.65;
    }

    public sealed class FakeWallType(bool layered)
    {
        public FakeStructure? GetCompoundStructure() => layered ? new FakeStructure() : null;
    }

    public sealed class FakeStructure
    {
        public IList<CompoundStructureLayer> GetLayers() =>
        [
            new(20, FakeFunction.Finish1, 70), new(115, FakeFunction.Structure, 71), new(15, FakeFunction.Finish2, -1),
        ];
    }

    public sealed class CompoundStructureLayer(double mm, FakeFunction function, long material)
    {
        public double Width => mm / 304.8;

        public FakeFunction Function => function;

        public FakeId MaterialId => new(material);
    }

    public sealed class FakeRound(double radius)
    {
        public double Radius => radius < 0 ? throw new InvalidOperationException("not round") : radius;

        public bool DeleteAll() => FakeRun.Touch();
    }

    public sealed class FakeRun
    {
        public static int SideEffects { get; set; }

        public static int Reads { get; set; }

        public double Ratio
        {
            get
            {
                Reads++;
                return 0.5;
            }
        }

        public FakePoint Origin => new();

        public IList<FakeStep> Steps => [new(1), new(2)];

        public bool Update() => Touch();

        public bool DeleteAll() => Touch();

        internal static bool Touch()
        {
            SideEffects++;
            return true;
        }
    }

    public sealed class FakeStep(int number)
    {
        public int Number => number;

        public bool DeleteAll() => FakeRun.Touch();
    }

    /// <summary>Like ConnectorSet: a list with members of its own, and no ICollection.</summary>
    public sealed class FakeRunSet : System.Collections.IEnumerable
    {
        public int Size => 60;

        public bool Clear() => FakeRun.Touch();

        public System.Collections.IEnumerator GetEnumerator() => Enumerable.Range(0, 60).Select(_ => new FakeRun()).GetEnumerator();
    }
}
