using System.Diagnostics;
using System.Diagnostics.Metrics;
using FluentAssertions;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.OpenTelemetry.Tests;

public sealed class OperationFailureTests
{
    [Fact]
    public async Task Unobserved_operations_return_the_original_tasks()
    {
        var plain = Task.CompletedTask;
        var result = Task.FromResult(42);
        var first = NgbTrace.MeasureAsync("test.write", plain, static (task, _) => task, default);
        var second = NgbTrace.MeasureAsync("test.read", result, static (task, _) => task, default);

        first.Should().BeSameAs(plain);
        second.Should().BeSameAs(result);
        await Task.WhenAll(first, second);
    }

    [Fact]
    public async Task Metrics_only_record_each_failed_call_once_and_preserve_the_exception()
    {
        using var listener = new MeterListener();
        var operations = new List<string>();
        listener.InstrumentPublished = (instrument, current) =>
        {
            if (instrument.Name == "ngb.operation.duration")
                current.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<double>((_, _, tags, _) =>
            operations.Add((string)tags.ToArray().Single(tag => tag.Key == "operation.code").Value!));
        listener.Start();

        var error = new InvalidOperationException("private");
        Func<Task> write = () => NgbTrace.MeasureAsync("test.write", error,
            static (failure, _) => Task.FromException(failure), default);
        Func<Task> read = () => NgbTrace.MeasureAsync("test.read", error,
            static (failure, _) => Task.FromException<int>(failure), default);

        (await write.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(error);
        (await read.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(error);
        operations.Should().Equal("test.write", "test.read");
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("cancelled")]
    [InlineData("error")]
    public async Task Stage_and_parent_preserve_failure_classification_without_exception_text(string expected)
    {
        using var cancellation = new CancellationTokenSource();
        if (expected == "cancelled")
            cancellation.Cancel();

        var ct = cancellation.Token;
        Exception failure = expected switch
        {
            "timeout" => new NgbTimeoutException("test", new TimeoutException("private")),
            "cancelled" => new OperationCanceledException(ct),
            _ => new InvalidOperationException("private")
        };

        var stopped = new List<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == NgbTrace.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = stopped.Add
        };
        ActivitySource.AddActivityListener(listener);
        using var parent = new Activity("caller").Start();
        Func<Task> execute = () => NgbTrace.MeasureAsync("test.write", failure,
            static (error, token) => NgbTrace.StageAsync("test.handler", error,
                static (original, _) => throw original, token), ct);

        (await execute.Should().ThrowAsync<Exception>()).Which.Should().BeSameAs(failure);
        Activity.Current.Should().BeSameAs(parent);
        stopped.Select(span => span.OperationName).Should().Equal("test.handler", "test.write");
        stopped[0].ParentSpanId.Should().Be(stopped[1].SpanId);
        foreach (var span in stopped)
        {
            span.GetTagItem("outcome").Should().Be(expected);
            span.Status.Should().Be(expected == "cancelled" ? ActivityStatusCode.Unset : ActivityStatusCode.Error);
            span.StatusDescription.Should().BeNull();
            span.Events.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Application_operations_report_wrapped_timeouts()
    {
        using var registry = new NgbDiagnostics(["app.read"], []);
        var error = new NgbTimeoutException("read", new TimeoutException());
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == NgbTrace.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        Activity? observed = null;
        Func<Task> execute = () => registry.ExecuteAsync("app.read", (_, _) =>
        {
            observed = Activity.Current;
            throw error;
        });

        (await execute.Should().ThrowAsync<NgbTimeoutException>()).Which.Should().BeSameAs(error);
        observed!.GetTagItem("outcome").Should().Be("timeout");
        observed.Status.Should().Be(ActivityStatusCode.Error);
    }

    [Fact]
    public void Only_the_current_execution_deadline_can_reclassify_cancellation()
    {
        using var client = new CancellationTokenSource();
        using var execution = CancellationTokenSource.CreateLinkedTokenSource(client.Token);
        using var other = new CancellationTokenSource();
        var error = new OperationCanceledException(execution.Token);

        using (new ReportDeadline(execution.Token, client.Token))
        {
            ReportDeadline.HasExpired(execution.Token).Should().BeFalse();
            execution.Cancel();
            using (new ReportDeadline(other.Token, client.Token))
            {
                DiagnosticOutcomes.Failure(error, execution.Token).Should().Be("cancelled");
            }

            DiagnosticOutcomes.Failure(error, execution.Token).Should().Be("timeout");
            client.Cancel();
            DiagnosticOutcomes.Failure(error, execution.Token).Should().Be("cancelled");
        }

        ReportDeadline.HasExpired(execution.Token).Should().BeFalse();
        DiagnosticOutcomes.Failure(new TaskCanceledException("private", new TimeoutException())).Should().Be("timeout");
        DiagnosticOutcomes.Failure(new OperationCanceledException()).Should().Be("error");
    }
}
