using Dapper;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.Outbox;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.UnitOfWork;
using NGB.Tools.Exceptions;

namespace NGB.PostgreSql.Communications;

internal sealed class PostgresDeliveryRepository(IUnitOfWork uow, IOutboxEventRepository outbox) : IDeliveryRepository
{
    internal static readonly TimeSpan Lease = TimeSpan.FromMinutes(30);

    private static readonly string FilesSql = $"""
        SELECT communication_id AS "MessageId", storage_key AS "StorageKey", snapshot_id IS NOT NULL AS "Generated",
               file_name AS "FileName", content_type AS "ContentType", size_bytes AS "SizeBytes",
               version_tag AS "VersionTag"
        FROM platform_communication_attachments
        WHERE communication_id = ANY(@Ids) AND state = {(short)CommunicationFileState.Bound}
        ORDER BY id;
        """;

    public async Task<IReadOnlyList<DeliveryClaim>> ClaimAsync(
        CommunicationProvider provider,
        string consumer,
        int count,
        DateTime now,
        CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            -- A previous sender's uncertain handoff still needs recovery. Take expired leases
            -- first and use only the remaining capacity for the indexed sender partition.
            WITH expired AS (
                SELECT s.event_id, s.consumer_code
                FROM platform_outbox_consumer_state s
                LEFT JOIN platform_communication_deliveries d ON d.event_id = s.event_id
                LEFT JOIN platform_communications m ON m.id = d.communication_id
                WHERE s.consumer_code = @Consumer AND s.status = 2 AND s.locked_at_utc < @Stale
                  AND (d.id IS NULL OR d.status >= 4 OR d.transmission_started OR m.channel <> @Channel
                       OR (d.provider_code = @Code AND m.sender_key = @SenderKey
                           AND (@AllowsAttachments OR NOT EXISTS (
                               SELECT 1 FROM platform_communication_attachments a WHERE a.communication_id = m.id
                           ))))
                ORDER BY s.locked_at_utc, s.event_id
                LIMIT @Count
                FOR UPDATE OF s SKIP LOCKED
            ), due AS (
                SELECT s.event_id, s.consumer_code
                FROM platform_outbox_consumer_state s
                WHERE s.status IN (1, 4) AND s.next_attempt_at_utc <= @Now
                  AND s.dispatch_partition IS NOT NULL
                  AND s.dispatch_partition = (SELECT sha256(convert_to(jsonb_build_array(@Consumer, @Code, @SenderKey)::text, 'UTF8')))
                  AND (@AllowsAttachments OR NOT EXISTS (
                      SELECT 1 FROM platform_communication_deliveries d
                      JOIN platform_communication_attachments a ON a.communication_id = d.communication_id
                      WHERE d.event_id = s.event_id
                  ))
                ORDER BY s.next_attempt_at_utc, s.event_id
                LIMIT (@Count - (SELECT count(*) FROM expired))
                FOR UPDATE OF s SKIP LOCKED
            ), candidates AS (
                SELECT event_id, consumer_code FROM expired
                UNION ALL
                SELECT event_id, consumer_code FROM due
            ), claimed AS (
                UPDATE platform_outbox_consumer_state s
                SET status = 2, locked_at_utc = @Now, attempt_count = s.attempt_count + 1, last_error = NULL
                FROM candidates c
                WHERE s.event_id = c.event_id AND s.consumer_code = c.consumer_code AND c.consumer_code = @Consumer
                RETURNING s.event_id, s.attempt_count
            ), owned AS (
                UPDATE platform_communication_deliveries d
                SET status = 2, claim_number = c.attempt_count
                FROM claimed c
                WHERE d.event_id = c.event_id AND d.status < 4
                RETURNING d.event_id
            )
            SELECT c.event_id AS "EventId", c.attempt_count AS "ClaimNumber", d.id,
                   d.communication_id AS "CommunicationId", d.attempt_count AS "AttemptCount",
                   d.preparation_failures AS "PreparationFailures", d.transmission_started AS "TransmissionStarted",
                   d.status >= 4 AS "Terminal", e.trace_parent AS "TraceParent",
                   (e.event_type = 'communications.dispatch' AND e.schema_version = 1
                    AND e.payload_json->>'deliveryId' = d.id::text AND m.channel = @Channel
                    AND (d.transmission_started OR (d.provider_code = @Code AND m.sender_key = @SenderKey))
                    AND o.event_id IS NOT NULL) AS "ValidEvent",
                   d.address, d.recipient_name AS "RecipientName", m.sender_key AS "SenderKey",
                   m.sender_name AS "SenderName", m.reply_to AS "ReplyTo", m.subject,
                   m.body_text AS "BodyText", m.body_html AS "BodyHtml", m.metadata::text AS "Metadata"
            FROM claimed c
            JOIN platform_outbox_events e ON e.event_id = c.event_id
            LEFT JOIN owned o ON o.event_id = c.event_id
            LEFT JOIN platform_communication_deliveries d ON d.event_id = c.event_id
            LEFT JOIN platform_communications m ON m.id = d.communication_id;
            """;

        var args = new
        {
            Consumer = consumer,
            Count = count,
            Now = now,
            Stale = now - Lease,
            Channel = (short)provider.Channel,
            provider.Code,
            provider.SenderKey,
            provider.AllowsAttachments
        };

        var claims = (await uow.Connection.QueryAsync<DeliveryClaim>(new CommandDefinition(
                sql,
                args,
                uow.Transaction,
                cancellationToken: ct)))
            .AsList();

        if (claims.Count == 0 || !provider.AllowsAttachments)
            return claims;

        var files = await uow.Connection.QueryAsync<FileRow>(new CommandDefinition(
            FilesSql,
            new
            {
                Ids = claims.Select(x => x.CommunicationId).Distinct().ToArray()
            },
            uow.Transaction,
            cancellationToken: ct));
        var byMessage = files.ToLookup(x => x.MessageId);

        foreach (var claim in claims)
        {
            claim.Files = byMessage[claim.CommunicationId]
                .Select(x => new DeliveryFile(x.StorageKey, x.Generated, x.FileName, x.ContentType, x.SizeBytes, x.VersionTag))
                .ToArray();
        }

        return claims;
    }

    public async Task<bool> BeginTransmissionAsync(
        DeliveryClaim claim,
        string consumer,
        DateTime now,
        CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            WITH owner AS (
                SELECT event_id FROM platform_outbox_consumer_state
                WHERE event_id = @EventId AND consumer_code = @Consumer AND status = 2
                  AND attempt_count = @ClaimNumber AND locked_at_utc >= @Stale
                FOR UPDATE
            )
            UPDATE platform_communication_deliveries d
            SET transmission_started = true, attempted_at_utc = @Now
            FROM owner o
            WHERE d.event_id = o.event_id AND d.id = @Id AND d.status = 2
              AND d.claim_number = @ClaimNumber AND NOT d.transmission_started;
            """;

        var args = new
        {
            claim.EventId,
            claim.Id,
            claim.ClaimNumber,
            Consumer = consumer,
            Now = now,
            Stale = now - Lease
        };

        return await uow.Connection.ExecuteAsync(new CommandDefinition(sql, args, uow.Transaction, cancellationToken: ct)) == 1;
    }

