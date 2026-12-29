using Dapper;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.UnitOfWork;

namespace NGB.PostgreSql.Communications;

internal sealed class PostgresCommunicationMaintenanceRepository(IUnitOfWork uow) : ICommunicationMaintenanceRepository
{
    private static readonly TimeSpan DeletionRetryDelay = TimeSpan.FromMinutes(10);

    // Keep state predicates literal so PostgreSQL can match partial indexes with generic plans.
    private static readonly string ClaimFilesSql = $"""
        WITH candidates AS (
            SELECT id FROM platform_communication_attachments
            WHERE state <> {(short)CommunicationFileState.Bound}
              AND ((state IN ({(short)CommunicationFileState.Uploading}, {(short)CommunicationFileState.Ready})
                    AND updated_at_utc < @Cutoff)
                   OR (state = {(short)CommunicationFileState.PendingDeletion} AND updated_at_utc <= @RetryBefore))
            ORDER BY updated_at_utc, id
            LIMIT @Count
            FOR UPDATE SKIP LOCKED
        )
        UPDATE platform_communication_attachments a
        SET state = {(short)CommunicationFileState.PendingDeletion}, updated_at_utc = @Now
        FROM candidates c
        WHERE a.id = c.id
        RETURNING a.id, a.storage_key AS "StorageKey", NOT EXISTS (
            SELECT 1 FROM platform_communication_attachments live
            WHERE live.snapshot_id = a.snapshot_id AND live.id <> a.id
              AND live.state = {(short)CommunicationFileState.Bound}
        ) AS "DeleteObject";
        """;

    public async Task<int> PruneAsync(DateTime cutoff, DateTime now, int count, CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);
        const string candidates = """
            SELECT m.id, m.operation_id AS "OperationId"
            FROM platform_communication_deliveries d
            JOIN platform_communications m ON m.id = d.communication_id
            JOIN platform_communication_operations o ON o.id = m.operation_id
            WHERE d.status >= 4 AND d.completed_at_utc < @Cutoff
              AND NOT EXISTS (
                  SELECT 1 FROM platform_communication_deliveries other
                  WHERE other.communication_id = m.id AND (other.status < 4 OR other.completed_at_utc >= @Cutoff)
              )
              AND d.id = (SELECT first.id FROM platform_communication_deliveries first
                          WHERE first.communication_id = m.id ORDER BY first.id LIMIT 1)
            ORDER BY d.completed_at_utc, d.communication_id
            LIMIT @Count
            FOR UPDATE OF m, o SKIP LOCKED;
            """;

        var batch = (await uow.Connection.QueryAsync<Candidate>(new CommandDefinition(candidates,
            new { Cutoff = cutoff, Count = count }, uow.Transaction, cancellationToken: ct))).AsList();
        if (batch.Count == 0)
            return 0;

        const string sql = """
            DELETE FROM platform_communication_attachments
            WHERE communication_id = ANY(@Messages) AND attachment_id IS NOT NULL;

            UPDATE platform_communication_attachments
            SET communication_id = NULL, state = @PendingDeletion, updated_at_utc = @Now
            WHERE communication_id = ANY(@Messages) AND snapshot_id IS NOT NULL;

            DELETE FROM platform_communications WHERE id = ANY(@Messages);

            DELETE FROM platform_communication_operations o
            WHERE o.id = ANY(@Operations)
              AND NOT EXISTS (SELECT 1 FROM platform_communications m WHERE m.operation_id = o.id);
            """;

        var args = new
        {
            PendingDeletion = (short)CommunicationFileState.PendingDeletion,
            Messages = batch.Select(x => x.Id).ToArray(),
            Operations = batch.Select(x => x.OperationId).Distinct().ToArray(),
            Now = now
        };

        await uow.Connection.ExecuteAsync(new CommandDefinition(sql, args, uow.Transaction, cancellationToken: ct));

        return batch.Count;
    }

    public async Task<IReadOnlyList<SnapshotDeletion>> ClaimFilesAsync(
        DateTime cutoff,
        DateTime now,
        int count,
        CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        var args = new
        {
            Cutoff = cutoff,
            Now = now,
            RetryBefore = now - DeletionRetryDelay,
            Count = count
        };

        return (await uow.Connection.QueryAsync<SnapshotDeletion>(new CommandDefinition(
                ClaimFilesSql,
                args,
                uow.Transaction,
                cancellationToken: ct)))
            .AsList();
    }

    public async Task ConfirmAsync(IReadOnlyList<Guid> ids, CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = "DELETE FROM platform_communication_attachments WHERE id = ANY(@Ids) AND state = @PendingDeletion;";

        await uow.Connection.ExecuteAsync(new CommandDefinition(
            sql,
            new
            {
                Ids = ids.ToArray(),
                PendingDeletion = (short)CommunicationFileState.PendingDeletion
            },
            uow.Transaction,
            cancellationToken: ct));
    }

    private sealed record Candidate(Guid Id, Guid OperationId);
}
