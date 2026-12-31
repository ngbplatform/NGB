using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Metadata;

namespace NGB.Contracts.Communications;

public sealed record ScenarioDto(
    string Code,
    string Label,
    string Channel,
    bool CustomRecipient,
    bool GeneratedFile,
    bool RequiresPeriod)
{
    public string? ChannelLabel { get; init; }
    public string? SubjectLabel { get; init; }
    public string? AddressInputType { get; init; }
    public bool AllowsAttachments { get; init; }
    public bool GeneratedFileRequired { get; init; }
}

public sealed record CommunicationCapabilitiesDto(
    IReadOnlyList<ScenarioDto> Scenarios,
    bool CanViewHistory,
    bool CanAttach,
    int MaxAttachments,
    long MaxBytes);

public sealed record PrepareCommunicationDto(
    BusinessObjectRef Target,
    string Definition,
    DateOnly? From = null,
    DateOnly? To = null);

public sealed record CommunicationDraftDto(
    Guid? RecipientId,
    string? Name,
    string? Address,
    string Subject,
    string Message,
    bool Valid);

public sealed record PreparedCommunicationDto(
    string Version,
    IReadOnlyList<CommunicationDraftDto> Recipients,
    CommunicationDraftDto? Manual);

public sealed record RecipientEditDto(
    Guid? RecipientId,
    string? Name,
    string? Address,
    string Subject,
    string Message);

public sealed record PreviewCommunicationDto(
    PrepareCommunicationDto Scenario,
    string Version,
    IReadOnlyList<RecipientEditDto> Recipients,
    IReadOnlyList<Guid> Attachments,
    Guid? GeneratedFileId = null);

public sealed record ConfirmCommunicationDto(
    PreviewCommunicationDto Request,
    string Confirmation,
    Guid RequestId);

public sealed record PreviewRecipientDto(
    Guid? RecipientId,
    string? Name,
    string Address,
    string Subject,
    string Message,
    string? Html);

public sealed record CommunicationFileDto(Guid Id, string Name, string ContentType, long Size, bool Generated);

public sealed record CommunicationPreviewDto(
    string Confirmation,
    IReadOnlyList<PreviewRecipientDto> Recipients,
    IReadOnlyList<CommunicationFileDto> Files,
    string? PreviousAddress = null,
    string? PreviousSender = null);

public sealed record CommunicationQueuedDto(Guid OperationId, IReadOnlyList<Guid> DeliveryIds, string Status);

public sealed record ResendCommunicationDto(string Confirmation, Guid RequestId);

public sealed record HistorySearchDto(
    BusinessObjectRef? Target = null,
    string? Cursor = null,
    bool Ascending = false,
    DateTime? FromUtc = null,
    DateTime? UntilUtc = null,
    string? Channel = null,
    string? Status = null,
    string? Source = null,
    string? Search = null,
    string? Sender = null,
    string? TypeCode = null,
    string? Template = null,
    string? Provider = null,
    bool? HasFiles = null);

public sealed record HistoryItemDto(
    Guid Id,
    DateTime CreatedAtUtc,
    string Source,
    BusinessObjectRef? Target,
    string Channel,
    string Status,
    string? Recipient,
    string? Address,
    string Subject,
    string? Sender,
    int Attachments,
    int Attempts,
    string Template,
    string Provider);

public sealed record CommunicationHistoryOptionsDto(
    IReadOnlyList<MetadataOptionDto> Channels,
    IReadOnlyList<MetadataOptionDto> Statuses,
    IReadOnlyList<MetadataOptionDto> Sources,
    IReadOnlyList<MetadataOptionDto> RecordTypes);

public sealed record CommunicationHistoryDto(IReadOnlyList<HistoryItemDto> Items, string? NextCursor)
{
    public CommunicationHistoryOptionsDto? Options { get; init; }
    public string? TargetDisplay { get; init; }
}

public sealed record DeliveryDetailsDto(
    HistoryItemDto Item,
    string Text,
    string? Html,
    string? Reason,
    DateTime? AttemptedAtUtc,
    DateTime? CompletedAtUtc,
    Guid? ResendOf,
    bool CanResend,
    IReadOnlyList<CommunicationFileDto> Files);
