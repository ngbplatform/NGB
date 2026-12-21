using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.Extensions.Configuration;
using NGB.Hosting.AspNetCore.Logging;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class PolicyTests
{
    [Fact]
    public void Hosts_without_entry_assembly_metadata_omit_the_application_version()
    {
        var assembly = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName("UnversionedHost"), AssemblyBuilderAccess.RunAndCollect);

        Assert.Null(DependencyInjection.ApplicationVersion(null));
        Assert.Null(DependencyInjection.ApplicationVersion(assembly));
        Assert.NotEmpty(DependencyInjection.ApplicationVersion(typeof(PolicyTests).Assembly)!);
    }

    [Fact]
    public void Document_actions_record_only_sanitized_exceptions()
    {
        using var policy = new ExportPolicy();
        using var source = new ActivitySource("NGB.Platform.DocumentActionsWorkCenter");
        using var provider = Sdk.CreateTracerProviderBuilder().AddNgbSources().Build();
        using var span = source.StartActivity("document.action.execute")!;
        span.AddException(new InvalidOperationException("private value", new Exception("private nested")));

        var exception = Assert.Single(span.Events);
        Assert.DoesNotContain(exception.Tags, tag => tag.Value?.ToString()?.Contains("private") == true);
        Assert.Contains(exception.Tags, tag => tag.Key == "exception.type" && Equals(tag.Value, "InvalidOperationException"));
    }

    [Theory]
    [InlineData("http://127.0.0.1:4318", "Grpc")]
    [InlineData("http://localhost/prefix", "Grpc")]
    [InlineData("http://localhost/v1/traces/", "HttpProtobuf")]
    [InlineData("http://localhost:4318/?secret=value", "HttpProtobuf")]
    [InlineData("http://localhost:4318/#secret", "HttpProtobuf")]
    [InlineData("not a URL", "HttpProtobuf")]
    public void InvalidTransportCombinationsDoNotExposeTheAddress(string endpoint, string protocol)
    {
        var configuration = new ConfigurationManager
        {
            ["Observability:Enabled"] = "true",
            ["Observability:Otlp:Protocol"] = protocol,
            ["Observability:Otlp:Endpoint"] = endpoint
        };

        var error = Assert.Throws<NgbConfigurationViolationException>(() => ObservabilityOptions.Read(configuration, "app"));
        Assert.DoesNotContain(endpoint, error.Message);
    }

    [Theory]
    [InlineData("0", 0)]
    [InlineData("0.15", 0.15)]
    [InlineData("1", 1)]
    public void ConfigurationUsesLocalDefaultsAndAllowsFractionalRatios(string ratio, double expected)
    {
        var configuration = new ConfigurationManager
        {
            ["Observability:Enabled"] = "true",
            ["Observability:Tracing:SamplingRatio"] = ratio,
            ["OTEL_RESOURCE_ATTRIBUTES"] = "owner=private"
        };
        var options = Assert.IsType<ObservabilityOptions>(ObservabilityOptions.Read(configuration, "app_host-1"));
        Assert.Equal("app_host-1", options.ServiceName);
        Assert.Equal(4318, options.Endpoint.Port);
        Assert.Equal(expected, options.Ratio);
        Assert.Throws<NgbConfigurationViolationException>(() => ObservabilityOptions.Read(configuration, null!));
        Assert.Throws<NgbConfigurationViolationException>(() => ObservabilityOptions.Read(configuration, ""));
        Assert.Throws<NgbConfigurationViolationException>(() => ObservabilityOptions.Read(configuration, new string('a', 129)));
    }

    [Fact]
    public void Otlp_accepts_bounded_headers_and_preserves_the_base_path_for_both_signals()
    {
        var name = new string('a', 128);
        var headers = "x=" + new string('s', 8190);
        var configuration = new ConfigurationManager
        {
            ["Observability:Enabled"] = "true",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "https://collector.example/ingest/",
            ["OTEL_EXPORTER_OTLP_HEADERS"] = headers
        };
        var options = Assert.IsType<ObservabilityOptions>(ObservabilityOptions.Read(configuration, name));
        var traces = new OtlpExporterOptions();
        var metrics = new OtlpExporterOptions();

        options.ConfigureTraces(traces);
        options.ConfigureMetrics(metrics);

        Assert.Equal(name, options.ServiceName);
        Assert.Equal(new Uri("https://collector.example/ingest/v1/traces"), traces.Endpoint);
        Assert.Equal(new Uri("https://collector.example/ingest/v1/metrics"), metrics.Endpoint);
        foreach (var exporter in new[] { traces, metrics })
        {
            Assert.Equal(3000, exporter.TimeoutMilliseconds);
            Assert.Equal(headers, exporter.Headers);
        }

        configuration["OTEL_EXPORTER_OTLP_HEADERS"] = headers + "x";
        var error = Assert.Throws<NgbConfigurationViolationException>(() => ObservabilityOptions.Read(configuration, name));
        Assert.DoesNotContain(headers, error.Message);
    }

    [Fact]
    public void EnvironmentOverridesDoNotCrossHostOrCultureBoundaries()
    {
        var prior = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var api = new ConfigurationManager
            {
                ["Observability:Enabled"] = "true",
                ["Observability:Tracing:SamplingRatio"] = "0.125",
                ["Observability:Otlp:Protocol"] = "Grpc",
                ["Observability:Otlp:Endpoint"] = "http://localhost:4317",
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "https://receiver.example/prefix",
                ["OTEL_EXPORTER_OTLP_PROTOCOL"] = "http/protobuf",
                ["OTEL_EXPORTER_OTLP_HEADERS"] = "x_test-header=synthetic",
                ["OTEL_RESOURCE_ATTRIBUTES"] = "service.name=resource",
                ["OTEL_SERVICE_NAME"] = "api.host-1"
            };
            var worker = new ConfigurationManager
            {
                ["Observability:Enabled"] = "true",
                ["Observability:Otlp:Protocol"] = "Grpc",
                ["OTEL_RESOURCE_ATTRIBUTES"] = "owner=ignored, service.name=worker"
            };
            var watchdog = new ConfigurationManager
            {
                ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "invalid"
            };

            var server = Assert.IsType<ObservabilityOptions>(ObservabilityOptions.Read(api, "server"));
            var jobs = Assert.IsType<ObservabilityOptions>(ObservabilityOptions.Read(worker, "jobs"));
            Assert.Null(ObservabilityOptions.Read(watchdog, "watchdog"));
            Assert.Equal(0.125, server.Ratio);
            Assert.Equal("api.host-1", server.ServiceName);
            Assert.Equal("https://receiver.example/prefix", server.Endpoint.AbsoluteUri);
            Assert.Equal("worker", jobs.ServiceName);
            Assert.Equal(4317, jobs.Endpoint.Port);
            Assert.Null(jobs.Headers);
            Assert.Equal(1, jobs.Ratio);

            api["OTEL_EXPORTER_OTLP_HEADERS"] = "x=" + new string('x', 8191);
            var error = Assert.Throws<NgbConfigurationViolationException>(() => ObservabilityOptions.Read(api, "api"));
            Assert.DoesNotContain("x=", error.Message);
        }
        finally
        {
            CultureInfo.CurrentCulture = prior;
        }
    }

    [Fact]
    public void RandomInputsDoNotCreateMetricSeriesOrStartActivitiesWithoutSubscribers()
    {
        var dimensions = new HashSet<(string? Code, string? Outcome)>();
        var count = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == NgbDiagnostics.MeterName)
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
        {
            Assert.Equal("ngb.application.operation.duration", instrument.Name);
            Assert.Equal(2, tags.Length);
            Assert.Equal("operation.code", tags[0].Key);
            Assert.Equal("outcome", tags[1].Key);
            dimensions.Add((tags[0].Value as string, tags[1].Value as string));
            count++;
        });
        listener.Start();

        var ambient = Activity.Current;
        using var registry = new NgbDiagnostics(["demo.operation"], ["plan"]);
        for (var index = 0; index < 10000; index++)
        {
            var id = Guid.NewGuid();
            var code = $"demo.{id:N}";
            using var operation = registry.StartOperation(code);
            operation.SetAttribute("document.id", id);
            operation.SetAttribute("item.count", index);
            Assert.Null(operation.StartStage(code));
            Assert.Same(ambient, Activity.Current);
            operation.Complete();
        }

        Assert.Equal(10000, count);
        Assert.Equal(("unknown", "success"), Assert.Single(dimensions));
        var excessive = Enumerable.Range(0, 513).Select(value => $"demo.{value}");
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics(excessive, []));
    }

    [Fact]
    public void Operations_and_stages_have_separate_limits_while_custom_instruments_share_one()
    {
        var codes = Enumerable.Range(0, 511).Select(index => $"demo.code{index}").ToList();
        var lastCode = new string('x', 96);
        codes.Add(lastCode);
        var counters = Enumerable.Range(0, 511).ToDictionary(index => $"demo.count{index}", _ => "s");
        var measurements = new Dictionary<string, string> { ["demo.time"] = new string('u', 32) };
        using var provider = Sdk.CreateTracerProviderBuilder().AddNgbSources().Build();
        using var diagnostics = new NgbDiagnostics(codes, codes, counters, measurements);
        using var operation = diagnostics.StartOperation(lastCode);

        Assert.Equal(lastCode, Activity.Current!.GetTagItem("operation.code"));
        using (operation.StartStage(lastCode))
            Assert.Equal(lastCode, Activity.Current!.GetTagItem("stage.code"));

        measurements.Add("demo.extra", "s");
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics([], [], counters, measurements));
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics([], codes.Append("demo.extra")));
    }

    [Fact]
    public void Custom_instruments_require_an_application_prefix()
    {
        var counters = new Dictionary<string, string> { ["requests"] = "{request}" };

        Assert.Throws<ArgumentException>(() => new NgbDiagnostics([], [], counters));
    }

    [Fact]
    public void Platform_spans_keep_supported_identifiers_codes_and_counts()
    {
        using var policy = new ExportPolicy();
        using var span = new Activity("application.operation").Start();
        var id = Guid.NewGuid().ToString("D");
        var attributes = new Dictionary<string, object>
        {
            ["document.id"] = id,
            ["execution.id"] = id,
            ["correlation.id"] = id,
            ["event.id"] = id,
            ["run.id"] = Guid.NewGuid().ToString("N"),
            ["hangfire.job.id"] = "123",
            ["item.count"] = 7L,
            ["success.count"] = 4L,
            ["failure.count"] = 1L,
            ["skipped.count"] = 2L,
            ["attempt"] = 1,
            ["operation.code"] = "pm.rent.generate",
            ["stage.code"] = "pm.rent.plan",
            ["ngb.document.type"] = "pm.rent_charge",
            ["ngb.document.action"] = "post",
            ["outcome"] = "success",
            ["template.kind"] = "standard",
            ["messaging.system"] = "postgresql",
            ["messaging.destination.name"] = "work-center",
            ["messaging.message.type"] = "document.action.completed.v1",
            ["policy.type"] = "CrmWorkCenterPolicy",
            ["lock.category"] = "document",
            ["mcp.tool.name"] = "ngb_read"
        };

        foreach (var pair in attributes)
            span.SetTag(pair.Key, pair.Value);

        span.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        span.AddEvent(new ActivityEvent("received-first-response"));
        policy.OnEnd(span);

        Assert.True(span.Recorded);
        Assert.Equal(attributes.Count, span.TagObjects.Count());
        foreach (var pair in attributes)
            Assert.Equal(pair.Value, span.GetTagItem(pair.Key));
    }

    [Fact]
    public void Platform_attributes_reject_wrong_types_and_malformed_codes()
    {
        using var policy = new ExportPolicy();
        using var span = new Activity("application.operation").Start();
        span.SetTag("outcome", 7);
        span.SetTag("attempt", "bad");
        span.SetTag("operation.code", "");
        span.SetTag("ngb.document.type", new string('x', 161));
        span.SetTag("hangfire.job.id", "not an id");
        span.SetTag("document.id", "not a guid");
        span.SetTag("stage.code", "name=value");
        span.SetTag("query", "private");

        policy.OnEnd(span);

        Assert.Empty(span.TagObjects);
    }

    [Theory]
    [InlineData("exception.type", 123)]
    [InlineData("exception.type", "private")]
    [InlineData("exception.type", "private Exception")]
    [InlineData("exception.message", "private")]
    [InlineData("exception.stacktrace", "private")]
    public void Untrusted_event_payload_prevents_export(string key, object value)
    {
        using var policy = new ExportPolicy();
        using var span = new Activity("application.operation").Start();
        span.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        span.AddEvent(new ActivityEvent("exception", tags: new ActivityTagsCollection { [key] = value }));

        policy.OnEnd(span);

        Assert.False(span.Recorded);
    }

    [Fact]
    public void Link_trace_state_prevents_export()
    {
        using var policy = new ExportPolicy();
        using var span = new Activity("work_center.outbox.project").Start();
        span.ActivityTraceFlags = ActivityTraceFlags.Recorded;
        var context = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(),
            ActivityTraceFlags.Recorded, "tenant=private");
        span.AddLink(new ActivityLink(context));

        policy.OnEnd(span);

        Assert.False(span.Recorded);
    }

    [Theory]
    [InlineData(null, "HTTP")]
    [InlineData("/api/item/{id}", "HTTP /api/item/{id}")]
    [InlineData("/api/item?token=canary", "HTTP")]
    [InlineData("canary@example.com", "HTTP")]
    [InlineData("/path\ncanary", "HTTP")]
    public void TransportAttributesKeepOnlyTheRouteTemplate(string? route, string expected)
    {
        using var policy = new ExportPolicy();
        using var source = new ActivitySource("Microsoft.AspNetCore");
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(source.Name).Build();
        using var span = source.StartActivity("raw canary", ActivityKind.Server)!;
        span.TraceStateString = "name=canary";
        span.SetTag("url.full", "https://localhost/?token=canary");
        span.SetTag("http.route", route);
        span.SetTag("http.request.method", "GET");
        span.SetTag("http.response.status_code", 204);
        span.SetTag("network.protocol.version", "1.1");
        span.SetStatus(ActivityStatusCode.Error, "canary");
        policy.OnEnd(span);

        Assert.Equal(expected, span.DisplayName);
        Assert.Equal(string.Empty, span.TraceStateString);
        Assert.Null(span.StatusDescription);
        Assert.Null(span.GetTagItem("url.full"));
        Assert.Equal("GET", span.GetTagItem("http.request.method"));
        Assert.Equal(204, span.GetTagItem("http.response.status_code"));
        Assert.Equal("1.1", span.GetTagItem("network.protocol.version"));
    }

    [Theory]
    [InlineData("HTTP validation", "unknown", 99, "not-a-version")]
    [InlineData("HEAD", "00000", 100, "1.1")]
    [InlineData("HEAD", "00000", 200, "1.1")]
    [InlineData("GET", "00000", 599, "1.1")]
    [InlineData("PATCH", "22001", 200, "1.1")]
    [InlineData("PUT", "22003", 200, "1.1")]
    [InlineData("OPTIONS", "XX000", 200, "1.1")]
    [InlineData("GET", "42P01", 600, "1.0")]
    [InlineData("POST", "23503", 201, "2")]
    [InlineData("DELETE", "42703", 404, "3")]
    [InlineData("TRACE", "", 500, "1")]
    public void TransportRejectsArbitraryMethodsAndBoundsIntegerStatusCodes(
        string method,
        string sqlState,
        long status,
        string version)
    {
        using var policy = new ExportPolicy();
        using var source = new ActivitySource("System.Net.Http");
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(source.Name).Build();
        using var activity = source.StartActivity("request")!;
        activity.SetTag("http.request.method", method);
        activity.SetTag("http.response.status_code", status);
        activity.SetTag("network.protocol.version", version);
        activity.SetTag("db.response.status_code", sqlState);
        policy.OnEnd(activity);
        Assert.Equal(status is >= 100 and < 600, activity.GetTagItem("http.response.status_code") is not null);
        Assert.Equal(method is not ("TRACE" or "HTTP validation"), activity.GetTagItem("http.request.method") is not null);
        Assert.Equal(version != "not-a-version", activity.GetTagItem("network.protocol.version") is not null);
        Assert.Equal(sqlState.Length == 5, activity.GetTagItem("db.response.status_code") is not null);
    }

    [Theory]
    [InlineData("INSERT INTO documents ( id, version ) VALUES ( @id @value ) RETURNING id",
        "INSERT INTO documents ( id, version ) VALUES ( ? ? ) RETURNING id")]
    [InlineData("UPDATE documents SET status = @status WHERE document_id <> 100 AND id > 1",
        "UPDATE documents SET status = ? WHERE document_id <> ? AND id > ?")]
    [InlineData("SELECT type_code AS status FROM platform_outbox_consumer_state WHERE id IS NOT NULL OR id < 7 ORDER BY id ASC LIMIT 10",
        "SELECT type_code AS status FROM platform_outbox_consumer_state WHERE id IS NOT NULL OR id < ? ORDER BY id ASC LIMIT ?")]
    [InlineData("SELECT id FROM documents WHERE id IN ( 1 ) ORDER BY id DESC",
        "SELECT id FROM documents WHERE id IN ( ? ) ORDER BY id DESC")]
    [InlineData("WITH private_cte AS ( SELECT 1 ) SELECT * FROM private_cte", "WITH")]
    [InlineData("DELETE FROM documents WHERE id = $key$canary$key$", "DELETE")]
    [InlineData("SELECT id FROM documents WHERE id = 'canary' OR id = 42", "SELECT")]
    public void DatabaseShapesKeepSupportedOperatorsAndOnlyRegisteredNames(string sql, string expected)
    {
        Assert.Equal(expected, SqlQuerySanitizer.QueryShape(sql));
    }

    [Fact]
    public void Routes_and_application_codes_keep_their_last_allowed_character()
    {
        using var policy = new ExportPolicy();
        using var source = new ActivitySource("Microsoft.AspNetCore");
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(source.Name).Build();
        using var request = source.StartActivity("request")!;
        var route = "/".PadRight(256, 'a');
        request.SetTag("http.route", route);
        policy.OnEnd(request);
        Assert.Equal("HTTP " + route, request.DisplayName);

        using var operation = new Activity("application.operation").Start();
        var code = new string('x', 160);
        operation.SetTag("ngb.document.type", code);
        policy.OnEnd(operation);
        Assert.Equal(code, operation.GetTagItem("ngb.document.type"));
    }

    [Fact]
    public void DatabaseIdentifiersAndStatementBudgetsFailClosed()
    {
        Assert.Equal("command", SqlQuerySanitizer.QueryShape(new string('a', 8193)));
        Assert.Equal("SELECT id FROM platform_outbox_events FOR UPDATE SKIP LOCKED",
            SqlQuerySanitizer.QueryShape("select id from platform_outbox_events for update skip locked"));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape("SELECT " + new string('a', 129)));
        Assert.Equal("SELECT", SqlQuerySanitizer.QueryShape("SELECT " + string.Concat(Enumerable.Repeat("id ", 700))));

        using var policy = new ExportPolicy();
        using var source = new ActivitySource("Npgsql");
        using var provider = Sdk.CreateTracerProviderBuilder().AddSource(source.Name).Build();
        using var span = source.StartActivity("postgresql canary")!;
        span.SetTag("db.system.name", "postgresql");
        span.SetTag("db.response.status_code", "42P01");
        span.SetTag("db.query.text", "SELECT id FROM documents WHERE id = 42");
        policy.OnEnd(span);
        Assert.Equal("42P01", span.GetTagItem("db.response.status_code"));
        Assert.Equal("postgresql", span.GetTagItem("db.system.name"));
        Assert.Equal("postgresql SELECT", span.DisplayName);
        Assert.Equal("SELECT id FROM documents WHERE id = ?", span.GetTagItem("db.query.text"));

        span.SetTag("db.response.status_code", "abcde");
        span.SetTag("db.system.name", "unknown");
        span.SetTag("http.response.status_code", 1000);
        span.SetTag("http.route", new string('x', 257));
        policy.OnEnd(span);
        Assert.Null(span.GetTagItem("db.response.status_code"));
        Assert.Null(span.GetTagItem("db.system.name"));
        span.SetTag("db.system.name", 17);
        span.SetTag("http.response.status_code", "500");
        span.SetTag("db.response.status_code", 23503);
        policy.OnEnd(span);
        Assert.Null(span.GetTagItem("db.system.name"));
        Assert.Null(span.GetTagItem("db.response.status_code"));
        Assert.Null(span.GetTagItem("http.response.status_code"));
        Assert.Null(span.GetTagItem("http.route"));
    }

    [Fact]
    public void UnrecordedContextSurvivesSerializationAndInvalidHeadersFallBackToANewRoot()
    {
        var expected = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-00";
        Assert.True(NgbTrace.TryParse(expected, out var parent));
        Assert.False(NgbTrace.TryParse(expected[..53] + "ff", out _));
        Assert.False(NgbTrace.TryParse("01" + expected[2..], out _));
        Assert.False(NgbTrace.TryParse(new string('0', 55), out _));
        Assert.False(NgbTrace.TryParse(null, out _));
        Assert.False(NgbTrace.TryParse(expected.Replace("00f067aa0ba902b7", "0000000000000000"), out _));
        Assert.Null(NgbTrace.Capture(null, false));
        using var current = new Activity("request").SetParentId(parent.TraceId, parent.SpanId, ActivityTraceFlags.None).Start();
        current.ActivityTraceFlags = ActivityTraceFlags.None;
        var captured = NgbTrace.Capture(null, true);
        Assert.EndsWith("-00", captured);
        Assert.True(NgbTrace.TryParse(captured, out var parsed));
        Assert.Equal(current.TraceId, parsed.TraceId);
        Assert.Equal(current.SpanId, parsed.SpanId);

        using var source = new ActivitySource("isolated");
        var scope = new NgbTrace.ConsumerScope(source, "job.execute", expected);
        Assert.Null(scope.Span);
        scope.Dispose();
        scope.Dispose();
        Assert.Same(current, Activity.Current);
    }

    [Fact]
    public void OnlyPlatformConsumersWithOneProducerLinkCanOverrideTheRootRatio()
    {
        var sampler = new NgbSampler(0);
        var link = new ActivityLink(new ActivityContext(ActivityTraceId.CreateRandom(),
            ActivitySpanId.CreateRandom(), ActivityTraceFlags.Recorded, isRemote: true));
        var unrelated = new SamplingParameters(default, ActivityTraceId.CreateRandom(),
            "application.operation", ActivityKind.Consumer, links: new[] { link });
        var ambiguous = new SamplingParameters(default, ActivityTraceId.CreateRandom(),
            "job.execute", ActivityKind.Consumer, links: new[] { link, link });

        Assert.Equal(SamplingDecision.Drop, sampler.ShouldSample(unrelated).Decision);
        Assert.Equal(SamplingDecision.Drop, sampler.ShouldSample(ambiguous).Decision);
        Assert.True(sampler.Shutdown());
    }

    [Fact]
    public void AThrowingListenerCannotStrandTheAmbientContext()
    {
        using var current = new Activity("poll").Start();
        using var source = new ActivitySource("isolated");
        using var listener = new ActivityListener
        {
            ShouldListenTo = item => item == source,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => throw new InvalidOperationException("listener")
        };
        ActivitySource.AddActivityListener(listener);
        using (var consumer = new NgbTrace.ConsumerScope(source, "job.execute", null))
        {
            Assert.Null(consumer.Span);
            Assert.Null(Activity.Current);
        }

        Assert.Same(current, Activity.Current);
    }

    [Fact]
    public void ApplicationAttributesStayOnTracesAndUnknownCodesAreBounded()
    {
        using var provider = Sdk.CreateTracerProviderBuilder().AddNgbSources().Build();
        using var meters = Sdk.CreateMeterProviderBuilder().AddNgbMeters().Build();
        using var registry = new NgbDiagnostics(["demo.operation"], ["plan"]);
        using var operation = registry.StartOperation("demo.operation");
        var span = Activity.Current!;
        var id = Guid.NewGuid();
        operation.SetAttribute("correlation.id", id);
        operation.SetAttribute("execution.id", id);
        operation.SetAttribute("failure.count", 1);
        operation.SetAttribute("success.count", 16);
        operation.SetAttribute("event.id", id);
        operation.SetAttribute("skipped.count", 17);
        operation.SetAttribute("raw", 777);
        operation.SetAttribute("unknown", id);

        Assert.Equal(id.ToString("D"), span.GetTagItem("correlation.id"));
        Assert.Equal(id.ToString("D"), span.GetTagItem("execution.id"));
        Assert.Equal(1L, span.GetTagItem("failure.count"));
        Assert.Equal(16L, span.GetTagItem("success.count"));
        Assert.Equal(id.ToString("D"), span.GetTagItem("event.id"));
        Assert.Equal(17L, span.GetTagItem("skipped.count"));
        Assert.Null(span.GetTagItem("raw"));
        Assert.Null(span.GetTagItem("unknown"));
        using (operation.StartStage("untrusted"))
            Assert.Equal("unknown", Activity.Current!.GetTagItem("stage.code"));

        operation.RecordException(new InvalidOperationException("private"));
        operation.Cancel();
        operation.Complete();
        operation.Dispose();
        Assert.Equal(ActivityStatusCode.Error, span.Status);
        Assert.Equal("error", span.GetTagItem("outcome"));
        using var incomplete = registry.StartOperation("untrusted");
        var incompleteSpan = Activity.Current!;
        incomplete.Dispose();
        Assert.Equal("incomplete", incompleteSpan.GetTagItem("outcome"));

        TransactionEffects.Accounting(null, 1, 1);
        TransactionEffects.RegisterWrite(null, operational: false);
    }

    [Fact]
    public void ProjectionPreservesJobDeliveryAndRequestContextWithoutRenderingRawMessages()
    {
        var id = Guid.NewGuid();
        var delivery = Project(
            ("SourceContext", "NGB.Runtime.WorkCenter"),
            ("EventId", id.ToString("D")),
            ("Attempt", 2),
            ("ExceptionType", "canary"));
        Assert.Contains(id.ToString("D"), delivery.RenderMessage());
        Assert.DoesNotContain("canary", delivery.RenderMessage());
        Assert.Contains("Exception", delivery.RenderMessage());

        var job = Project(
            ("SourceContext", "Hangfire.Server"),
            ("JobId", "platform.schema.validate"),
            ("DurationMs", 10L),
            ("RunId", id),
            ("Outcome", "Succeeded"));
        Assert.Contains("Succeeded", job.RenderMessage());
        Assert.Contains("platform.schema.validate", job.RenderMessage());

        var request = Project(
            ("SourceContext", "Serilog.AspNetCore.RequestLoggingMiddleware"),
            ("RequestId", "ABC012:001"),
            ("ConnectionId", "bad@canary"),
            ("RequestMethod", "GET"),
            ("Elapsed", 42.0),
            ("StatusCode", 200));
        Assert.Contains("200", request.RenderMessage());
        Assert.Contains("RequestId", request.Properties.Keys);
        Assert.DoesNotContain("ConnectionId", request.Properties.Keys);

        var unknown = Project(
            ("SourceContext", "Microsoft.AspNetCore"),
            ("JobId", "invalid job"),
            ("RunId", "invalid id"),
            ("StatusCode", "invalid code"));
        Assert.Single(unknown.Properties);
        Assert.Contains("Microsoft", unknown.RenderMessage());
    }

    [Fact]
    public void StructuredDiagnosticsPreserveOnlyTypedIdentifiersAndCounts()
    {
        var id = Guid.NewGuid();
        foreach (var key in new[] { "DocumentId", "UserId", "RunId", "EventId", "ExecutionId",
                     "CorrelationId", "CausationId", "TaskId", "CatalogItemId" })
        {
            Assert.Contains(key, Project((key, id)).Properties.Keys);
            Assert.Contains(key, Project((key, id.ToString())).Properties.Keys);
            Assert.DoesNotContain(key, Project((key, 42L)).Properties.Keys);
        }

        foreach (var key in new[] { "StatusCode", "Attempt", "DurationMs", "Elapsed", "ThreadId", "LeaseCount",
                     "CandidateCount", "CreatedCount", "SkippedExistingCount", "CleanedUpDraftCount", "FailedCount" })
        {
            Assert.Contains(key, Project((key, 42)).Properties.Keys);
            Assert.DoesNotContain(key, Project((key, "canary")).Properties.Keys);
        }

        var elapsed = Project(("Elapsed", 12.5f));
        Assert.Equal(12.5f, Assert.IsType<ScalarValue>(elapsed.Properties["Elapsed"]).Value);

        foreach (var method in new[] { "HEAD", "PATCH", "POST", "PUT", "OPTIONS", "DELETE" })
            Assert.Contains("RequestMethod", Project(("RequestMethod", method)).Properties.Keys);

        foreach (var outcome in new[] { "Succeeded", "Failed", "Cancelled", "SkippedOverlap", "SkippedNoImplementation" })
            Assert.Contains("Outcome", Project(("Outcome", outcome)).Properties.Keys);

        var structured = new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Warning,
            null,
            new MessageTemplateParser().Parse("canary"),
            [new LogEventProperty("SourceContext", new SequenceValue([new ScalarValue("canary")]))]);
        Assert.DoesNotContain("canary", DiagnosticSink.Project(structured).RenderMessage());
        Assert.Contains("JobId", Project(("JobId", "pm.generate_monthly-rent")).Properties.Keys);

        var invalid = Project(
            ("SourceContext", "NGB.Some component"),
            ("RequestMethod", "canary"),
            ("RequestId", new string('A', 65)),
            ("ConnectionId", Guid.NewGuid()),
            ("JobId", new string('x', 97)),
            ("Outcome", "canary"));
        Assert.Single(invalid.Properties);
        Assert.Contains("Application", invalid.RenderMessage());
        Assert.Contains("Hangfire", Project(("SourceContext", "Hangfire.Server")).RenderMessage());

        foreach (var error in new[] { "canary", "canary Exception", new string('x', 98) + "Exception" })
        {
            var failure = Project(("ExceptionType", error), ("Attempt", 1L));
            Assert.DoesNotContain(error, failure.RenderMessage());
            Assert.Contains("Exception", failure.RenderMessage());
        }
    }

    [Fact]
    public void Log_fields_at_their_length_limits_survive_projection_without_truncation()
    {
        var source = "NGB.".PadRight(160, 'a');
        var request = new string('A', 64);
        var job = new string('j', 96);
        var error = "Exception".PadLeft(96, 'E');
        var projected = Project(
            ("SourceContext", source),
            ("RequestId", request),
            ("JobId", job),
            ("ExceptionType", error));

        Assert.Equal(source, Assert.IsType<ScalarValue>(projected.Properties["SourceContext"]).Value);
        Assert.Equal(request, Assert.IsType<ScalarValue>(projected.Properties["RequestId"]).Value);
        Assert.Equal(job, Assert.IsType<ScalarValue>(projected.Properties["JobId"]).Value);
        Assert.Equal(error, Assert.IsType<ScalarValue>(projected.Properties["ExceptionType"]).Value);

        var overflow = Project(("SourceContext", source + "x"), ("ExceptionType", "E" + error));
        Assert.Equal("Application", Assert.IsType<ScalarValue>(overflow.Properties["SourceContext"]).Value);
        Assert.Equal("Exception", Assert.IsType<ScalarValue>(overflow.Properties["ExceptionType"]).Value);
    }

    private static LogEvent Project(params (string Name, object Value)[] attributes)
        => DiagnosticSink.Project(new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Warning,
            null,
            new MessageTemplateParser().Parse("canary"),
            attributes.Select(pair => new LogEventProperty(pair.Name, new ScalarValue(pair.Value)))));
}
