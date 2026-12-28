using System.IO;
using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>Electrical circuits: what an item may ask for, who goes on one circuit, what a panel can feed, and which ends are open.</summary>
public class CircuitTests
{
    private static readonly CircuitSupply Wye208 = new("120/208 Wye", true, (110, 130, 120), (200, 220, 208));
    private static readonly CircuitSupply Wye400 = new("230/400 Wye", true, (220, 240, 230), (380, 415, 400));
    private static readonly CircuitSupply Single = new("230 Single", false, (220, 240, 230), null);

    [Theory]
    [InlineData("""{"element":[1,2],"panel":"DB1","rating":16,"name":"Sockets"}""", "")]
    [InlineData("""{"element_items":[0],"panel":77,"rating":"16 A"}""", "")]
    [InlineData("""{"circuit":5,"element":[3]}""", "")]
    [InlineData("""{"circuit":5,"panel":"DB1"}""", "")]
    [InlineData("""{"panel":"DB1"}""", "needs element (ids of sockets, lights, equipment), or circuit")]
    [InlineData("""{"element":[1]}""", "needs panel (id or Panel Name of the board that feeds it), or circuit")]
    [InlineData("""{"element":[]}""", "needs element (ids of sockets, lights, equipment) and panel")]
    [InlineData("""{"circuit":5}""", "with circuit it needs what to add or change")]
    [InlineData("""{"circuit":5,"distribution_system":"230/400 Wye"}""", "distribution_system changes no circuit but its panel: pass panel too, or use the kind distribution_system")]
    [InlineData("""{"circuit":5,"distribution_system":"230/400 Wye","panel":"DB1"}""", "")]
    [InlineData("""{"circuit":"DB1/3","element":[3]}""", "circuit must be the id")]
    [InlineData("""{"element":[1],"panel":"DB1","rating":0}""", "rating must be the amperes")]
    [InlineData("""{"element":[1],"panel":"DB1","rating":"B16"}""", "rating must be the amperes")]
    [InlineData("""{"element":[1],"panel":"DB1","system":"water"}""", "system must be one of power, data")]
    [InlineData("""{"element":[1],"panel":"DB1","points":[[0,0]]}""", "takes no points")]
    public void AnItem_SaysWhatIsMissing(string json, string expected)
    {
        var problems = string.Join("; ", CircuitInput.Problems(json));
        Assert.True(expected.Length == 0 ? problems.Length == 0 : problems.Contains(expected, StringComparison.Ordinal), problems);
    }

    [Fact]
    public void TheSpec_HasTheNumbersOfTheItem()
    {
        var item = new Dictionary<string, object?> { ["circuit"] = "512", ["element"] = 3L, ["rating"] = "10,5 A", ["system"] = "Fire Alarm" };
        var problems = new List<string>();
        var spec = CircuitSpec.Read(k => item.GetValueOrDefault(k), problems);
        Assert.Empty(problems);
        Assert.Equal((512L, 10.5, "fire_alarm"), (spec.Circuit, spec.Rating, spec.SystemWord));
    }

    [Theory]
    [InlineData("PowerBalanced", "power")]
    [InlineData("PowerUnBalanced", "power")]
    [InlineData("PowerCircuit", "power")]
    [InlineData("fire alarm", "fire_alarm")]
    [InlineData("NurseCall", "nurse_call")]
    [InlineData("UndefinedSystemType", null)]
    [InlineData(null, null)]
    public void SystemsHaveOneWord(string? api, string? word) => Assert.Equal(word, CircuitRules.WordOf(api));

    [Fact]
    public void TheConnectorsDecideTheSystem()
    {
        string? Choose(string? asked, out string? problem, params string[][] free) => CircuitRules.Choose(free.Select((f, i) => ((long)i + 1, (IReadOnlyCollection<string>)f)).ToList(), asked, out problem);

        Assert.Equal("power", Choose(null, out _, ["power"], ["power"], []));
        Assert.Equal("data", Choose(null, out _, ["data"]));
        Assert.Equal("power", Choose(null, out _, ["power", "data"], ["power", "data"])); // both would do: a circuit is one of power
        Assert.Equal("data", Choose(null, out _, ["power", "data"], ["data"]));
        Assert.Equal("data", Choose("data", out _, ["power"], ["data"]));
        Assert.Null(Choose(null, out var none, []));
        Assert.Null(none);
        Assert.Null(Choose(null, out var problem, ["power"], ["data"]));
        Assert.Contains("power: 1; data: 2", problem);
    }

