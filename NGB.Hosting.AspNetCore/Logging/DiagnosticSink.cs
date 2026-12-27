using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Logging;
using NGB.Tools.Diagnostics;
using Serilog.Core;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Parsing;

namespace NGB.Hosting.AspNetCore.Logging;

/// <summary>
/// Project the event before either sink renders it. Filters and property enrichers
/// alone cannot remove exception text or a dynamically constructed message template.
/// </summary>
internal sealed class DiagnosticSink(Logger output, string application, ILogger? logs) : ILogEventSink, IDisposable
{
    // Preallocate for a typical projected event. This is not a property count limit.
    private const int InitialPropertyCapacity = 12;
    private const int MaxSourceContextLength = 160;
    private const int MaxRequestIdentifierLength = 64;
    private const int MaxJobIdLength = 96;
    private const int MaxExceptionTypeLength = 96;

    private const string RequestLoggingSource = "Serilog.AspNetCore.RequestLoggingMiddleware";
    private const string HttpComponent = "HTTP";
    private const string MicrosoftComponent = "Microsoft";
    private const string HangfireComponent = "Hangfire";
    private const string ApplicationComponent = "Application";

    private static readonly MessageTemplateParser Parser = new();
    private static readonly MessageTemplate Request =
        Parser.Parse("HTTP {RequestMethod} responded {StatusCode} in {Elapsed:0.0000} ms");
    private static readonly MessageTemplate RoutedRequest =
        Parser.Parse("HTTP {RequestMethod} {RequestRoute} responded {StatusCode} in {Elapsed:0.0000} ms");
    private static readonly MessageTemplate Failure = Parser.Parse("{SourceContext} failed with {ExceptionType}");
    private static readonly MessageTemplate Job =
        Parser.Parse("Background job {JobId} finished with {Outcome} in {DurationMs} ms");
    private static readonly MessageTemplate Delivery =
        Parser.Parse("Outbox delivery {EventId} failed on attempt {Attempt} with {ExceptionType}");
    private static readonly MessageTemplate Event = Parser.Parse("Diagnostic event from {SourceContext}");
    private static readonly MessageTemplate InfrastructureEvent = Parser.Parse("{EventCode} from {SourceContext}");
    private static readonly MessageTemplate InfrastructureFailure =
        Parser.Parse("{EventCode} from {SourceContext} with {ExceptionType}");

    public void Emit(LogEvent logEvent)
    {
        var projected = Project(logEvent);
        // Use the host identity, never an Application field supplied by a scope or message.
        projected.AddPropertyIfAbsent(new LogEventProperty(ApplicationComponent, new ScalarValue(application)));
        output.Write(projected);

        var level = LevelConvert.ToExtensionsLevel(projected.Level);
        if (logs is null || !logs.IsEnabled(level))
            return;

        var record = new DiagnosticLogRecord(
            projected.RenderMessage(CultureInfo.InvariantCulture),
            projected.Timestamp.UtcDateTime,
            projected.TraceId.GetValueOrDefault(),
            projected.SpanId.GetValueOrDefault(),
            projected.Properties.Count);

        foreach (var (key, value) in projected.Properties)
        {
            record.Add(new KeyValuePair<string, object?>(key, ((ScalarValue)value).Value));
        }

        logs.Log(level, default, record, null, static (entry, _) => entry.Message);
    }

    internal static LogEvent Project(LogEvent input)
    {
        var properties = new List<LogEventProperty>(InitialPropertyCapacity);
        var source = GetScalar(input, DiagnosticLogProperties.SourceContext) as string;
        var component = GetComponent(source);

        properties.Add(new LogEventProperty(DiagnosticLogProperties.SourceContext, new ScalarValue(component)));

        var eventCode = DiagnosticEvents.CodeFor(input.MessageTemplate.Text);
        if (eventCode is not null)
            properties.Add(new LogEventProperty(DiagnosticLogProperties.EventCode, new ScalarValue(eventCode)));

        foreach (var (key, value) in input.Properties)
        {
            if (value is ScalarValue { Value: { } scalar } && IsAllowedProperty(key, scalar, component))
                properties.Add(new LogEventProperty(key, value));
        }

        var error = input.Exception?.GetType().Name 
            ?? GetScalar(input, DiagnosticLogProperties.ExceptionType) as string;

        if (error is not null)
        {
            if (error.Length > MaxExceptionTypeLength
                || !error.EndsWith(DiagnosticValues.ExceptionSuffix, StringComparison.Ordinal)
                || !error.All(DiagnosticValues.IsIdentifierCharacter))
            {
                error = DiagnosticValues.ExceptionSuffix;
            }

            properties.Add(new LogEventProperty(DiagnosticLogProperties.ExceptionType, new ScalarValue(error)));
        }

        return new LogEvent(
            input.Timestamp,
            input.Level,
            null,
            SelectTemplate(component, eventCode, error, properties),
            properties,
            input.TraceId ?? Activity.Current?.TraceId ?? default,
            input.SpanId ?? Activity.Current?.SpanId ?? default);
    }

