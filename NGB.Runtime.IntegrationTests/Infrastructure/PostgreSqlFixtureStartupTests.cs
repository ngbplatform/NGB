using DotNet.Testcontainers.Containers;
using FluentAssertions;
using NGB.Testing.PostgreSql;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace NGB.Runtime.IntegrationTests.Infrastructure;

public sealed class PostgreSqlFixtureStartupTests
{
    [Fact]
    public async Task InitializeAsync_RetriesMaintenanceConnectionTimeoutOnTheSameContainer()
    {
        var fixture = new BackgroundJobsFixture
        {
            FirstProbeFailure = new NpgsqlException("The operation has timed out", new TimeoutException())
        };
        try
        {
            await fixture.InitializeAsync();

            fixture.StartAttempts.Should().Be(1);
            fixture.CheckedDatabases.Should().Equal("postgres", "postgres", "ngb_jobs_startup_tests");
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task InitializeAsync_PropagatesPermanentConnectionFailuresImmediately()
    {
        var error = new NpgsqlException("Invalid connection settings.");
        var fixture = new BackgroundJobsFixture { FirstProbeFailure = error };
        try
        {
            Func<Task> initialize = fixture.InitializeAsync;

            var failure = await initialize.Should().ThrowAsync<NpgsqlException>();
            failure.Which.Should().BeSameAs(error);
            fixture.StartAttempts.Should().Be(1);
            fixture.CheckedDatabases.Should().Equal("postgres");
            fixture.ConnectionString.Should().BeEmpty();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task InitializeAsync_RetriesRyukAndVerifiesBothBackgroundJobsDatabases()
    {
        var fixture = new BackgroundJobsFixture(new ResourceReaperException("Initialization has been cancelled."));
        try
        {
            await fixture.InitializeAsync();

            fixture.StartAttempts.Should().Be(2);
            fixture.CheckedDatabases.Should().Equal("postgres", "ngb_jobs_startup_tests");
            var settings = new NpgsqlConnectionStringBuilder(fixture.ConnectionString);
            settings.Database.Should().Be("ngb_jobs_startup_tests");
            settings.MaxPoolSize.Should().Be(16);
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task InitializeAsync_StopsAfterThreeRyukFailuresAndPreservesLastError()
    {
        var last = new ResourceReaperException("Ryuk is still unavailable.");
        var fixture = new BackgroundJobsFixture(
            new ResourceReaperException("First failure."),
            new ResourceReaperException("Second failure."),
            last);
        try
        {
            Func<Task> initialize = fixture.InitializeAsync;

            var failure = await initialize.Should().ThrowAsync<ResourceReaperException>();
            failure.Which.Should().BeSameAs(last);
            fixture.StartAttempts.Should().Be(3);
            fixture.CheckedDatabases.Should().BeEmpty();
            fixture.ConnectionString.Should().BeEmpty();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

    [Fact]
    public async Task InitializeAsync_DoesNotRetryAnUnrelatedContainerTimeout()
    {
        var timeout = new TimeoutException("Container startup timed out.");
        var fixture = new BackgroundJobsFixture(timeout);
        try
        {
            Func<Task> initialize = fixture.InitializeAsync;

            var failure = await initialize.Should().ThrowAsync<TimeoutException>();
            failure.Which.Should().BeSameAs(timeout);
            fixture.StartAttempts.Should().Be(1);
            fixture.CheckedDatabases.Should().BeEmpty();
        }
        finally
        {
            await fixture.DisposeAsync();
        }
    }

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

    private sealed class BackgroundJobsFixture(params Exception[] failures)
        : PostgreSqlContainerFixture(maxPoolSize: 16, useMaintenanceDatabase: true)
    {
        protected override string DatabaseName => "ngb_jobs_startup_tests";

        public NpgsqlException? FirstProbeFailure { get; init; }
        public int StartAttempts { get; private set; }
        public List<string> CheckedDatabases { get; } = [];

        protected override Task StartContainerAsync(PostgreSqlContainer container, CancellationToken cancellationToken)
        {
            StartAttempts++;
            if (StartAttempts <= failures.Length)
                throw failures[StartAttempts - 1];

            return base.StartContainerAsync(container, cancellationToken);
        }

        protected override Task ProbeDatabaseAsync(string connectionString, CancellationToken cancellationToken)
        {
            CheckedDatabases.Add(new NpgsqlConnectionStringBuilder(connectionString).Database!);
            if (CheckedDatabases.Count == 1 && FirstProbeFailure is not null)
                throw FirstProbeFailure;

            return base.ProbeDatabaseAsync(connectionString, cancellationToken);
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
