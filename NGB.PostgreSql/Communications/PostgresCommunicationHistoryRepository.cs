using System.Text.Json;
using Dapper;
using NGB.Communications.Delivery;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.UnitOfWork;
using NGB.Tools.Exceptions;

namespace NGB.PostgreSql.Communications;

internal sealed class PostgresCommunicationHistoryRepository(IUnitOfWork uow) : ICommunicationHistoryRepository
{
    private static readonly short[] PublicDestinations = Enum.GetValues<NotificationDeliveryChannel>()
        .Where(channel => ExternalChannelAttribute.For(channel)?.PrivateDestination == false)
        .Select(channel => (short)channel)
        .ToArray();

    private const string Visibility = """
        (
            (o.source_kind = 3 AND @ViewSystem)
            OR (o.source_kind IN (1, 4) AND (@ViewAll OR d.recipient_id = @UserId))
            OR (o.source_kind = 2 AND (@ViewAll OR o.actor_key = @ActorKey)
                AND ((o.object_kind = 1 AND (@AllTypes OR o.object_type_code = ANY(@Catalogs))
                      AND EXISTS (SELECT 1 FROM catalogs c WHERE c.id = o.object_id AND c.catalog_code = o.object_type_code))
                  OR (o.object_kind IN (2, 3) AND (@AllTypes OR o.object_type_code = ANY(@Documents))
                      AND EXISTS (SELECT 1 FROM documents h WHERE h.id = o.object_id AND h.type_code = o.object_type_code))))
        )
        """;

    private const string Files = """
        SELECT a.id, a.attachment_id AS "AttachmentId", a.snapshot_id AS "SnapshotId",
               a.storage_key AS "StorageKey", a.file_name AS "FileName", a.content_type AS "ContentType",
               a.size_bytes AS "SizeBytes", a.binding #>> '{}' AS "Binding", a.version_tag AS "VersionTag"
        """;

    public Task<IReadOnlyList<HistoryRecord>> SearchAsync(HistoryQuery query, CancellationToken ct)
        => ReadAsync(query.ToQuery(), ct);

