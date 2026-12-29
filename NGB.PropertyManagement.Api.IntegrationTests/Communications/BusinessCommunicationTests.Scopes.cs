using System.Collections.Concurrent;
using System.Data;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NGB.Attachments;
using NGB.Communications.Providers;
using NGB.Communications.Storage;
using NGB.Contracts.BusinessObjects;
using NGB.Contracts.Communications;
using NGB.Persistence.Communications;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.DependencyInjection;
using NGB.Runtime.UnitOfWork;
using NGB.Testing.Minio;
using Npgsql;
using Xunit;
using static NGB.PropertyManagement.Api.IntegrationTests.Communications.CommunicationLeaseSeed;

namespace NGB.PropertyManagement.Api.IntegrationTests.Communications;

public sealed partial class BusinessCommunicationTests
{
    [Fact]
    public async Task Minio_and_download_response_can_borrow_the_only_connection_before_the_request_finishes()
    {
        await using var minio = new MinioIntegrationFixture(communications: true);
        await minio.InitializeAsync();
        await using var factory = CreateMinioFactory(minio, minio.Endpoint);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, await SeedLeaseAsync(factory));
        var storage = factory.Services.GetRequiredService<ICommunicationSnapshotStorage>();
        var observed = new ConcurrentQueue<string>();
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<PostgresOptions>(UseSingleConnection);
            services.AddSingleton<ICommunicationSnapshotStorage>(sp => new CheckedStorage(storage,
                sp.GetRequiredService<IHttpContextAccessor>(), sp.GetRequiredService<IServiceScopeFactory>(), observed));
        }));
        using var client = CreateClient(factory, host);
        var statement = await QueueStatementAsync(client, target);
        var delivery = statement.Queued.DeliveryIds.Single();
        await FailDeliveryAsync(factory.Services, delivery, default);

        var path = $"deliveries/{delivery}/resend";
        var preview = await PostAsync<CommunicationPreviewDto>(client, $"{path}-preview", new { });
        var command = new ResendCommunicationDto(preview.Confirmation, Guid.NewGuid());
        var resent = await PostAsync<CommunicationQueuedDto>(client, path, command);
        resent.OperationId.Should().NotBe(statement.Queued.OperationId);

        observed.Should().Contain($"{Root}/attachments/generate");
        observed.Should().Contain($"{Root}/attachments/{statement.Preview.Files.Single().Id}/download");
        observed.Should().Contain("download response");
        observed.Should().Contain($"{Root}/preview");
        observed.Should().Contain($"{Root}/send");
        observed.Should().Contain($"{Root}/{path}-preview");
        observed.Should().Contain($"{Root}/{path}");
    }

    [Fact]
    public async Task Ordinary_attachment_read_allows_another_authenticated_request_on_a_single_connection_pool()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var storage = new SnapshotStorage();
        await using var factory = CreateFactory(attachments: true);
        var target = new BusinessObjectRef(BusinessObjectKind.Document, PropertyManagementCodes.Lease, await SeedLeaseAsync(factory));
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<PostgresOptions>(UseSingleConnection);
            services.AddSingleton<ISealedAttachmentReader>(storage);
        }));
        using var client = CreateClient(factory, host);
        await using var setup = factory.Services.CreateAsyncScope();
        var file = (await SeedFilesAsync(setup.ServiceProvider, storage, target, 1)).Single();
        var draft = await PrepareReminderAsync(client, target, [file.Id]);
        var preview = await PostAsync<CommunicationPreviewDto>(client, "preview", draft);
        var command = new ConfirmCommunicationDto(draft, preview.Confirmation, Guid.NewGuid());
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.BeforeRead = () =>
        {
            reading.TrySetResult();
            return resume.Task.WaitAsync(timeout.Token);
        };

        var send = PostAsync<CommunicationQueuedDto>(client, "send", command);
        try
        {
            await reading.Task.WaitAsync(timeout.Token);
            var history = await PostAsync<CommunicationHistoryDto>(client, "history/search", new HistorySearchDto(target))
                .WaitAsync(timeout.Token);
            history.Items.Should().BeEmpty();
            send.IsCompleted.Should().BeFalse();
        }
        finally
        {
            resume.TrySetResult();
        }

        var queued = await send.WaitAsync(timeout.Token);
        queued.DeliveryIds.Should().ContainSingle();
    }

    private static void UseSingleConnection(PostgresOptions options)
    {
        var connection = new NpgsqlConnectionStringBuilder(options.ConnectionString)
        {
            ApplicationName = $"communication-scopes-{Guid.NewGuid():N}",
            Pooling = true,
            MinPoolSize = 0,
            MaxPoolSize = 1,
            Timeout = 5
        };
        options.ConnectionString = connection.ConnectionString;
    }

    private static async Task FailDeliveryAsync(IServiceProvider services, Guid delivery, CancellationToken ct)
    {
        await using var scope = services.CreateAsyncScope();
        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var repository = scope.ServiceProvider.GetRequiredService<IDeliveryRepository>();
        var provider = scope.ServiceProvider.GetRequiredService<CommunicationProvider>();
        const string consumer = "communications.email";
        var claims = await uow.ExecuteInUowTransactionAsync(token =>
            repository.ClaimAsync(provider, consumer, 1, DateTime.UtcNow, token), ct);
        var claim = claims.Should().ContainSingle().Which;
        claim.Id.Should().Be(delivery);
        var failure = new DeliveryResult(DeliveryStatus.Failed, "invalid_snapshot", null, false, true);
        var saved = await uow.ExecuteInUowTransactionAsync(token =>
            repository.FinishAsync(claim, consumer, failure, DateTime.UtcNow, token), ct);
        saved.Should().BeTrue();
    }

    private sealed class CheckedStorage(
        ICommunicationSnapshotStorage storage,
        IHttpContextAccessor context,
        IServiceScopeFactory scopes,
        ConcurrentQueue<string> observed) : ICommunicationSnapshotStorage
    {
        public async Task WriteAsync(string key, Stream source, long length, CancellationToken ct)
        {
            var http = context.HttpContext!;
            await CheckPoolAsync(http, http.Request.Path.Value!, ct);
            await storage.WriteAsync(key, source, length, ct);
        }

        public async Task<Stream> OpenReadAsync(string key, long length, CancellationToken ct)
        {
            var http = context.HttpContext!;
            var path = http.Request.Path.Value!;
            await CheckPoolAsync(http, path, ct);
            if (path.EndsWith("/download", StringComparison.Ordinal))
                http.Response.OnStarting(() => CheckPoolAsync(http, "download response", http.RequestAborted));

            return await storage.OpenReadAsync(key, length, ct);
        }

        public Task DeleteAsync(string key, CancellationToken ct) => storage.DeleteAsync(key, ct);

        private async Task CheckPoolAsync(HttpContext http, string stage, CancellationToken ct)
        {
            var request = http.RequestServices.GetRequiredService<IUnitOfWork>();
            request.HasActiveTransaction.Should().BeFalse();
            request.Connection.State.Should().Be(ConnectionState.Closed);

            // A live child scope would still hold the only connection even if the request UoW is closed.
            await using var probe = scopes.CreateAsyncScope();
            var other = probe.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var settings = new NpgsqlConnectionStringBuilder(other.Connection.ConnectionString);
            settings.MaxPoolSize.Should().Be(1);
            await other.EnsureConnectionOpenAsync(ct);
            other.Connection.State.Should().Be(ConnectionState.Open);
            observed.Enqueue(stage);
        }
    }
}
