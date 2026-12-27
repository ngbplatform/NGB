using System.Data.Common;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;

namespace NGB.Tools.Diagnostics;

/// <summary>
/// Writers may share an outer transaction. Record pending quantities by the
/// concrete transaction object so independent scopes and retries cannot mix.
/// </summary>
internal static class TransactionEffects
{
    private static readonly ConditionalWeakTable<DbTransaction, Pending> Transactions = new();
    private static readonly Meter Meter = new(NgbTrace.SourceName, NgbTrace.Version);
    private static readonly Counter<long> Committed = Meter.CreateCounter<long>(DiagnosticInstruments.TransactionEffects);

    internal static bool Enabled => Committed.Enabled;

    internal static void Accounting(DbTransaction? transaction, int entries, int turnovers)
    {
        if (transaction is null || !Enabled)
            return;

        var pending = Transactions.GetOrCreateValue(transaction);
        Interlocked.Add(ref pending.Entries, entries);
        Interlocked.Add(ref pending.Turnovers, turnovers);
    }

    internal static void RegisterWrite(DbTransaction? transaction, bool operational, int count = 1)
    {
        if (transaction is null || !Enabled)
            return;

        var pending = Transactions.GetOrCreateValue(transaction);
        if (operational)
            Interlocked.Add(ref pending.OperationalWrites, count);
        else
            Interlocked.Add(ref pending.ReferenceWrites, count);
    }

    internal static void Finish(DbTransaction transaction, bool committed)
    {
        if (!Transactions.Remove(transaction, out var pending) || !committed)
            return;

        Record("accounting.entry", pending.Entries);
        Record("accounting.turnover", pending.Turnovers);
        Record("operational_register.write", pending.OperationalWrites);
        Record("reference_register.write", pending.ReferenceWrites);
    }

    private static void Record(string effect, long count)
    {
        if (count > 0)
            Committed.TryAdd(count, new KeyValuePair<string, object?>(DiagnosticMetricTags.Effect, effect));
    }

    private sealed class Pending
    {
        internal long Entries;
        internal long Turnovers;
        internal long OperationalWrites;
        internal long ReferenceWrites;
    }
}
