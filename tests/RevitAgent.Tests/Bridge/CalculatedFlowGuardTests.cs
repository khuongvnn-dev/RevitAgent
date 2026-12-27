using System.IO;
using System.Text.RegularExpressions;

namespace RevitAgent.Tests.Bridge;

/// <summary>
/// No tool of the Bridge asks Revit for what it calculates about a pipe or duct network, outside of MepFlowReader.cs. Asked inside a
/// transaction, after the network has changed, Revit 2024 waited for its own calculation for ever (Connector.Direction, seen live on 2026-12-27
/// in about one of three runs of 834 joints): the user loses everything that is not saved. The source is read, because the rule is about where such
/// a line stands.
/// </summary>
public class CalculatedFlowGuardTests
{
    private const string Helper = "MepFlowReader.cs";

    /// <summary>Names of things that are lines, and so have a direction that nobody calculates.</summary>
    private const string Lines = @"\b(axis|line|drawn|l|axis\.Value)|\bAxis\(\w+\)";

    private static readonly Regex Calculated = new(string.Join('|',
        @"\bFlowDirectionType\b",
        @"\.(Flow|Demand|VelocityPressure|PressureDrop|Coefficient|FlowState|PressureLossOfCriticalPath|DuctNetwork|PipingNetwork|IsWellConnected)\b(?!\s*\()",
        @"\.(GetFlow|GetStaticPressure|GetFixtureUnits|GetVolume|GetPumpSets|GetSectionByNumber|GetSectionByIndex|GetCriticalPathSectionNumbers)\s*\(",
        @"\bRBS_(?!\w*(CONFIGURATION|DIRECTION|METHOD|FACTOR_PARAM|ADDITIONAL|CLASS_PARAM))\w*(FLOW|VELOCITY|PRESSURE|FRICTION|REYNOLDS|FIXTURE_UNITS|LOSS_COEFFICIENT)\w*",
        @"(?<!" + Lines + @")\.Direction\b(?!\s*\()"));

    [Fact]
    public void OnlyTheHelper_NamesAValueThatRevitCalculates()
    {
        var found = Sources().Where(f => Path.GetFileName(f) != Helper).SelectMany(f => File.ReadAllLines(f).Select((line, i) => (File: Path.GetFileName(f), Number: i + 1, Line: line.Trim())))
            .Where(l => !l.Line.StartsWith("//", StringComparison.Ordinal) && Calculated.IsMatch(l.Line)).Select(l => $"{l.File}:{l.Number}: {l.Line}").ToList();

        Assert.True(found.Count == 0, "These lines may ask Revit for a calculated value of a network, which can hang it inside a transaction. Read it in " + Helper
            + " before the first change, or, when it is the direction of a line, add the name of that line to the list in this test:\n" + string.Join('\n', found));
    }

    [Fact]
    public void TheHelper_IsAskedOnce_BeforeTheTransaction()
    {
        var calls = Sources().SelectMany(f => File.ReadAllLines(f).Where(l => l.Contains("MepFlowReader.Before(", StringComparison.Ordinal)).Select(l => (File: Path.GetFileName(f), Line: l.Trim()))).ToList();

        var (file, line) = Assert.Single(calls);
        Assert.Equal("CreateTools.cs", file);
        var source = File.ReadAllText(Sources().Single(f => Path.GetFileName(f) == file));
        Assert.True(source.IndexOf(line, StringComparison.Ordinal) < source.IndexOf("ModelEdit.Run(", StringComparison.Ordinal));
        Assert.Contains("|| doc.IsModifiable)", File.ReadAllText(Sources().Single(f => Path.GetFileName(f) == Helper)), StringComparison.Ordinal); // and it reads nothing inside one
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
    public void AForbiddenLine_IsSeen(string line) => Assert.Matches(Calculated, line);

    [Theory]
    [InlineData("var way = axis.Direction;")]
    [InlineData("return Axis(run).Direction;")]
    [InlineData("part.Direction(0, turn)")]
    [InlineData("MepFit.Flow(main, branch, away)")]
    [InlineData("BuiltInParameter.RBS_PIPE_FLOW_DIRECTION_PARAM")]
    [InlineData("BuiltInParameter.RBS_PIPING_SYSTEM_TYPE_PARAM")]
    public void AHarmlessLine_IsNot(string line) => Assert.DoesNotMatch(Calculated, line);

    private static IEnumerable<string> Sources() => Directory.EnumerateFiles(Path.Combine(CoreHintTests.FindRepoRoot(), "src", "RevitAgent.Bridge"), "*.cs", SearchOption.AllDirectories)
        .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal));
}
