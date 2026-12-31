using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;

namespace NGB.Persistence.Communications;

public sealed record HistoryScope(
    string ActorKey,
    Guid? UserId,
    bool ViewAll,
    bool ViewSystem,
    bool AllTypes,
    string[] Documents,
    string[] Catalogs);

public sealed record HistoryRecordType(BusinessObjectKind Kind, string TypeCode);

public sealed record DeliveryHistoryQuery(
    HistoryScope Scope,
    Guid? DeliveryId = null,
    BusinessObjectRef? Target = null,
    bool Ascending = false,
    DateTime? AfterUtc = null,
    Guid? AfterId = null,
    DateTime? FromUtc = null,
    DateTime? UntilUtc = null,
    NotificationDeliveryChannel? Channel = null,
    CommunicationSource? Source = null,
    DeliveryStatus? Status = null,
    string? Search = null,
    string? Sender = null,
    string? TypeCode = null,
    string? Template = null,
    string? Provider = null,
    bool? HasFiles = null)
{
    public bool HasFilters => DeliveryId.HasValue
        || Target is not null
        || FromUtc.HasValue
        || UntilUtc.HasValue
        || Channel.HasValue
        || Source.HasValue
        || Status.HasValue
        || Search is not null
        || Sender is not null
        || TypeCode is not null
        || Template is not null
        || Provider is not null
        || HasFiles.HasValue;
}

public sealed class HistoryRecord
{
    public Guid Id { get; init; }
    public Guid CommunicationId { get; init; }
    public DateTime CreatedAtUtc { get; init; }
    public short Source { get; init; }
    public short? ObjectKind { get; init; }
    public string? TypeCode { get; init; }
    public Guid? ObjectId { get; init; }
    public short Channel { get; init; }
    public short Status { get; init; }
    public Guid? RecipientId { get; init; }
    public string? Recipient { get; init; }
    public required string Address { get; init; }
    public required string Subject { get; init; }
    public required string Sender { get; init; }
    public int Attachments { get; init; }
    public int Attempts { get; init; }
    public required string Definition { get; init; }
    public required string Template { get; init; }
    public required string TemplateVersion { get; init; }
    public required string Provider { get; init; }
    public string? Body { get; init; }
    public string? Html { get; init; }
    public string? Reason { get; init; }
    public DateTime? AttemptedAtUtc { get; init; }
    public DateTime? CompletedAtUtc { get; init; }
    public Guid? ResendOf { get; init; }

    public BusinessObjectRef? Target => ObjectId is { } id && ObjectKind is { } kind
        ? new BusinessObjectRef((BusinessObjectKind)kind, TypeCode!, id)
        : null;
}

public sealed record CommunicationBinding(
    Guid Id,
    Guid? AttachmentId,
    Guid? SnapshotId,
    string StorageKey,
    string FileName,
    string ContentType,
    long SizeBytes,
    string Binding,
    string? VersionTag);

public sealed record StoredCommunicationFile(
    CommunicationBinding File,
    BusinessObjectRef Target,
    string OwnerKey,
    short State,
    Guid? DeliveryId);

public interface ICommunicationHistoryRepository
{
    Task<IReadOnlyList<HistoryRecord>> ReadAsync(DeliveryHistoryQuery query, CancellationToken ct)
        => SearchAsync(HistoryQuery.FromQuery(query), ct);

    async Task<bool> HasVisibleHistoryAsync(HistoryScope scope, BusinessObjectRef target, CancellationToken ct)
        => (await ReadAsync(new DeliveryHistoryQuery(scope, Target: target), ct)).Count > 0;

    async Task<IReadOnlyCollection<HistoryRecordType>> VisibleHistoryTypesAsync(
        HistoryScope scope,
        string[] typeCodes,
        CancellationToken ct)
    {
        // Existing stores can use the same scoped, paginated search as the history page.
        var result = new HashSet<HistoryRecordType>();

        foreach (var code in typeCodes)
        {
            var query = new DeliveryHistoryQuery(scope, TypeCode: code);

            while (true)
            {
                var rows = await ReadAsync(query, ct);
                foreach (var row in rows)
                {
                    if (row.Target is { } target && target.TypeCode == code)
                        result.Add(new HistoryRecordType(target.Kind, code));
                }

                if (rows.Count <= CommunicationRequestLimits.HistoryPageSize)
                    break;

                var last = rows[^1];
                query = query with { AfterUtc = last.CreatedAtUtc, AfterId = last.Id };
            }
        }

        return result;
    }

    Task<IReadOnlyList<HistoryRecord>> SearchAsync(HistoryQuery query, CancellationToken ct);
    Task<IReadOnlyList<CommunicationBinding>> FilesAsync(Guid message, bool lockRows, CancellationToken ct);
    Task<StoredCommunicationFile?> FileAsync(Guid id, bool lockRow, CancellationToken ct);

    Task RegisterAsync(
        CommunicationBinding file,
        BusinessObjectRef target,
        string owner,
        DateTime now,
        CancellationToken ct);

    Task MarkReadyAsync(Guid id, DateTime now, CancellationToken ct);

    Task BindAsync(
        CommunicationOperation operation,
        IReadOnlyList<Guid> messages,
        IReadOnlyList<CommunicationBinding> files,
        CancellationToken ct);
}
