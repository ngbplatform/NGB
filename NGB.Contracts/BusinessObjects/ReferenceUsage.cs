namespace NGB.Contracts.BusinessObjects;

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
