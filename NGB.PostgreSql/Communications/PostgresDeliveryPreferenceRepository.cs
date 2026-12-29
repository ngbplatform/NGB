using Dapper;
using NGB.Communications.Delivery;
using NGB.Core.Security;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.UnitOfWork;

namespace NGB.PostgreSql.Communications;

internal sealed class PostgresDeliveryPreferenceRepository(IUnitOfWork uow) : IDeliveryPreferenceRepository
{
    private const string Select = """
        SELECT user_id AS "UserId", notification_code AS "Code", channel AS "Channel",
               is_enabled AS "Enabled", version AS "Version"
        FROM platform_user_notification_preferences
        WHERE user_id = ANY(@Users)
        """;

    public Task<IReadOnlyList<DeliverySetting>> ReadAsync(IReadOnlyList<Guid> users, CancellationToken ct)
        => QueryAsync(Select, new { Users = users.ToArray() }, ct);

    public Task<IReadOnlyList<DeliverySetting>> ReadForNotificationAsync(
        IReadOnlyList<Guid> users,
        string code,
        IReadOnlyList<NotificationDeliveryChannel> channels,
        CancellationToken ct)
    {
        const string sql = Select + " AND notification_code = @Code AND channel = ANY(@Channels)";
        var args = new
        {
            Users = users.ToArray(),
            Code = code,
            Channels = channels.Select(channel => (short)channel).ToArray()
        };

        return QueryAsync(sql, args, ct);
    }

    private async Task<IReadOnlyList<DeliverySetting>> QueryAsync(string sql, object args, CancellationToken ct)
    {
        await uow.EnsureConnectionOpenAsync(ct);
        var rows = await uow.Connection.QueryAsync<Row>(new CommandDefinition(
            sql,
            args,
            uow.Transaction,
            cancellationToken: ct));

        return rows
            .Select(x => new DeliverySetting(x.UserId, x.Code, (NotificationDeliveryChannel)x.Channel, x.Enabled, x.Version))
            .ToArray();
    }

    public async Task<bool> SaveAsync(IReadOnlyList<DeliverySetting> updates, DateTime now, CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            WITH input AS (
                SELECT * FROM unnest(@Users::uuid[], @Codes::text[], @Channels::smallint[], @Enabled::boolean[], @Versions::bigint[])
                    AS i(user_id, code, channel, enabled, version)
            ), changed AS (
                UPDATE platform_user_notification_preferences p
                SET is_enabled = i.enabled, updated_at_utc = @Now, version = p.version + 1
                FROM input i
                WHERE i.user_id = p.user_id AND i.code = p.notification_code AND i.channel = p.channel AND i.version = p.version
                RETURNING p.user_id
            ), created AS (
                INSERT INTO platform_user_notification_preferences (
                    user_id, notification_code, channel, is_enabled, updated_at_utc, version
                )
                SELECT user_id, code, channel, enabled, @Now, 1 FROM input WHERE version = 0
                ON CONFLICT DO NOTHING
                RETURNING user_id
            )
            SELECT (SELECT count(*) FROM changed) + (SELECT count(*) FROM created);
            """;

        var args = new
        {
            Users = updates.Select(x => x.UserId).ToArray(),
            Codes = updates.Select(x => x.Code).ToArray(),
            Channels = updates.Select(x => (short)x.Channel).ToArray(),
            Enabled = updates.Select(x => x.Enabled).ToArray(),
            Versions = updates.Select(x => x.Version).ToArray(),
            Now = now
        };

        return await uow.Connection.ExecuteScalarAsync<long>(new CommandDefinition(
            sql,
            args,
            uow.Transaction,
            cancellationToken: ct)) == updates.Count;
    }

    public async Task<IReadOnlySet<Guid>> SelectAuthorizedAsync(
        IReadOnlyList<Guid> users,
        NgbPermissionKey permission,
        IReadOnlyCollection<string> administratorRoles,
        CancellationToken ct)
    {
        await uow.EnsureOpenForTransactionAsync(ct);

        const string sql = """
            SELECT DISTINCT u.user_id
            FROM platform_users u
            JOIN platform_user_roles ur ON ur.user_id = u.user_id
            JOIN platform_roles r ON r.role_id = ur.role_id
            WHERE u.user_id = ANY(@Users) AND u.is_active AND r.is_active
              AND (lower(r.code) = ANY(@AdminCodes) OR EXISTS (
                  SELECT 1 FROM platform_role_permissions p
                  WHERE p.role_id = r.role_id AND p.resource_kind = @ResourceKind
                    AND p.resource_code = @ResourceCode AND p.action_code = @ActionCode
              ));
            """;

        var args = new
        {
            Users = users.ToArray(),
            AdminCodes = administratorRoles.Select(x => x.ToLowerInvariant()).ToArray(),
            permission.ResourceKind,
            permission.ResourceCode,
            permission.ActionCode
        };

        return (await uow.Connection.QueryAsync<Guid>(new CommandDefinition(
                sql,
                args,
                uow.Transaction,
                cancellationToken: ct)))
            .ToHashSet();
    }

    private sealed record Row(Guid UserId, string Code, short Channel, bool Enabled, long Version);
}