    public async Task<IReadOnlyList<HistoryRecord>> ReadAsync(DeliveryHistoryQuery query, CancellationToken ct)
    {
        await uow.EnsureConnectionOpenAsync(ct);
        var direction = query.Ascending ? "ASC" : "DESC";
        var compare = query.Ascending ? ">" : "<";
        var detail = query.DeliveryId.HasValue ? ", m.body_text AS \"Body\", m.body_html AS \"Html\"" : "";

        // A single message may have thousands of deliveries. For the unfiltered feed, look it
        // up by primary key in delivery order to avoid sorting the entire fan-out.
        // Keep selective filters and recipient scopes eligible for their own indexes.
        var messageJoin = query.Scope.ViewAll && !query.HasFilters
            ? """
              JOIN LATERAL (
                  SELECT id, operation_id, channel, subject, sender_key, definition_code, template_code, template_version
                  FROM platform_communications
                  WHERE id = d.communication_id
                  LIMIT 1
              ) m ON true
              """
            : "JOIN platform_communications m ON m.id = d.communication_id";

        var sql = $"""
            SELECT d.id, d.communication_id AS "CommunicationId", d.created_at_utc AS "CreatedAtUtc",
                   o.source_kind AS "Source", o.object_kind AS "ObjectKind", o.object_type_code AS "TypeCode",
                   o.object_id AS "ObjectId", m.channel, d.status, d.recipient_id AS "RecipientId",
                   d.recipient_name AS "Recipient", d.address, m.subject, m.sender_key AS "Sender",
                   (SELECT count(*)::integer FROM platform_communication_attachments a WHERE a.communication_id = m.id) AS "Attachments",
                   d.attempt_count AS "Attempts", m.definition_code AS "Definition", m.template_code AS "Template",
                   m.template_version AS "TemplateVersion", d.provider_code AS "Provider", d.reason_code AS "Reason",
                   d.attempted_at_utc AS "AttemptedAtUtc", d.completed_at_utc AS "CompletedAtUtc", d.resend_of AS "ResendOf"
                   {detail}
            FROM platform_communication_deliveries d
            {messageJoin}
            JOIN platform_communication_operations o ON o.id = m.operation_id
            WHERE {Visibility}
              AND (@DeliveryId::uuid IS NULL OR d.id = @DeliveryId)
              AND (@AfterId::uuid IS NULL OR (d.created_at_utc, d.id) {compare} (@AfterUtc, @AfterId))
              AND (@FromUtc::timestamptz IS NULL OR d.created_at_utc >= @FromUtc)
              AND (@UntilUtc::timestamptz IS NULL OR d.created_at_utc < @UntilUtc)
              AND (@Channel::smallint IS NULL OR m.channel = @Channel)
              AND (@Status::smallint IS NULL OR d.status = @Status)
              AND (@Source::smallint IS NULL OR o.source_kind = @Source)
              AND (@Kind::smallint IS NULL OR o.object_kind = @Kind)
              AND (@TypeCode::text IS NULL OR o.object_type_code = @TypeCode)
              AND (@ObjectId::uuid IS NULL OR o.object_id = @ObjectId)
              AND (@Provider::text IS NULL OR d.provider_code = @Provider)
              AND (@Template::text IS NULL OR m.template_code = @Template)
              AND (@Sender::text IS NULL OR (m.channel = ANY(@PublicDestinations) AND m.sender_key = @Sender))
              AND (@Search::text IS NULL OR strpos(lower(m.subject), lower(@Search)) > 0
                   OR strpos(lower(d.recipient_name), lower(@Search)) > 0
                   OR (m.channel = ANY(@PublicDestinations) AND strpos(lower(d.address), lower(@Search)) > 0))
              AND (@HasFiles::boolean IS NULL OR @HasFiles = EXISTS (
                  SELECT 1 FROM platform_communication_attachments a WHERE a.communication_id = m.id))
            ORDER BY d.created_at_utc {direction}, d.id {direction}
            LIMIT {CommunicationRequestLimits.HistoryPageSize + 1};
            """;

        var args = new
        {
            query.Scope.ViewSystem,
            query.Scope.ViewAll,
            query.Scope.UserId,
            query.Scope.ActorKey,
            query.Scope.AllTypes,
            query.Scope.Catalogs,
            query.Scope.Documents,
            PublicDestinations,
            query.DeliveryId,
            query.AfterUtc,
            query.AfterId,
            query.FromUtc,
            query.UntilUtc,
            Channel = (short?)query.Channel,
            Status = (short?)query.Status,
            Source = (short?)query.Source,
            Kind = (short?)query.Target?.Kind,
            TypeCode = query.Target?.TypeCode ?? query.TypeCode,
            ObjectId = query.Target?.Id,
            query.Provider,
            query.Template,
            query.Sender,
            query.Search,
            query.HasFiles
        };

        return (await uow.Connection.QueryAsync<HistoryRecord>(new CommandDefinition(
                sql,
                args,
                uow.Transaction,
                cancellationToken: ct)))
            .AsList();
    }

    public async Task<bool> HasVisibleHistoryAsync(HistoryScope scope, BusinessObjectRef target, CancellationToken ct)
    {
        const string sql = $"""
            SELECT EXISTS (
                SELECT 1
                FROM platform_communication_operations o
                JOIN platform_communications m ON m.operation_id = o.id
                JOIN platform_communication_deliveries d ON d.communication_id = m.id
                WHERE o.object_kind = @Kind
                  AND o.object_type_code = @TypeCode
                  AND o.object_id = @ObjectId
                  AND {Visibility}
            );
            """;

        var args = new
        {
            scope.ViewSystem,
            scope.ViewAll,
            scope.UserId,
            scope.ActorKey,
            scope.AllTypes,
            scope.Catalogs,
            scope.Documents,
            Kind = (short)target.Kind,
            target.TypeCode,
            ObjectId = target.Id
        };

        await uow.EnsureConnectionOpenAsync(ct);

        return await uow.Connection.ExecuteScalarAsync<bool>(new CommandDefinition(
            sql,
            args,
            uow.Transaction,
            cancellationToken: ct));
    }

