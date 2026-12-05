using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NGB.Application.Abstractions.Services;
using NGB.Contracts.Output;

namespace NGB.Api.Controllers;

[Authorize, ApiController, Route("api/documents/{documentType}/{id:guid}/print-preview")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class DocumentPrintController(IDocumentPrintService service) : ControllerBase
{
    [HttpGet]
    public Task<DocumentPrintPreview> Get(string documentType, Guid id, CancellationToken ct)
        => service.PrepareAsync(documentType, id, ct);
}
