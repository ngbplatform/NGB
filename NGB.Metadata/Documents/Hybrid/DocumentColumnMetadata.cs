using NGB.Metadata.Base;

namespace NGB.Metadata.Documents.Hybrid;

public sealed record DocumentColumnMetadata(
    string ColumnName,
    ColumnType Type,
    bool Required = false,
    int? MaxLength = null,
    string? UiLabel = null,
    LookupSourceMetadata? Lookup = null,
    MirroredDocumentRelationshipMetadata? MirroredRelationship = null,
    IReadOnlyList<FieldOptionMetadata>? Options = null
)
{
    /// <summary>The target of a stored reference for a field without an editor lookup.</summary>
    public LookupSourceMetadata? ReferenceTarget { get; init; }

    /// <summary>A relationship maintained by the owning application which represents this field.</summary>
    public string? EquivalentRelationshipCode { get; init; }
}
