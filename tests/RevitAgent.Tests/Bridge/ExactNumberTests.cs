using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>Before and after of model_set_values: seen live on 2026-12-27, a door of 780 mm was "1" before and of 1300 mm "1" after.</summary>
public class ExactNumberTests
{
    [Theory]
    [InlineData("1", 780, 1000.0, "mm", "1 (780 mm)")]
    [InlineData("1", 1300, 1000.0, "mm", "1 (1300 mm)")]
    [InlineData("1", 1000, 1000.0, "mm", "1")]
    [InlineData("1", 779.99999999999, 1000.0, "mm", "1 (780 mm)")]
    [InlineData("0", -12.345678, 0.0, "mm", "0 (-12.35 mm)")]
    [InlineData("1301", 1300.5, 1301.0, "mm", "1301")]
    [InlineData("1301", 1300.4, 1301.0, "mm", "1301 (1300.4 mm)")]
    [InlineData("1300000", 1300000, 1300000.0, "mm", "1300000")]
    [InlineData("12.35 m²", 12.345678901, 12.35, "m2", "12.35 m² (12.34568 m2)")]
    [InlineData("12.35 m²", 12.3495, 12.35, "m2", "12.35 m²")]
    [InlineData("0.00 m³", 0.0000123456789, 0.0, "m3", "0.00 m³ (0.00001234568 m3)")]
    [InlineData("0.00 m³", 0, 0.0, "m3", "0.00 m³")]
    [InlineData("30°", 30.4567, 30.0, "deg", "30° (30.457 deg)")]
    [InlineData("30.46°", 30.4567, 30.46, "deg", "30.46°")]
    public void TheNumber_FollowsATextThatDoesNotGiveIt(string shown, double value, double read, string symbol, string told) =>
        Assert.Equal(told, ExactNumber.Beside(shown, value, read, symbol));

    [Fact]
    public void ATextThatCannotBeRead_GetsTheNumber() => Assert.Equal("Varies (780 mm)", ExactNumber.Beside("Varies", 780, null, "mm"));
}
