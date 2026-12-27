using System.Reflection;
using MemberPathFakes.DB;
using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Mep;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge
{
    /// <summary>Which values Revit calculates for a network, how long after a change they are left alone, and what an answer says then.</summary>
    public class MepCalculatedTests
    {
        private const string Late = "Revit is calculating the network after the change of 12 s ago; asking now can hang Revit for good. Ask again in 48 s, or leave the field out.";

        [Theory]
        [InlineData("RBS_DUCT_FLOW_PARAM")]
        [InlineData("RBS_PIPE_FLOW_PARAM")]
        [InlineData("RBS_PIPE_FLOW_STATE_PARAM")]
        [InlineData("RBS_VELOCITY")]
        [InlineData("RBS_VELOCITY_PRESSURE")]
        [InlineData("RBS_PIPE_VELOCITY_PARAM")]
        [InlineData("RBS_PRESSURE_DROP")]
        [InlineData("RBS_PIPE_PRESSUREDROP_PARAM")]
        [InlineData("RBS_DUCT_STATIC_PRESSURE")]
        [InlineData("RBS_LOSS_COEFFICIENT")]
        [InlineData("RBS_FRICTION")]
        [InlineData("RBS_REYNOLDSNUMBER_PARAM")]
        [InlineData("RBS_PIPE_FIXTURE_UNITS_PARAM")]
        [InlineData("RBS_PIPE_SYSTEM_FIXTURE_UNIT_PARAM")]
        public void ResultsOfTheCalculation_AreKnown(string parameter) => Assert.True(MepCalculated.IsParameter(parameter));

        [Theory]
        [InlineData("RBS_PIPE_DIAMETER_PARAM")]
        [InlineData("RBS_DUCT_SYSTEM_CALCULATION_PARAM")]
        [InlineData("RBS_CALCULATED_SIZE")]
        [InlineData("RBS_SYSTEM_NAME_PARAM")]
        [InlineData("RBS_DUCT_FLOW_DIRECTION_PARAM")]
        [InlineData("RBS_DUCT_FLOW_CONFIGURATION_PARAM")]
        [InlineData("RBS_DUCT_FITTING_LOSS_METHOD_PARAM")]
        [InlineData("RBS_FP_SPRINKLER_PRESSURE_CLASS_PARAM")]
        [InlineData("CURVE_ELEM_LENGTH")]
        [InlineData("INVALID")]
        public void OthersAreNot(string parameter) => Assert.False(MepCalculated.IsParameter(parameter));

        [Fact]
        public void AMember_CountsByTheTypeThatHasIt()
        {
            Assert.True(MepCalculated.IsMember("Connector", "Direction"));
            Assert.True(MepCalculated.IsMember("PipingSystem", "GetFlow"));
            Assert.False(MepCalculated.IsMember("Line", "Direction"));
            Assert.False(MepCalculated.IsMember("Connector", "AssignedFlowDirection")); // what the family says
            Assert.False(MepCalculated.IsMember("Connector", "IsConnected"));
            Assert.False(MepCalculated.IsMember(null, "Flow"));
        }

        [Fact]
        public void AMinuteAfterTheLastChange_OfThatDocument_TheyMayBeAskedFor()
        {
            var now = 100.0;
            var clock = new ChangeClock(() => now);
            Assert.Null(MepCalculated.Reason(clock.Since(1))); // a document that nobody has changed

            clock.Touch(1);
            now = 112.4;
            clock.BeginCall();
            Assert.Equal(Late, MepCalculated.Reason(clock.Since(1)));
            Assert.Equal("not read, Revit is calculating the network: ask again in 48 s", MepCalculated.Short(clock.Since(1)));
            Assert.Null(MepCalculated.Reason(clock.Since(2)));

            clock.Touch(1); // changed again
            now = 171.9;
            clock.BeginCall();
            Assert.Contains("Ask again in 1 s", MepCalculated.Reason(clock.Since(1)));
            now = 172.4;
            clock.BeginCall();
            Assert.Null(MepCalculated.Reason(clock.Since(1)));
            Assert.Null(MepCalculated.Short(clock.Since(1)));
        }

        [Fact]
        public void WhatACallMayAskFor_IsDecidedAtItsStart()
        {
            var now = 0.0;
            var clock = new ChangeClock(() => now);
            clock.Touch(1);

            now = 59;
            clock.BeginCall();
            now = 65; // the minute ends while the call runs: a total of the rest of the elements would look like one of all
            Assert.Contains("Ask again in 1 s", MepCalculated.Reason(clock.Since(1)));

            now = 200;
            clock.BeginCall();
            Assert.Null(MepCalculated.Reason(clock.Since(1)));
            now = 290;
            clock.Touch(1); // the call itself changed the model, long after it began
            Assert.Contains("0 s ago", MepCalculated.Reason(clock.Since(1)));
            now = 340;
            clock.BeginCall();
            Assert.Contains("50 s ago", MepCalculated.Reason(clock.Since(1)));
        }

        [Fact]
        public void AName_IsJudgedWithoutTheElement()
        {
            (string, bool)[] known = [("Mark", false), ("Flow", true), ("Size", false), ("Size", false), ("Strömung", true), ("size", false), ("Offset", false), ("Offset", true)];
            Assert.Equal([0], MepCalculated.Find(known, "Mark"));
            Assert.Equal([0], MepCalculated.Find(known, "MARK"));
            Assert.Equal([2, 3], MepCalculated.Find(known, "Size")); // an exact name first
            Assert.Equal([5], MepCalculated.Find(known, "size"));
            Assert.Empty(MepCalculated.Find(known, "Damper Angle")!); // perhaps one of the family alone
            Assert.Null(MepCalculated.Find(known, "Flow"));
            Assert.Null(MepCalculated.Find(known, "strömung"));
            Assert.Null(MepCalculated.Find(known, "Offset")); // one of the two would be fetched
        }

        // ---- the answers ----

        [Fact]
        public void InATable_TheColumnIsNull_OneNoteSaysWhy_AndTheOthersAreThere()
        {
            const string direction = "@ConnectorManager.Connectors.Direction";
            var table = QueryTable.For("table", ["Mark", direction])!;
            for (var i = 1; i <= 3; i++)
            {
                table.Add(i, "D", _ => QueryValue.OfText("A"), _ => MemberPathReader.Error(MemberPathErrors.Calculating, Late.Replace("48", (48 - i).ToString())));
            }

            var o = new WireObject();
            table.WriteTo(o);
            Assert.Equal("""[[1,"D","A",null],[2,"D","A",null],[3,"D","A",null]]""", WireJson.Serialize(o["rows"]));
            Assert.False(o.ContainsKey("errors"));
            Assert.Equal($"'{direction}' was not read and is null: {Late.Replace("48", "47")}", Assert.Single(table.Notes(0)));
        }

        [Theory]
        [InlineData(double.NaN)]
        [InlineData(double.PositiveInfinity)]
        [InlineData(double.NegativeInfinity)]
        public void ANumberThatIsNone_IsNullEverywhere(double number)
        {
            Assert.False(QueryValue.IsFinite(number));
            Assert.Equal(QueryKind.None, QueryValue.OfNumber(number, number).Kind);
            Assert.Equal("[null]", WireJson.Serialize(new List<object?> { number }));

            var totals = new QueryTotals([], ["Flow"]);
            totals.Add(1, [], [QueryValue.OfNumber(2, 2, "litersPerSecond")]);
            totals.Add(2, [], [QueryValue.OfNumber(number, number, "litersPerSecond")]);
            var flow = Assert.IsType<WireObject>(Assert.IsType<WireObject>(totals.ToWire()["totals"])["Flow"]);
            Assert.Equal(1, flow["without_value"]);
            Assert.Contains("\"sum\":2", WireJson.Serialize(flow));
        }

        [Fact]
        public void AValueThatWasWrittenAndCannotBeReadYet_IsNoDifference_ButANote()
        {
            var late = new Comparison(null);
            late.Skip("Flow", "not read, Revit is calculating the network: ask again in 60 s");
            var other = new Comparison(null);
            other.Skip("Flow", "not read, Revit is calculating the network: ask again in 60 s");
            other.Text("Mark", "A", "A");
            var result = new WireObject { { "notes", new List<object?> { "first" } } };

            ReadBackReport.Attach(result, [(1, late), (2, other)]);

            Assert.Equal("1 of 1 as asked", result[ReadBackReport.Line]);
            Assert.Equal(["first", "'Flow' was written on 2 element(s) but not compared: not read, Revit is calculating the network: ask again in 60 s."], Assert.IsType<List<object?>>(result["notes"]));
        }

        [Fact]
        public void AMemberPath_NeverAsksForIt_AndOneErrorStandsForTheWholeList()
        {
            var duct = new FakeDuct();
            var waiting = new MemberPathReader(new MemberReadPolicy(ns => ns == "MemberPathFakes.DB"), new Waiting(), new MemberPathBudget(TimeSpan.FromMinutes(5)));

            var error = Assert.IsType<WireObject>(waiting.Read(duct, "@Ends.Flow")["error"]);
            Assert.Equal(MemberPathErrors.Calculating, error["code"]);
            Assert.Equal(Late, error["message"]);
            Assert.Equal(0, duct.Ends.Sum(e => e.Asked));
            Assert.Equal([1L, 2L], Assert.IsType<List<object?>>(waiting.Read(duct, "@Ends.Number")["value"])); // the others are read
        }

        [Fact]
        public void AMemberPath_GivesNull_ForANumberThatIsNone()
        {
            var reader = new MemberPathReader(new MemberReadPolicy(ns => ns == "MemberPathFakes.DB"), new Quiet(), new MemberPathBudget(TimeSpan.FromMinutes(5)));
            var one = reader.Read(new FakeDuct(), "@Loss");
            Assert.Null(one["value"]);
            Assert.StartsWith("not calculated", (string?)one["note"]);
            Assert.Equal("[2.5,null]", WireJson.Serialize(reader.Read(new FakeDuct(), "@Ends.Flow")["value"]));

            var table = QueryTable.For("table", ["@Loss"])!;
            table.Add(1, "D", _ => null, _ => one);
            var o = new WireObject();
            table.WriteTo(o);
            Assert.Equal("""[[1,"D",null]]""", WireJson.Serialize(o["rows"]));
            Assert.StartsWith("'@Loss': null where it is not calculated", Assert.Single(table.Notes(0)));
        }

        private sealed class Waiting : MemberHost
        {
            public override string? WhyNotNow(object target, MemberInfo member) => member.Name == "Flow" && target is FakeEnd ? Late : null;
        }

        private sealed class Quiet : MemberHost
        {
        }
    }
}

namespace MemberPathFakes.DB
{
    public sealed class FakeDuct
    {
        public List<FakeEnd> Ends { get; } = [new(1, 2.5), new(2, double.NaN)];

        public double Loss => double.PositiveInfinity;
    }

    public sealed class FakeEnd(long number, double flow)
    {
        internal int Asked { get; private set; }

        public long Number => number;

        public double Flow
        {
            get
            {
                Asked++;
                return flow;
            }
        }
    }
}
