using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;

namespace NGB.Application.Abstractions.Services;

public interface ICommunicationService
{
    Task<CommunicationCapabilitiesDto> CapabilitiesAsync(BusinessObjectRef target, CancellationToken ct);
    Task<PreparedCommunicationDto> PrepareAsync(PrepareCommunicationDto request, CancellationToken ct);
    Task<CommunicationPreviewDto> PreviewAsync(PreviewCommunicationDto request, CancellationToken ct);
    Task<CommunicationQueuedDto> SendAsync(ConfirmCommunicationDto request, CancellationToken ct);
    Task<CommunicationPreviewDto> ResendPreviewAsync(Guid deliveryId, CancellationToken ct);
    Task<CommunicationQueuedDto> ResendAsync(Guid deliveryId, ResendCommunicationDto request, CancellationToken ct);
}

public interface ICommunicationHistory
{
    Task<CommunicationHistoryDto> SearchAsync(HistorySearchDto request, CancellationToken ct);
    Task<DeliveryDetailsDto> DetailsAsync(Guid id, CancellationToken ct);
}

public interface ICommunicationFiles
{
    Task<CommunicationFileDto> GenerateAsync(PrepareCommunicationDto request, CancellationToken ct);
    Task<(CommunicationFileDto File, Stream Content)> DownloadAsync(Guid id, CancellationToken ct);
}
