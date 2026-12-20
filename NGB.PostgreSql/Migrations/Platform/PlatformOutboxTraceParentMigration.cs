using NGB.Persistence.Migrations;

namespace NGB.PostgreSql.Migrations.Platform;

internal sealed class PlatformOutboxTraceParentMigration : IDdlObject
{
    private const string ResourceName = "NGB.PostgreSql.db.migrations.V2026_12_19_0100__platform_outbox_trace_parent.sql";

    public string Name => "platform_outbox_trace_parent";

    public string Generate() => PlatformReadPathIndexesMigration.ReadEmbeddedSql(ResourceName);
}
