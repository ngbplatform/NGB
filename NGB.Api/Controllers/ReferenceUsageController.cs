using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NGB.Application.Abstractions.BusinessObjects;
using NGB.Contracts.BusinessObjects;

namespace NGB.Api.Controllers;

[Authorize, ApiController, Route("api/business-objects/where-used")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class ReferenceUsageController(IReferenceUsageService service) : ControllerBase
{
    [HttpGet]
    public Task<ReferenceUsagePage> Get(
        [FromQuery] BusinessObjectKind kind,
        [FromQuery] string typeCode,
        [FromQuery] Guid objectId,
        CancellationToken ct,
        [FromQuery] string? search = null,
        [FromQuery] int limit = ReferenceUsageLimits.DefaultPageSize,
        [FromQuery] string? cursor = null)
        => service.GetAsync(new(kind, typeCode, objectId), search, limit, cursor, ct);
}
