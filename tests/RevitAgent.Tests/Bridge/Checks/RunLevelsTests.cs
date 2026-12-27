using RevitAgent.Contracts.Bridge.Checks;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>A fitting without a level takes the one of the run it is connected to.</summary>
public class RunLevelsTests
{
    // 1 cap - 2 tray - 3 elbow - 4 tray; 5 cap - 6 reducer - 7 tray; 8 tap on 9 (equipment) - 10 pipe; 11 alone
    private static readonly Dictionary<long, long[]> Joints = new()
    {
        [1] = [2], [2] = [1, 3], [3] = [4, 2], [4] = [3], [5] = [6], [6] = [5, 7], [7] = [6], [8] = [9], [9] = [8, 10], [10] = [9], [11] = [],
    };

    private static readonly HashSet<long> Runs = [2, 4, 7, 10];

    [Theory]
    [InlineData(1, 2L)]
    [InlineData(3, 2L)] // both ends are as near
    [InlineData(5, 7L)] // through another fitting
    [InlineData(8, null)] // a run ends at equipment
    [InlineData(11, null)]
    public void TheNearestRun(long fitting, long? expected) =>
        Assert.Equal(expected, RunLevels.Nearest(fitting, id => Joints[id], Runs.Contains, id => id != 9));

    [Fact]
    public void ARunWithoutALevel_IsPassed() => Assert.Equal(4, RunLevels.Nearest(1, id => Joints[id], id => id == 4, _ => true));
}
