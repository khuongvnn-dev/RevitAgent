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
        var note = MepLeftover.Note("Return Air 1", left.System, "Return Air 2", left.Elements);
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
