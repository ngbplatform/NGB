using Microsoft.Extensions.Diagnostics.HealthChecks;
using NGB.Tools.Diagnostics;

namespace NGB.Hosting.AspNetCore.Health;

public abstract class BaseHttpExternalHealthCheck(
    IHttpClientFactory httpClientFactory,
    string url,
    string name,
    string? httpClientName = null)
    : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var httpClient = string.IsNullOrWhiteSpace(httpClientName)
                ? httpClientFactory.CreateClient()
                : httpClientFactory.CreateClient(httpClientName);

            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Options.Set(DiagnosticHealthProbe.RequestKey, true);
            using var response = await httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);
            if (response.IsSuccessStatusCode)
                return HealthCheckResult.Healthy($"{name} is reachable and responding.");

            return HealthCheckResult.Unhealthy($"{name} URL returned status code {response.StatusCode}.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy($"Error checking {name} URL: {ex.Message}");
        }
    }
}
