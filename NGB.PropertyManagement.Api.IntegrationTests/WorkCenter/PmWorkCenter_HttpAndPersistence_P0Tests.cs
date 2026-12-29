using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NGB.Api.WorkCenter;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Contracts.Documents;
using NGB.Contracts.WorkCenter;
using NGB.Core.Security;
using NGB.Core.WorkCenter;
using NGB.Definitions.WorkCenter;
using NGB.Persistence.AuditLog;
using NGB.Persistence.Outbox;
using NGB.Persistence.Security;
using NGB.Persistence.UnitOfWork;
using NGB.Persistence.WorkCenter;
using NGB.PropertyManagement.Api.IntegrationTests.Infrastructure;
using NGB.PropertyManagement.Security;
using NGB.PropertyManagement.Runtime.DocumentActions;
using NGB.PropertyManagement.WorkCenter;
using NGB.Runtime.Observability;
using NGB.Runtime.UnitOfWork;
using NGB.Tools.Diagnostics;
using NGB.Tools.Exceptions;
using Xunit;
using Xunit.Abstractions;

namespace NGB.PropertyManagement.Api.IntegrationTests.WorkCenter;

[Collection(PmIntegrationCollection.Name)]
public sealed class PmWorkCenter_HttpAndPersistence_P0Tests : IAsyncLifetime
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly PmIntegrationFixture _fixture;
    private readonly ITestOutputHelper _output;

    public PmWorkCenter_HttpAndPersistence_P0Tests(PmIntegrationFixture fixture, ITestOutputHelper output)
    {
        _fixture = fixture;
        _output = output;
    }

    public Task InitializeAsync() => _fixture.ResetDatabaseAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Legacy_updates_preserve_external_preferences_and_email_only_projection_is_idempotent(bool communications)
    {
        await using var factory = new PmApiFactory(_fixture, new Dictionary<string, string?>
        {
            ["FeatureManagement:Communications"] = communications.ToString(),
            ["Communications:Smtp:Host"] = "smtp.invalid",
            ["Communications:Smtp:Anonymous"] = "true",
            ["Communications:Email:FromAddress"] = "test@example.org"
        });
        using var authenticated = factory.CreateClient();
        var (admin, _) = await SeedUsersAndAdminRoleAsync(factory, await GetSubjectAsync(PmKeycloakTestUsers.Admin),
            await GetSubjectAsync(PmKeycloakTestUsers.Viewer));
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IWorkCenterPreferenceDefinitionSource, EmailDefinition>()));
        var browser = Environment.GetEnvironmentVariable("NGB_LEGACY_PREFERENCES_TEST");
        if (!string.IsNullOrEmpty(browser))
            host.UseKestrel(0);

        var endpoint = string.IsNullOrEmpty(browser)
            ? new Uri("https://localhost")
            : new Uri(host.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = endpoint });
        client.DefaultRequestHeaders.Authorization = authenticated.DefaultRequestHeaders.Authorization;

        const string delivery = "/api/me/delivery-preferences";
        const string legacy = "/api/me/notification-preferences";
        const string code = EmailDefinition.Code;
        if (communications)
        {
            var before = await GetAsync<NotificationDeliveryPreferenceDto[]>(client, delivery);
            before.Single(x => x.Code == code && x.Channel == "Email").IsEnabled.Should().BeFalse();
            var update = new UpdateDeliveryPreferencesDto([new(code, "Email", true, 0)]);
            using var enabled = await client.PutAsJsonAsync(delivery, update, JsonOptions);
            enabled.StatusCode.Should().Be(HttpStatusCode.NoContent);
            using var stale = await client.PutAsJsonAsync(delivery, update, JsonOptions);
            stale.StatusCode.Should().Be(HttpStatusCode.Conflict);
        }

        var previous = await GetAsync<NotificationPreferenceDto[]>(client, legacy);
        previous.Should().OnlyContain(x => x.Channel == NGB.Contracts.WorkCenter.NotificationChannel.InApp);
        previous.Single(x => x.Code == code).IsEnabled.Should().BeTrue();
        if (!string.IsNullOrEmpty(browser))
        {
            await SubmitLegacyPreferencesAsync(browser, client.BaseAddress!);
        }
        else
        {
            var disable = new UpdateNotificationPreferencesRequestDto(
                [new(code, NGB.Contracts.WorkCenter.NotificationChannel.InApp, false)]);
            using var disabled = await client.PutAsJsonAsync(legacy, disable, JsonOptions);
            disabled.StatusCode.Should().Be(HttpStatusCode.NoContent);
        }

        if (!communications)
        {
            var current = await GetAsync<NotificationPreferenceDto[]>(client, legacy);
            current.Single(x => x.Code == code).IsEnabled.Should().BeFalse();
            current.Should().OnlyContain(x => x.Channel == NGB.Contracts.WorkCenter.NotificationChannel.InApp);
            return;
        }

        var after = await GetAsync<NotificationDeliveryPreferenceDto[]>(client, delivery);
        after.Single(x => x.Code == code && x.Channel == "InApp").IsEnabled.Should().BeFalse();
        after.Single(x => x.Code == code && x.Channel == "Email").IsEnabled.Should().BeTrue();

        await using var scope = host.Services.CreateAsyncScope();
        var notifications = scope.ServiceProvider.GetRequiredService<INotificationService>();
        var source = Source(Guid.CreateVersion7());
        var request = new CreateNotificationRequest(code, source, "Payment", "Review the payment", null,
            [admin], null, "test-email", null, null);
        (await notifications.CreateAsync(request, default)).ItemId.Should().BeNull();
        (await notifications.CreateAsync(request, default)).ItemId.Should().BeNull();

        var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
        (await outbox.GetHealthAsync("communications.email", default)).PendingCount.Should().Be(1);
    }

    [Fact]
    public async Task Role_notifications_batch_recipients_and_reject_overflow_without_partial_writes()
    {
        await using var factory = new PmApiFactory(_fixture, new Dictionary<string, string?>
        {
            ["FeatureManagement:Communications"] = "true",
            ["Communications:Smtp:Host"] = "smtp.invalid",
            ["Communications:Smtp:Anonymous"] = "true",
            ["Communications:Email:FromAddress"] = "test@example.org"
        });

        using var client = factory.CreateClient();
        var (admin, _) = await SeedUsersAndAdminRoleAsync(factory, await GetSubjectAsync(PmKeycloakTestUsers.Admin),
            await GetSubjectAsync(PmKeycloakTestUsers.Viewer));
        await using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<IWorkCenterPreferenceDefinitionSource>(
                new EmailDefinition(NotificationChannelMode.EnabledByDefault))));
        await using var scope = host.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var uow = services.GetRequiredService<IUnitOfWork>();
        var users = services.GetRequiredService<IPlatformUserRepository>();
        var assignments = services.GetRequiredService<IPlatformUserRoleRepository>();
        var role = await services.GetRequiredService<IPlatformRoleRepository>().GetByCodeAsync("pm-ar-clerk");
        var outbox = services.GetRequiredService<IOutboxEventRepository>();
        var notifications = services.GetRequiredService<INotificationService>();
        var expected = 0;
        var members = 1;
        var calls = 0;
        using var measurement = new Activity("WorkCenter.RoleFanOut").Start();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Npgsql",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity =>
            {
                if (activity.TraceId == measurement.TraceId)
                    Interlocked.Increment(ref calls);
            }
        };
        ActivitySource.AddActivityListener(listener);

        var measure = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NGB_COMMUNICATIONS_K6"));
        foreach (var size in new[] { 1, 100, 2000, 2001 })
        {
            await uow.ExecuteInUowTransactionAsync(async ct =>
            {
                while (members < size)
                {
                    var index = ++members;
                    var id = await users.UpsertAsync($"probe-{index}", $"member{index}@example.test", $"Member {index}", true, ct);
                    await assignments.ReplaceUserRolesAsync(id, [role!.RoleId], admin, ct);
                }
            }, default);

            var samples = new List<double>();
            var maximumCalls = 0;
            for (var i = 0; i < (measure ? 23 : 1); i++)
            {
                var request = new CreateNotificationRequest(EmailDefinition.Code, Source(Guid.CreateVersion7()),
                    "Payment", "Review the payment", null, [], null, Guid.NewGuid().ToString(), null, null)
                {
                    RecipientRoleCode = "pm-ar-clerk"
                };

                calls = 0;
                var started = Stopwatch.GetTimestamp();
                if (size > 2000)
                {
                    await FluentActions.Awaiting(() => notifications.CreateAsync(request, default))
                        .Should().ThrowAsync<NgbConfigurationViolationException>();
                }
                else
                {
                    (await notifications.CreateAsync(request, default)).ItemId.Should().NotBeNull();
                    expected += size;
                }

                if (i >= 3)
                    samples.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);

                maximumCalls = Math.Max(maximumCalls, calls);
                calls.Should().BeInRange(1, 20, "role membership, permissions and deliveries use bounded batches");
                (await outbox.GetHealthAsync("communications.email", default)).PendingCount.Should().Be(expected);
            }

            if (measure)
            {
                samples.Sort();
                _output.WriteLine($"Role {size} SQL max={maximumCalls} pending={expected} create with commit ms "
                    + $"p50={samples[9]:F2} p95={samples[18]:F2} p99={samples[19]:F2}");
            }
        }
    }

    private async Task SubmitLegacyPreferencesAsync(string script, Uri api)
    {
        api.IsLoopback.Should().BeTrue();
        var keycloak = _fixture.Keycloak;
        var start = new ProcessStartInfo("node")
        {
            ArgumentList = { script },
            UseShellExecute = false
        };
        start.Environment["NGB_TEST_API"] = api.GetLeftPart(UriPartial.Authority);
        start.Environment["NGB_TEST_KEYCLOAK"] = keycloak.BaseUrl;
        start.Environment["NGB_TEST_REALM"] = keycloak.Realm;
        start.Environment["NGB_TEST_CLIENT"] = PmKeycloakTestClients.WebClient;
        start.Environment["NGB_TEST_USERNAME"] = keycloak.DefaultUser.Username;
        start.Environment["NGB_TEST_PASSWORD"] = keycloak.DefaultUser.Password;
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        process.ExitCode.Should().Be(0);
    }

    private sealed class EmailDefinition(NotificationChannelMode mode = NotificationChannelMode.DisabledByDefault)
        : IWorkCenterPreferenceDefinitionSource
    {
        public const string Code = "pm.test_email";

        public IReadOnlyList<WorkCenterPreferenceDefinition> GetDefinitions() =>
        [
            new(Code, NGB.Core.WorkCenter.WorkCenterPreferenceKind.Notification, "Payment", "Receivables",
                true, true, NGB.Core.WorkCenter.NotificationSeverity.Information,
                new HashSet<NGB.Core.WorkCenter.NotificationChannel> { NGB.Core.WorkCenter.NotificationChannel.InApp },
                TimeSpan.FromDays(30))
            {
                ExternalChannels = new Dictionary<NotificationDeliveryChannel, NotificationChannelMode>
                {
                    [NotificationDeliveryChannel.Email] = mode
                }
            }
        ];
    }

    [Fact]
    public async Task WorkCenter_supports_deduplication_feed_mutations_preferences_claims_and_source_IDOR_protection()
    {
        await using var factory = new PmApiFactory(_fixture);
        using var adminClient = factory.CreateClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

        var adminSubject = await GetSubjectAsync(PmKeycloakTestUsers.Admin);
        var viewerSubject = await GetSubjectAsync(PmKeycloakTestUsers.Viewer);
        var (adminUserId, viewerUserId) = await SeedUsersAndAdminRoleAsync(
            factory,
            adminSubject,
            viewerSubject);

        var sourceId = Guid.CreateVersion7();
        var taskKey = $"test:work-center:direct:{sourceId:D}";
        var notificationKey = $"test:work-center:notification:{sourceId:D}";
        Guid directTaskId;
        Guid notificationId;

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<IWorkCenterTaskService>();
            var notifications = scope.ServiceProvider.GetRequiredService<INotificationRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();

            var taskRequest = TaskRequest(
                sourceId,
                taskKey,
                assignedUserId: adminUserId,
                assignedRoleCode: null,
                dueAtUtc: DateTime.UtcNow.AddHours(-1));
            directTaskId = (await tasks.CreateAsync(taskRequest, CancellationToken.None)).ItemId!.Value;
            (await tasks.CreateAsync(taskRequest, CancellationToken.None)).ItemId.Should().Be(directTaskId);

            var notification = Notification(sourceId, notificationKey);
            notificationId = (await uow.ExecuteInUowTransactionAsync(
                ct => notifications.CreateAsync(notification, [adminUserId], ct),
                CancellationToken.None)).NotificationId;
            (await uow.ExecuteInUowTransactionAsync(
                ct => notifications.CreateAsync(notification, [adminUserId], ct),
                CancellationToken.None)).NotificationId.Should().Be(notificationId);
        }

        var summary = await GetAsync<WorkCenterSummaryDto>(adminClient, "/api/work-center/summary");
        summary.AttentionCount.Should().Be(2);
        summary.OpenTaskCount.Should().Be(1);
        summary.OverdueTaskCount.Should().Be(1);
        summary.NotificationCount.Should().Be(1);
        summary.UnreadNotificationCount.Should().Be(1);

        var otherVerticalSummary = await GetAsync<WorkCenterSummaryDto>(
            adminClient,
            "/api/work-center/summary?vertical=crm");
        otherVerticalSummary.AttentionCount.Should().Be(0);
        otherVerticalSummary.OpenTaskCount.Should().Be(0);
        otherVerticalSummary.NotificationCount.Should().Be(0);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var reads = scope.ServiceProvider.GetRequiredService<IWorkCenterReadRepository>();
            var adminRoles = await scope.ServiceProvider
                .GetRequiredService<IPlatformUserRoleRepository>()
                .GetRolesForUserAsync(adminUserId);
            var taskHealth = await reads.GetTaskHealthAsync(DateTime.UtcNow, CancellationToken.None);
            taskHealth.OpenTaskCount.Should().Be(1);
            taskHealth.OverdueTaskCount.Should().Be(1);
            var rawFeed = await reads.GetItemsAsync(
                new WorkCenterQuery(
                    adminUserId,
                    adminRoles.Select(static x => x.RoleId).ToArray(),
                    AllowAllSources: true,
                    AllowedResourceKinds: [],
                    AllowedResourceCodes: [],
                    Cursor: null,
                    Limit: 2,
                    View: WorkCenterQueryView.Attention,
                    Vertical: null,
                    Priority: null,
                    Severity: null,
                    Overdue: null,
                    Unread: null,
                    NowUtc: DateTime.UtcNow),
                CancellationToken.None);
            rawFeed.Should().HaveCount(2);
        }

        var firstPage = await GetAsync<WorkCenterPageDto>(
            adminClient,
            "/api/work-center/items?tab=attention&limit=1");
        firstPage.Items.Should().ContainSingle();
        firstPage.NextCursor.Should().NotBeNullOrWhiteSpace();
        var secondPage = await GetAsync<WorkCenterPageDto>(
            adminClient,
            $"/api/work-center/items?tab=attention&limit=1&cursor={Uri.EscapeDataString(firstPage.NextCursor!)}");
        secondPage.Items.Should().ContainSingle();
        secondPage.Items[0].Id.Should().NotBe(firstPage.Items[0].Id);

        var feed = await GetAsync<WorkCenterPageDto>(
            adminClient,
            "/api/work-center/items?tab=attention&limit=20");
        var directTask = feed.Items.Single(x => x.Id == directTaskId);
        directTask.IsOverdue.Should().BeTrue();
        directTask.PrimaryActionCode.Should()
            .Be(PropertyManagementDocumentActionCodes.OpenReceivablesReconciliation.Value);
        directTask.Target.Should().NotBeNull();
        feed.Items.Single(x => x.Id == notificationId).IsRead.Should().BeFalse();

        var preferences = await GetAsync<IReadOnlyList<NotificationPreferenceDto>>(
            adminClient,
            "/api/me/notification-preferences");
        var taskPreference = preferences.Single(
            x => x.Code == PropertyManagementWorkCenterCodes.ApplyReceivablePaymentTask
                 && x.Channel == NGB.Contracts.WorkCenter.NotificationChannel.InApp);
        taskPreference.Kind.Should().Be(NGB.Contracts.WorkCenter.WorkCenterPreferenceKind.Task);
        taskPreference.IsEnabled.Should().BeTrue();

        var preferenceResponse = await adminClient.PutAsJsonAsync(
            "/api/me/notification-preferences",
            new UpdateNotificationPreferencesRequestDto(
            [
                new UpdateNotificationPreferenceDto(
                    taskPreference.Code,
                    NGB.Contracts.WorkCenter.NotificationChannel.InApp,
                    IsEnabled: false)
            ]),
            JsonOptions);
        preferenceResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<IWorkCenterTaskService>();
            var suppressedTask = await tasks.CreateAsync(
                TaskRequest(
                    Guid.CreateVersion7(),
                    $"test:work-center:suppressed-task:{Guid.CreateVersion7():D}",
                    assignedUserId: null,
                    assignedRoleCode: PropertyManagementWorkCenterCodes.AccountsReceivableClerkRole,
                    dueAtUtc: DateTime.UtcNow.AddDays(1)),
                CancellationToken.None);
            suppressedTask.ItemId.Should().BeNull();
            suppressedTask.ChangedUserIds.Should().BeEmpty();
        }

        (await adminClient.PostAsync(
            $"/api/work-center/notifications/{notificationId:D}/read",
            content: null)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        var summaryAfterNotificationRead = await GetAsync<WorkCenterSummaryDto>(
            adminClient,
            "/api/work-center/summary");
        summaryAfterNotificationRead.AttentionCount.Should().Be(1);
        summaryAfterNotificationRead.NotificationCount.Should().Be(1);
        summaryAfterNotificationRead.UnreadNotificationCount.Should().Be(0);

        (await adminClient.PostAsync(
            $"/api/work-center/notifications/{notificationId:D}/dismiss",
            content: null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await adminClient.PostAsync(
            $"/api/work-center/tasks/{directTaskId:D}/read",
            content: null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await adminClient.PostAsJsonAsync(
            $"/api/work-center/tasks/{directTaskId:D}/snooze",
            new SnoozeWorkCenterTaskRequestDto(DateTime.UtcNow.AddHours(1)),
            JsonOptions)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        summary = await GetAsync<WorkCenterSummaryDto>(adminClient, "/api/work-center/summary");
        summary.AttentionCount.Should().Be(0);
        summary.OpenTaskCount.Should().Be(1);
        summary.OverdueTaskCount.Should().Be(0);
        summary.NotificationCount.Should().Be(0);
        summary.UnreadNotificationCount.Should().Be(0);

        var attentionAfterSnooze = await GetAsync<WorkCenterPageDto>(
            adminClient,
            "/api/work-center/items?tab=attention&limit=20");
        attentionAfterSnooze.Items.Should().NotContain(x => x.Id == directTaskId);

        var tasksAfterSnooze = await GetAsync<WorkCenterPageDto>(
            adminClient,
            "/api/work-center/items?tab=tasks&limit=20");
        var snoozedTask = tasksAfterSnooze.Items.Single(x => x.Id == directTaskId);
        snoozedTask.TaskStatus.Should().Be(NGB.Contracts.WorkCenter.WorkCenterTaskStatus.Open);
        snoozedTask.SnoozedUntilUtc.Should().BeAfter(DateTime.UtcNow);

        preferenceResponse = await adminClient.PutAsJsonAsync(
            "/api/me/notification-preferences",
            new UpdateNotificationPreferencesRequestDto(
            [
                new UpdateNotificationPreferenceDto(
                    taskPreference.Code,
                    NGB.Contracts.WorkCenter.NotificationChannel.InApp,
                    IsEnabled: true)
            ]),
            JsonOptions);
        preferenceResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);

        var roleTaskKey = $"test:work-center:role:{Guid.CreateVersion7():D}";
        Guid roleTaskId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<IWorkCenterTaskService>();
            roleTaskId = (await tasks.CreateAsync(
                TaskRequest(
                    Guid.CreateVersion7(),
                    roleTaskKey,
                    assignedUserId: null,
                    assignedRoleCode: "pm-ar-clerk",
                    dueAtUtc: DateTime.UtcNow.AddDays(1)),
                CancellationToken.None)).ItemId!.Value;
        }

        var claimResponse = await adminClient.PostAsJsonAsync(
            $"/api/work-center/tasks/{roleTaskId:D}/claim",
            new ClaimWorkCenterTaskRequestDto(ExpectedVersion: 1),
            JsonOptions);
        claimResponse.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var staleClaimResponse = await adminClient.PostAsJsonAsync(
            $"/api/work-center/tasks/{roleTaskId:D}/claim",
            new ClaimWorkCenterTaskRequestDto(ExpectedVersion: 1),
            JsonOptions);
        staleClaimResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<IWorkCenterTaskService>();
            await tasks.CompleteByDeduplicationKeyAsync(
                PropertyManagementWorkCenterCodes.ApplyReceivablePaymentTask,
                roleTaskKey,
                CancellationToken.None);
        }
        var completed = await GetAsync<WorkCenterPageDto>(
            adminClient,
            "/api/work-center/items?tab=completed&limit=20");
        completed.Items.Single(x => x.Id == roleTaskId).TaskStatus.Should()
            .Be(NGB.Contracts.WorkCenter.WorkCenterTaskStatus.Completed);

        var inaccessibleSourceId = Guid.CreateVersion7();
        Guid inaccessibleTaskId;
        Guid inaccessibleNotificationId;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var tasks = scope.ServiceProvider.GetRequiredService<IWorkCenterTaskRepository>();
            var notifications = scope.ServiceProvider.GetRequiredService<INotificationRepository>();
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var now = DateTime.UtcNow;
            var inaccessibleTask = new WorkCenterTask(
                Guid.CreateVersion7(),
                PropertyManagementWorkCenterCodes.ApplyReceivablePaymentTask,
                PropertyManagementWorkCenterCodes.ApplyReceivablePaymentTask,
                Source(inaccessibleSourceId),
                "Review receivable payment",
                "Review the payment in receivables reconciliation.",
                Core.WorkCenter.WorkCenterPriority.High,
                Core.WorkCenter.WorkCenterTaskStatus.Open,
                AssignedUserId: viewerUserId,
                AssignedRoleId: null,
                ClaimedByUserId: null,
                DueAtUtc: null,
                now,
                CompletedAtUtc: null,
                CancelledAtUtc: null,
                $"test:work-center:inaccessible-task:{inaccessibleSourceId:D}",
                Version: 1,
                CorrelationId: null,
                CausationId: null);
            inaccessibleTaskId = (await uow.ExecuteInUowTransactionAsync(
                ct => tasks.CreateAsync(
                    inaccessibleTask,
                    PropertyManagementDocumentActionCodes.OpenReceivablesReconciliation.Value,
                    new WorkCenterNavigationTargetRecord(
                        "pm.receivables.reconciliation",
                        new Dictionary<string, string?>
                        {
                            ["paymentId"] = inaccessibleSourceId.ToString("D")
                        }),
                    [viewerUserId],
                    ct),
                CancellationToken.None)).TaskId;
            inaccessibleNotificationId = (await uow.ExecuteInUowTransactionAsync(
                ct => notifications.CreateAsync(
                    new WorkCenterNotification(
                        Guid.CreateVersion7(),
                        "pm.notification.integration_test",
                        Source(inaccessibleSourceId),
                        "Apply receivable payment",
                        "A receivable payment task was assigned.",
                        NGB.Core.WorkCenter.NotificationSeverity.Information,
                        DateTime.UtcNow,
                        ExpiresAtUtc: null,
                        $"test:work-center:inaccessible-notification:{inaccessibleSourceId:D}",
                        CorrelationId: null,
                        CausationId: null),
                    [viewerUserId],
                    ct),
                CancellationToken.None)).NotificationId;
        }

        using var viewerClient = factory.CreateAuthenticatedClient(
            new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") },
            PmKeycloakTestUsers.Viewer);
        var viewerSummary = await GetAsync<WorkCenterSummaryDto>(
            viewerClient,
            "/api/work-center/summary");
        viewerSummary.AttentionCount.Should().Be(0);
        (await viewerClient.PostAsync(
            $"/api/work-center/tasks/{inaccessibleTaskId:D}/read",
            content: null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await viewerClient.PostAsync(
            $"/api/work-center/notifications/{inaccessibleNotificationId:D}/read",
            content: null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Two_api_replicas_refresh_the_same_pending_event_without_a_health_request()
    {
        await using var factory = new PmApiFactory(_fixture);

        WebApplicationFactory<Program> Replica(bool metrics)
            => factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            {
                if (metrics)
                {
                    services.AddSingleton(new NgbMetricsEnabled());
                    services.AddNgbWorkCenterOutboxProcessing();
                }

                // Hold delivery while both real reader loops inspect the same committed queue.
                var consumer = services.Single(descriptor => descriptor.ServiceType == typeof(IHostedService)
                    && descriptor.ImplementationType?.Name == "WorkCenterOutboxHostedService");
                services.Remove(consumer);
            }));

        await using var writer = Replica(metrics: false);
        writer.Services.GetService<WorkCenterOperationalMetrics>().Should().BeNull();
        await using (var scope = writer.Services.CreateAsyncScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
            var pending = OutboxEvent("test.snapshot", DateTime.UtcNow.AddMinutes(-16));
            await uow.ExecuteInUowTransactionAsync(
                ct => outbox.AppendAsync(pending, ["work-center"], ct), CancellationToken.None);
        }

        var samples = new Dictionary<Meter, long>();
        var oldest = new List<double>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, current) =>
            {
                if (instrument.Name is "ngb.outbox.pending" or "ngb.outbox.oldest_age")
                    current.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) => samples[instrument.Meter] = value);
        listener.SetMeasurementEventCallback<double>((_, value, _, _) => oldest.Add(value));
        listener.Start();
        await using var first = Replica(metrics: true);
        await using var second = Replica(metrics: true);
        var one = first.Services.GetRequiredService<WorkCenterOperationalMetrics>();
        var two = second.Services.GetRequiredService<WorkCenterOperationalMetrics>();
        one.Should().NotBeSameAs(two);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (one.IsDue || two.IsDue)
            await Task.Delay(20, timeout.Token);

        listener.RecordObservableInstruments();
        samples.Values.Where(count => count > 0).Should().Equal(1, 1);
        samples.Values.Max().Should().Be(1);
        oldest.Count(age => age >= 900).Should().Be(2);
    }

    [Fact]
    public async Task Outbox_supports_skip_locked_retry_history_completion_dead_letter_and_health()
    {
        const string consumerCode = "work-center-integration-test";
        await using var factory = new PmApiFactory(_fixture);
        var now = DateTime.UtcNow;
        // PostgreSQL timestamps retain microseconds, so keep exact round-trip assertions portable.
        now = now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMicrosecond));
        var retryEvent = OutboxEvent("test.retry", now);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
            await uow.ExecuteInUowTransactionAsync(
                ct => outbox.AppendAsync(
                    retryEvent,
                    [consumerCode, consumerCode.ToUpperInvariant()],
                    ct),
                CancellationToken.None);
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
            var health = await outbox.GetHealthAsync(consumerCode, CancellationToken.None);
            health.PendingCount.Should().Be(1);
            health.FailedCount.Should().Be(0);
            health.OldestOccurredAtUtc.Should().Be(retryEvent.OccurredAtUtc);
        }

        await using (var firstScope = factory.Services.CreateAsyncScope())
        await using (var secondScope = factory.Services.CreateAsyncScope())
        {
            var firstUow = firstScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var secondUow = secondScope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var firstOutbox = firstScope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
            var secondOutbox = secondScope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();

            await firstUow.BeginTransactionAsync();
            var firstClaim = await firstOutbox.ClaimBatchAsync(
                consumerCode,
                batchSize: 100,
                now,
                CancellationToken.None);
            firstClaim.Should().ContainSingle();
            firstClaim[0].AttemptCount.Should().Be(1);

            await secondUow.BeginTransactionAsync();
            var concurrentClaim = await secondOutbox.ClaimBatchAsync(
                consumerCode,
                batchSize: 100,
                now,
                CancellationToken.None);
            concurrentClaim.Should().BeEmpty("SKIP LOCKED must prevent duplicate delivery");
            await secondUow.CommitAsync();

            var retryAt = now.AddMinutes(1);
            await firstOutbox.MarkFailedAsync(
                retryEvent.EventId,
                consumerCode,
                attemptNumber: 1,
                completedAtUtc: now.AddSeconds(1),
                nextAttemptAtUtc: retryAt,
                sanitizedError: "  transient\n  database timeout  ",
                deadLetter: false,
                CancellationToken.None);
            await firstUow.CommitAsync();
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
            var health = await outbox.GetHealthAsync(consumerCode, CancellationToken.None);
            health.PendingCount.Should().Be(1);
            health.FailedCount.Should().Be(1);

            await uow.BeginTransactionAsync();
            (await outbox.ClaimBatchAsync(
                consumerCode,
                batchSize: 100,
                nowUtc: now.AddSeconds(30),
                CancellationToken.None)).Should().BeEmpty();
            var retryClaim = await outbox.ClaimBatchAsync(
                consumerCode,
                batchSize: 100,
                nowUtc: now.AddMinutes(2),
                CancellationToken.None);
            retryClaim.Should().ContainSingle();
            retryClaim[0].AttemptCount.Should().Be(2);
            await outbox.MarkCompletedAsync(
                retryEvent.EventId,
                consumerCode,
                attemptNumber: 2,
                completedAtUtc: now.AddMinutes(2).AddSeconds(1),
                CancellationToken.None);
            await uow.CommitAsync();
        }

        var deadLetterEvent = OutboxEvent("test.dead_letter", now.AddMinutes(3));
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
            await uow.ExecuteInUowTransactionAsync(
                ct => outbox.AppendAsync(deadLetterEvent, [consumerCode], ct),
                CancellationToken.None);
            await uow.BeginTransactionAsync();
            var claim = await outbox.ClaimBatchAsync(
                consumerCode,
                batchSize: 500,
                nowUtc: now.AddMinutes(4),
                CancellationToken.None);
            claim.Should().ContainSingle();
            await outbox.MarkFailedAsync(
                deadLetterEvent.EventId,
                consumerCode,
                attemptNumber: 1,
                completedAtUtc: now.AddMinutes(4).AddSeconds(1),
                nextAttemptAtUtc: null,
                sanitizedError: new string('x', 2_500),
                deadLetter: true,
                CancellationToken.None);
            await uow.CommitAsync();
        }

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var outbox = scope.ServiceProvider.GetRequiredService<IOutboxEventRepository>();
            var health = await outbox.GetHealthAsync(consumerCode, CancellationToken.None);
            health.PendingCount.Should().Be(0);
            health.FailedCount.Should().Be(1);
            health.OldestOccurredAtUtc.Should().BeNull();
        }
    }

    private async Task<(Guid AdminUserId, Guid ViewerUserId)> SeedUsersAndAdminRoleAsync(
        PmApiFactory factory,
        string adminSubject,
        string viewerSubject)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<IPropertyManagementSecuritySetupService>()
            .EnsureDefaultsAsync(CancellationToken.None);

        var uow = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var users = scope.ServiceProvider.GetRequiredService<IPlatformUserRepository>();
        var userRoles = scope.ServiceProvider.GetRequiredService<IPlatformUserRoleRepository>();
        var roles = scope.ServiceProvider.GetRequiredService<IPlatformRoleRepository>();
        var arRole = await roles.GetByCodeAsync("pm-ar-clerk", CancellationToken.None);
        arRole.Should().NotBeNull();

        return await uow.ExecuteInUowTransactionAsync(async ct =>
        {
            var adminUserId = await users.UpsertAsync(
                adminSubject,
                "pm-admin@example.test",
                "PM Admin",
                isActive: true,
                ct);
            var viewerUserId = await users.UpsertAsync(
                viewerSubject,
                "pm-viewer@example.test",
                "PM Viewer",
                isActive: true,
                ct);
            await userRoles.ReplaceUserRolesAsync(
                adminUserId,
                [arRole!.RoleId],
                assignedByUserId: adminUserId,
                ct);
            await userRoles.ReplaceUserRolesAsync(
                viewerUserId,
                [],
                assignedByUserId: adminUserId,
                ct);
            return (adminUserId, viewerUserId);
        }, CancellationToken.None);
    }

    private async Task<string> GetSubjectAsync(PmKeycloakTestUser user)
    {
        var token = await _fixture.Keycloak.GetAccessTokenAsync(user);
        return new JwtSecurityTokenHandler().ReadJwtToken(token).Subject;
    }

    private static CreateWorkCenterTaskRequest TaskRequest(
        Guid sourceId,
        string deduplicationKey,
        Guid? assignedUserId,
        string? assignedRoleCode,
        DateTime? dueAtUtc)
        => new(
            PropertyManagementWorkCenterCodes.ApplyReceivablePaymentTask,
            Source(sourceId),
            "Review receivable payment",
            "Review the payment in receivables reconciliation.",
            NGB.Core.WorkCenter.WorkCenterPriority.High,
            assignedUserId,
            assignedRoleCode,
            dueAtUtc,
            PropertyManagementDocumentActionCodes.OpenReceivablesReconciliation,
            new DocumentActionTargetDto(
                "pm.receivables.reconciliation",
                new Dictionary<string, string?> { ["paymentId"] = sourceId.ToString("D") }),
            deduplicationKey,
            CorrelationId: null,
            CausationId: null);

    private static WorkCenterNotification Notification(
        Guid sourceId,
        string deduplicationKey)
        => new(
            Guid.CreateVersion7(),
            "pm.notification.integration_test",
            Source(sourceId),
            "Payment imported",
            "A payment was imported for review.",
            NGB.Core.WorkCenter.NotificationSeverity.Information,
            DateTime.UtcNow,
            ExpiresAtUtc: null,
            deduplicationKey,
            CorrelationId: null,
            CausationId: null);

    private static WorkCenterSourceReference Source(Guid sourceId)
        => new(
            NgbResourceKinds.Document,
            PropertyManagementCodes.ReceivablePayment,
            sourceId,
            $"Payment {sourceId:N}",
            SubtitleSnapshot: null);

    private static OutboxEventEnvelope OutboxEvent(string eventType, DateTime nowUtc)
    {
        var eventId = Guid.CreateVersion7();
        return new OutboxEventEnvelope(
            eventId,
            eventType,
            SchemaVersion: 1,
            OccurredAtUtc: nowUtc,
            Source: "ngb.integration-tests",
            Subject: $"test/{eventId:D}",
            ActorUserId: null,
            CorrelationId: Guid.CreateVersion7(),
            CausationId: null,
            PayloadJson: """{"data":{"test":true}}""",
            CreatedAtUtc: nowUtc);
    }

    private static async Task<T> GetAsync<T>(HttpClient client, string requestUri)
    {
        using var response = await client.GetAsync(requestUri);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(JsonOptions)
            ?? throw new InvalidOperationException($"Endpoint '{requestUri}' returned an empty response.");
    }
}
