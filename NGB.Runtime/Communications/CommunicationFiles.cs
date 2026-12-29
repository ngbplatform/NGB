using System.Security.Cryptography;
using System.Text.Json;
using NGB.Attachments;
using NGB.Communications.Configuration;
using NGB.Communications.Destinations;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Core.Security;
using NGB.Persistence.Attachments;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.Security;
using NGB.Runtime.UnitOfWork;
using NGB.Tools.Exceptions;

namespace NGB.Runtime.Communications;

internal sealed class CommunicationFiles(
    CommunicationAccess access,
    CommunicationPreparation preparation,
    CommunicationHistory history,
    CommunicationTemplates templates,
    ICommunicationHistoryRepository repository,
    IAttachmentRepository attachments,
    IUnitOfWork uow,
    IEnumerable<ICommunicationWorkbook> workbooks,
    DeliveryOptions limits,
    TimeProvider clock)
{
    private const int MaxFileNameLength = 255;
    private const string SnapshotPrefix = "snapshots/";
    private const string Spreadsheet = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    public async Task<CommunicationBinding> RegisterAsync(
        PrepareCommunicationDto request,
        Stream stream,
        bool storageAvailable,
        CancellationToken ct)
    {
        var actor = await access.CurrentAsync(ct);
        var context = await preparation.ResolveAsync(actor, request, null, ct);
        RequireGenerated(actor, request.Target, request.Definition);

        var generator = workbooks.SingleOrDefault(x => x.Code == request.Definition);
        if (generator is null || !storageAvailable || !context.Provider.AllowsAttachments)
            throw Invalid();

        var fileName = await generator.GenerateAsync(request, stream, ct);
        if (!stream.CanSeek || stream.Length == 0 || stream.Length > limits.MaxAttachmentsSizeBytes)
            throw Invalid();

        stream.Position = 0;
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct));
        stream.Position = 0;
        var id = Guid.CreateVersion7();

        var file = new CommunicationBinding(
            id,
            null,
            id,
            $"{SnapshotPrefix}{id:N}",
            fileName,
            Spreadsheet,
            stream.Length,
            JsonSerializer.Serialize(new FileBinding(request, context.Version)),
            hash);

        Validate([file]);

        await uow.ExecuteInUowTransactionAsync(
            token => repository.RegisterAsync(
                file, request.Target,
                CommunicationAccess.Actor(actor),
                clock.GetUtcNow().UtcDateTime,
                token),
            ct);

        return file;
    }

    public async Task<CommunicationFileDto> MarkReadyAsync(CommunicationBinding file, CancellationToken ct)
    {
        await uow.ExecuteInUowTransactionAsync(token =>
            repository.MarkReadyAsync(
                file.Id,
                clock.GetUtcNow().UtcDateTime,
                token),
            ct);

        return CommunicationHistory.Describe(file);
    }

    public async Task<IReadOnlyList<CommunicationBinding>> ResolveAsync(
        PermissionSnapshot actor,
        PreviewCommunicationDto request,
        ScenarioContext context,
        bool locked,
        CancellationToken ct)
    {
        var target = request.Scenario.Target;
        var selected = new List<CommunicationBinding>();

        if (request.Attachments is null
            || request.Attachments.Count > limits.MaxAttachments
            || request.Attachments.Count != request.Attachments.Distinct().Count())
        {
            throw Invalid();
        }

        if (request.Attachments.Count > 0)
        {
            if (!await access.CanAttachAsync(actor, ct))
                throw new NgbPermissionDeniedException(NgbSystemPermissions.AttachmentsRead);

            var rows = await attachments.GetByIdsAsync(target, request.Attachments, locked, ct);

            foreach (var id in request.Attachments.Order())
            {
                if (!rows.TryGetValue(id, out var row)
                    || row.Id != id
                    || row.Target != target
                    || row.Status != AttachmentStatus.Ready
                    || row.StorageDeletedAtUtc.HasValue)
                {
                    throw Invalid();
                }

                selected.Add(new CommunicationBinding(
                    row.Id,
                    row.Id,
                    null,
                    row.StorageObjectKey,
                    row.FileName,
                    row.ContentType,
                    row.SizeBytes,
                    request.Scenario.Definition,
                    null));
            }
        }

        if (request.GeneratedFileId is { } generated)
        {
            RequireGenerated(actor, target, request.Scenario.Definition);
            var stored = await repository.FileAsync(generated, locked, ct);

            if (stored is null
                || (CommunicationFileState)stored.State != CommunicationFileState.Ready
                || stored.Target != target
                || stored.OwnerKey != CommunicationAccess.Actor(actor)
                || stored.File.SnapshotId != generated
                || stored.File.Binding != JsonSerializer.Serialize(new FileBinding(request.Scenario, context.Version)))
            {
                throw new CommunicationConflictException();
            }

            selected.Add(stored.File);
        }

        if (selected.Count > 0 && !context.Provider.AllowsAttachments)
            throw Invalid();

        Validate(selected);

        return selected;
    }

    public async Task<CommunicationBinding> ResolveDownloadAsync(Guid id, CancellationToken ct)
    {
        var actor = await access.CurrentAsync(ct);
        var row = await repository.FileAsync(id, false, ct)
            ?? throw new CommunicationNotFoundException();

        var state = (CommunicationFileState)row.State;
        if (state == CommunicationFileState.Bound && row.DeliveryId is { } delivery)
            await history.FindAsync(delivery, actor, ct);
        else if (state != CommunicationFileState.Ready || row.OwnerKey != CommunicationAccess.Actor(actor))
            throw new CommunicationNotFoundException();

        if (row.File.SnapshotId.HasValue)
        {
            var binding = JsonSerializer.Deserialize<FileBinding>(row.File.Binding) ?? throw Invalid();
            if (state == CommunicationFileState.Ready)
            {
                var context = await preparation.ResolveAsync(actor, binding.Request, null, ct);
                if (binding.Version != context.Version)
                    throw new CommunicationConflictException();
            }

            RequireGenerated(actor, row.Target, binding.Request.Definition);
        }
        else if (!await access.CanAttachAsync(actor, ct))
        {
            throw new NgbPermissionDeniedException(NgbSystemPermissions.AttachmentsRead);
        }

        return row.File;
    }

    public void RequireGenerated(PermissionSnapshot actor, BusinessObjectRef target, string definition)
    {
        if (!CommunicationAccess.CanReadFiles(actor, target, templates.Get(definition).Definition))
            throw new NgbPermissionDeniedException(CommunicationAccess.Key(target, NgbPermissionActions.Print));
    }

    public void Validate(IReadOnlyList<CommunicationBinding> files)
    {
        long remaining = limits.MaxAttachmentsSizeBytes;
        if (files.Count > limits.MaxAttachments)
            throw Invalid();

        foreach (var file in files)
        {
            if (file.SizeBytes < 0
                || file.SizeBytes > remaining
                || !CommunicationAddress.IsHeader(file.FileName)
                || file.FileName.IndexOfAny(['/', '\\']) >= 0
                || file.FileName.Length is < 1 or > MaxFileNameLength
                || !CommunicationAddress.IsHeader(file.ContentType))
            {
                throw Invalid();
            }

            remaining -= file.SizeBytes;
        }
    }

    internal static NgbArgumentInvalidException Invalid()
        => new("files", "Invalid or unavailable communication attachment.");

    private sealed record FileBinding(PrepareCommunicationDto Request, long Version);
}

internal static class SnapshotIntegrity
{
    public static async Task<bool> MatchesAsync(Stream stream, long size, string? version, CancellationToken ct)
    {
        if (!stream.CanSeek || stream.Length != size)
            return false;

        stream.Position = 0;
        if (version is null)
            return true;

        var hash = await SHA256.HashDataAsync(stream, ct);
        stream.Position = 0;

        return Convert.ToHexStringLower(hash) == version;
    }
}