    [Theory]
    [InlineData(120, 1, true)]
    [InlineData(208, 2, true)]
    [InlineData(208, 3, true)]
    [InlineData(208, 1, false)] // one pole gives the voltage to ground
    [InlineData(230, 1, false)]
    [InlineData(null, 1, true)] // what an element does not tell is no reason against it
    [InlineData(208, null, true)]
    public void APanelFeedsWhatItsSystemGives(int? volts, int? poles, bool expected) => Assert.Equal(expected, Wye208.Serves(new CircuitLoad(1, volts, poles)));

    [Fact]
    public void ASinglePhaseSystem_FeedsOnePoleOnly()
    {
        Assert.True(Single.Serves(new CircuitLoad(1, 230, 1)));
        Assert.False(Single.Serves(new CircuitLoad(1, 230, 2)));
        Assert.False(new CircuitSupply("240", false, (110, 130, 120), (220, 250, 240)).Serves(new CircuitLoad(1, 240, 3)));
    }

    [Fact]
    public void OneCircuit_HasOneVoltage()
    {
        Assert.Null(CircuitRules.Mixed([new(1, 230, 1), new(2, 240, 1), new(3, null, 1), new(4, 230, null)]));
        var mixed = CircuitRules.Mixed([new(1, 120, 1), new(2, 120, 1), new(3, 230, 1)]);
        Assert.Contains("120 V on 1 pole (1, 2); 230 V on 1 pole (3)", mixed);
        Assert.NotNull(CircuitRules.Mixed([new(1, 208, 2), new(2, 208, 3)]));
    }

    [Fact]
    public void AWrongVoltage_NamesWhatWouldFit()
    {
        CircuitLoad[] lights = [new(11, 230, 1), new(12, 230, 1)];
        Assert.Null(CircuitRules.NotServed(new("panel 'DB1'"), Wye400, lights, [Wye400], []));

        var other = CircuitRules.NotServed(new("panel 'DB1'"), Wye208, lights, [Wye208, Wye400], []);
        Assert.Contains("230 V on 1 pole is what 2 element(s) want (11, 12), but panel 'DB1' with distribution system '120/208 Wye' (120 V on 1 pole, 208 V on 2 or 3 poles)", other);
        Assert.Contains("also takes '230/400 Wye' (230 V on 1 pole, 400 V on 2 or 3 poles): pass distribution_system", other);
        Assert.Contains("The document has '230/400 Wye' (230 V on 1 pole, 400 V on 2 or 3 poles), which this panel does not take. ", CircuitRules.NotServed(new("panel 'DB1'"), Wye208, lights, [Wye208], [Wye400]));
        Assert.Contains("No distribution system of the document gives it", CircuitRules.NotServed(new("panel 'DB1'"), Wye208, lights, [Wye208], []));
    }

    [Fact]
    public void APanelWithoutASystem_IsToldWhichFit()
    {
        CircuitLoad[] sockets = [new(1, 120, 1)];
        Assert.Contains("Pass distribution_system, one that fits this panel and these elements: '120/208 Wye'", CircuitRules.NoSupply(new("panel 7"), sockets, [Wye208], [Wye400]));
        Assert.Contains("none of them gives what the elements want: 120 V on 1 pole", CircuitRules.NoSupply(new("panel 7"), sockets, [Wye400], []));
        Assert.Contains("none that this panel takes, only '230/400 Wye'", CircuitRules.NoSupply(new("panel 7"), sockets, [], [Wye400]));
    }

