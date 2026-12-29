using System.Net.Mime;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NGB.Api.Features;
using NGB.Api.Reporting;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Core.Features;

namespace NGB.Api.Controllers;

[Authorize, ApiController, Route("api/communications")]
[NgbFeature(NgbFeatures.Communications)]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CommunicationsController(
    ICommunicationService communications,
    ICommunicationHistory history,
    ICommunicationFiles files)
    : ControllerBase
{
    private const int MaxCommandBytes = 16 * 1024;
    private const int MaxMessageRequestBytes = 1024 * 1024;

    [HttpGet("capabilities")]
    public Task<CommunicationCapabilitiesDto> Capabilities(
        [FromQuery] BusinessObjectKind kind,
        [FromQuery] string typeCode,
        [FromQuery] Guid objectId,
        CancellationToken ct)
        => communications.CapabilitiesAsync(new(kind, typeCode, objectId), ct);

    [HttpPost("prepare"), RequestSizeLimit(MaxCommandBytes)]
    public Task<PreparedCommunicationDto> Prepare(PrepareCommunicationDto request, CancellationToken ct)
        => communications.PrepareAsync(request, ct);

    [HttpPost("preview"), RequestSizeLimit(MaxMessageRequestBytes)]
    public Task<CommunicationPreviewDto> Preview(PreviewCommunicationDto request, CancellationToken ct)
        => communications.PreviewAsync(request, ct);

    [HttpPost("send"), RequestSizeLimit(MaxMessageRequestBytes)]
    public async Task<IActionResult> Send(ConfirmCommunicationDto request, CancellationToken ct)
        => Accepted(await communications.SendAsync(request, ct));

    [HttpPost("history/search"), RequestSizeLimit(MaxCommandBytes)]
    public Task<CommunicationHistoryDto> Search(HistorySearchDto request, CancellationToken ct)
        => history.SearchAsync(request, ct);

    [HttpGet("deliveries/{id:guid}")]
    public Task<DeliveryDetailsDto> Details(Guid id, CancellationToken ct)
        => history.DetailsAsync(id, ct);

    [HttpPost("deliveries/{id:guid}/resend-preview")]
    public Task<CommunicationPreviewDto> ResendPreview(Guid id, CancellationToken ct)
        => communications.ResendPreviewAsync(id, ct);

    [HttpPost("deliveries/{id:guid}/resend"), RequestSizeLimit(MaxCommandBytes)]
    public async Task<IActionResult> Resend(Guid id, ResendCommunicationDto request, CancellationToken ct)
        => Accepted(await communications.ResendAsync(id, request, ct));

    [HttpPost("attachments/generate"), RequestSizeLimit(MaxCommandBytes)]
    [ReportRequestBudget(download: true)]
    public Task<CommunicationFileDto> Generate(PrepareCommunicationDto request, CancellationToken ct)
        => files.GenerateAsync(request, ct);

    [HttpGet("attachments/{id:guid}/download")]
    [HttpPost("attachments/{id:guid}/download")]
    public async Task<IActionResult> Download(Guid id, CancellationToken ct)
    {
        var download = await files.DownloadAsync(id, ct);
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(download.Content, MediaTypeNames.Application.Octet, download.File.Name);
    }
}
