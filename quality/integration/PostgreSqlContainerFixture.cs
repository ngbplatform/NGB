using DotNet.Testcontainers.Containers;
using NGB.Testing.Containers;
using Npgsql;
using Testcontainers.PostgreSql;
using Xunit;

namespace NGB.Testing.PostgreSql;

/// <summary>
/// Starts an isolated PostgreSQL server and verifies its forwarded port before the test host starts.
/// Only container startup and readiness can be retried. Host startup and migrations run once.
/// </summary>
public abstract class PostgreSqlContainerFixture(int maxPoolSize, bool useMaintenanceDatabase = false) : IAsyncLifetime
{
    private static readonly TimeSpan DatabaseReadyTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DatabaseReadyRetryDelay = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan ContainerStartupRetryDelay = TimeSpan.FromMilliseconds(500);
    private const int ContainerStartupAttempts = 3;

    private PostgreSqlContainer? _container;

    protected abstract string DatabaseName { get; }

    // Run the same integration suite against the deployed PostgreSQL version without changing its default.
    protected virtual string PostgreSqlImage =>
        Environment.GetEnvironmentVariable("NGB_TEST_POSTGRES_IMAGE") is { Length: > 0 } image ? image : "postgres:16";

    public string ConnectionString { get; private set; } = string.Empty;

    public virtual Task InitializeAsync() => StartDatabaseContainerAsync(CancellationToken.None);

    protected virtual PostgreSqlBuilder ConfigureContainer(PostgreSqlBuilder builder) => builder;

    protected virtual Task StartContainerAsync(PostgreSqlContainer container, CancellationToken cancellationToken)
        => container.StartAsync(cancellationToken);

    // PostgresDatabaseProvisioner opens the maintenance database before the application database.
    private IEnumerable<string> GetConnectionStrings(string connectionString)
    {
        if (useMaintenanceDatabase)
            yield return new NpgsqlConnectionStringBuilder(connectionString) { Database = "postgres" }.ConnectionString;

        yield return connectionString;
    }

    private async Task StartDatabaseContainerAsync(CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string? connectionString = null;
            var container = ConfigureContainer(new PostgreSqlBuilder(PostgreSqlImage)
                .WithDatabase(DatabaseName)
                .WithUsername("postgres")
                .WithPassword("postgres"))
                .Build();

            try
            {
                // Rider and coverage runners start several testhost processes concurrently.
                // Testcontainers initializes one Ryuk resource reaper per process; flooding
                // Docker Desktop with those handshakes can cancel an otherwise healthy fixture.
                // Serialize only container startup across processes. Once started, test
                // collections and projects continue to execute in parallel.
                await using (var startupLease = await TestcontainerStartupGate.AcquireAsync(cancellationToken))
                    await StartContainerAsync(container, cancellationToken);

                // Docker Desktop can report readiness inside PostgreSQL while the forwarded
                // port is unreachable. Retry with a fresh port before running any migrations.
                connectionString = BuildPooledConnectionString(container.GetConnectionString());
                foreach (var databaseConnection in GetConnectionStrings(connectionString))
                    await WaitUntilDatabaseAcceptsConnectionsAsync(databaseConnection, cancellationToken);

                _container = container;
                ConnectionString = connectionString;
                return;
            }
            catch (Exception exception)
            {
                await DisposeFailedContainerAsync(container);
                var retryable = exception is ResourceReaperException
                    || (connectionString is not null && exception is TimeoutException);
                if (!retryable || attempt >= ContainerStartupAttempts || cancellationToken.IsCancellationRequested)
                    throw;

                await Task.Delay(ContainerStartupRetryDelay * attempt, cancellationToken);
            }
        }
    }

    private static async Task DisposeFailedContainerAsync(PostgreSqlContainer container)
    {
        try
        {
            await container.DisposeAsync();
        }
        catch
        {
            // Preserve the startup exception that caused the retry. The failed
            // container may not have reached a state in which disposal can contact Docker.
        }
    }

    public virtual async Task DisposeAsync()
    {
        if (_container is null)
            return;

        try
        {
            foreach (var connectionString in GetConnectionStrings(ConnectionString))
            {
                await using var connection = new NpgsqlConnection(connectionString);
                NpgsqlConnection.ClearPool(connection);
            }
        }
        finally
        {
            await _container.DisposeAsync();
        }
    }

    private string BuildPooledConnectionString(string connectionString)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = "NGB integration tests",
            Options = "-c timezone=UTC",
            Pooling = true,
            MinPoolSize = 0,
            MaxPoolSize = maxPoolSize,
            ConnectionIdleLifetime = 30,
            ConnectionPruningInterval = 5,
            Timeout = 15,
            CommandTimeout = 30,
            NoResetOnClose = false,
            // The disposable PostgreSQL container is local and is not configured with TLS.
            // Being explicit avoids an unnecessary SSLRequest during every new connection.
            SslMode = SslMode.Disable
        };

        return builder.ConnectionString;
    }

    protected virtual async Task WaitUntilDatabaseAcceptsConnectionsAsync(
        string connectionString,
        CancellationToken cancellationToken)
    {
        var readinessConnectionString = new NpgsqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            Timeout = 3,
            CommandTimeout = 3
        }.ConnectionString;

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(DatabaseReadyTimeout);

        Exception? lastError = null;

        while (!timeoutSource.IsCancellationRequested)
        {
            try
            {
                await ProbeDatabaseAsync(readinessConnectionString, timeoutSource.Token);
                return;
            }
            catch (Exception exception) when (
                IsTransientReadinessFailure(exception) &&
                !cancellationToken.IsCancellationRequested)
            {
                lastError = exception;
                if (timeoutSource.IsCancellationRequested)
                    break;

                try
                {
                    await Task.Delay(DatabaseReadyRetryDelay, timeoutSource.Token);
                }
                catch (OperationCanceledException) when (
                    timeoutSource.IsCancellationRequested &&
                    !cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (
                timeoutSource.IsCancellationRequested &&
                !cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new TimeoutException(
            $"PostgreSQL test container did not accept client connections within {DatabaseReadyTimeout.TotalSeconds:0} seconds.",
            lastError);
    }

    protected virtual async Task ProbeDatabaseAsync(string connectionString, CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1;";
        await command.ExecuteScalarAsync(cancellationToken);
    }

    private static bool IsTransientReadinessFailure(Exception exception) =>
        exception switch
        {
            PostgresException postgresException => postgresException.SqlState is
                "08000" or // connection_exception
                "08001" or // sqlclient_unable_to_establish_sqlconnection
                "08003" or // connection_does_not_exist
                "08004" or // sqlserver_rejected_establishment_of_sqlconnection
                "08006" or // connection_failure
                "53300" or // too_many_connections
                "57P03",   // cannot_connect_now
            NpgsqlException npgsqlException => npgsqlException.IsTransient,
            TimeoutException => true,
            _ => false
        };
}
