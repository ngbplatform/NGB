using System.Buffers;
using System.Diagnostics;
using NGB.Tools.Diagnostics;
using OpenTelemetry;

namespace NGB.OpenTelemetry;

/// <summary>Project spans before the SDK batch processor can enqueue the original values.</summary>
internal sealed class ExportPolicy : BaseProcessor<Activity>
{
    private const int MinHttpStatusCode = 100;
    private const int MaxHttpStatusCode = 599;
    private const int SqlStateLength = 5;

    // NGB limits metadata size independently of the SDK's general attribute limits.
    private const int MaxHttpRouteLength = 256;
    private const int MaxDiagnosticCodeLength = 160;

    private const string HttpDisplayName = "HTTP";
    private const string ExceptionEvent = "exception";
    private const string FirstResponseEvent = "received-first-response";
    private const string RedactedExceptionMessage = "Operation failed.";

    // Only the span name needs a bounded vocabulary. The statement is a separate attribute.
    private static readonly SearchValues<char> OperationSeparators = SearchValues.Create(" \t\n\r\f\v(;");

    private static readonly string[] DatabaseOperations =
    [
        "SELECT", "INSERT", "UPDATE", "DELETE", "WITH", "MERGE", "CALL", "COPY",
        "CREATE", "ALTER", "DROP", "TRUNCATE", "EXPLAIN"
    ];

    // Retain standalone database work when it is slow enough to investigate.
    private static readonly TimeSpan SlowDatabaseOperation = TimeSpan.FromMilliseconds(100);

    private readonly ActivityListener _exceptions = new()
    {
        ShouldListenTo = source => TelemetrySources.IsTransport(source.Name)
            || source.Name is DiagnosticSources.Operations or DiagnosticSources.DocumentActionsWorkCenter,
        ExceptionRecorder = RecordException
    };

    public ExportPolicy()
    {
        ActivitySource.AddActivityListener(_exceptions);
    }

    private static void RecordException(Activity activity, Exception error, ref TagList tags)
    {
        tags.Clear();
        tags.Add(TelemetryAttributes.ExceptionMessage, RedactedExceptionMessage);
        tags.Add(TelemetryAttributes.ExceptionType, error.GetType().Name);
        tags.Add(TelemetryAttributes.ExceptionStackTrace, string.Empty);
    }

    public override void OnEnd(Activity activity)
    {
        // A null value falls back to the parent's tracestate while the child is being exported.
        activity.TraceStateString = string.Empty;
        activity.SetStatus(activity.Status);

        // Events and links cannot be removed after creation. Drop the whole span
        // if their metadata cannot be exported safely.
        if (HasUnsafeMetadata(activity))
        {
            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
            return;
        }

        var source = activity.Source.Name;
        if (IsRoutineDatabaseRoot(activity, source))
        {
            activity.ActivityTraceFlags &= ~ActivityTraceFlags.Recorded;
            return;
        }

        if (!TelemetrySources.IsTransport(source))
        {
            activity.DisplayName = activity.OperationName;
            FilterTags(activity, IsOperationTag);
            return;
        }

        var sql = activity.GetTagItem(TelemetryAttributes.DbQueryText) as string;
        FilterTags(activity, IsTransportTag);

        if (source == TelemetrySources.Npgsql)
        {
            activity.DisplayName = $"{DiagnosticValues.PostgreSql} {DatabaseOperation(sql)}";
            if (!string.IsNullOrWhiteSpace(sql))
            {
                // Keep Npgsql's CommandText verbatim. Never collect or interpolate bound parameter values.
                activity.SetTag(TelemetryAttributes.DbQueryText, sql);
                activity.SetTag(TelemetryAttributes.SqlFingerprint, SqlQueryFingerprint.Create(sql));
            }
        }
        else
        {
            var route = activity.GetTagItem(TelemetryAttributes.HttpRoute) as string;
            activity.DisplayName = route is null ? HttpDisplayName : $"{HttpDisplayName} {route}";
        }
    }

    private static string DatabaseOperation(string? sql)
    {
        var text = sql.AsSpan().TrimStart();
        var end = text.IndexOfAny(OperationSeparators);
        var token = end < 0 ? text : text[..end];

        foreach (var operation in DatabaseOperations)
        {
            if (token.Equals(operation, StringComparison.OrdinalIgnoreCase))
                return operation;
        }

        return "command";
    }

