using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NGB.PropertyManagement.Api.IntegrationTests.Communications;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using Testcontainers.PostgreSql;

namespace NGB.Performance.Communications;

internal sealed class DatabaseMetrics
{
    private PostgreSqlContainer? _database;

    public PostgreSqlBuilder Configure(PostgreSqlBuilder builder)
        => builder.WithCommand("-c", "log_lock_waits=on", "-c", "deadlock_timeout=100ms",
            "-c", "log_min_error_statement=panic", "-c", "log_parameter_max_length=0");

    public Task StartAsync(PostgreSqlContainer database, CancellationToken ct)
    {
        _database = database;
        return database.StartAsync(ct);
    }

    public async Task SaveAsync(string directory, CancellationToken ct)
    {
        var (_, log) = await _database!.GetLogsAsync(ct: ct);
        var waits = Regex.Matches(log, @"acquired .* after ([0-9.]+) ms")
            .Select(match => double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))
            .ToArray();
        var result = new
        {
            thresholdMs = 100,
            waiting = Regex.Count(log, @"still waiting for .* after "),
            acquired = waits.Length,
            maxWaitMs = waits.DefaultIfEmpty().Max(),
            totalWaitMs = waits.Sum(),
            deadlocks = Regex.Count(log, "deadlock detected")
        };
        await File.WriteAllTextAsync(Path.Combine(directory, "postgres.json"), JsonSerializer.Serialize(result), ct);
        if (result.deadlocks != 0)
            throw new InvalidOperationException("PostgreSQL reported a deadlock.");
    }
}

internal sealed class MixedFixture(DatabaseMetrics metrics) : PmIntegrationFixture
{
    protected override PostgreSqlBuilder ConfigureContainer(PostgreSqlBuilder builder)
        => metrics.Configure(builder);

    protected override Task StartContainerAsync(PostgreSqlContainer container, CancellationToken cancellationToken)
        => metrics.StartAsync(container, cancellationToken);
}

internal sealed class UpgradeFixture(DatabaseMetrics metrics) : CommunicationUpgradeFixture
{
    protected override PostgreSqlBuilder ConfigureContainer(PostgreSqlBuilder builder)
        => metrics.Configure(builder);

    protected override Task StartContainerAsync(PostgreSqlContainer container, CancellationToken cancellationToken)
        => metrics.StartAsync(container, cancellationToken);
}