    public async Task<bool> FinishAsync(
        DeliveryClaim claim,
        string consumer,
        DeliveryResult result,
        DateTime now,
        CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string ownerSql = """
            SELECT locked_at_utc FROM platform_outbox_consumer_state
            WHERE event_id = @EventId AND consumer_code = @Consumer AND status = 2 AND attempt_count = @ClaimNumber
            FOR UPDATE;
            """;

        var owner = new { claim.EventId, claim.ClaimNumber, Consumer = consumer };
        var started = await uow.Connection.QuerySingleOrDefaultAsync<DateTime?>(new CommandDefinition(
            ownerSql,
            owner,
            uow.Transaction,
            cancellationToken: ct));

        if (started is null)
            return false;

        if (now < started.Value)
            now = started.Value;

        if (claim.Id is not null && !claim.Terminal)
        {
            const string sql = """
                UPDATE platform_communication_deliveries
                SET status = @Status, transmission_started = false, reason_code = @ReasonCode, provider_id = @ProviderId,
                    attempt_count = attempt_count + @Attempts, preparation_failures = preparation_failures + @Failures,
                    completed_at_utc = CASE WHEN @Terminal THEN greatest(@Now, created_at_utc) END
                WHERE id = @Id AND event_id = @EventId AND status = 2 AND claim_number = @ClaimNumber;
                """;

            var args = new
            {
                claim.Id,
                claim.EventId,
                claim.ClaimNumber,
                Status = (short)result.Status,
                Terminal = result.Status.IsTerminal(),
                Attempts = result.CountAttempt ? 1 : 0,
                Failures = result.PreparationFailure ? 1 : 0,
                result.ReasonCode,
                result.ProviderId,
                Now = now
            };

            if (await uow.Connection.ExecuteAsync(new CommandDefinition(sql, args, uow.Transaction, cancellationToken: ct)) != 1)
                throw new NgbInvariantViolationException("Delivery ownership changed during completion.");
        }

        if (result.Status == DeliveryStatus.Accepted)
        {
            await outbox.MarkCompletedAsync(claim.EventId, consumer, claim.ClaimNumber, now, ct);
        }
        else
        {
            await outbox.MarkFailedAsync(
                claim.EventId,
                consumer,
                claim.ClaimNumber,
                now,
                result.RetryAtUtc,
                result.ReasonCode,
                result.Status != DeliveryStatus.RetryScheduled,
                ct);
        }

        return true;
    }

    private sealed record FileRow(
        Guid MessageId,
        string StorageKey,
        bool Generated,
        string FileName,
        string ContentType,
        long SizeBytes,
        string? VersionTag);
}
