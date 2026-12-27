using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>What a plan made for the doors of a level proves about their families. Doors 1, 2, 3... of the types 100, 200; heights in feet.</summary>
public class SwingSampleTests
{
    private static readonly long[] Nobody = [];

    /// <summary>"This family draws no swing" was said of doors on a closed workset, and no plan was made for the level where one is seen.</summary>
    [Fact]
    public void ADoorThatThePlanHides_SaysNothingAboutItsFamily()
    {
        var sample = new SwingSample([(1, 100, 0.3), (2, 100, 0.3), (3, 200, 0.3)], perType: 3, maxCuts: 6);
        Assert.Equal([3L], Run(sample, visible: [3], withSwing: Nobody));
        Assert.Equal([200L], sample.WithoutSwing);
    }

    [Fact]
    public void ADoorThatIsShown_IsReadAgainAtItsOwnHeight_BeforeItsFamilyIsSaidToDrawNone()
    {
        var sample = new SwingSample([(1, 100, 6.3)], 3, 6); // a high window: the usual height shows it from above
        sample.Read(1, null, hasSwing: false);
        Assert.Empty(sample.WithoutSwing);
        Assert.Equal(6.3, sample.NextCut());
        Assert.True(sample.Wants(1, isInPlan: true));
        sample.Read(1, 6.3, hasSwing: false);
        Assert.Equal([100L], sample.WithoutSwing);
        Assert.Null(sample.NextCut());
    }

    [Fact]
    public void WithoutASillHeight_TheUsualHeightDecides()
    {
        var sample = new SwingSample([(1, 100, null)], 3, 6);
        Run(sample, [1], Nobody);
        Assert.Equal([100L], sample.WithoutSwing);
    }

    [Fact]
    public void OneInstanceWithASwing_TellsForItsType_AndEndsTheSearch()
    {
        var sample = new SwingSample([(1, 100, 0.3), (2, 100, 3.3), (3, 100, 6.3)], 3, 6);
        Assert.Equal([1L, 2L], Run(sample, [1, 2, 3], withSwing: [2]));
        Assert.Empty(sample.WithoutSwing);
        Assert.Null(sample.NextCut());
    }

    [Fact]
    public void OnlySoManyOfATypeAreRead_AndHiddenOnesDoNotCount()
    {
        var doors = Enumerable.Range(1, 9).Select(i => ((long)i, 100L, (double?)0.3)).ToList();
        var sample = new SwingSample(doors, 3, 6);
        Assert.Equal([5L, 6L, 7L], Run(sample, [5, 6, 7, 8, 9], Nobody)); // 1 to 4 are hidden
        Assert.Equal([100L], sample.WithoutSwing);
    }

    /// <summary>A family whose height was never reached is not known, so nothing is said about it.</summary>
    [Fact]
    public void AfterTheLastCut_WhatWasNotCutStaysOpen()
    {
        var sample = new SwingSample(Enumerable.Range(1, 4).Select(i => ((long)i, 100L * i, (double?)i)), 3, 2);
        Run(sample, [1, 2, 3, 4], Nobody);
        Assert.Equal([100L, 200L], sample.WithoutSwing.Order());
    }

    /// <summary>Reads as the Bridge does and returns the doors that were read, each once.</summary>
    private static List<long> Run(SwingSample sample, long[] visible, long[] withSwing)
    {
        var read = new List<long>();
        void Pass(double? cut)
        {
            foreach (var door in Enumerable.Range(1, 9).Select(i => (long)i).Where(d => visible.Contains(d) && sample.Wants(d, isInPlan: true)))
            {
                sample.Read(door, cut, withSwing.Contains(door));
                read.Add(door);
            }
        }

        Assert.All(Enumerable.Range(1, 3), d => Assert.False(sample.Wants(d, isInPlan: false)));
        Pass(null);
        while (sample.NextCut() is { } cut)
        {
            Pass(cut);
        }

        return read.Distinct().Order().ToList();
    }
}
