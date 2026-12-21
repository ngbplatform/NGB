using System.Collections.Frozen;
using System.Text;
using System.Text.RegularExpressions;

namespace NGB.OpenTelemetry;

/// <summary>Only a recognized SQL shape may be exported. Never copy an unknown token into a span.</summary>
internal static class SqlQuerySanitizer
{
    private const string UnknownCommand = "command";
    private const string ParameterMarker = "?";
    private const string NumericParameterOrLiteral = @"^\$[0-9]+$|^[0-9]+$";

    // Bound parsing work before splitting and normalizing driver-provided text.
    private const int MaxInputLength = 8192;
    private const int MaxTokenLength = 128;

    // Budget for the final attribute, including spaces between normalized tokens.
    private const int MaxShapeLength = 2048;

    // A restricted second pass for joins, CTEs and aggregates. The last alternative
    // consumes every unsupported non-space character so nothing can be skipped.
    private static readonly Regex StructuralTokens = new(
        @"[A-Za-z_][A-Za-z_0-9]*|@[A-Za-z_][A-Za-z_0-9]*|\$[0-9]+|[0-9]+|<>|<=|>=|\S",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly FrozenSet<string> StructuralKeywords = new[]
    {
        "WITH", "RECURSIVE", "JOIN", "LEFT", "RIGHT", "INNER", "OUTER", "FULL", "CROSS", "ON",
        "DISTINCT", "GROUP", "HAVING", "UNION", "ALL", "OFFSET", "COUNT", "SUM", "AVG", "MIN", "MAX",
        "COALESCE", "FILTER", "OVER", "PARTITION", "CASE", "WHEN", "THEN", "ELSE", "END", ".", ",", "<=", ">="
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> RegisteredTables = new[]
    {
        "documents", "catalog_items", "platform_outbox_events", "platform_outbox_consumer_state"
    }.ToFrozenSet(StringComparer.Ordinal);

    public static string QueryShape(string? sql)
    {
        if (sql is null || sql.Length > MaxInputLength)
            return UnknownCommand;

        var words = sql.Trim().TrimEnd(';').Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return UnknownCommand;

        var operation = words[0].ToUpperInvariant();
        if (operation is not ("SELECT" or "INSERT" or "UPDATE" or "DELETE" or "WITH"))
            return UnknownCommand;

        if (sql.Contains("--", StringComparison.Ordinal) || sql.Contains("/*", StringComparison.Ordinal))
            return operation;

        var shape = new StringBuilder();
        foreach (var word in words)
        {
            if (word.Length > MaxTokenLength)
                return operation;

            var normalized = NormalizeToken(word);
            var separator = shape.Length == 0 ? string.Empty : " ";
            if (normalized is null)
                return StructuralShape(sql, operation);

            if (shape.Length + separator.Length + normalized.Length > MaxShapeLength)
                return operation;

            shape.Append(separator).Append(normalized);
        }

        return shape.ToString();
    }

    private static string StructuralShape(string sql, string operation)
    {
        var shape = new StringBuilder();
        var registeredTable = false;
        var input = sql.AsSpan().Trim().TrimEnd(';');

        foreach (var match in StructuralTokens.EnumerateMatches(input))
        {
            if (match.Length > MaxTokenLength)
                return operation;

            var word = input.Slice(match.Index, match.Length).ToString();
            var normalized = NormalizeToken(word);
            if (normalized is null)
            {
                var keyword = word.ToUpperInvariant();
                if (StructuralKeywords.Contains(keyword))
                    normalized = keyword;
                else if (char.IsAsciiLetter(word[0]) || word[0] == '_')
                    normalized = "_";
                else
                    return operation;
            }

            registeredTable |= RegisteredTables.Contains(normalized);

            if (shape.Length > 0)
                shape.Append(' ');
            if (shape.Length + normalized.Length > MaxShapeLength)
                return operation;

            shape.Append(normalized);
        }

        return registeredTable ? shape.ToString() : operation;
    }

    private static string? NormalizeToken(string word)
    {
        var token = word.ToLowerInvariant();
        if (token is "select" or "from" or "where" or "and" or "or" or "for" or "update"
            or "insert" or "into" or "values" or "delete" or "limit" or "order" or "by"
            or "set" or "returning" or "as" or "in" or "asc" or "desc" or "is" or "null"
            or "not" or "skip" or "locked" or "=" or "<>" or ">" or "<" or "*" or "(" or ")")
        {
            return token.ToUpperInvariant();
        }

        var identifier = token.TrimEnd(',');
        if (RegisteredTables.Contains(identifier) || identifier is "id" or "document_id" or "version" or "status" or "type_code")
            return token;

        if (token.StartsWith('@') || Regex.IsMatch(token, NumericParameterOrLiteral))
            return ParameterMarker;

        return null;
    }
}
