namespace NGB.Contracts.BusinessObjects;

public static class ReferenceUsageLimits
{
    public const int MinPageSize = 1;
    public const int DefaultPageSize = 25;
    public const int MaxPageSize = 100;
    public const int MaxCursorLength = 4096;
}

public sealed record ReferenceUsageLocation(string Label, long Occurrences);

public sealed record ReferenceUsageItem(
    BusinessObjectRef Source,
    string TypeLabel,
    string Display,
    string Status,
    IReadOnlyList<ReferenceUsageLocation> Locations);

public sealed record ReferenceUsageGroup(BusinessObjectKind Kind, string TypeCode, string TypeLabel, long Count);

public sealed record ReferenceUsagePage(IReadOnlyList<ReferenceUsageItem> Items, string? NextCursor)
{
    public IReadOnlyList<ReferenceUsageGroup> Groups { get; init; } = [];
    public long Total => Groups.Sum(group => group.Count);
}
