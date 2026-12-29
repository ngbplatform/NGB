using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NGB.Persistence.UnitOfWork;
using NGB.Runtime.Communications;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed class CommunicationPhaseTests
{
    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task Direct_calls_requests_without_files_and_caller_transactions_keep_the_current_scope(
        bool isolate,
        bool requiresStorage,
        bool hasTransaction)
    {
        await using var provider = CreateProvider(hasTransaction);
        await using var request = provider.CreateAsyncScope();
        var phase = new CommunicationPhase<Resource>(request.ServiceProvider, isolate);
        var current = phase.Current;

        var resource = await phase.RunAsync(value => Task.FromResult(value), requiresStorage);

        resource.Should().BeSameAs(current);
        current.Disposed.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Isolated_phases_dispose_resources_before_return_even_after_failure_or_cancellation(bool cancel)
    {
        await using var provider = CreateProvider(false);
        await using var request = provider.CreateAsyncScope();
        var phase = new CommunicationPhase<Resource>(request.ServiceProvider, true);
        var current = phase.Current;
        using var cancellation = new CancellationTokenSource();
        Resource? failed = null;
        var run = () => phase.RunAsync(resource =>
        {
            failed = resource;
            cancellation.Cancel();
            return cancel
                ? Task.FromCanceled<bool>(cancellation.Token)
                : Task.FromException<bool>(new InvalidOperationException());
        });

        if (cancel)
            await run.Should().ThrowAsync<OperationCanceledException>();
        else
            await run.Should().ThrowAsync<InvalidOperationException>();

        failed.Should().NotBeNull().And.NotBeSameAs(current);
        failed!.Disposed.Should().BeTrue();
        var next = await phase.RunAsync(value => Task.FromResult(value));
        next.Should().NotBeSameAs(failed).And.NotBeSameAs(current);
        next.Disposed.Should().BeTrue();
        current.Disposed.Should().BeFalse();
    }

    private static ServiceProvider CreateProvider(bool hasTransaction)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => Mock.Of<IUnitOfWork>(uow => uow.HasActiveTransaction == hasTransaction));
        services.AddScoped<Resource>();
        return services.BuildServiceProvider(validateScopes: true);
    }

    private sealed class Resource : IAsyncDisposable
    {
        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            return ValueTask.CompletedTask;
        }
    }
}