    private static string GetComponent(string? source)
        => source switch
        {
            RequestLoggingSource => HttpComponent,
            _ when source?.StartsWith(DiagnosticSources.Prefix, StringComparison.Ordinal) == true
                && source.Length <= MaxSourceContextLength
                && source.All(DiagnosticValues.IsIdentifierCharacter) => source,
            _ when source?.StartsWith(MicrosoftComponent + ".", StringComparison.Ordinal) == true => MicrosoftComponent,
            _ when source?.StartsWith(HangfireComponent + ".", StringComparison.Ordinal) == true => HangfireComponent,
            _ => ApplicationComponent
        };

    private static bool IsAllowedProperty(string key, object scalar, string component)
        => key switch
        {
            DiagnosticLogProperties.DocumentId
                or DiagnosticLogProperties.UserId
                or DiagnosticLogProperties.EventId
                or DiagnosticLogProperties.RunId
                or DiagnosticLogProperties.ExecutionId
                or DiagnosticLogProperties.CorrelationId
                or DiagnosticLogProperties.CausationId
                or DiagnosticLogProperties.TaskId
                or DiagnosticLogProperties.CatalogItemId
                => scalar is Guid || (scalar is string id && Guid.TryParse(id, out _)),
            DiagnosticLogProperties.RequestId or DiagnosticLogProperties.ConnectionId
                => scalar is string { Length: <= MaxRequestIdentifierLength } requestId
                    && requestId.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'Z' or ':'),
            DiagnosticLogProperties.JobId => scalar is string { Length: <= MaxJobIdLength } job
                && job.All(DiagnosticValues.IsIdentifierCharacter),
            DiagnosticLogProperties.RequestMethod => DiagnosticValues.IsHttpMethod(scalar),
            DiagnosticLogProperties.RequestRoute => component == HttpComponent && DiagnosticValues.IsHttpRoute(scalar),
            DiagnosticLogProperties.Outcome => DiagnosticJobOutcomes.IsKnown(scalar),
            DiagnosticLogProperties.StatusCode
                or DiagnosticLogProperties.Attempt
                or DiagnosticLogProperties.DurationMs
                or DiagnosticLogProperties.Elapsed
                or DiagnosticLogProperties.ThreadId
                or DiagnosticLogProperties.LeaseCount
                or DiagnosticLogProperties.CandidateCount
                or DiagnosticLogProperties.CreatedCount
                or DiagnosticLogProperties.SkippedExistingCount
                or DiagnosticLogProperties.CleanedUpDraftCount
                or DiagnosticLogProperties.FailedCount
                => scalar is int or long or double or float,
            _ => false
        };

    private static MessageTemplate SelectTemplate(
        string component,
        string? eventCode,
        string? error,
        List<LogEventProperty> properties)
    {
        if (component == HttpComponent)
            return properties.Exists(p => p.Name == DiagnosticLogProperties.RequestRoute) 
                ? RoutedRequest
                : Request;

        if (eventCode is not null)
            return error is null ? InfrastructureEvent : InfrastructureFailure;

        if (error is not null)
        {
            return properties.Exists(p => p.Name == DiagnosticLogProperties.Attempt)
                && properties.Exists(p => p.Name == DiagnosticLogProperties.EventId)
                    ? Delivery
                    : Failure;
        }

        return properties.Exists(p => p.Name == DiagnosticLogProperties.Outcome)
            && properties.Exists(p => p.Name == DiagnosticLogProperties.JobId)
                ? Job
                : Event;
    }

    private static object? GetScalar(LogEvent input, string key)
        => input.Properties.TryGetValue(key, out var value) && value is ScalarValue scalar ? scalar.Value : null;

    public void Dispose() => output.Dispose();
}
