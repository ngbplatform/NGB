using System.Data;
using System.Data.Common;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using FluentAssertions;
using NGB.Hosting.AspNetCore.Logging;
using NGB.Tools.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Trace;
using Serilog.Events;
using Serilog.Parsing;
using Xunit;

[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace NGB.OpenTelemetry.Tests;

public sealed class DiagnosticsTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(0, true)]
    public void ConsumersLinkAcrossAttemptsAndRestoreAmbientActivity(double ratio, bool recorded)
    {
        using var provider = Sdk.CreateTracerProviderBuilder()
            .SetSampler(new NgbSampler(ratio))
            .AddNgbSources()
            .Build();
        using var outer = new Activity("poll").Start();
        var traceId = ActivityTraceId.CreateRandom();
        var spanId = ActivitySpanId.CreateRandom();
        var parent = $"00-{traceId}-{spanId}-{(recorded ? "01" : "00")}";
        var attempts = new HashSet<ActivityTraceId>();

        foreach (var operation in new[] { "job.execute", "work_center.outbox.project" })
        {
            using (var delivery = NgbTrace.StartConsumer(operation, parent))
            {
                Assert.Equal(recorded, delivery.Span?.Recorded == true);
                if (recorded)
                {
                    var span = Assert.IsType<Activity>(delivery.Span);
                    Assert.Null(span.ParentId);
                    Assert.NotEqual(traceId, span.TraceId);
                    Assert.True(attempts.Add(span.TraceId));
                    var link = Assert.Single(span.Links);
                    Assert.Equal(traceId, link.Context.TraceId);
                    Assert.Equal(spanId, link.Context.SpanId);
                    using var child = NgbTrace.Measure("child");
                    Assert.Equal(span.TraceId, child.Span?.TraceId);
                }
            }

            Assert.Same(outer, Activity.Current);
        }

        using var fallback = NgbTrace.StartConsumer("job.execute", "malformed");
        Assert.Equal(ratio == 1, fallback.Span?.Recorded == true);
        using (NgbTrace.BeginPoll())
        {
            using var query = NgbTrace.Start("transaction.commit");
            Assert.False(query?.Recorded == true);
        }

        Assert.False(NgbTrace.IsPolling);
    }

    [Fact]
    public async Task Faulty_subscribers_preserve_the_business_exception_and_restore_the_parent()
    {
        using var parent = new Activity("caller").Start();
        var stopped = 0;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "NGB.Operations",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = _ =>
            {
                stopped++;
                throw new InvalidOperationException("faulty stop callback");
            }
        };
        ActivitySource.AddActivityListener(listener);
        using var meter = new MeterListener();
        meter.InstrumentPublished = (instrument, subscriber) =>
        {
            if (instrument.Meter.Name == "NGB.Application")
                subscriber.EnableMeasurementEvents(instrument);
        };
        var recorded = 0;
        meter.SetMeasurementEventCallback<double>((_, _, _, _) =>
        {
            recorded++;
            throw new InvalidOperationException("faulty histogram");
        });
        meter.SetMeasurementEventCallback<long>((_, _, _, _) => throw new InvalidOperationException("faulty counter"));
        meter.Start();
        using var diagnostics = new NgbDiagnostics(["test.run"], ["test.stage"],
            new Dictionary<string, string> { ["test.count"] = "{item}" });
        var original = new ArgumentException("original");

        Func<Task> run = () => diagnostics.ExecuteAsync("test.run", (operation, _) =>
        {
            using var stage = operation.StartStage("test.stage");
            diagnostics.IncrementCounter("test.count");
            throw original;
        });
        var caught = await run.Should().ThrowAsync<ArgumentException>();

        caught.Which.Should().BeSameAs(original);
        recorded.Should().Be(1);
        stopped.Should().Be(2);
        Activity.Current.Should().BeSameAs(parent);
    }

    [Fact]
    public void UntrustedIncomingDecisionUsesLocalPolicy()
    {
        foreach (var recorded in new[] { true, false })
        {
            var sampler = new NgbSampler(recorded ? 0 : 1);
            var context = new ActivityContext(ActivityTraceId.CreateRandom(), ActivitySpanId.CreateRandom(),
                recorded ? ActivityTraceFlags.Recorded : ActivityTraceFlags.None, isRemote: true);
            var server = new SamplingParameters(context, context.TraceId, "HTTP", ActivityKind.Server);
            Assert.Equal(!recorded, sampler.ShouldSample(server).Decision == SamplingDecision.RecordAndSample);

            var child = new SamplingParameters(context, context.TraceId, "child", ActivityKind.Internal);
            Assert.Equal(recorded, sampler.ShouldSample(child).Decision == SamplingDecision.RecordAndSample);
            Assert.True(sampler.Shutdown());
        }
    }

    [Fact]
    public async Task RegistryLimitsCodesAndDoesNotCountCompletedScopesTwice()
    {
        var measurements = new List<(string Name, double Value, Dictionary<string, object?> Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Meter.Name == NgbDiagnostics.MeterName)
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            measurements.Add((instrument.Name, value, tags.ToArray().ToDictionary())));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            measurements.Add((instrument.Name, value, tags.ToArray().ToDictionary())));
        listener.Start();
        using var diagnostics = new NgbDiagnostics(["demo.work"], ["read"],
            new Dictionary<string, string> { ["demo.rows"] = "{row}" },
            new Dictionary<string, string> { ["demo.size"] = "By" });

        using var operation = diagnostics.StartOperation("user-controlled");
        operation.SetAttribute("document.id", Guid.NewGuid());
        operation.SetAttribute("item.count", 3);
        operation.Complete();
        operation.Dispose();
        operation.Dispose();
        diagnostics.IncrementCounter("demo.rows", 2);
        diagnostics.IncrementCounter("demo.rows", -1);
        diagnostics.RecordMeasurement("demo.size", double.NaN);
        diagnostics.RecordMeasurement("demo.size", 30);
        Assert.Equal(3, measurements.Count);
        Assert.Equal("unknown", measurements[0].Tags["operation.code"]);
        Assert.Equal("success", measurements[0].Tags["outcome"]);
        Assert.Equal(2, measurements[1].Value);
        Assert.Equal(30, measurements[2].Value);

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            diagnostics.ExecuteAsync("demo.work", (_, ct) => Task.FromCanceled(ct), cancel.Token));
        await Assert.ThrowsAsync<TimeoutException>(() =>
            diagnostics.ExecuteAsync("demo.work", (_, _) => throw new TimeoutException("canary")));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            diagnostics.ExecuteAsync("demo.work", (_, _) => throw new InvalidOperationException("canary")));
        Assert.Equal("cancelled", measurements[3].Tags["outcome"]);
        Assert.Equal("timeout", measurements[4].Tags["outcome"]);
        Assert.Equal("error", measurements[5].Tags["outcome"]);

        Assert.Throws<ArgumentException>(() => new NgbDiagnostics(["bad value"], []));
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics(["same", "same"], []));
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics([], [],
            new Dictionary<string, string> { ["ngb.operation"] = "s" }));
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics([], [],
            new Dictionary<string, string> { ["app.operation"] = "personal data" }));
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics([], [],
            new Dictionary<string, string> { ["app.operation"] = "" }));
    }

    [Fact]
    public void ApplicationRegistriesCheckCodeAndUnitBoundsBeforeRecording()
    {
        using var diagnostics = new NgbDiagnostics(["app.batch_1-retry"], [],
            new Dictionary<string, string> { ["app.count"] = "{row}/s" },
            new Dictionary<string, string> { ["app.rate"] = "%", ["app.time"] = "ms", ["app.units"] = "kg.m/s_2-x" });
        diagnostics.IncrementCounter("unregistered");
        diagnostics.RecordMeasurement("unregistered", 1);
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics([""], []));
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics([new string('a', 97)], []));
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics(["1app"], []));
        Assert.Throws<ArgumentException>(() => new NgbDiagnostics([], [],
            new Dictionary<string, string> { ["app.rate"] = new string('u', 33) }));
    }

    [Fact]
    public void Disabled_platform_measurements_do_not_allocate_or_create_spans_per_row()
    {
        static void Measure()
        {
            using var measurement = NgbTrace.Measure("document.post");
            if (measurement.Span is not null)
                throw new InvalidOperationException("Unexpected trace listener.");
        }

        for (var index = 0; index < 100; index++)
            Measure();

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 10000; index++)
            Measure();

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void ConcurrentCompletionCanConsumeThePendingEffectsOnlyOnce()
    {
        long observed = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Name == "ngb.transaction.effects")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref observed, value));
        listener.Start();

        using var transaction = new TestTransaction();
        TransactionEffects.RegisterWrite(transaction, operational: true);
        Parallel.For(0, 32, _ => TransactionEffects.Finish(transaction, committed: true));
        Assert.Equal(1, observed);
    }

    [Fact]
    public void EffectsArePublishedOnlyAfterTheOuterCommit()
    {
        var counts = new Dictionary<string, long>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Name == "ngb.transaction.effects")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
            counts.Add((string)tags[0].Value!, value));
        listener.Start();

        using var committed = new TestTransaction();
        using var failed = new TestTransaction();
        TransactionEffects.Accounting(committed, 5, 2);
        TransactionEffects.Accounting(committed, 3, 1);
        TransactionEffects.RegisterWrite(committed, operational: true);
        TransactionEffects.RegisterWrite(committed, operational: false);
        TransactionEffects.Accounting(failed, 99, 50);
        TransactionEffects.Finish(failed, committed: false);
        TransactionEffects.Finish(failed, committed: true);
        Assert.Empty(counts);

        TransactionEffects.Finish(committed, committed: true);
        TransactionEffects.Finish(committed, committed: true);
        TransactionEffects.Accounting(failed, 0, 0);
        TransactionEffects.Finish(failed, committed: true);
        Assert.Equal(8, counts["accounting.entry"]);
        Assert.Equal(3, counts["accounting.turnover"]);
        Assert.Equal(1, counts["operational_register.write"]);
        Assert.Equal(1, counts["reference_register.write"]);
    }

    private sealed class TestTransaction : DbTransaction
    {
        public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

        protected override DbConnection? DbConnection => null;

        public override void Commit() => throw new NotSupportedException();

        public override void Rollback() => throw new NotSupportedException();
    }

    [Fact]
    public void StructuredEventAndRenderedMessageOmitUntrustedValues()
    {
        using var activity = new Activity("operation").Start();
        var id = Guid.NewGuid();
        var raw = new LogEvent(
            DateTimeOffset.UtcNow,
            LogEventLevel.Error,
            new InvalidOperationException("canary", new Exception("canary")),
            new MessageTemplateParser().Parse("canary {RequestPath} {@Body}"),
            [
                new LogEventProperty("RequestPath", new ScalarValue("/canary?access_token=canary")),
                new LogEventProperty("Body", new StructureValue([new LogEventProperty("name", new ScalarValue("canary"))])),
                new LogEventProperty("DocumentId", new ScalarValue(id))
            ]);

        var projected = DiagnosticSink.Project(raw);
        Assert.Null(projected.Exception);
        Assert.Equal(activity.TraceId, projected.TraceId);
        Assert.Equal(activity.SpanId, projected.SpanId);
        Assert.Equal(id, Assert.IsType<ScalarValue>(projected.Properties["DocumentId"]).Value);
        Assert.DoesNotContain("canary", projected.RenderMessage());
        Assert.Contains("InvalidOperationException", projected.RenderMessage());
        Assert.DoesNotContain(projected.Properties.Values, value => value.ToString().Contains("canary"));
    }
}