    [Fact]
    public void AMissingVoltage_ComesWithTheWayOut()
    {
        // Lamps of a European maker on an American board, in a document that has only American voltages.
        CircuitBoard board = new("panel 'DB1'", new CircuitLoad(7, 208, 3), "'Voltage' of the type 55");
        CircuitLoad[] lamps = [new(11, 230, 1)];

        var refused = CircuitRules.NotServed(board, Wye208, lamps, [Wye208], [], "'Lamp Voltage' of the type 9");
        Assert.Contains("""make it with an item before this one, {"kind": "distribution_system", "volts": [230, 400]}, and pass distribution_system: "230/400 Wye";""", refused);
        Assert.Contains("the panel is made for 208 V on 3 poles, so first set parameter 'Voltage' of the type 55 to 400 V with model_set_values", refused);
        Assert.Contains("set parameter 'Lamp Voltage' of the type 9 to 120 V with model_set_values, if the real ones are made for that", refused);
        Assert.Contains("(their family has it fixed)", CircuitRules.NotServed(board, Wye208, lamps, [Wye208], []));

        var none = CircuitRules.NoSupply(board, lamps, [Wye208], []);
        Assert.Contains("\"volts\": [230, 400]", none);
        Assert.Contains("'Voltage' of the type 55 to 400 V", none);
        Assert.Contains("'230/400 Wye' would feed them; the panel is made for 208 V", CircuitRules.NoSupply(board, lamps, [Wye208], [Wye400]));
        Assert.DoesNotContain("the panel is made for", CircuitRules.NoSupply(new("panel 7", new CircuitLoad(7, 400, 3)), lamps, [], []));
        Assert.DoesNotContain("distribution_system\", \"volts", CircuitRules.NoSupply(board, [new(1, 12, 1)], [], [])); // no net has 12 V

        var notTaken = CircuitRules.NotTaken(board, Wye400, [Wye208]);
        Assert.Contains("does not take distribution system '230/400 Wye'", notTaken);
        Assert.Contains("'Voltage' of the type 55 to 400 V", notTaken);
        Assert.Contains("It takes '120/208 Wye'", notTaken);
        Assert.Contains("it needs a board of another family: this one has its voltage fixed", CircuitRules.NotTaken(new("panel 7", new CircuitLoad(7, 208, 3)), Wye400, []));
    }

    [Theory]
    [InlineData("[230,400]", "230/400 Wye", true, 4, "[230, 400]")]
    [InlineData("[120,208]", "120/208 Wye", true, 4, "[120, 208]")]
    [InlineData("\"230/400\"", "230/400 Wye", true, 4, "[230, 400]")]
    [InlineData("\"230/400 V\"", "230/400 Wye", true, 4, "[230, 400]")]
    [InlineData("[120,240]", "120/240 Single", false, 3, "[120, 240]")]
    [InlineData("[230]", "230 Single", false, 2, "[230]")]
    [InlineData("230", "230 Single", false, 2, "[230]")]
    [InlineData("[0,400]", "400 Delta", true, 3, "[0, 400]")]
    public void TwoVoltages_AreADistributionSystem(string volts, string name, bool threePhase, int wires, string written)
    {
        var problems = new List<string>();
        var spec = DistributionSpec.Read(RevitAgent.Contracts.Bridge.Wire.WireJson.ParseObject("{\"volts\":" + volts + "}")["volts"], problems);
        Assert.Empty(problems);
        Assert.Equal((name, threePhase, wires, written), (spec!.Name, spec.ThreePhase, spec.Wires, spec.Volts));
        Assert.True(spec.Is(spec.Supply));
    }

    [Theory]
    [InlineData("[230,300]", "no net has 230 V to ground and 300 V between two lines")]
    [InlineData("[400,230]", "no net has 400 V to ground")] // the wrong way round
    [InlineData("[]", "volts must be [line to ground, line to line]")]
    [InlineData("[0,0]", "volts must be")]
    [InlineData("[230,400,50]", "volts must be")]
    [InlineData("[-230,400]", "volts must be")]
    [InlineData("[10000,17300]", "volts must be")]
    [InlineData("\"wye\"", "volts must be")]
    public void VoltagesThatAreNoNet_AreRefused(string volts, string expected) => Assert.Contains(expected, string.Join("; ", CircuitInput.SystemProblems("{\"volts\":" + volts + "}")));

    [Fact]
    public void ADistributionSystem_IsKnownByItsVoltages()
    {
        var spec = DistributionSpec.Proposal(new CircuitLoad(1, 230, 1))!;
        Assert.True(spec.Is(Wye400));
        Assert.False(spec.Is(Wye208));
        Assert.False(spec.Is(new CircuitSupply("230 Single", false, (220, 240, 230), (380, 415, 400))));
        Assert.True(spec.Supply.Serves(new CircuitLoad(1, 220, 1))); // 220, 230 and 240 V lamps hang on one net
        Assert.True(spec.Supply.Serves(new CircuitLoad(1, 240, 1)));
        Assert.Equal("[120, 208]", DistributionSpec.Proposal(new CircuitLoad(1, 208, 3))!.Volts);
        Assert.Equal("[277, 480]", DistributionSpec.Proposal(new CircuitLoad(1, 277, 1))!.Volts);
        Assert.Null(DistributionSpec.Proposal(new CircuitLoad(1, null, 1)));
    }

