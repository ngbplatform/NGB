using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Persistence.Outbox;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.Bootstrap;
using NGB.PostgreSql.Dapper;
using NGB.PostgreSql.DependencyInjection;
using NGB.PostgreSql.Migrations.Evolve;
using NGB.Runtime.UnitOfWork;
using NGB.Testing.PostgreSql;
using Npgsql;
using Xunit;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public class CommunicationUpgradeFixture() : PostgreSqlContainerFixture(10)
{
    public const string Consumer = "legacy.integration";

    protected override string DatabaseName => "communications_upgrade";

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        DapperTypeHandlers.Register();
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        var previous = new EvolveDb.Evolve(connection)
        {
            IsEraseDisabled = true,
            EnableClusterMode = false,
            Schemas = ["public"],
            MetadataTableName = "migration_changelog__platform",
            TargetVersion = new EvolveDb.Migration.MigrationVersion("2026_12_19_0100"),
            EmbeddedResourceAssemblies = [typeof(DatabaseBootstrapper).Assembly],
            EmbeddedResourceFilters = ["NGB.PostgreSql.db.migrations.V"]
        };
        previous.Migrate();
    }

    public ServiceProvider CreateServices()
        => new ServiceCollection().AddLogging().AddNgbPostgres(ConnectionString).BuildServiceProvider();

    public static async Task<Guid[]> AppendAsync(IServiceProvider services, int count, CancellationToken ct)
    {
        var repository = services.GetRequiredService<IOutboxEventRepository>();
        var ids = new Guid[count];
        for (var i = 0; i < count; i++)
        {
            var now = DateTime.UtcNow;
            ids[i] = Guid.CreateVersion7();
            var envelope = new OutboxEventEnvelope(ids[i], "test.legacy", 1, now, "test", "subject",
                null, Guid.CreateVersion7(), null, "{}", now);
            await repository.AppendAsync(envelope, [Consumer], ct);
        }

        return ids;
    }
}

public sealed class CommunicationUpgradeTests(CommunicationUpgradeFixture fixture)
    : IClassFixture<CommunicationUpgradeFixture>
{
    [Fact]
    public async Task Upgrade_preserves_pending_and_completed_events_while_a_legacy_writer_commits()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        var ct = timeout.Token;
        await using var services = fixture.CreateServices();
        await using var scope = services.CreateAsyncScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
        const string consumer = CommunicationUpgradeFixture.Consumer;
        var original = await uow.ExecuteInUowTransactionAsync(token =>
            CommunicationUpgradeFixture.AppendAsync(scope.ServiceProvider, 3, token), ct);
        var completed = (await ClaimAsync(1)).Single();
        await uow.ExecuteInUowTransactionAsync(token => outbox.MarkCompletedAsync(completed.Event.EventId,
            consumer, completed.AttemptCount, DateTime.UtcNow, token), ct);

        var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = uow.ExecuteInUowTransactionAsync(async token =>
        {
            var ids = await CommunicationUpgradeFixture.AppendAsync(scope.ServiceProvider, 1, token);
            opened.SetResult();
            await release.Task.WaitAsync(token);
            return ids.Single();
        }, ct);
        await opened.Task.WaitAsync(ct);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var migrating = Task.Run(() => PostgresEvolveMigrator.MigrateAsync(
            fixture.ConnectionString,
            [typeof(DatabaseBootstrapper).Assembly],
            log: _ => started.TrySetResult(),
            metadataTableName: "migration_changelog__platform",
            ct: ct), ct);
        try
        {
            await Task.WhenAny(migrating, started.Task).WaitAsync(ct);
        }
        finally
        {
            release.TrySetResult();
        }

        var concurrent = await pending;
        await migrating;
        started.Task.IsCompletedSuccessfully.Should().BeTrue();
        await DatabaseBootstrapper.InitializeAsync(fixture.ConnectionString, ct);

        var expected = original.Except([completed.Event.EventId]).Append(concurrent);
        var claimed = await ClaimAsync(10);
        claimed.Select(x => x.Event.EventId).Should().BeEquivalentTo(expected);
        claimed.Should().OnlyContain(x => x.AttemptCount == 1 && x.Event.EventType == "test.legacy");
        (await ClaimAsync(10)).Should().BeEmpty();

        Task<IReadOnlyList<OutboxConsumerWorkItem>> ClaimAsync(int count)
            => uow.ExecuteInUowTransactionAsync(token =>
                outbox.ClaimBatchAsync(consumer, count, DateTime.UtcNow, token), ct);
    }
}
