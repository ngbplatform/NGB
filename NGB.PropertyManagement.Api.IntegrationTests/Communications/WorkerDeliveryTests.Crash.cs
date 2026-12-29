using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Delivery;
using NGB.Persistence.Communications;
using NGB.Persistence.Outbox;
using NGB.Runtime.Communications;
using Xunit;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public sealed partial class WorkerDeliveryTests
{
    [Theory]
    [InlineData("claimed", false, DeliveryStatus.Accepted)]
    [InlineData("marked", false, DeliveryStatus.Unknown)]
    [InlineData("before-finalize", true, DeliveryStatus.Unknown)]
    [InlineData("before-commit", true, DeliveryStatus.Unknown)]
    public async Task Process_death_recovers_the_committed_phase_without_a_second_handoff(
        string phase, bool accepted, DeliveryStatus expected)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var ct = timeout.Token;
        var sender = new Sender { Configured = true };
        using var initial = Worker(sender);
        await using var scope = initial.Services.CreateAsyncScope();
        var queue = scope.ServiceProvider.GetRequiredService<CommunicationQueue>();
        var history = scope.ServiceProvider.GetRequiredService<ICommunicationHistoryRepository>();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
        var request = Notice("crash", 1);
        var receipt = await queue.EnqueueAsync(request, ct);
        var id = receipt.DeliveryIds.Single();
        var query = new HistoryQuery(new HistoryScope("system", null, true, false, false, [], []),
            new(), null, null, null, null, null, id);

        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true
        };
        start.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "communications-test-worker",
            "NGB.Communications.TestWorker.dll"));
        start.ArgumentList.Add(phase);
        using var child = Process.Start(start) ?? throw new InvalidOperationException("Worker failed to start.");
        try
        {
            await child.StandardInput.WriteLineAsync(fixture.ConnectionString);
            child.StandardInput.Close();
            if (accepted)
                (await child.StandardOutput.ReadLineAsync(ct)).Should().Be($"accepted {id:N}@example.test");

            (await child.StandardOutput.ReadLineAsync(ct)).Should().Be(phase);
            (await history.SearchAsync(query, ct)).Single().Status.Should().Be((short)DeliveryStatus.Processing);
        }
        finally
        {
            if (!child.HasExited)
                child.Kill(entireProcessTree: true);

            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }

        child.ExitCode.Should().NotBe(0);
        using var restarted = Worker(sender, configureServices: services =>
            services.AddSingleton<TimeProvider>(new FutureTime(DateTime.UtcNow.AddHours(1))));
        await restarted.StartAsync(ct);
        while ((await history.SearchAsync(query, ct)).Single().Status == (short)DeliveryStatus.Processing)
            await Task.Delay(25, ct);

        await restarted.StopAsync(ct);
        var record = (await history.SearchAsync(query, ct)).Should().ContainSingle().Which;
        record.Status.Should().Be((short)expected);
        record.Attempts.Should().Be(1);
        sender.Messages.Should().HaveCount(phase == "claimed" ? 1 : 0);
        (await outbox.GetHealthAsync("communications.email", ct)).PendingCount.Should().Be(0);
        (await queue.EnqueueAsync(request, ct)).Should().BeEquivalentTo(receipt);
    }

    private static CommunicationCommand Notice(string key, int count)
    {
        var content = new CommunicationContent("notice", "notice", "1", "Notice", "Text", "<p>Text</p>");
        var recipients = Enumerable.Range(1, count).Select(index =>
            new CommunicationTarget(RecipientKind.User, Guid.CreateVersion7(), index.ToString(),
                $"user{index}@example.test", null, content)).ToArray();

        return new CommunicationCommand(CommunicationSource.WorkCenter, "notice", "system",
            key, NotificationDeliveryChannel.Email, recipients);
    }
}