    [Fact]
    public void AnElementThatCannotGoOn_SaysWhy()
    {
        (string? System, long Id, string Name)[] on = [("power", 900, "circuit DB1: 3")];
        Assert.Null(CircuitRules.WhyNot("power", ["power"], [], false));
        Assert.Equal("it has no electrical connector", CircuitRules.WhyNot("power", [], [], false));
        Assert.Contains("switch system, which its API cannot make", CircuitRules.WhyNot("power", [], [], true));
        Assert.Contains("no connector for power, only for data", CircuitRules.WhyNot("power", ["data", "data"], [], false));
        Assert.Contains("on circuit DB1: 3 (id 900) already", CircuitRules.WhyNot("power", ["power"], on, false));
        Assert.Null(CircuitRules.WhyNot("power", ["power", "power"], on, false)); // its second connector is free
        Assert.Null(CircuitRules.WhyNot("data", ["power", "data"], on, false));
    }

    [Fact]
    public void AnEndIsConnected_WhenACircuitWithAPanelFeedsIt()
    {
        Assert.Equal((1, 1), CircuitRules.Ends(["power"], [], false));
        Assert.Equal((1, 0), CircuitRules.Ends(["power"], ["power"], false));
        Assert.Equal((2, 1), CircuitRules.Ends(["power", "data"], ["power"], false));
        Assert.Equal((1, 0), CircuitRules.Ends(["power"], [], true)); // the first board: its supply comes from outside the model
        Assert.Equal((2, 1), CircuitRules.Ends(["power", "data"], [], true));
        Assert.True(CircuitRules.IsElectric("OST_LightingFixtures"));
        Assert.False(CircuitRules.IsElectric("OST_MechanicalEquipment")); // a pump in a model of pipes is not less connected without a circuit
    }

    [Fact]
    public void ASubBoardWithoutAFeed_IsNotTheFirstBoard()
    {
        Assert.Empty(CircuitRules.WithoutFeed([(1, true, false)])); // the only board of the building: its supply comes from outside the model
        Assert.Empty(CircuitRules.WithoutFeed([(1, true, false), (2, true, true)])); // a main board and a sub-board on a circuit of it
        Assert.Empty(CircuitRules.WithoutFeed([(1, true, false), (2, false, false)])); // the second one is an open end by itself: it feeds nothing
        Assert.Equal([1L, 2L], CircuitRules.WithoutFeed([(1, true, false), (2, true, false), (3, true, true)])); // nobody can say which of the two is the first

        Assert.Equal((1, 1), CircuitRules.Ends(["power"], [], false)); // so each of them has an open end
        var note = CircuitRules.FeedNote([1, 2]);
        Assert.Contains("boards 1, 2 feed circuits, but no circuit feeds them", note);
        Assert.Contains("element = the sub-board, panel = that board", note);
    }

    [Fact]
    public void ABoardThatCannotBeRead_LeavesTheAnswersOfTheOthers()
    {
        List<long> read = [];
        var unread = CircuitRules.NotRead<long, InvalidOperationException>([1, 12, 3], b => read.Add(b == 12 ? throw new InvalidOperationException() : b));
        Assert.Equal([1L, 3L], read);
        Assert.Equal([12L], unread);
        Assert.Throws<ArgumentException>(() => CircuitRules.NotRead<long, InvalidOperationException>([1], _ => throw new ArgumentException("a fault of the code"))); // only errors of Revit are passed over

        // A socket on a circuit, one on none and a sub-board do not depend on it; only who the first board is does.
        LodAnswer Of(bool isFed, bool feeds, out string why) => LodSupply.Circuit(isFed, feeds, false, isFed, [], unread, out why);
        Assert.Equal(LodAnswer.Yes, Of(isFed: true, feeds: false, out _));
        Assert.Equal(LodAnswer.No, Of(isFed: false, feeds: false, out _));
        Assert.Equal(LodAnswer.Yes, Of(isFed: true, feeds: true, out _));
        Assert.Equal(LodAnswer.Unknown, Of(isFed: false, feeds: true, out var why));
        Assert.Contains("Revit gave an error for board 12", why);
    }

