using NGB.Communications.Configuration;
using NGB.Communications.Storage;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Core.Security;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.AuditLog;
using NGB.Runtime.BusinessObjects;
using NGB.Runtime.Security;
using NGB.Runtime.UnitOfWork;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;
using NGB.Tools.Extensions;

namespace NGB.Runtime.Communications;

internal sealed class CommunicationService(
    CommunicationAccess access,
    CommunicationTemplates templates,
    CommunicationProviders providers,
    CommunicationPreparation preparation,
    CommunicationQueue queue,
    CommunicationHistory history,
    CommunicationFiles files,
    ICommunicationHistoryRepository records,
    ICommunicationRepository operations,
    IUnitOfWork uow,
    IAuditLogService audit,
    DeliveryOptions limits,
    IEnumerable<ICommunicationWorkbook> generators,
    ICommunicationSnapshotStorage? storage = null)
{
    private const string SendAuditAction = "communication.send";
    private const string ResendAuditAction = "communication.resend";

    public async Task<CommunicationCapabilitiesDto> CapabilitiesAsync(BusinessObjectRef target, CancellationToken ct)
    {
        var actor = await access.CurrentAsync(ct);
        var options = new List<ScenarioDto>();
        var historyAllowed = actor.Has(NgbSystemPermissions.CommunicationsView)
            && actor.Has(CommunicationAccess.Key(target, NgbPermissionActions.ViewCommunications));
        var definitions = templates.Definitions
            .Where(x => x.TypeCode == target.TypeCode && x.Kind == target.Kind)
            .ToArray();
        var canSend = definitions.Length > 0
            && actor.Has(CommunicationAccess.Key(target, NgbPermissionActions.SendCommunication));

        if (historyAllowed && !canSend)
        {
            await access.RequireHistoryObjectAsync(target, actor, ct);

            // A retired scenario can still have deliveries visible to this reader.
            if (definitions.Length == 0)
                historyAllowed = await records.HasVisibleHistoryAsync(CommunicationAccess.Scope(actor), target, ct);
        }

        if (canSend && await access.VersionAsync(target, false, ct) is not null)
        {
            foreach (var definition in definitions)
            {
                var provider = providers.Find(definition.Channel);
                if (provider is null)
                    continue;

                var channel = templates.Get(definition.Code).Channel;
                var custom = !channel.PrivateDestination && definition.AllowCustomRecipient
                    && actor.Has(CommunicationAccess.Key(target, NgbPermissionActions.SendCommunicationToCustomRecipient));
                var workbook = provider.AllowsAttachments && storage is not null && generators.Any(x => x.Code == definition.Code)
                    && CommunicationAccess.CanReadFiles(actor, target, definition);

                if (definition.ReportCode is not null && !workbook)
                    continue;

                options.Add(new ScenarioDto(
                    definition.Code,
                    definition.Label,
                    definition.Channel.ToString(),
                    custom,
                    workbook,
                    definition.RequiresPeriod)
                {
                    ChannelLabel = provider.ChannelLabel ?? definition.Channel.ToDisplay(),
                    SubjectLabel = channel.SubjectLabel,
                    AddressInputType = channel.AddressInputType,
                    AllowsAttachments = provider.AllowsAttachments,
                    GeneratedFileRequired = definition.ReportCode is not null
                });
            }
        }

        return new CommunicationCapabilitiesDto(
            options,
            historyAllowed,
            await access.CanAttachAsync(actor, ct),
            limits.MaxAttachments,
            limits.MaxAttachmentsSizeBytes);
    }

    public async Task<PreparedCommunicationDto> PrepareAsync(PrepareCommunicationDto request, CancellationToken ct)
    {
        var actor = await access.CurrentAsync(ct);
        var context = await preparation.ResolveAsync(actor, request, null, ct);

        return CommunicationPreparation.Prepare(request, context);
    }

    public async Task<(CommunicationPreviewDto Preview, IReadOnlyList<CommunicationBinding> Files)> PreviewAsync(
        PreviewCommunicationDto? request,
        Guid? original,
        CancellationToken ct)
    {
        var actor = await access.CurrentAsync(ct);
        var prepared = await BuildAsync(actor, request, original, null, ct);

        var preview = prepared.Preview;
        if (prepared.Context.Template.Channel.PrivateDestination)
        {
            // The confirmation binds the resolved destinations. Only names go to the browser.
            preview = preview with
            {
                Recipients = preview.Recipients.Select(x => x with { Address = string.Empty }).ToArray(),
                PreviousAddress = null,
                PreviousSender = null
            };
        }

        return (preview, prepared.Files);
    }

    public async Task<(CommunicationQueuedDto? Receipt, PendingSend? Pending)> PrepareSendAsync(
        Confirmation command,
        CancellationToken ct)
    {
        var (request, original, requestId, confirmation) = command;
        if (requestId == Guid.Empty
            || confirmation is not { Length: CommunicationQueue.DigestHexLength }
            || (request is null && original is null))
        {
            throw new NgbArgumentInvalidException(nameof(requestId), "A valid confirmation is required.");
        }

        var actor = await access.CurrentAsync(ct);
        var actorKey = CommunicationAccess.Actor(actor);
        var key = requestId.ToString("N");
        var fingerprint = CommunicationQueue.Digest(new { request, original, confirmation });
        var existing = await uow.ExecuteInUowTransactionAsync(token =>
            operations.FindAsync(actorKey, CommunicationSource.BusinessObject, key, token), ct);

        if (existing is not null)
        {
            if (existing.Fingerprint != fingerprint)
                throw new CommunicationConflictException();

            var target = request?.Scenario.Target
                ?? (await history.FindAsync(original!.Value, actor, ct)).Target
                ?? throw new CommunicationNotFoundException();

            if (original.HasValue)
                CommunicationAccess.Require(actor, NgbSystemPermissions.CommunicationsResend);

            CommunicationAccess.Require(actor, CommunicationAccess.Key(target, NgbPermissionActions.SendCommunication));
            await access.VersionAsync(target, false, ct);

            return (Receipt(existing), null);
        }

        var checkedPreview = await BuildAsync(actor, request, original, null, ct);

        var pending = new PendingSend(
            command,
            actorKey,
            actor.UserId,
            actor.AccessVersion,
            actor.IsBootstrapAdmin,
            fingerprint,
            checkedPreview.Scenario.Target,
            checkedPreview.Context.Version,
            checkedPreview.Preview.Confirmation,
            checkedPreview.Files);

        if (pending.Files.Count > 0)
            return (null, pending);

        return (await CommitAsync(pending, actor, ct), null);
    }

    public async Task<CommunicationQueuedDto> CompleteSendAsync(PendingSend pending, CancellationToken ct)
    {
        var actor = await access.CurrentAsync(ct);
        if (CommunicationAccess.Actor(actor) != pending.ActorKey || actor.IsBootstrapAdmin != pending.BootstrapAdmin)
            throw new NgbPermissionDeniedException(NgbSystemPermissions.CommunicationsView);

        CommunicationAccess.Require(actor, CommunicationAccess.Key(pending.Target, NgbPermissionActions.SendCommunication));
        if (pending.Command.Original.HasValue)
            CommunicationAccess.Require(actor, NgbSystemPermissions.CommunicationsResend);

        return await CommitAsync(pending, actor, ct);
    }

    private async Task<CommunicationQueuedDto> CommitAsync(
        PendingSend pending,
        PermissionSnapshot actor,
        CancellationToken ct)
    {
        var (request, original, requestId, confirmation) = pending.Command;
        if (confirmation != pending.ExpectedConfirmation)
            throw new CommunicationConflictException();

        var actorKey = pending.ActorKey;
        var key = requestId.ToString("N");
        var fingerprint = pending.Fingerprint;
        var target = pending.Target;

        return await uow.ExecuteInUowTransactionAsync(async token =>
        {
            var version = await access.VersionAsync(target, true, token);
            var prior = await operations.FindAsync(actorKey, CommunicationSource.BusinessObject, key, token);
            if (prior is not null)
                return prior.Fingerprint == fingerprint ? Receipt(prior) : throw new CommunicationConflictException();

            if (actor.UserId != pending.UserId || actor.AccessVersion != pending.AccessVersion)
                throw new NgbPermissionDeniedException(CommunicationAccess.Key(target, NgbPermissionActions.SendCommunication));

            if (version != pending.Version)
                throw new CommunicationConflictException();

            var locked = new LockedCommunicationSource(target, version.Value);
            var confirmed = await BuildAsync(actor, request, original, locked, token);
            if (confirmation != confirmed.Preview.Confirmation)
                throw new CommunicationConflictException();

            if ((actor.UserId is null && !actor.IsBootstrapAdmin)
                || !await operations.LockActorAsync(actor.AuthSubject!, pending.UserId, pending.AccessVersion, token))
            {
                throw new NgbPermissionDeniedException(CommunicationAccess.Key(target, NgbPermissionActions.SendCommunication));
            }

            var context = confirmed.Context;
            var targets = confirmed.Preview.Recipients
                .Select(x => new CommunicationTarget(
                    x.RecipientId.HasValue ? RecipientKind.Related : RecipientKind.Manual,
                    x.RecipientId,
                    x.RecipientId?.ToString("N") ?? x.Address.ToLowerInvariant(),
                    x.Address,
                    x.Name,
                    new CommunicationContent(
                        confirmed.Scenario.Definition,
                        confirmed.TemplateCode,
                        confirmed.TemplateVersion,
                        x.Subject,
                        x.Message,
                        x.Html)))
                .ToArray();

            var command = new CommunicationCommand(
                CommunicationSource.BusinessObject,
                confirmed.Scenario.Definition,
                actorKey,
                key,
                context.Provider.Channel,
                targets,
                actor.UserId,
                Object: target,
                Version: context.Version,
                ResendOf: original,
                Fingerprint: fingerprint);

            var result = await queue.EnqueueAsync(command, token, async (operation, messages, inner) =>
            {
                await records.BindAsync(operation, messages.Select(x => x.Id).ToArray(), confirmed.Files, inner);

                await audit.WriteAsync(
                    ContentAudit.ParentKind(target),
                    target.Id,
                    original.HasValue ? ResendAuditAction : SendAuditAction,
                    metadata: new
                    {
                        OperationId = operation.Id,
                        operation.ResendOf,
                        command.Channel,
                        confirmed.Scenario.Definition,
                        Recipients = targets.Length,
                        Attachments = confirmed.Files.Count
                    },
                    correlationId: operation.CorrelationId,
                    ct: inner);
            });

            return Receipt(result);
        }, ct);
    }

    private async Task<Prepared> BuildAsync(
        PermissionSnapshot actor,
        PreviewCommunicationDto? request,
        Guid? original,
        LockedCommunicationSource? locked,
        CancellationToken ct)
    {
        using var measure = CommunicationDiagnostics.Measure("preview");
        ScenarioContext context;
        PrepareCommunicationDto scenario;
        IReadOnlyList<CommunicationBinding> selected;
        IReadOnlyList<PreviewRecipientDto> recipients;
        string? previousAddress = null;
        string? previousSender = null;
        string templateVersion;
        string templateCode;
        if (original is { } id)
        {
            CommunicationAccess.Require(actor, NgbSystemPermissions.CommunicationsResend);
            var row = await history.FindAsync(id, actor, ct);
            if (row.Source != (short)CommunicationSource.BusinessObject
                || row.Target is not { } target
                || !((DeliveryStatus)row.Status).IsTerminal())
            {
                throw new CommunicationConflictException();
            }

            scenario = new PrepareCommunicationDto(target, row.Definition);
            context = await preparation.ResolveAsync(actor, scenario, locked, ct);
            if ((short)context.Provider.Channel != row.Channel)
                throw new CommunicationConflictException();

            var edit = new RecipientEditDto(row.RecipientId, row.Recipient, row.Address, row.Subject, row.Body!);
            var (name, address) = CommunicationPreparation.Destination(context, edit);
            recipients = [new PreviewRecipientDto(row.RecipientId, name, address, row.Subject, row.Body!, row.Html)];
            previousAddress = row.Address;
            previousSender = row.Sender;
            templateVersion = row.TemplateVersion;
            templateCode = row.Template;

            selected = await records.FilesAsync(row.CommunicationId, locked is not null, ct);
            if (selected.Count != row.Attachments || (selected.Count > 0 && !context.Provider.AllowsAttachments))
                throw new CommunicationConflictException();

            if (selected.Any(x => x.AttachmentId.HasValue) && !await access.CanAttachAsync(actor, ct))
                throw new NgbPermissionDeniedException(NgbSystemPermissions.AttachmentsRead);

            if (selected.Any(x => x.SnapshotId.HasValue))
                files.RequireGenerated(actor, target, row.Definition);

            files.Validate(selected);
        }
        else
        {
            scenario = request!.Scenario;
            context = await preparation.ResolveAsync(actor, scenario, locked, ct);
            recipients = CommunicationPreparation.Recipients(request, context);
            selected = await files.ResolveAsync(actor, request, context, locked is not null, ct);
            templateVersion = context.Template.Version;
            templateCode = context.Template.Definition.Code;
        }

        var confirmation = CommunicationQueue.Digest(new
        {
            context.Fingerprint,
            original,
            recipients,
            selected,
            templateCode,
            templateVersion
        });

        var preview = new CommunicationPreviewDto(
            confirmation,
            recipients,
            selected.Select(CommunicationHistory.Describe).ToArray(),
            previousAddress,
            previousSender);

        return new Prepared(scenario, context, preview, selected, templateCode, templateVersion);
    }

    private static CommunicationQueuedDto Receipt(CommunicationReceipt receipt)
        => new(receipt.Id, receipt.DeliveryIds, nameof(DeliveryStatus.Queued));

    internal sealed record Confirmation(
        PreviewCommunicationDto? Request,
        Guid? Original,
        Guid RequestId,
        string ConfirmationToken);

    internal sealed record PendingSend(
        Confirmation Command,
        string ActorKey,
        Guid? UserId,
        long AccessVersion,
        bool BootstrapAdmin,
        string Fingerprint,
        BusinessObjectRef Target,
        long Version,
        string ExpectedConfirmation,
        IReadOnlyList<CommunicationBinding> Files);

    private sealed record Prepared(
        PrepareCommunicationDto Scenario,
        ScenarioContext Context,
        CommunicationPreviewDto Preview,
        IReadOnlyList<CommunicationBinding> Files,
        string TemplateCode,
        string TemplateVersion);
}
