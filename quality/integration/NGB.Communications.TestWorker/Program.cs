using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NGB.BackgroundJobs.DependencyInjection;
using NGB.Communications.Delivery;
using NGB.Communications.Messages;
using NGB.Communications.Providers;
using NGB.Persistence.Communications;
using NGB.PostgreSql.Dapper;
using NGB.PostgreSql.DependencyInjection;

using var lifetime = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var connection = await Console.In.ReadLineAsync(lifetime.Token) ?? throw new EndOfStreamException();
var checkpoint = new Checkpoint(args.Single(), lifetime.Token);
var configuration = new ConfigurationManager
{
    ["FeatureManagement:Communications"] = "true",
    ["Communications:Email:PollIntervalSeconds"] = "1",
    ["Communications:Email:Parallelism"] = "1"
};

DapperTypeHandlers.Register();
using var host = new HostBuilder().ConfigureServices(services =>
{
    services.AddNgbPostgres(connection);
    services.AddSingleton(new CommunicationProvider(NotificationDeliveryChannel.Email, "fixture", "owner@example.test"));
    services.AddSingleton<IEmailSender>(new Sender(checkpoint));
    var type = services.Single(x => x.ServiceType == typeof(IDeliveryRepository)).ImplementationType!;
    services.AddScoped<IDeliveryRepository>(sp =>
        new Repository((IDeliveryRepository)ActivatorUtilities.CreateInstance(sp, type), checkpoint));
    services.AddNgbCommunicationWorker(configuration);
}).Build();

await host.StartAsync(lifetime.Token);
await Task.Delay(Timeout.InfiniteTimeSpan, lifetime.Token);

internal sealed class Checkpoint(string target, CancellationToken lifetime)
{
    public async Task ReachAsync(string phase)
    {
        if (phase != target)
            return;

        await Console.Out.WriteLineAsync(phase);
        await Console.Out.FlushAsync();
        await Task.Delay(Timeout.InfiniteTimeSpan, lifetime);
    }
}

internal sealed class Sender(Checkpoint checkpoint) : IEmailSender, ICommunicationSession
{
    public async Task<CommunicationAttempt?> PrepareAsync(CancellationToken ct)
    {
        await checkpoint.ReachAsync("claimed");
        return null;
    }

    public async Task<CommunicationAttempt> SendAsync(EmailMessage message, CancellationToken ct)
    {
        await checkpoint.ReachAsync("marked");
        await Console.Out.WriteLineAsync("accepted " + message.MessageId);
        return new CommunicationAttempt(AttemptOutcome.Accepted, "accepted");
    }
}

internal sealed class Repository(IDeliveryRepository inner, Checkpoint checkpoint) : IDeliveryRepository
{
    public Task<IReadOnlyList<DeliveryClaim>> ClaimAsync(CommunicationProvider provider,
        string consumer, int count, DateTime now, CancellationToken ct)
        => inner.ClaimAsync(provider, consumer, count, now, ct);

    public Task<bool> BeginTransmissionAsync(DeliveryClaim claim, string consumer, DateTime now, CancellationToken ct)
        => inner.BeginTransmissionAsync(claim, consumer, now, ct);

    public async Task<bool> FinishAsync(DeliveryClaim claim, string consumer, DeliveryResult result,
        DateTime now, CancellationToken ct)
    {
        await checkpoint.ReachAsync("before-finalize");
        var saved = await inner.FinishAsync(claim, consumer, result, now, ct);
        if (saved)
            await checkpoint.ReachAsync("before-commit");

        return saved;
    }
}
