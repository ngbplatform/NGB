using Dapper;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;

namespace NGB.PostgreSql.Communications;

internal sealed class PostgresCommunicationHealthReader(IUnitOfWork uow) : ICommunicationHealthReader
{
    public async Task<IReadOnlyList<DeliveryHealth>> ReadAsync(
        IReadOnlyCollection<CommunicationProvider> providers,
        DateTime now,
        CancellationToken ct)
    {
        await uow.EnsureConnectionOpenAsync(ct);

        // When every provider supports files, let PostgreSQL remove the attachment lookup
        // before estimating the cost of the active backlog.
        const string sql = """
            WITH providers AS (
                SELECT * FROM unnest(@Channels, @Codes, @Senders, @Attachments) AS p(channel, code, sender, files)
            ), queue AS (
                SELECT m.channel, d.status, s.next_attempt_at_utc AS due, s.locked_at_utc AS locked,
                       (p.channel IS NULL OR (NOT (true = ALL(@Attachments)) AND NOT p.files AND EXISTS (
                           SELECT 1 FROM platform_communication_attachments a WHERE a.communication_id = m.id
                       ))) AND NOT d.transmission_started AS blocked
                FROM platform_communication_deliveries d
                JOIN platform_communications m ON m.id = d.communication_id
                LEFT JOIN platform_outbox_consumer_state s ON s.event_id = d.event_id
                LEFT JOIN providers p ON p.channel = m.channel AND p.code = d.provider_code AND p.sender = m.sender_key
                WHERE d.status < 4
                UNION ALL
                SELECT m.channel, d.status, NULL, NULL, false
                FROM platform_communication_deliveries d
                JOIN platform_communications m ON m.id = d.communication_id
                WHERE d.status >= 4 AND d.status IN (5, 6) AND d.completed_at_utc >= @Recent
            )
            SELECT channel::integer AS "Channel",
                   count(*) FILTER (WHERE status IN (1, 3) AND NOT blocked AND due <= @Now) AS "Ready",
                   count(*) FILTER (WHERE status IN (1, 3) AND NOT blocked AND due > @Now) AS "Deferred",
                   count(*) FILTER (WHERE status = 2) AS "Processing",
                   count(*) FILTER (WHERE blocked) AS "Blocked",
                   count(*) FILTER (WHERE (status = 2 AND (locked IS NULL OR locked < @Stale))
                                      OR (status IN (1, 3) AND due IS NULL)) AS "Stale",
                   count(*) FILTER (WHERE status = 5) AS "Failed",
                   count(*) FILTER (WHERE status = 6) AS "Unknown",
                   min(due) FILTER (WHERE status IN (1, 3) AND NOT blocked AND due <= @Now) AS "OldestReady"
            FROM queue
            GROUP BY channel;
            """;
        var args = new
        {
            Channels = providers.Select(p => (short)p.Channel).ToArray(),
            Codes = providers.Select(p => p.Code).ToArray(),
            Senders = providers.Select(p => p.SenderKey).ToArray(),
            Attachments = providers.Select(p => p.AllowsAttachments).ToArray(),
            Now = now,
            Recent = now.AddMinutes(-DeliveryHealth.RecentFailureWindowMinutes),
            Stale = now - PostgresDeliveryRepository.Lease
        };

        return (await uow.Connection.QueryAsync<DeliveryHealth>(new CommandDefinition(
                sql,
                args,
                uow.Transaction,
                commandTimeout: 10,
                cancellationToken: ct)))
            .AsList();
    }
}
