using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NGB.Application.Abstractions.Services;
using NGB.Runtime.Observability;
using NGB.Tools.Diagnostics;

namespace NGB.Api.WorkCenter;

internal sealed class WorkCenterMetricsHostedService(
    IServiceScopeFactory scopes,
    WorkCenterOperationalMetrics metrics,
    TimeProvider clock,
    ILogger<WorkCenterMetricsHostedService> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                stoppingToken.ThrowIfCancellationRequested();
                if (metrics.IsDue)
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var reader = scope.ServiceProvider.GetService<IWorkCenterOperationalHealthReader>();
                    if (reader is null)
                        return;

                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    timeout.CancelAfter(WorkCenterMetricTiming.ReadTimeout);
                    await reader.ReadAsync(timeout.Token);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning(DiagnosticEvents.SnapshotFailure, error.GetType().Name);
            }

            await Task.Delay(WorkCenterMetricTiming.RefreshInterval, clock, stoppingToken);
        }
    }
}