    [Theory]
    [InlineData("""{"circuit":9001,"name":"Kitchen"}""", 0, false)] // renamed, also when a type got another voltage since
    [InlineData("""{"circuit":9001,"rating":20}""", 0, false)]
    [InlineData("""{"circuit":9001,"element":[7],"name":"Kitchen"}""", 0, false)] // 7 is on it already
    [InlineData("""{"circuit":9001,"element":[8]}""", 1, true)]
    [InlineData("""{"circuit":9001,"panel":"DB2"}""", 0, true)]
    [InlineData("""{"circuit":9001,"name":"Kitchen","distribution_system":"230/400 Wye"}""", 0, true)]
    [InlineData("""{"element":[8],"panel":"DB1"}""", 1, true)]
    public void AVoltage_IsLookedAtWhenSomethingIsConnected(string json, int added, bool expected)
    {
        var item = RevitAgent.Contracts.Bridge.Wire.WireJson.ParseObject(json);
        Assert.Equal(expected, CircuitSpec.Read(k => item[k], []).NeedsSupply(added));
    }

    [Fact]
    public void ABoardThatFeedsCircuits_KeepsItsVoltages()
    {
        Assert.Null(CircuitRules.KeepsSupply("panel 'DB1'", null, "230/400 Wye", [])); // it has none yet
        Assert.Null(CircuitRules.KeepsSupply("panel 'DB1'", "120/208 Wye", "230/400 Wye", [])); // it feeds nothing yet
        Assert.Null(CircuitRules.KeepsSupply("panel 'DB1'", "230/400 Wye", "230/400 Wye", [11]));
        var refused = CircuitRules.KeepsSupply("panel 'DB1'", "120/208 Wye", "230/400 Wye", [11, 12]);
        Assert.Contains("panel 'DB1' feeds 2 circuit(s) with distribution system '120/208 Wye' (11, 12)", refused);
        Assert.Contains("delete these circuits first", refused);
    }

    [Fact]
    public void VoltagesInAnotherUnit_AreNotKept()
    {
        var spec = DistributionSpec.Proposal(new CircuitLoad(1, 230, 1))!;
        Assert.Null(spec.NotMade(Wye400));
        const double Internal = 10.7639; // volts in the units that Revit works with inside
        var small = new CircuitSupply("230/400 Wye", true, (218.5 / Internal, 241.5 / Internal, 230 / Internal), (380 / Internal, 420 / Internal, 400 / Internal));
        var wrong = spec.NotMade(small);
        Assert.Contains("asked for a distribution system of [230, 400] V", wrong);
        Assert.Contains("21.4 V on 1 pole", wrong);
    }

    [Fact]
    public void TheGuide_SendsAnElementWithoutACircuitToTheKindThatMakesIt()
    {
        var rows = File.ReadAllLines(Path.Combine(CoreHintTests.FindRepoRoot(), "docs", "agent-guide", "recipes.md")).Where(l => l.StartsWith('|') && l.Split('|')[1].Contains("`circuit`", StringComparison.Ordinal)).ToList();
        var row = Assert.Single(rows);
        Assert.Contains("`distribution_system`", row.Split('|')[2]);
        Assert.DoesNotContain("no tool here makes", row);
    }

    [Theory]
    [InlineData("DB1", "3", "DB1: 3")]
    [InlineData("DB1", "", "DB1")]
    [InlineData(null, "3", "no panel: 3")]
    [InlineData(null, null, "no panel")]
    public void ACircuitHasALabel(string? panel, string? number, string expected) => Assert.Equal(expected, CircuitRules.Label(panel, number));

    [Fact]
    public void ALoadAboveTheBreaker_IsTold()
    {
        Assert.Contains("67.5 A, more than the 20 A", CircuitRules.Overload(67.5, 20));
        Assert.Null(CircuitRules.Overload(16, 16));
        Assert.Null(CircuitRules.Overload(null, 16));
        Assert.Null(CircuitRules.Overload(5, 0));
    }

    [Fact]
    public void ManyIds_AreCut() => Assert.Equal("1, 2, 3, 4, 5, 6, 7, 8, 9, 10 and 35 more", CircuitRules.Ids(Enumerable.Range(1, 45).Select(i => (long)i)));
}
