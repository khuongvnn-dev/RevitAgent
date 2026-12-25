using RevitAgent.Contracts.Bridge;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge;

/// <summary>Arguments the Bridge must not guess about: which document a key names, id lists, category types.</summary>
public class ToolInputTests
{
    private static readonly (string Title, string? File)[] Open =
    {
        ("Tower", @"C:\runs\a\model\Tower.rvt"),
        ("Tower", @"C:\runs\b\model\Tower.rvt"),
        ("Plant", @"C:\runs\c\model\Plant.rvt"),
        ("Draft", null),
    };

    private static List<int> Match(string key) => ToolInput.MatchDocuments(key, Open);

    [Theory]
    [InlineData(@"C:\runs\b\model\Tower.rvt", 1)]
    [InlineData("c:/runs/a/model/tower.RVT", 0)]
    [InlineData(@"C:\runs\a\..\c\model\Plant.rvt", 2)]
    [InlineData("Plant", 2)]
    [InlineData("plant.rvt", 2)]
    [InlineData("Draft", 3)]
    public void FullPathOrUniqueTitle_NamesOneDocument(string key, int index) => Assert.Equal(new[] { index }, Match(key));

    [Theory]
    [InlineData(@"C:\runs\closed\model\Tower.rvt")] // closed document, same file name as two open ones
    [InlineData(@"C:\elsewhere\Plant.rvt")]
    [InlineData(@"C:\Draft")]
    public void FullPath_NeverFallsBackToATitle(string key) => Assert.Empty(Match(key));

    [Theory]
    [InlineData("Tower")]
    [InlineData("tower.rvt")]
    public void SharedTitle_NamesEveryCandidate(string key) => Assert.Equal(new[] { 0, 1 }, Match(key));

    [Fact]
    public void UnknownTitle_NamesNothing() => Assert.Empty(Match("Plan"));

    private static List<long>? Ids(string json) => ToolInput.ElementIds((List<object?>)WireJson.Parse(json)!);

    [Fact]
    public void Integers_AndNumericStrings_AreIds() => Assert.Equal(new long[] { 5, 6, 7, 5 }, Ids("[5,\"6\",7.0,5]"));

    [Fact]
    public void EmptyList_IsEmpty() => Assert.Empty(Ids("[]")!);

    [Theory]
    [InlineData("[null]")]
    [InlineData("[5,null]")]
    [InlineData("[1.4]")]
    [InlineData("[\"abc\"]")]
    [InlineData("[\"\"]")]
    [InlineData("[true]")]
    [InlineData("[{\"id\":5}]")]
    [InlineData("[[5]]")]
    public void AnythingElse_RejectsTheWholeList(string json) => Assert.Null(Ids(json));

    [Theory]
    [InlineData("model", "model")]
    [InlineData("Annotation", "annotation")]
    [InlineData("analytical_model", "analyticalmodel")]
    [InlineData("internal", "internal")]
    public void KnownCategoryType_IsNormalized(string value, string expected) => Assert.Equal(expected, ToolInput.CategoryType(value));

    [Theory]
    [InlineData("banana")]
    [InlineData("models")]
    [InlineData("_")]
    public void UnknownCategoryType_IsNull(string value) => Assert.Null(ToolInput.CategoryType(value));
}
