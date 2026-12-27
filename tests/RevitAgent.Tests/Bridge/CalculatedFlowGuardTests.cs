using System.IO;
using System.Text.RegularExpressions;
using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// No code of the Bridge names a value that Revit calculates for a pipe or duct network (<see cref="MepCalculated"/>). Asked for one after a
/// change, Revit 2024 waited for its own calculation for ever, seen live on 2026-12-27 in about one of three runs of 834 joints. Such a value
/// is only read when a caller names it, through ParameterReader and MemberReader, which know when it is safe. The source is read, because the
/// rule is about lines that somebody may write.
/// </summary>
public class CalculatedFlowGuardTests
{
    /// <summary>Names of things that are lines, and so have a direction that nobody calculates.</summary>
    private const string Lines = @"\b(axis|line|drawn|l|axis\.Value)|\bAxis\(\w+\)";

    private static readonly Regex Members = new(string.Join('|',
        @"\bFlowDirectionType\b",
        @"\.(Flow|Demand|VelocityPressure|PressureDrop|Coefficient|FlowState|PressureLossOfCriticalPath|SectionsCount)\b(?!\s*\()",
        @"\.(GetFlow|GetStaticPressure|GetFixtureUnits|GetVolume|GetSectionByNumber|GetSectionByIndex|GetCriticalPathSectionNumbers)\s*\(",
        @"(?<!" + Lines + @")\.Direction\b(?!\s*\()"));

    [Fact]
    public void NoLineOfTheBridge_NamesAValueThatRevitCalculates()
    {
        var found = Sources().SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: Path.GetFileName(f), Number: i + 1, Line: line.Trim())))
            .Where(l => IsCalculated(l.Line)).Select(l => $"{l.File}:{l.Number}: {l.Line}").ToList();

        Assert.True(found.Count == 0, "These lines may ask Revit for a calculated value of a network, which can hang it for good after a change. Do without it, or ask NetworkCalculation first; "
            + "when it is the direction of a line, add the name of that line to the list in this test:\n" + string.Join('\n', found));
    }

    [Fact]
    public void ParametersAndMembersThatACallerNames_AreReadThroughTheGuard()
    {
        Assert.Contains("NetworkCalculation.Short(p) ??", Source("ParameterReader.cs"), StringComparison.Ordinal);
        Assert.Contains("NetworkCalculation.WhyNot(_doc)", Source("MemberReader.cs"), StringComparison.Ordinal);
        Assert.Contains("NetworkCalculation.WhyNot(schedule.Document)", Source("ScheduleTools.cs"), StringComparison.Ordinal);
        Assert.Contains("NetworkCalculation.BeginCall()", Source("RevitExecutor.cs"), StringComparison.Ordinal);
        Assert.Contains("DocumentChanged += NetworkCalculation.OnDocumentChanged", Source("BridgeApplication.cs"), StringComparison.Ordinal);
    }

    /// <summary>Fetching a parameter already waits for the calculation, so a name goes through ParameterReader, which decides before it fetches.</summary>
    [Fact]
    public void ParametersAreFetchedByNameOrAllTogether_OnlyInParameterReader()
    {
        // These look at the family instance that they have just made, in a transaction whose calculation is paused.
        string[] writers = ["FamilyPlacer.cs", "MepSkewTee.cs", "OpeningSizer.cs"];
        var found = Sources().Where(f => Path.GetFileName(f) != "ParameterReader.cs").SelectMany(f => File.ReadAllLines(f).Select(l => (File: Path.GetFileName(f), Line: l.Trim())))
            .Where(l => !l.Line.StartsWith("//", StringComparison.Ordinal) && Regex.IsMatch(l.Line, @"\.(LookupParameter|GetParameters|GetOrderedParameters)\(|\.ParametersMap\b|\.Parameters(\.Cast|\)$)"))
            .Where(l => !writers.Contains(l.File)).Select(l => l.File + ": " + l.Line).ToList();
        Assert.True(found.Count == 0, "Use ParameterReader.Lookup, Named or All instead:\n" + string.Join('\n', found));
    }

    [Fact]
    public void EveryToolThatChangesNetworks_PausesTheirCalculation()
    {
        foreach (var file in new[] { "EditTools.cs", "TransformTools.cs", "CreateTools.cs" })
        {
            Assert.Contains("NetworkPause.For(doc, ", Source(file), StringComparison.Ordinal);
        }

        var runs = Regex.Matches(Source("TransformTools.cs"), @"ModelEdit\.Run\(").Count;
        var pauses = Regex.Matches(Source("TransformTools.cs"), @"\},?\s+Pause\(doc, ids\)\);").Count;
        Assert.Equal(runs - 1, pauses); // all but the one that attaches walls
        Assert.Contains("NetworkPause.Copied(source, type);", Source("CreateResourceKinds.cs"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ends.FirstOrDefault(c => c.Direction == null)")]
    [InlineData("if (connector.Direction.ToString() == \"In\")")]
    [InlineData("var f = c.Flow;")]
    [InlineData("var d = end.Demand + end.PressureDrop;")]
    [InlineData("system.GetFlow()")]
    [InlineData("e.get_Parameter(BuiltInParameter.RBS_PIPE_FLOW_PARAM)")]
    [InlineData("e.get_Parameter(BuiltInParameter.RBS_VELOCITY)")]
    [InlineData("e.get_Parameter(BuiltInParameter.RBS_DUCT_STATIC_PRESSURE)")]
    public void AForbiddenLine_IsSeen(string line) => Assert.True(IsCalculated(line));

    [Theory]
    [InlineData("var way = axis.Direction;")]
    [InlineData("return Axis(run).Direction;")]
    [InlineData("part.Direction(0, turn)")]
    [InlineData("// c.Direction was read here")]
    [InlineData("BuiltInParameter.RBS_PIPE_FLOW_DIRECTION_PARAM")]
    [InlineData("BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM")]
    public void AHarmlessLine_IsNot(string line) => Assert.False(IsCalculated(line));

    private static bool IsCalculated(string line) => !line.StartsWith("//", StringComparison.Ordinal)
        && (Members.IsMatch(line) || Regex.Matches(line, @"\bRBS_\w+").Any(m => MepCalculated.IsParameter(m.Value)));

    private static string Source(string name) => File.ReadAllText(Sources().Single(f => Path.GetFileName(f) == name));

    private static IEnumerable<string> Sources() => Directory.EnumerateFiles(Path.Combine(CoreHintTests.FindRepoRoot(), "src", "RevitAgent.Bridge"), "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal));
}