    private static bool IsRoutineDatabaseRoot(Activity activity, string source)
    {
        if (source != TelemetrySources.Npgsql
            && !(source == DiagnosticSources.Operations && activity.OperationName
                     is DiagnosticOperations.TransactionBeginTransaction
                     or DiagnosticOperations.TransactionCommit))
        {
            return false;
        }

        // Decide at completion, when failures, timings and explicit error events are known.
        return activity.ParentSpanId == default
            && activity.Status != ActivityStatusCode.Error
            && activity.Duration < SlowDatabaseOperation
            && activity.GetTagItem(TelemetryAttributes.DbResponseStatusCode) is null
            && activity.GetTagItem(DiagnosticAttributes.Outcome) is null
            // Npgsql emits this timing marker on normal reads. HasUnsafeMetadata already checked its tags.
            && (source == TelemetrySources.Npgsql
                ? activity.Events.All(item => item.Name == FirstResponseEvent)
                : !activity.Events.Any())
            && !activity.Links.Any();
    }

    private static void FilterTags(Activity activity, Func<string, object?, bool> allowed)
    {
        List<string>? remove = null;
        foreach (var tag in activity.TagObjects)
        {
            if (!allowed(tag.Key, tag.Value))
                (remove ??= []).Add(tag.Key);
        }

        if (remove is null)
            return;

        foreach (var key in remove)
            activity.SetTag(key, null);
    }

    private static bool IsTransportTag(string key, object? value)
        => key switch
        {
            TelemetryAttributes.HttpRequestMethod => DiagnosticValues.IsHttpMethod(value),
            TelemetryAttributes.HttpRoute => value is string { Length: > 0 and <= MaxHttpRouteLength } route
                && !route.Contains('=')
                && !route.Contains('@')
                && !route.Any(char.IsControl),
            TelemetryAttributes.HttpResponseStatusCode => value is >= MinHttpStatusCode and <= MaxHttpStatusCode
                or long and >= MinHttpStatusCode and <= MaxHttpStatusCode,
            TelemetryAttributes.DbSystemName => value is DiagnosticValues.PostgreSql,
            TelemetryAttributes.DbResponseStatusCode => value is string { Length: SqlStateLength } state
                && state.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c)),
            TelemetryAttributes.NetworkProtocolVersion => value is "1" or "1.0" or "1.1" or "2" or "3",
            _ => false
        };

    private static bool IsOperationTag(string key, object? value)
    {
        if (DiagnosticAttributes.IsApplicationIdentifier(key) || key == DiagnosticAttributes.RunId)
            return Guid.TryParse(value as string, out _);

        if (DiagnosticAttributes.IsApplicationCount(key) || key == DiagnosticAttributes.Attempt)
            return value is int or long;

        return key switch
        {
            DiagnosticAttributes.HangfireJobId => long.TryParse(value as string, out _),
            DiagnosticAttributes.OperationCode
                or DiagnosticAttributes.StageCode
                or DiagnosticAttributes.DocumentType
                or DiagnosticAttributes.DocumentAction
                or DiagnosticAttributes.Outcome
                or DiagnosticAttributes.TemplateKind
                or DiagnosticAttributes.MessagingSystem
                or DiagnosticAttributes.MessagingDestinationName
                or DiagnosticAttributes.MessagingMessageType
                or DiagnosticAttributes.PolicyType
                or DiagnosticAttributes.ToolName
                or DiagnosticAttributes.LockCategory
                => value is string code && IsCode(code),
            _ => false
        };
    }

    private static bool HasUnsafeMetadata(Activity activity)
    {
        // AddTag permits duplicate keys. SetTag(key, null) only removes the first
        // match, so a mixed pair could otherwise leave the rejected value behind.
        HashSet<string>? keys = null;
        foreach (var tag in activity.EnumerateTagObjects())
        {
            keys ??= new HashSet<string>(StringComparer.Ordinal);
            if (!keys.Add(tag.Key))
                return true;
        }

        foreach (var link in activity.Links)
        {
            if (link.Context.TraceState is not null || link.Tags?.Any() == true)
                return true;
        }

        foreach (var item in activity.Events)
        {
            if (item.Name == FirstResponseEvent && !item.Tags.Any())
                continue;

            if (item.Name != ExceptionEvent)
                return true;

            foreach (var tag in item.Tags)
            {
                if (tag is { Key: TelemetryAttributes.ExceptionMessage, Value: RedactedExceptionMessage })
                    continue;

                if (tag is { Key: TelemetryAttributes.ExceptionStackTrace, Value: "" })
                    continue;

                if (tag is { Key: TelemetryAttributes.ExceptionType, Value: string type }
                    && type.EndsWith(DiagnosticValues.ExceptionSuffix, StringComparison.Ordinal)
                    && IsCode(type))
                {
                    continue;
                }

                return true;
            }
        }

        return false;
    }

    private static bool IsCode(string value)
        => value.Length is > 0 and <= MaxDiagnosticCodeLength && value.All(DiagnosticValues.IsIdentifierCharacter);

    protected override void Dispose(bool disposing)
    {
        _exceptions.Dispose();

        base.Dispose(disposing);
    }
}
