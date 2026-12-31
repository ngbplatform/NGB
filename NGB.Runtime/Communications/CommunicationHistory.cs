using System.Text.Json;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Contracts.Communications;
using NGB.Core.Security;
using NGB.Persistence.Communications;
using NGB.Runtime.Security;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Communications;

internal sealed class CommunicationHistory(
    CommunicationAccess access,
    ICommunicationHistoryRepository repository,
    CommunicationProviders providers,
    CommunicationTemplates templates,
    CommunicationHistoryOptions options)
    : ICommunicationHistory
{
    public async Task<CommunicationHistoryDto> SearchAsync(HistorySearchDto request, CancellationToken ct)
    {
        var snapshot = await access.CurrentAsync(ct);
        var scope = CommunicationAccess.Scope(snapshot);

        var display = request.Target is { } target
            ? await access.RequireHistoryObjectAsync(target, snapshot, ct)
            : null;

        if (request.Cursor?.Length > CommunicationRequestLimits.MaxHistoryCursorLength
            || request.Sender?.Length > CommunicationMessageLimits.MaxSenderKeyLength
            || request.FromUtc >= request.UntilUtc
            || request.FromUtc is { Kind: not DateTimeKind.Utc }
            || request.UntilUtc is { Kind: not DateTimeKind.Utc }
            || new[] { request.Search, request.Provider, request.TypeCode, request.Template }
                .Any(x => x?.Length > CommunicationRequestLimits.MaxHistoryFilterLength))
        {
            throw Invalid();
        }

        var binding = CommunicationQueue.Digest(new
        {
            scope.ActorKey,
            Filter = request with { Cursor = null }
        });
        var cursor = ReadCursor(request.Cursor, binding);
        var query = new DeliveryHistoryQuery(scope,
            Target: request.Target,
            Ascending: request.Ascending,
            AfterUtc: cursor?.Created,
            AfterId: cursor?.Id,
            FromUtc: request.FromUtc,
            UntilUtc: request.UntilUtc,
            Channel: Filter<NotificationDeliveryChannel>(request.Channel),
            Source: Filter<CommunicationSource>(request.Source),
            Status: Filter<DeliveryStatus>(request.Status),
            Search: request.Search,
            Sender: request.Sender,
            TypeCode: request.TypeCode,
            Template: request.Template,
            Provider: request.Provider,
            HasFiles: request.HasFiles);
        var rows = await repository.ReadAsync(query, ct);
        var items = rows.Take(CommunicationRequestLimits.HistoryPageSize).Select(Item).ToArray();
        var next = rows.Count <= CommunicationRequestLimits.HistoryPageSize
            ? null
            : Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new Cursor(
                items[^1].CreatedAtUtc,
                items[^1].Id,
                binding)));

        return new CommunicationHistoryDto(items, next)
        {
            Options = await options.ForAsync(scope, templates, repository, ct),
            TargetDisplay = display
        };
    }

    public async Task<HistoryRecord> FindAsync(Guid id, PermissionSnapshot snapshot, CancellationToken ct)
    {
        var query = new DeliveryHistoryQuery(CommunicationAccess.Scope(snapshot), DeliveryId: id);
        var row = (await repository.ReadAsync(query, ct)).SingleOrDefault()
            ?? throw new CommunicationNotFoundException();

        if (row.Target is { } target)
            await access.RequireHistoryObjectAsync(target, snapshot, ct);

        return row;
    }

    public async Task<DeliveryDetailsDto> DetailsAsync(Guid id, CancellationToken ct)
    {
        var snapshot = await access.CurrentAsync(ct);
        var row = await FindAsync(id, snapshot, ct);
        var files = new List<CommunicationFileDto>();
        var canResend = false;

        if (row is { Target: { } target, Source: (short)CommunicationSource.BusinessObject })
        {
            var definition = templates.Definitions.SingleOrDefault(x => x.Code == row.Definition);
            var canAttach = await access.CanAttachAsync(snapshot, ct);
            var canGenerate = definition is not null && CommunicationAccess.CanReadFiles(snapshot, target, definition);

            foreach (var file in await repository.FilesAsync(row.CommunicationId, false, ct))
            {
                if (file.AttachmentId.HasValue ? canAttach : canGenerate)
                    files.Add(Describe(file));
            }

            canResend = ((DeliveryStatus)row.Status).IsTerminal()
                && definition is not null
                && files.Count == row.Attachments
                && providers.Find(definition.Channel) is not null
                && snapshot.Has(NgbSystemPermissions.CommunicationsResend)
                && snapshot.Has(CommunicationAccess.Key(target, NgbPermissionActions.SendCommunication))
                && (row.RecipientId.HasValue
                    || (definition.AllowCustomRecipient
                    && snapshot.Has(CommunicationAccess.Key(target, NgbPermissionActions.SendCommunicationToCustomRecipient))))
                && await access.VersionAsync(target, false, ct) is not null;
        }

        return new DeliveryDetailsDto(
            Item(row),
            row.Body!,
            row.Html,
            row.Reason,
            row.AttemptedAtUtc,
            row.CompletedAtUtc,
            row.ResendOf,
            canResend,
            files);
    }

    public static CommunicationFileDto Describe(CommunicationBinding file)
        => new(file.Id, file.FileName, file.ContentType, file.SizeBytes, file.SnapshotId.HasValue);

    private static HistoryItemDto Item(HistoryRecord row)
    {
        var channel = (NotificationDeliveryChannel)row.Channel;
        var privateDestination = ExternalChannelAttribute.For(channel)?.PrivateDestination != false;

        return new HistoryItemDto(
            row.Id,
            row.CreatedAtUtc,
            ((CommunicationSource)row.Source).ToString(),
            row.Target,
            channel.ToString(),
            ((DeliveryStatus)row.Status).ToString(),
            row.Recipient,
            privateDestination
                ? null
                : row.Address,
            row.Subject,
            privateDestination
                ? null
                : row.Sender,
            row.Attachments,
            row.Attempts,
            row.Template,
            row.Provider);
    }

    private static T? Filter<T>(string? value) where T : struct, Enum
    {
        if (value is null)
            return null;

        return Enum.TryParse<T>(value, out var parsed) && Enum.IsDefined(parsed) && parsed.ToString() == value
            ? parsed
            : throw Invalid();
    }

    private static Cursor? ReadCursor(string? encoded, string binding)
    {
        if (encoded is null)
            return null;

        try
        {
            var cursor = JsonSerializer.Deserialize<Cursor>(Convert.FromBase64String(encoded));
            if (cursor is null
                || cursor.Binding != binding
                || cursor.Id == Guid.Empty
                || cursor.Created.Kind != DateTimeKind.Utc)
            {
                throw Invalid();
            }

            return cursor;
        }
        catch (Exception error) when (error is FormatException or JsonException)
        {
            throw Invalid();
        }
    }

    private static NgbArgumentInvalidException Invalid()
        => new("history", "Invalid history filter or cursor.");

    private sealed record Cursor(DateTime Created, Guid Id, string Binding);
}