    public async Task<IReadOnlyCollection<HistoryRecordType>> VisibleHistoryTypesAsync(
        HistoryScope scope,
        string[] typeCodes,
        CancellationToken ct)
    {
        // Probe the object index once per candidate and stop at its first visible delivery.
        const string sql = $"""
            SELECT k.kind, t.code
            FROM unnest(@Kinds) AS k(kind)
            CROSS JOIN unnest(@TypeCodes) AS t(code)
            WHERE EXISTS (
                SELECT 1
                FROM platform_communication_operations o
                JOIN platform_communications m ON m.operation_id = o.id
                JOIN platform_communication_deliveries d ON d.communication_id = m.id
                WHERE o.object_kind = k.kind
                  AND o.object_type_code = t.code
                  AND o.object_id IS NOT NULL
                  AND {Visibility}
            );
            """;

        var args = new
        {
            scope.ViewSystem,
            scope.ViewAll,
            scope.UserId,
            scope.ActorKey,
            scope.AllTypes,
            scope.Catalogs,
            scope.Documents,
            Kinds = Enum.GetValues<BusinessObjectKind>().Select(kind => (short)kind).ToArray(),
            TypeCodes = typeCodes
        };

        await uow.EnsureConnectionOpenAsync(ct);

        var rows = await uow.Connection.QueryAsync<(short Kind, string Code)>(new CommandDefinition(
            sql,
            args,
            uow.Transaction,
            cancellationToken: ct));

        return rows.Select(x => new HistoryRecordType((BusinessObjectKind)x.Kind, x.Code)).ToArray();
    }

    public async Task<IReadOnlyList<CommunicationBinding>> FilesAsync(Guid message, bool lockRows, CancellationToken ct)
    {
        await uow.EnsureConnectionOpenAsync(ct);
        var sql = Files + " FROM platform_communication_attachments a WHERE a.communication_id = @Message ORDER BY a.id"
            + (lockRows ? " FOR SHARE OF a" : "");

        return (await uow.Connection.QueryAsync<CommunicationBinding>(
            new CommandDefinition(
                sql,
                new { Message = message },
                uow.Transaction, cancellationToken: ct)))
            .AsList();
    }

    public async Task<StoredCommunicationFile?> FileAsync(Guid id, bool lockRow, CancellationToken ct)
    {
        await uow.EnsureConnectionOpenAsync(ct);
        var sql = Files + """
            , a.object_kind AS "Kind", a.object_id AS "ObjectId", a.object_type_code AS "TypeCode",
              a.owner_key AS "OwnerKey", a.state,
              (SELECT d.id FROM platform_communication_deliveries d WHERE d.communication_id = a.communication_id
               ORDER BY d.id LIMIT 1) AS "DeliveryId"
            FROM platform_communication_attachments a
            WHERE a.id = @Id AND a.state IN (@Ready, @Bound)
            """ + (lockRow ? " FOR UPDATE OF a" : "");

        var rows = await uow.Connection
            .QueryAsync<CommunicationBinding, FileOwner, StoredCommunicationFile>(
                new CommandDefinition(
                    sql,
                    new
                    {
                        Id = id,
                        Ready = (short)CommunicationFileState.Ready,
                        Bound = (short)CommunicationFileState.Bound
                    },
                    uow.Transaction,
                    cancellationToken: ct),
            (file, owner)
                => new StoredCommunicationFile(file, new(
                    (BusinessObjectKind)owner.Kind,
                    owner.TypeCode,
                    owner.ObjectId),
                    owner.OwnerKey,
                    owner.State,
                    owner.DeliveryId),
                splitOn: "Kind");

        return rows.SingleOrDefault();
    }

