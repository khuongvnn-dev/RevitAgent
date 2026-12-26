using RevitAgent.Contracts.Bridge;

namespace RevitAgent.Core.Families;

/// <summary>What was not measured. As long as there is something, family_search does not say that a size does not exist.</summary>
public static class SizeGaps
{
    private const int MaxNamed = 5;

    /// <summary>What is not known about the sizes of a family; empty when all its types and tables were read.</summary>
    public static IReadOnlyList<string> Of(FamilyEntry family)
    {
        if (family.Details is not { } details)
        {
            return ["its sizes were not read"];
        }

        return new[] { FamilyFacts.Cut("types", family.Types.Count, family.TypeCount), details.Error }.OfType<string>().Concat(details.NotAll).ToList();
    }

    /// <summary>The families with a gap by name, or null when there are none.</summary>
    public static string? Describe(IReadOnlyList<FamilyEntry> families)
    {
        var open = families.Select(f => (f.Name, Gaps: Of(f))).Where(f => f.Gaps.Count > 0).ToList();
        return open.Count == 0 ? null
            : string.Join("; ", open.Take(MaxNamed).Select(f => $"{f.Name} ({string.Join(", ", f.Gaps)})")) + (open.Count > MaxNamed ? $"; and {open.Count - MaxNamed} more families" : string.Empty);
    }

    /// <summary>The value of <c>fits</c>: "false" is only said of a family that was measured to the end.</summary>
    public static object Fits(FamilyEntry family, SizeFit fit) =>
        fit.Fits ? fit.Joined.Count > 0 ? "any size, taken from what it joins" : true
        : Of(family) is { Count: > 0 } gaps ? $"not in what was read: {string.Join(", ", gaps)}"
        : false;

    /// <summary>What to say when no type fits.</summary>
    /// <param name="all">Every type of every family that could be meant was measured.</param>
    public static string NoneFits(bool all) => all
        ? "No type has exactly these sizes. "
        : "No type that was measured has exactly these sizes, but one may exist: not everything was measured, see notes, not_read and not_readable. ";
}
