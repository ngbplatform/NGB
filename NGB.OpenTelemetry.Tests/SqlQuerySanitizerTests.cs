using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class SqlQuerySanitizerTests
{
    // A fixed prefix of 2046 characters leaves room for one space and one normalized character.
    private static readonly string Prefix = "SELECT " + string.Concat(Enumerable.Repeat("id, ", 509)) + "id,";

    [Fact]
    public void Last_token_and_its_separator_must_fit_in_the_normalized_shape()
    {
        var exact = Prefix + " *";
        var overflow = Prefix + " id";

        Assert.Equal(2048, exact.Length);
        Assert.Equal(2049, overflow.Length);
        Assert.Equal(exact, SqlQuerySanitizer.QueryShape(exact));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape(overflow));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape(exact + " FROM documents"));
    }

    [Fact]
    public void Shape_budget_applies_after_placeholder_normalization()
    {
        var parameter = "@" + new string('a', 127);
        Assert.Equal(Prefix + " ?", SqlQuerySanitizer.QueryShape(Prefix + " " + parameter));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape(Prefix + " " + parameter + "x"));
    }

    [Fact]
    public void Input_budget_applies_before_whitespace_normalization()
    {
        var exact = "select id".PadRight(8192);
        Assert.Equal("SELECT id", SqlQuerySanitizer.QueryShape(exact));
        Assert.Equal("command", SqlQuerySanitizer.QueryShape(exact + " "));
    }

    [Theory]
    [InlineData("SELECT id FROM documents WHERE id = @id", "563de4693b8b92d53f69394b")]
    [InlineData("select id from documents where id = 42", "563de4693b8b92d53f69394b")]
    [InlineData("SELECT 'sensitive'", "6e4261695ad1aa36aac75303")]
    public void Fingerprints_preserve_existing_grouping_keys(string sql, string expected)
    {
        var shape = SqlQuerySanitizer.QueryShape(sql);

        Assert.Equal(expected, SqlQueryFingerprint.Create(shape));
    }

    [Fact]
    public void Joins_ctes_and_aggregates_preserve_structure_without_private_names_or_values()
    {
        var first = SqlQuerySanitizer.QueryShape(
            "  SELECT COUNT(d.id) FROM documents d LEFT JOIN catalog_items _c ON d.private_key=_c.id WHERE d.version >= 123;");
        var second = SqlQuerySanitizer.QueryShape(
            "SELECT count(t.id) FROM documents t LEFT JOIN catalog_items b ON t.canary = b.id WHERE t.version >= $1");
        var grouped = SqlQuerySanitizer.QueryShape(
            "WITH private_cte AS (SELECT status, SUM(private_amount) FROM documents GROUP BY status) SELECT * FROM private_cte");

        Assert.Equal("SELECT COUNT ( _ . id ) FROM documents _ LEFT JOIN catalog_items _ ON _ . _ = _ . id WHERE _ . version >= ?", first);
        Assert.Equal(first, second);
        Assert.Equal("WITH _ AS ( SELECT status , SUM ( _ ) FROM documents GROUP BY status ) SELECT * FROM _", grouped);
        Assert.NotEqual(SqlQueryFingerprint.Create(first), SqlQueryFingerprint.Create(grouped));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape("SELECT COUNT(*) FROM documents WHERE id = 'canary'"));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape("SELECT COUNT(*) FROM documents WHERE id = $abc$canary$abc$"));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape("SELECT COUNT(*) FROM documents; SELECT 1"));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape("SELECT COUNT(*) FROM documents " + new string('x', 129)));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape("SELECT COUNT(*) FROM documents " + string.Concat(Enumerable.Repeat("id ", 700))));
    }

    [Fact]
    public void Overlong_shape_exports_only_the_operation_and_its_fingerprint()
    {
        using var policy = new ExportPolicy();
        using var source = new ActivitySource("Npgsql");
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(source.Name).Build();
        using var span = source.StartActivity("original")!;
        span.SetTag("db.query.text", Prefix + " id");

        policy.OnEnd(span);

        Assert.Equal("SELECT", span.GetTagItem("db.query.text"));
        Assert.Equal("postgresql SELECT", span.DisplayName);
        Assert.Equal("6e4261695ad1aa36aac75303", span.GetTagItem("ngb.sql.fingerprint"));
    }
}