    public async Task RegisterAsync(
        CommunicationBinding file,
        BusinessObjectRef target,
        string owner,
        DateTime now,
        CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            INSERT INTO platform_communication_attachments (
                id, owner_key, object_kind, object_type_code, object_id, snapshot_id, storage_key,
                file_name, content_type, size_bytes, binding, version_tag, state, created_at_utc, updated_at_utc
            )
            VALUES (@Id, @Owner, @Kind, @TypeCode, @ObjectId, @Id, @StorageKey, @FileName,
                    @ContentType, @SizeBytes, to_jsonb(@Binding::text), @VersionTag, @Uploading, @Now, @Now);
            """;

        var args = new
        {
            file.Id,
            Owner = owner,
            Kind = (short)target.Kind,
            target.TypeCode,
            ObjectId = target.Id,
            file.StorageKey,
            file.FileName,
            file.ContentType,
            file.SizeBytes,
            file.Binding,
            file.VersionTag,
            Uploading = (short)CommunicationFileState.Uploading,
            Now = now
        };

        await uow.Connection.ExecuteAsync(new CommandDefinition(sql, args, uow.Transaction, cancellationToken: ct));
    }

    public async Task MarkReadyAsync(Guid id, DateTime now, CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            UPDATE platform_communication_attachments SET state = @Ready, updated_at_utc = @Now
            WHERE id = @Id AND state = @Uploading;
            """;

        var args = new
        {
            Id = id,
            Now = now,
            Uploading = (short)CommunicationFileState.Uploading,
            Ready = (short)CommunicationFileState.Ready
        };

        if (await uow.Connection.ExecuteAsync(new CommandDefinition(sql, args, uow.Transaction, cancellationToken: ct)) != 1)
            throw new NgbInvariantViolationException("Generated file reservation expired.");
    }

    public async Task BindAsync(
        CommunicationOperation operation,
        IReadOnlyList<Guid> messages,
        IReadOnlyList<CommunicationBinding> files,
        CancellationToken ct)
    {
        if (files.Count == 0)
            return;

        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            INSERT INTO platform_communication_attachments (
                id, communication_id, owner_key, object_kind, object_type_code, object_id, attachment_id, snapshot_id,
                storage_key, file_name, content_type, size_bytes, binding, version_tag, state, created_at_utc, updated_at_utc
            )
            SELECT gen_random_uuid(), message_id, @ActorKey, @Kind, @TypeCode, @ObjectId, f."AttachmentId", f."SnapshotId",
                   f."StorageKey", f."FileName", f."ContentType", f."SizeBytes", to_jsonb(f."Binding"),
                   f."VersionTag", @Bound, @CreatedAtUtc, @CreatedAtUtc
            FROM unnest(@Messages::uuid[]) AS m(message_id)
            CROSS JOIN jsonb_to_recordset(@Files::jsonb) AS f(
                "AttachmentId" uuid, "SnapshotId" uuid, "StorageKey" text, "FileName" text,
                "ContentType" text, "SizeBytes" bigint, "Binding" text, "VersionTag" text
            );

            DELETE FROM platform_communication_attachments
            WHERE id = ANY(@TemporaryIds) AND state = @Ready AND owner_key = @ActorKey;
            """;

        var target = operation.Object!.Value;
        var args = new
        {
            operation.ActorKey,
            Kind = (short)target.Kind,
            target.TypeCode,
            ObjectId = target.Id,
            operation.CreatedAtUtc,
            Ready = (short)CommunicationFileState.Ready,
            Bound = (short)CommunicationFileState.Bound,
            Messages = messages.ToArray(),
            Files = JsonSerializer.Serialize(files),
            TemporaryIds = files.Where(x => x.SnapshotId.HasValue).Select(x => x.Id).ToArray()
        };

        await uow.Connection.ExecuteAsync(new CommandDefinition(sql, args, uow.Transaction, cancellationToken: ct));
    }

    private sealed record FileOwner(
        short Kind,
        Guid ObjectId,
        string TypeCode,
        string OwnerKey,
        short State,
        Guid? DeliveryId);
}
