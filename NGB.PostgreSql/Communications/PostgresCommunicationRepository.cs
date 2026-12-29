using System.Text.Json;
using Dapper;
using NGB.Persistence.Communications;
using NGB.Persistence.Security;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.UnitOfWork;
using NGB.Tools.Exceptions;

namespace NGB.PostgreSql.Communications;

internal sealed class PostgresCommunicationRepository(IUnitOfWork uow, IUserAccessVersionRepository versions)
    : ICommunicationRepository, ICommunicationOutbox
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public async Task<CommunicationReceipt?> FindAsync(
        string actor,
        CommunicationSource source,
        string key,
        CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            SELECT o.id, o.fingerprint, ARRAY(
                SELECT d.id FROM platform_communications m
                JOIN platform_communication_deliveries d ON d.communication_id = m.id
                WHERE m.operation_id = o.id ORDER BY d.id
            ) AS "DeliveryIds"
            FROM platform_communication_operations o
            WHERE o.actor_key = @Actor AND o.source_kind = @Source AND o.request_key = @Key
            FOR SHARE OF o;
            """;

        var row = await uow.Connection.QuerySingleOrDefaultAsync<ReceiptRow>(new CommandDefinition(
            sql,
            new
            {
                Actor = actor,
                Source = (short)source,
                Key = key
            },
            uow.Transaction, 
            cancellationToken: ct));

        return row is null
            ? null
            : new CommunicationReceipt(row.Id, row.Fingerprint, row.DeliveryIds);
    }

    public async Task<bool> LockActorAsync(string subject, Guid? userId, long accessVersion, CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        // Lock in the same order as account changes. The audit write can update the user projection.
        const string sql = """
            WITH actor AS MATERIALIZED (
                SELECT user_id, is_active
                FROM platform_users
                WHERE auth_subject = @Subject
                FOR NO KEY UPDATE
            )
            SELECT actor.user_id AS "UserId", actor.is_active AS "IsActive",
                   (SELECT version FROM platform_user_access_versions
                    WHERE user_id = actor.user_id FOR SHARE) AS "AccessVersion"
            FROM actor;
            """;

        var row = await uow.Connection.QuerySingleOrDefaultAsync<ActorRow>(new CommandDefinition(
            sql,
            new { Subject = subject.Trim() },
            uow.Transaction,
            cancellationToken: ct));

        if (row is null)
            return userId is null;

        if (!row.IsActive || row.UserId != userId)
            return false;

        // A grant may create the first version concurrently. Compare the locked result in that case too.
        var version = row.AccessVersion ?? (await versions.GetOrCreateAsync(row.UserId, ct)).Version;

        return version == accessVersion;
    }

    public async Task<bool> ReserveAsync(CommunicationOperation operation, CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            INSERT INTO platform_communication_operations (
                id, actor_key, actor_user_id, source_kind, source_key, request_key, fingerprint,
                object_kind, object_type_code, object_id, object_version, resend_of, correlation_id, causation_id, created_at_utc
            )
            VALUES (
                @Id, @ActorKey, @ActorUserId, @SourceKind, @SourceKey, @RequestKey, @Fingerprint,
                @ObjectKind, @ObjectTypeCode, @ObjectId, @ObjectVersion, @ResendOf, @CorrelationId, @CausationId, @CreatedAtUtc
            )
            ON CONFLICT (actor_key, source_kind, request_key) DO NOTHING;
            """;

        var args = new
        {
            operation.Id,
            operation.ActorKey,
            operation.ActorUserId,
            SourceKind = (short)operation.SourceKind,
            operation.SourceKey,
            operation.RequestKey,
            operation.Fingerprint,
            ObjectKind = (short?)operation.Object?.Kind,
            ObjectTypeCode = operation.Object?.TypeCode,
            ObjectId = operation.Object?.Id,
            operation.ObjectVersion,
            operation.ResendOf,
            operation.CorrelationId,
            operation.CausationId,
            operation.CreatedAtUtc
        };

        return await uow.Connection.ExecuteAsync(new CommandDefinition(sql, args, uow.Transaction, cancellationToken: ct)) == 1;
    }

    public async Task AppendAsync(
        CommunicationOperation operation,
        IReadOnlyList<CommunicationSnapshot> messages,
        IReadOnlyList<DeliveryRequest> deliveries,
        CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            INSERT INTO platform_communications (
                id, operation_id, channel, definition_code, template_code, template_version, subject,
                body_text, body_html, sender_key, sender_name, reply_to, metadata, created_at_utc
            )
            SELECT id, @Id, channel, definition_code, template_code, template_version, subject,
                   body_text, body_html, sender_key, sender_name, reply_to, metadata, @CreatedAtUtc
            FROM jsonb_to_recordset(@Messages::jsonb) AS m(
                id uuid, channel smallint, definition_code text, template_code text, template_version text,
                subject text, body_text text, body_html text, sender_key text, sender_name text, reply_to text, metadata jsonb
            );

            INSERT INTO platform_communication_deliveries (
                id, communication_id, event_id, deduplication_key, provider_code, recipient_kind, recipient_id,
                destination_key, recipient_name, address, resend_of, created_at_utc
            )
            SELECT id, communication_id, event_id, deduplication_key, provider_code, recipient_kind, recipient_id,
                   destination_key, recipient_name, address, resend_of, @CreatedAtUtc
            FROM jsonb_to_recordset(@Deliveries::jsonb) AS d(
                id uuid, communication_id uuid, event_id uuid, deduplication_key text, provider_code text,
                recipient_kind smallint, recipient_id uuid, destination_key text, recipient_name text, address text, resend_of uuid
            );
            """;

        var args = new
        {
            operation.Id,
            operation.CreatedAtUtc,
            Messages = JsonSerializer.Serialize(messages, Json),
            Deliveries = JsonSerializer.Serialize(deliveries, Json)
        };

        await uow.Connection.ExecuteAsync(new CommandDefinition(sql, args, uow.Transaction, cancellationToken: ct));
    }

    public async Task AppendBatchAsync(
        CommunicationOperation operation,
        string consumer,
        IReadOnlyList<DeliveryRequest> deliveries,
        string? traceParent,
        CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            WITH events AS (
                INSERT INTO platform_outbox_events (
                    event_id, event_type, schema_version, occurred_at_utc, source, subject, actor_user_id,
                    correlation_id, causation_id, payload_json, created_at_utc, trace_parent
                )
                SELECT event_id, 'communications.dispatch', 1, @CreatedAtUtc, 'communications',
                       'delivery:' || id::text, @ActorUserId, @CorrelationId, @CausationId,
                       jsonb_build_object('deliveryId', id), @CreatedAtUtc, @TraceParent
                FROM unnest(@Events::uuid[], @Ids::uuid[]) AS d(event_id, id)
                RETURNING event_id
            )
            INSERT INTO platform_outbox_consumer_state (
                event_id, consumer_code, status, attempt_count, next_attempt_at_utc, dispatch_partition
            )
            SELECT e.event_id, @Consumer, 1, 0, @CreatedAtUtc,
                   sha256(convert_to(jsonb_build_array(@Consumer, d.provider_code, m.sender_key)::text, 'UTF8'))
            FROM events e
            JOIN platform_communication_deliveries d ON d.event_id = e.event_id
            JOIN platform_communications m ON m.id = d.communication_id;
            """;

        var args = new
        {
            operation.CreatedAtUtc,
            operation.ActorUserId,
            operation.CorrelationId,
            operation.CausationId,
            Consumer = consumer,
            TraceParent = traceParent,
            Events = deliveries.Select(x => x.EventId).ToArray(),
            Ids = deliveries.Select(x => x.Id).ToArray()
        };

        var inserted = await uow.Connection.ExecuteAsync(new CommandDefinition(sql, args, uow.Transaction, cancellationToken: ct));
        if (inserted != deliveries.Count)
            throw new NgbInvariantViolationException("Every communication event requires a matching delivery.");
    }

    private sealed class ActorRow
    {
        public Guid UserId { get; init; }
        public bool IsActive { get; init; }
        public long? AccessVersion { get; init; }
    }

    private sealed class ReceiptRow
    {
        public Guid Id { get; init; }
        public required string Fingerprint { get; init; }
        public required Guid[] DeliveryIds { get; init; }
    }
}
