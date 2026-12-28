using RevitAgent.Contracts.Bridge.Checks;
using RevitAgent.Contracts.Bridge.Wire;

namespace RevitAgent.Tests.Bridge.Checks;

/// <summary>One element that Revit cannot read ("Faceting failed") is named, and everything else is still checked.</summary>
public class UnreadTests
{
    private sealed class FacetingException(string message) : Exception(message);

    private static string Json(CheckResult result) => WireJson.Serialize(result.ToWire(new CheckClock(10), 0, 20));

    [Fact]
    public void ABrokenElement_EndsOnlyItsOwnTurn()
    {
        var result = new CheckResult("clash") { InScope = 4 };
        foreach (var id in new long[] { 1, 2, 3, 4 })
        {
            result.Try<FacetingException>("comparing two elements", id == 2 ? "2 (Architecture) x 9" : id, () =>
            {
                if (id is 2 or 4)
                {
                    throw new FacetingException("Faceting failed.\r\nmore");
                }

                result.Checked++;
                result.Add(0, "pair " + id, () => new WireObject { { "a", id } });
            });
        }

        Assert.Equal((2, 2, 2), (result.Checked, result.Found, result.NotCheckedCount));
        Assert.False(result.Complete);
        Assert.Equal("problems", result.Result);
        Assert.Contains("""{"reason":"Revit gave an error while comparing two elements: Faceting failed","count":2,"ids":["2 (Architecture) x 9",4]}""", Json(result));

        Assert.Throws<InvalidOperationException>(() => result.Try<FacetingException>("x", 1L, () => throw new InvalidOperationException())); // our own mistakes are not hidden
    }

    [Fact]
    public void TheNextWayIsTried_WhenOneFailsOrGivesNothing()
    {
        Assert.Equal("face by face", Attempt.First<string, FacetingException>(out var why, () => throw new FacetingException("Faceting failed."), () => null, () => "face by face", () => throw new InvalidOperationException()));
        Assert.Equal("Faceting failed", why);
        Assert.Null(Attempt.First<string, FacetingException>(out why, () => throw new FacetingException("first"), () => throw new FacetingException("second")));
        Assert.Equal("first", why);
        Assert.Null(Attempt.First<string, FacetingException>(out why, () => null));
        Assert.Equal(string.Empty, why);
        Assert.Throws<InvalidOperationException>(() => Attempt.First<string, FacetingException>(out _, () => throw new InvalidOperationException()));
        Assert.Equal(123, Attempt.Why(new FacetingException(new string('x', 500))).Length);
    }

    [Fact]
    public void WhatCouldNotBeRead_IsToldOnce_ToTheCheckThatMetIt()
    {
        var unread = new Unread();
        unread.Add("Revit cannot mesh its solid", "77 (Architecture)");
        unread.Add("Revit cannot mesh its solid", "77 (Architecture)"); // met by the next pipe
        unread.Add("Revit cannot mesh its solid", 5L);
        var clash = new CheckResult("clash") { InScope = 3, Checked = 3 };
        unread.Tell(clash);
        Assert.Equal(2, clash.NotCheckedCount);
        Assert.Equal("incomplete", clash.Result); // never "clean"

        var next = new CheckResult("penetrations") { InScope = 3, Checked = 3 };
        unread.Tell(next);
        Assert.Equal("clean", next.Result);

        unread.Add("Revit cannot mesh its solid", 5L);
        Assert.Equal(["not looked at: 1 x Revit cannot mesh its solid (5)."], unread.Notes());
        Assert.Empty(unread.Notes());
    }

    [Fact]
    public void AnElementCountsOncePerReason()
    {
        var result = new CheckResult("clash") { InScope = 1 };
        result.NotChecked("has no solid", 5L);
        result.NotChecked("has no solid", 5L);
        result.NotChecked("has no level", 5L);
        Assert.Equal(2, result.NotCheckedCount);
    }

    [Fact]
    public void AFindingThatCannotBeDescribed_StaysAFinding()
    {
        var result = new CheckResult("clash") { InScope = 2, Checked = 2 };
        result.Add(0, "12+13", () => throw new FacetingException("The element was deleted."));
        result.Add(1, "14+15", () => new WireObject { { "a", 14L } });
        Assert.Contains("""[{"finding":"12+13","error":"Revit could not describe it: The element was deleted"},{"a":14}]""", Json(result));
    }
}
