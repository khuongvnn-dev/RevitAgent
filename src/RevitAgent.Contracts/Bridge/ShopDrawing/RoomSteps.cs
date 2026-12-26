namespace RevitAgent.Contracts.Bridge.ShopDrawing
{
    using System.Collections.Generic;

    /// <summary>
    /// The steps of a model_create_elements call that makes boundaries and then rooms between them. Computing the model again is not enough for
    /// Revit to divide a region that is there: it does so when the boundaries are committed.
    /// </summary>
    public static class RoomSteps
    {
        /// <summary>The index of the first item of every step; one step, from 0, when nothing has to be committed in between.</summary>
        /// <param name="kinds">Of all items, in their order; null for an item without one.</param>
        public static List<int> Starts(IReadOnlyList<string?> kinds)
        {
            var starts = new List<int> { 0 };
            var waiting = false;
            for (var i = 0; i < kinds.Count; i++)
            {
                switch (kinds[i]?.Trim().ToLowerInvariant())
                {
                    case "wall":
                    case "room_separation":
                        waiting = true;
                        break;
                    case "room":
                    case "space":
                        if (waiting)
                        {
                            starts.Add(i);
                            waiting = false;
                        }

                        break;
                }
            }

            return starts;
        }
    }
}
