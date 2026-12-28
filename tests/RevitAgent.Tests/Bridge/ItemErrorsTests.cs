using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Tests.Bridge;

/// <summary>A list with the same mistake in every item gets it told once, with the numbers of the items.</summary>
public class ItemErrorsTests
{
    [Fact]
    public void EqualErrorsAreJoined_AndTheAllowedNamesAreToldOnce()
    {
        var walls = Enumerable.Range(0, 30).Select(i => $"items[{i}] (wall) has unknown height; allowed: kind, points");
        var doors = new[] { 40, 41, 45 }.Select(i => $"items[{i}] (family_instance) has unknown width; allowed: kind, points");
        Assert.Equal(
            ["items[0-29] (wall) have unknown height; allowed: kind, points", "items[40-41, 45] (family_instance) have unknown width; allowed: the same"],
            ItemErrors.Join(walls.Concat(doors)));
    }

    [Fact]
    public void WhatIsSaidOfOneItemOrOfTheCall_StaysAsItIs() => Assert.Equal(
        ["items[3] (wall) needs points", "units must say the unit of points", "items[4-5].kind must be one of wall", "items[6-7] (door): no wall here has it"],
        ItemErrors.Join(["items[3] (wall) needs points", "units must say the unit of points", "items[4].kind must be one of wall", "items[6] (door): no wall here has it", "items[5].kind must be one of wall", "items[7] (door): no wall here has it"]));

    [Fact]
    public void ManyScatteredItems_AreNotAllListed()
    {
        var text = ItemErrors.Join(Enumerable.Range(0, 40).Select(i => $"items[{i * 2}] (wall) needs points")).Single();
        Assert.StartsWith("items[0, 2, 4, ", text, StringComparison.Ordinal);
        Assert.EndsWith(" and 30 more] (wall) need points", text, StringComparison.Ordinal);
    }
}
