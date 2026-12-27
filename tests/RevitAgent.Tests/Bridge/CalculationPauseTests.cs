using RevitAgent.Contracts.Bridge.Mep;

namespace RevitAgent.Tests.Bridge;

/// <summary>The calculation of the networks stands still during a change and is afterwards exactly as it was.</summary>
public class CalculationPauseTests
{
    [Fact]
    public void EveryTypeThatIsCalculated_IsPaused_AndGetsItsOwnLevelBack()
    {
        var model = new Model((1, "Supply Air", "All"), (2, "Exhaust Air", "None"), (3, "Cold Water", "Flow"), (4, "Return Air", "Performance"));
        var pause = new CalculationPause(model, []);
        Assert.Empty(model.Log); // nothing before the transaction

        pause.Begin();
        Assert.Equal(["1=None", "3=None", "4=None"], model.Log);

        model.Log.Clear();
        pause.End();
        Assert.Equal(["1=All", "3=Flow", "4=Performance"], model.Log);
        Assert.Empty(pause.Notes());
    }

    [Fact]
    public void ACallOfSeveralTransactions_PausesEachOfThem()
    {
        var model = new Model((1, "Supply Air", "All"));
        var pause = new CalculationPause(model, []);
        for (var i = 0; i < 2; i++)
        {
            pause.Begin();
            pause.End();
        }

        Assert.Equal(["1=None", "1=All", "1=None", "1=All"], model.Log);
        Assert.Empty(pause.Notes());
    }

    [Fact]
    public void ATypeThatCannotBeWritten_IsLeftOut_WithOneNote()
    {
        var model = new Model((1, "Supply Air", "All"), (2, "Return Air", "All"), (3, "Exhaust Air", "All"), (4, "Cold Water", "All"));
        model.Why[1] = model.Why[2] = "somebody else has it";
        model.Refuses.Add((3, "None"));
        var pause = new CalculationPause(model, []);
        pause.Begin();
        pause.End();

        Assert.Equal(["4=None", "4=All"], model.Log);
        Assert.Collection(
            pause.Notes(),
            n => Assert.StartsWith("calculation of system type 'Supply Air', 'Return Air' could not be paused (somebody else has it)", n),
            n => Assert.StartsWith("calculation of system type 'Exhaust Air' could not be paused (Revit says no)", n));
    }

    [Fact]
    public void ALevelThatDoesNotComeBack_IsToldWithTheOldOne()
    {
        var model = new Model((1, "Supply Air", "All"));
        model.Refuses.Add((1, "All"));
        var pause = new CalculationPause(model, []);
        pause.Begin();
        pause.End();

        var note = Assert.Single(pause.Notes());
        Assert.StartsWith("SERIOUS", note);
        Assert.Contains("'Supply Air' (id 1) was 'All' before this call and is 'None' now", note);
    }

    [Fact]
    public void ABeginningThatRevitRolledBack_IsNoPause()
    {
        var model = new Model((1, "Supply Air", "All"));
        var pause = new CalculationPause(model, []);
        pause.Begin();
        model.Set(1, "All"); // the rollback
        pause.Refused("the element is out of date");
        model.Log.Clear();
        pause.End();

        Assert.Empty(model.Log);
        Assert.Contains("'Supply Air' could not be paused (the element is out of date)", Assert.Single(pause.Notes()));
    }

    [Fact]
    public void WhatTheCallWritesItself_Stays()
    {
        var model = new Model((1, "Supply Air", "All"), (2, "Return Air", "All"));
        var pause = new CalculationPause(model, [1]);
        pause.Begin();
        model.Set(1, "Flow");
        pause.End();

        Assert.Equal(("Flow", "All"), (model.Level(1), model.Level(2)));
        Assert.Empty(pause.Notes());
    }

    [Fact]
    public void ATypeThatTheCallDeletes_IsNoProblem_AndACopyGetsTheLevelOfItsOriginal()
    {
        var model = new Model((1, "Supply Air", "All"), (2, "Return Air", "Flow"));
        var pause = new CalculationPause(model, []);
        pause.Copied(2, 9); // not paused yet: Revit copied the right level
        Assert.Empty(model.Log);

        pause.Begin();
        model.Levels[3] = new SystemLevel(3, "Return Air 2", model.Level(2)!);
        pause.Copied(2, 3);
        model.Levels.Remove(1);
        pause.End();

        Assert.Equal(("Flow", "Flow"), (model.Level(2), model.Level(3)));
        Assert.Empty(pause.Notes());
    }

    [Theory]
    [InlineData(false, "OwnedByCurrentUser", "CurrentWithCentral", null)]
    [InlineData(false, "NotOwned", "NotYetInCentral", null)] // made since the last synchronization
    [InlineData(false, "NotOwned", "CurrentWithCentral", "the central model is not asked")]
    [InlineData(false, "OwnedByOtherUser", "CurrentWithCentral", "somebody else")]
    [InlineData(false, "OwnedByCurrentUser", "UpdatedInCentral", "newer")]
    [InlineData(false, "NotOwned", "DeletedInCentral", "newer")]
    [InlineData(true, "NotOwned", "CurrentWithCentral", null)] // a detached copy
    [InlineData(true, "OwnedByOtherUser", "CurrentWithCentral", "somebody else")]
    public void InAWorksharedModel_OnlyWhatNeedsNoQuestionToTheCentralModel_IsWritten(bool alone, string checkout, string updates, string? why)
    {
        var answer = CalculationPause.Owned(alone, checkout, updates);
        if (why == null)
        {
            Assert.Null(answer);
        }
        else
        {
            Assert.Contains(why, answer);
        }
    }

    private sealed class Model(params (long Id, string Name, string Level)[] types) : ISystemLevels
    {
        public SortedDictionary<long, SystemLevel> Levels { get; } = new(types.ToDictionary(t => t.Id, t => new SystemLevel(t.Id, t.Name, t.Level)));

        public Dictionary<long, string> Why { get; } = [];

        public List<(long Id, string Level)> Refuses { get; } = [];

        public List<string> Log { get; } = [];

        public IReadOnlyList<SystemLevel> All() => [.. Levels.Values];

        public string? WhyNot(long id) => Why.GetValueOrDefault(id);

        public string? Level(long id) => Levels.GetValueOrDefault(id)?.Level;

        public string? Set(long id, string level)
        {
            if (Refuses.Contains((id, level)))
            {
                return "Revit says no";
            }

            Log.Add(id + "=" + level);
            Levels[id] = new SystemLevel(id, Levels.TryGetValue(id, out var type) ? type.Name : "new", level);
            return null;
        }
    }
}
