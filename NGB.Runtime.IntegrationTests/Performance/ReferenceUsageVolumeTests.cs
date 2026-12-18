using System.Diagnostics;
using System.Text.Json;
using Dapper;
using Microsoft.Extensions.DependencyInjection;
using NGB.Contracts.BusinessObjects;
using NGB.Persistence.BusinessObjects;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.Readers;
using NGB.Runtime.IntegrationTests.Infrastructure;
using Xunit;

namespace NGB.Runtime.IntegrationTests.Performance;

[Collection(PlatformPostgresCollection.Name)]
public sealed class ReferenceUsageVolumeTests(PostgresTestFixture fixture) : IntegrationTestBase(fixture)
{
    [Theory]
    [InlineData(1_000_000)]
    [InlineData(10_000_000)]
    public async Task Pages_real_typed_rows_with_selective_and_hot_targets(int rows)
    {
        using var host = IntegrationHostFactory.Create(Fixture.ConnectionString);
        await using var scope = host.Services.CreateAsyncScope();
        var unit = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var reader = scope.ServiceProvider.GetRequiredService<IReferenceUsageReader>();
        await unit.BeginTransactionAsync();
        var connection = unit.Connection;
        var hot = Guid.NewGuid();
        var selective = Guid.NewGuid();
        var empty = Guid.NewGuid();
        const string sourceType = "perf.reference_owner";
        const string seed = """
            CREATE TEMP TABLE perf_reference_lines (document_id uuid NOT NULL, target_id uuid NOT NULL) ON COMMIT DROP;

            INSERT INTO documents (id, type_code, date_utc, status, number)
            SELECT lpad(to_hex(i), 32, '0')::uuid, @SourceType, date '2026-01-01', 1, 'ORD-' || i
              FROM generate_series(1, 10000) AS i;

            INSERT INTO perf_reference_lines (document_id, target_id)
            SELECT lpad(to_hex(1 + (i - 1) % 10000), 32, '0')::uuid,
                   CASE WHEN i <= 100000 THEN @Hot WHEN i <= 100099 THEN @Selective
                        ELSE lpad(to_hex(i), 32, '0')::uuid END
              FROM generate_series(1, @Rows) AS i;

            CREATE INDEX perf_reference_target ON perf_reference_lines (target_id);
            CREATE INDEX perf_reference_owner ON perf_reference_lines (document_id);
            ANALYZE perf_reference_lines;
            ANALYZE documents;
            """;
        await connection.ExecuteAsync(seed, new { Rows = rows, Hot = hot, Selective = selective, SourceType = sourceType },
            unit.Transaction, commandTimeout: 300);
        var source = new ReferenceUsageSource(BusinessObjectKind.Document, sourceType, "Order", "documents", null,
            [new("perf_reference_lines", "target_id", "Lines / Item", null)], new Dictionary<string, string>());
        (string Name, Guid Target, int Occurrences)[] cases = [("empty", empty, 0), ("selective", selective, 1), ("hot", hot, 10)];
        var results = new List<object>();
        foreach (var (name, target, occurrences) in cases)
        {
            var first = await reader.ReadAsync(target, [source], null, null, 25, default);
            Assert.Equal(name switch { "hot" => 10000, "selective" => 99, _ => 0 }, first.Total);
            var after = first.Items.LastOrDefault()?.Source;
            var next = await reader.ReadAsync(target, [source], after, null, 25, default);
            Assert.Equal(occurrences == 0 ? 0 : 25, first.Items.Count);
            Assert.Equal(first.Items.Count, next.Items.Count);
            Assert.Empty(first.Items.Select(item => item.Source).Intersect(next.Items.Select(item => item.Source)));
            Assert.All(first.Items.Concat(next.Items), item =>
                Assert.Equal(new ReferenceUsageLocation("Lines / Item", occurrences), Assert.Single(item.Locations)));

            foreach (var position in new BusinessObjectRef?[] { null, after }.Distinct())
            {
                var elapsed = new List<double>();
                for (var sample = 0; sample < 40; sample++)
                {
                    var timer = Stopwatch.StartNew();
                    await reader.ReadAsync(target, [source], position, null, 25, default);
                    elapsed.Add(timer.Elapsed.TotalMilliseconds);
                }

                var plan = await ExplainAsync(target, position);
                var json = plan.GetRawText();
                Assert.Contains("perf_reference_target", json);
                elapsed.Sort();
                results.Add(new
                {
                    name, page = position.HasValue ? 2 : 1, samples = elapsed.Count,
                    p50Ms = elapsed[19], p95Ms = elapsed[37], p99Ms = elapsed[39], plan
                });
            }
        }

        var directory = Environment.GetEnvironmentVariable("NGB_REFERENCE_PERFORMANCE_DIR");
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, $"references-{rows}.json"), JsonSerializer.Serialize(
                new { rows, owners = 10_000, hotOccurrences = 100_000, results }, new JsonSerializerOptions { WriteIndented = true }));
        }

        await unit.RollbackAsync();

        async Task<JsonElement> ExplainAsync(Guid target, BusinessObjectRef? position)
        {
            var (sql, parameters) = PostgresReferenceUsageReader.BuildQuery(target, [source], position, null, 25)!.Value;
            var json = await connection.QuerySingleAsync<string>(
                "EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + sql, parameters, unit.Transaction);
            using var parsed = JsonDocument.Parse(json);
            return parsed.RootElement[0].Clone();
        }
    }
}
