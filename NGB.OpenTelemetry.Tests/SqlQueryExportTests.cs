using System.Diagnostics;
using FluentAssertions;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class SqlQueryExportTests
{
    [Theory]
    [InlineData("SELECT", "SELECT")]
    [InlineData("  select(id) from documents where version = $1;\r\n", "SELECT")]
    [InlineData("WITH totals AS (SELECT sum(amount)::numeric(18, 4) FROM invoices) SELECT * FROM totals", "WITH")]
    [InlineData("INSERT INTO \"crm\".\"Contacts\" (name) VALUES (@name) RETURNING id", "INSERT")]
    [InlineData("UPDATE documents SET status = 2 WHERE document_id = @id -- posted", "UPDATE")]
    [InlineData("DELETE FROM documents WHERE id = $1; SELECT 'done'", "DELETE")]
    [InlineData("/* report */\nSELECT 'счёт' AS title, $$text$$ AS body", "command")]
    [InlineData("DO $body$ BEGIN PERFORM 1; END $body$;", "command")]
    [InlineData("COPY orders TO STDOUT", "COPY")]
    public void Statement_is_preserved_independently_of_the_short_span_name(string sql, string operation)
    {
        var span = Export(sql);

        span.DisplayName.Should().Be($"postgresql {operation}");
        span.GetTagItem("db.query.text").Should().Be(sql);
        span.GetTagItem("ngb.sql.fingerprint").Should().Be(SqlQueryFingerprint.Create(sql));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \r\n\t")]
    [InlineData(100)]
    public void Missing_statement_does_not_create_a_synthetic_query_or_fingerprint(object? sql)
    {
        var span = Export(sql);

        span.DisplayName.Should().Be("postgresql command");
        span.GetTagItem("db.query.text").Should().BeNull();
        span.GetTagItem("ngb.sql.fingerprint").Should().BeNull();
    }

    [Fact]
    public void Dynamic_queries_with_the_same_long_prefix_have_distinct_fingerprints()
    {
        var columns = Enumerable.Range(1, 2000).Select(index => $"r.amount_{index}");
        var prefix = $"SELECT {string.Join(", ", columns)}\nFROM report_rows r WHERE ";
        var sql = prefix + "r.id = $1";

        var span = Export(sql);
        var other = Export(prefix + "r.account_id = $1");

        span.GetTagItem("db.query.text").Should().Be(sql);
        span.DisplayName.Should().Be("postgresql SELECT");
        span.GetTagItem("ngb.sql.fingerprint").Should().NotBe(other.GetTagItem("ngb.sql.fingerprint"));
    }

    [Fact]
    public void Fingerprint_depends_on_exact_text_and_ignores_bound_values()
    {
        const string sql = "SELECT id FROM documents WHERE id = @id";
        var first = Export(sql, "first");
        var second = Export(sql, "second");

        var fingerprint = first.GetTagItem("ngb.sql.fingerprint");
        fingerprint.Should().BeOfType<string>().Which.Should().MatchRegex("^[0-9a-f]{24}$");
        second.GetTagItem("ngb.sql.fingerprint").Should().Be(fingerprint);
        Export(sql + " ").GetTagItem("ngb.sql.fingerprint").Should().NotBe(fingerprint);
        first.GetTagItem("db.query.parameter.id").Should().BeNull();
        second.GetTagItem("db.query.parameter.id").Should().BeNull();
    }

    private static Activity Export(object? sql, string? parameter = null)
    {
        using var source = new ActivitySource("Npgsql");
        using var provider = Sdk.CreateTracerProviderBuilder()
            .AddSource(source.Name)
            .AddProcessor(new ExportPolicy())
            .Build();
        using var span = source.StartActivity("command", ActivityKind.Client)!;
        span.SetTag("db.query.text", sql);
        span.SetTag("db.query.parameter.id", parameter);
        span.SetEndTime(span.StartTimeUtc.AddMilliseconds(100));
        span.Stop();

        span.Recorded.Should().BeTrue();
        return span;
    }
}
