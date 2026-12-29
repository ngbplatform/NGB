using NGB.Application.Abstractions.Services;
using NGB.Communications.Configuration;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Tools.Diagnostics;

namespace NGB.Runtime.Communications;

internal sealed class CommunicationOperations(
    CommunicationPhase<CommunicationService> messages,
    CommunicationPhase<CommunicationFiles> files,
    CommunicationStorage storage,
    DeliveryOptions limits) : ICommunicationService, ICommunicationFiles
{
    public Task<CommunicationCapabilitiesDto> CapabilitiesAsync(BusinessObjectRef target, CancellationToken ct)
        => messages.Current.CapabilitiesAsync(target, ct);

    public Task<PreparedCommunicationDto> PrepareAsync(PrepareCommunicationDto request, CancellationToken ct)
        => messages.Current.PrepareAsync(request, ct);

    public Task<CommunicationPreviewDto> PreviewAsync(PreviewCommunicationDto request, CancellationToken ct)
        => PreviewAsync(request, null, ct);

    public Task<CommunicationPreviewDto> ResendPreviewAsync(Guid deliveryId, CancellationToken ct)
        => PreviewAsync(null, deliveryId, ct);

    private async Task<CommunicationPreviewDto> PreviewAsync(
        PreviewCommunicationDto? request,
        Guid? original,
        CancellationToken ct)
    {
        var prepared = await messages.RunAsync(
            service => service.PreviewAsync(request, original, ct),
            MayReadFiles(request));

        await storage.CheckAsync(prepared.Files, ct);

        return prepared.Preview;
    }

    public Task<CommunicationQueuedDto> SendAsync(ConfirmCommunicationDto request, CancellationToken ct)
        => ConfirmAsync(new(request.Request, null, request.RequestId, request.Confirmation), ct);

    public Task<CommunicationQueuedDto> ResendAsync(Guid deliveryId, ResendCommunicationDto request, CancellationToken ct)
        => ConfirmAsync(new(null, deliveryId, request.RequestId, request.Confirmation), ct);

    private async Task<CommunicationQueuedDto> ConfirmAsync(CommunicationService.Confirmation command, CancellationToken ct)
    {
        var (receipt, pending) = await messages.RunAsync(
            service => service.PrepareSendAsync(command, ct),
            MayReadFiles(command.Request));

        if (receipt is not null)
            return receipt;

        await storage.CheckAsync(pending!.Files, ct);

        return await messages.RunAsync(service => service.CompleteSendAsync(pending, ct));
    }

    // Resends resolve their attachments from the original delivery in the first scope.
    private static bool MayReadFiles(PreviewCommunicationDto? request)
        => request is null || request.GeneratedFileId.HasValue || request.Attachments is { Count: > 0 };

    public async Task<CommunicationFileDto> GenerateAsync(PrepareCommunicationDto request, CancellationToken ct)
    {
        using var measure = CommunicationDiagnostics.Measure("workbook");
        await using var stream = new BoundedWorkbookStream(limits.MaxAttachmentsSizeBytes);
        var file = await files.RunAsync(service => service.RegisterAsync(request, stream, storage.CanWrite, ct));

        await storage.WriteAsync(file, stream, ct);
        var result = await files.RunAsync(service => service.MarkReadyAsync(file, ct));
        CommunicationDiagnostics.WorkbookSize.Record(stream.Length);

        return result;
    }

    public async Task<(CommunicationFileDto File, Stream Content)> DownloadAsync(Guid id, CancellationToken ct)
    {
        var file = await files.RunAsync(service => service.ResolveDownloadAsync(id, ct));

        return (CommunicationHistory.Describe(file), await storage.OpenVerifiedAsync(file, ct));
    }
}
