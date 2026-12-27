using RevitAgent.Contracts.Bridge.ShopDrawing;

namespace RevitAgent.Tests.Bridge.ShopDrawing;

/// <summary>Where a call is committed before its rooms: Revit finds a region that new lines divide only after a commit (live, 2026-12-27).</summary>
public class RoomStepsTests
{
    [Theory]
    [InlineData("room_separation,room,room", "0,1")] // the call that failed: one step for both rooms
    [InlineData("wall,floor,wall,room,tag,space", "0,3")]
    [InlineData("wall,room,room_separation,room,room", "0,1,3")] // each new boundary counts, not each room
    [InlineData("room,room", "0")]
    [InlineData("room,wall,room_separation", "0")] // nothing asks for the regions after them
    [InlineData("floor,room", "0")]
    [InlineData("pipe,pipe,fitting", "0")]
    [InlineData("Wall, Room ", "0,1")]
    [InlineData("?,room", "0")]
    public void AStepStartsAtTheFirstRoom_AfterANewBoundary(string kinds, string starts) =>
        Assert.Equal(starts, string.Join(',', RoomSteps.Starts([.. kinds.Split(',').Select(k => k == "?" ? null : k)])));
}
