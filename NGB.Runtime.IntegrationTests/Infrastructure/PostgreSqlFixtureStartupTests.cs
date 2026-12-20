using FluentAssertions;
using NGB.Testing.PostgreSql;
using Xunit;

namespace NGB.Runtime.IntegrationTests.Infrastructure;

public sealed class PostgreSqlFixtureStartupTests
{
    [Fact]
    public async Task InitializeAsync_RetriesReadinessTimeout_ButDoesNotReplayMigrations()
    {
        var fixture = new StartupFixture();
        try
        {
            Func<Task> initialize = fixture.InitializeAsync;

            var failure = await initialize.Should().ThrowAsync<TimeoutException>();
            failure.Which.Should().BeSameAs(fixture.MigrationFailure);
            fixture.ReadinessChecks.Should().Be(2);
            fixture.MigrationAttempts.Should().Be(1);
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    private sealed class StartupFixture : PostgreSqlIntegrationFixtureBase
    {
        protected override string DatabaseName => "ngb_startup_tests";

        public int ReadinessChecks { get; private set; }
        public int MigrationAttempts { get; private set; }
        public TimeoutException MigrationFailure { get; } = new("Migration timed out.");

        protected override Task WaitUntilDatabaseAcceptsConnectionsAsync(
            string connectionString,
            CancellationToken cancellationToken)
        {
            ReadinessChecks++;
            if (ReadinessChecks == 1)
                throw new TimeoutException("Forwarded port unavailable.");

            return base.WaitUntilDatabaseAcceptsConnectionsAsync(connectionString, cancellationToken);
        }

        protected override Task ApplyMigrationsAsync(string connectionString, CancellationToken cancellationToken)
        {
            MigrationAttempts++;
            throw MigrationFailure;
        }
    }
}
