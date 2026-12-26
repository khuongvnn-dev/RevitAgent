using System.Text.Json.Nodes;
using RevitAgent.Contracts.Bridge.AlongRuns;
using RevitAgent.Contracts.Bridge.ShopDrawing;

namespace RevitAgent.Core.Bridge;

/// <summary>What is wrong with an item of the kinds opening, dimension, room, space, room_separation and railing, before it goes to Revit.</summary>
internal static class ShopDrawingItems
{
    public static bool Has(string kind) => kind is "opening" or "dimension" or "room" or "space" or "room_separation" or "railing";

    public static IEnumerable<string> Problems(string kind, JsonObject item, string? units) => kind switch
    {
        "opening" => Opening(item, units),
        "dimension" => Dimension(item),
        "room_separation" => item["points"] is not null && Count(item) < 2 ? ["needs points, 2 and more"] : [],
        "railing" => Railing(item),
        _ => Room(item),
    };

    private static IEnumerable<string> Opening(JsonObject item, string? units)
    {
        var points = Count(item);
        if (item["for"] is not null || item["category"] is not null)
        {
            if (points > 0 || item["sizes"] is not null)
            {
                yield return "for (or category) finds the places and rule gives the size: leave out points and sizes";
            }

            foreach (var problem in item["rule"] is { } rule ? SleeveRule.Problems(rule.ToJsonString(), units, opening: true) : ["for needs rule: " + SleeveRule.OpeningExample])
            {
                yield return problem;
            }

            yield break;
        }

        if (item["rule"] is { } given && ShapeProblem(given, item["sizes"]) is { } shape)
        {
            yield return shape;
        }

        if (item["sizes"] is null ? points < 3 : points != 1)
        {
            yield return "needs 1 point (the middle) and sizes, [[diameter]] or [[width, height]]; or 3 and more points (the outline, in a floor, roof or ceiling); or for: ids of runs, with rule";
        }

        if (item["top_level"] is not null ? item["level"] is null : item["sizes"] is null && item["element"] is null && item["element_items"] is null)
        {
            yield return item["top_level"] is not null ? "with top_level is a shaft: it needs level, where it starts" : "with an outline needs element (the floor, roof or ceiling), or level and top_level for a shaft";
        }
    }

    /// <summary>A hole at a point has its shape in <c>sizes</c>. The rule may repeat it, because that is where the schema lists the shapes.</summary>
    private static string? ShapeProblem(JsonNode rule, JsonNode? sizes)
    {
        if (sizes is null || rule is not JsonObject { Count: 1 } only || only["shape"] is not { } named)
        {
            return "rule goes with for: the ids of the runs the opening is made around. At a point sizes gives the hole: [[diameter]] is round, also in a wall, [[width, height]] is rectangular";
        }

        var shape = named.ToString().Trim().ToLowerInvariant();
        return !SleeveRule.Shapes.Contains(shape) ? "rule.shape must be one of " + string.Join(", ", SleeveRule.Shapes)
            : (Numbers(sizes), shape) switch
            {
                (1, "rect") => "sizes [[diameter]] is a round hole; a rectangular one is [[width, height]]",
                (2, "round") => "sizes [[width, height]] is a rectangular hole; a round one is [[diameter]], also in a wall",
                _ => null,
            };
    }

    private static int Numbers(JsonNode? node) => node is JsonArray list ? list.Sum(Numbers) : 1;

    private static IEnumerable<string> Railing(JsonObject item)
    {
        if (item["points"] is null ? item["element"] is null && item["element_items"] is null : Count(item) < 2)
        {
            yield return "needs points, the path (2 and more), or element: a stair or ramp without railings";
        }
    }

    private static IEnumerable<string> Dimension(JsonObject item)
    {
        if (item["refs"] is { } refs)
        {
            foreach (var problem in DimensionWords.Problems(refs.ToJsonString()))
            {
                yield return problem;
            }
        }

        if (item["points"] is not null && Count(item) != 1)
        {
            yield return "takes 1 point: the line of the dimension goes through it";
        }
    }

    private static IEnumerable<string> Room(JsonObject item)
    {
        var all = item["all"] is JsonValue flag && flag.TryGetValue<bool>(out var on) && on;
        if (!all)
        {
            if (Count(item) != 1)
            {
                yield return "needs 1 point inside closed walls, or all: true with level";
            }

            yield break;
        }

        if (item["level"] is null)
        {
            yield return "with all needs level";
        }

        if ((item["points"] ?? item["number"]) is not null)
        {
            yield return "with all takes no points and no number: Revit counts on from the last number";
        }
    }

    /// <summary>The points of an item; a single one may come without the outer brackets.</summary>
    private static int Count(JsonObject item) => item["points"] is JsonArray points ? points.Count > 0 && points[0] is JsonValue ? 1 : points.Count : 0;
}
