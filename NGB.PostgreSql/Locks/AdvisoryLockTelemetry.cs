using System.Collections.Frozen;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;

namespace NGB.PostgreSql.Locks;

internal static class AdvisoryLockTelemetry
{
    private static readonly Meter Meter = new(NgbTrace.SourceName, NgbTrace.Version);
    private static readonly Counter<long> Retries = Meter.CreateCounter<long>(DiagnosticInstruments.LockRetries);

    private static readonly FrozenDictionary<int, string> Categories = new Dictionary<int, string>
    {
        [AdvisoryLockNamespaces.Document] = "document",
        [AdvisoryLockNamespaces.Catalog] = "catalog",
        [AdvisoryLockNamespaces.Period] = "period",
        [AdvisoryLockNamespaces.AccountingHistory] = "accounting_history",
        [AdvisoryLockNamespaces.OperationalRegisterPeriod] = "operational_register_period",
        [AdvisoryLockNamespaces.OperationalRegister] = "operational_register",
        [AdvisoryLockNamespaces.OperationalRegisterFinalization] = "operational_register_finalization"
    }.ToFrozenDictionary();

    // Static delegates keep lock keys in the acquisition code and out of telemetry.
    internal static async Task MeasureAsync<TState>(
        string operation,
        int lockNamespace,
        TState state,
        Func<TState, CancellationToken, Task> acquire,
        CancellationToken ct)
    {
        using var scope = NgbTrace.Begin(operation);
        var started = Stopwatch.GetTimestamp();
        var outcome = DiagnosticOutcomes.Error;
        try
        {
            await acquire(state, ct);
            outcome = DiagnosticOutcomes.Acquired;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            outcome = DiagnosticOutcomes.Cancelled;
            throw;
        }
        catch (Exception error) when (error is NgbTimeoutException or TimeoutException or OperationCanceledException)
        {
            outcome = DiagnosticOutcomes.Timeout;
            throw;
        }
        finally
        {
            var category = Categories.GetValueOrDefault(lockNamespace, DiagnosticValues.UnknownCode);
            scope.Span?.SetTag(DiagnosticAttributes.LockCategory, category);
            scope.Span?.SetTag(DiagnosticAttributes.Outcome, outcome);

            if (outcome is DiagnosticOutcomes.Timeout or DiagnosticOutcomes.Error)
                scope.Span?.SetStatus(ActivityStatusCode.Error);

            NgbTrace.Duration.TryRecord(
                Stopwatch.GetElapsedTime(started).TotalSeconds,
                new KeyValuePair<string, object?>(DiagnosticAttributes.OperationCode, operation),
                new KeyValuePair<string, object?>(DiagnosticAttributes.LockCategory, category),
                new KeyValuePair<string, object?>(DiagnosticAttributes.Outcome, outcome));
        }
    }

    internal static void Retry(string operation, int lockNamespace)
        => Retries.TryAdd(
            1,
            new KeyValuePair<string, object?>(DiagnosticAttributes.OperationCode, operation),
            new KeyValuePair<string, object?>(
                DiagnosticAttributes.LockCategory,
                Categories.GetValueOrDefault(lockNamespace, DiagnosticValues.UnknownCode)));
}
