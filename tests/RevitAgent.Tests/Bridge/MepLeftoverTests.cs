using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>Systems that only the connection of a tap still has after two networks became one (<see cref="MepLeftover"/>).</summary>
public class MepLeftoverTests
{
    private const long Old = 100;
    private const long New = 200;

    // Main 1 with tap 2 and branch 3, as they were found in a real return air network: the runs belong to the new system, the tap to the old one.
    private static readonly (long Element, long? System, bool IsTap)[] Left = [(1, New, false), (1, New, false), (1, Old, true), (2, Old, true), (2, New, false), (3, New, false), (3, New, false)];

    [Fact]
    public void ASystemThatOnlyATapHas_IsFoundWithBothSidesOfTheTap()
    {
        var left = Assert.Single(MepLeftover.Find(Left));
        Assert.Equal((Old, New), (left.System, left.Now));
        Assert.Equal([1, 2], left.Elements);
        var note = MepLeftover.Note("Return Air 1", left.System, "Return Air 2", left.Elements, kept: null);
        Assert.Contains("'Return Air 1' (id 100)", note);
        Assert.Contains("only the tap connection of 1, 2", note);
    }

    [Fact]
    public void ANetworkOfOneSystem_OrOneThatARunHas_LeavesNothing()
    {
        Assert.Empty(MepLeftover.Find(Left.Select(c => (c.Element, (long?)New, c.IsTap)).ToList()));
        Assert.Empty(MepLeftover.Find([.. Left, (4, Old, false)])); // a run of the old system is on the network too: two systems on purpose
        Assert.Empty(MepLeftover.Find([(1, null, false), (1, Old, true)])); // without a system of its own there is nothing to go to
        Assert.Empty(MepLeftover.Find([]));
    }

    // ---- what belongs to it elsewhere ----

    [Fact]
    public void ASystemWithRunsInAnotherNetwork_IsKept_AndTheNoteNamesThem()
    {
        long[] taps = [1, 2];
        long[] network = [1, 2, 3];
        Assert.Null(MepLeftover.Kept(taps, network, carriers: [1, 2, 2], named: []));
        Assert.Equal("other elements belong to it: 7, 8", MepLeftover.Kept(taps, network, carriers: [8, 1, 2, 7, 8], named: [])); // a second part that is not connected with this one
        Assert.Equal("other elements belong to it: 3", MepLeftover.Kept(taps, network, carriers: [1, 2, 3], named: [])); // on this network, but more than the tap
        Assert.Equal("other elements belong to it: 1, 2", MepLeftover.Kept([], network, carriers: [1, 2], named: []));

        var note = MepLeftover.Note("Cold Water 1", Old, "Cold Water 2", taps, MepLeftover.Kept(taps, network, [1, 2, .. Enumerable.Range(20, 12).Select(i => (long)i)], []));
        Assert.StartsWith("of this network only the tap connection of 1, 2 still belongs to system 'Cold Water 1' (id 100), which was not deleted: other elements belong to it: 20, 21,", note);
        Assert.Contains("(+2 more); the network belongs to 'Cold Water 2'", note);
        Assert.DoesNotContain("no element of its own", note);
    }

    [Fact]
    public void TheNameOfASystem_IsAHint_ThatCountsOnlyOutsideTheNetwork()
    {
        long[] taps = [1, 2];
        long[] network = [1, 2, 3];
        Assert.Equal("runs elsewhere have its name as System Name: 9", MepLeftover.Kept(taps, network, carriers: taps, named: [1, 9]));
        Assert.Null(MepLeftover.Kept(taps, network, carriers: taps, named: [1, 3])); // their connectors told already that they belong to the other one
    }

    [Fact]
    public void AModelThatWasNotReadToTheEnd_KeepsTheSystem()
    {
        long[] taps = [1, 2];
        var kept = MepLeftover.Kept(taps, [1, 2, 3], carriers: taps, named: [], whole: false);
        Assert.StartsWith("the model was not looked at to the end", kept);
        Assert.Contains("was not deleted: the model was not looked at to the end", MepLeftover.Note("Cold Water 1", Old, "Cold Water 2", taps, kept));
        Assert.Equal("other elements belong to it: 7", MepLeftover.Kept(taps, [1, 2, 3], carriers: [1, 7], named: [], whole: false)); // what was found says more
    }

    [Theory]
    [InlineData("Cold Water 1", true)]
    [InlineData("Cold Water 2,Cold Water 1", true)]
    [InlineData("Cold Water 2, Cold Water 1 ", true)]
    [InlineData("Cold Water 11", false)]
    [InlineData("cold water 1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void ASystemName_CanHaveSeveralSystems(string? value, bool has) => Assert.Equal(has, MepLeftover.HasName(value, "Cold Water 1"));

    [Fact]
    public void ANameWithAComma_IsFoundToo()
    {
        Assert.True(MepLeftover.HasName("Supply, north", "Supply, north"));
        Assert.False(MepLeftover.HasName("", ""));
    }

    [Fact]
    public void DeletingIt_HelpedOnlyWhenTheTapGotTheSystemAndNothingElseChanged()
    {
        var clean = Left.Select(c => (c.Element, (long?)New, c.IsTap)).Reverse().ToList();
        Assert.True(MepLeftover.IsClean(Left, clean));
        Assert.False(MepLeftover.IsClean(Left, Left));
        Assert.False(MepLeftover.IsClean(Left, Left.Select(c => (c.Element, c.IsTap ? null : c.System, c.IsTap)).ToList())); // no system at all
        Assert.False(MepLeftover.IsClean(Left, Left.Select(c => (c.Element, c.IsTap ? 300 : c.System, c.IsTap)).ToList())); // a third one
        Assert.False(MepLeftover.IsClean(Left, clean.Select(c => (c.Element, (long?)300, c.IsTap)).ToList())); // the network lost its own
        Assert.False(MepLeftover.IsClean(Left, clean.Where(c => c.Element != 2).ToList())); // the tap is gone
    }
}
