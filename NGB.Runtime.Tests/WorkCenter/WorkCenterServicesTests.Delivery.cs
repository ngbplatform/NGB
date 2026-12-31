using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NGB.Api.Controllers;
using NGB.Application.Abstractions.Features;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Delivery;
using NGB.Contracts.WorkCenter;
using NGB.Core.WorkCenter;
using NGB.Definitions.WorkCenter;
using NGB.Persistence.AuditLog;
using NGB.Persistence.Communications;
using NGB.Persistence.Security;
using NGB.Persistence.WorkCenter;
using NGB.Runtime.Communications;
using NGB.Runtime.Security;
using NGB.Runtime.WorkCenter;
using NGB.Tools.Exceptions;
using Xunit;
using NotificationChannel = NGB.Core.WorkCenter.NotificationChannel;
using WorkCenterPreferenceKind = NGB.Core.WorkCenter.WorkCenterPreferenceKind;

namespace NGB.Runtime.Tests.WorkCenter;

public sealed partial class WorkCenterServicesTests
{
    private static readonly WorkCenterPreferenceDefinition Notice = Definition("created", true) with
    {
        ExternalChannels = new Dictionary<NotificationDeliveryChannel, NotificationChannelMode>
        {
            [NotificationDeliveryChannel.Email] = NotificationChannelMode.EnabledByDefault
        }
    };

    [Fact]
    public void Registry_rejects_invalid_external_channels_and_task_links()
    {
        var task = Definition("task.code", true, WorkCenterPreferenceKind.Task);
        foreach (var invalid in new[]
        {
            task with { ExternalChannels = Notice.ExternalChannels },
            task with { CreationNotificationCode = "missing" },
            task with { CreationNotificationCode = task.Code },
            task with { CreationNotificationCode = "CREATED" },
            task with { SupportedChannels = new HashSet<NotificationChannel> { (NotificationChannel)99 } },
            Definition("other", true) with { CreationNotificationCode = Notice.Code }
        })
        {
            Assert.Throws<NgbConfigurationViolationException>(() => Registry(invalid, Notice));
        }

        foreach (var (channel, mode) in new[]
        {
            (NotificationDeliveryChannel.InApp, NotificationChannelMode.Mandatory),
            ((NotificationDeliveryChannel)99, NotificationChannelMode.Mandatory),
            (NotificationDeliveryChannel.Push, (NotificationChannelMode)99)
        })
        {
            var invalid = Notice with
            {
                ExternalChannels = new Dictionary<NotificationDeliveryChannel, NotificationChannelMode> { [channel] = mode }
            };
            Assert.Throws<NgbConfigurationViolationException>(() => Registry(invalid));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Task_creation_projects_only_its_registered_notification(bool linked)
    {
        var task = Definition("task.code", true, WorkCenterPreferenceKind.Task) with
        {
            CreationNotificationCode = linked ? Notice.Code : null
        };
        var registry = Registry(task, Notice);
        var users = new Mock<IPlatformUserRepository>();
        SetupActiveUsers(users);
        var preferences = new Mock<INotificationPreferenceRepository>();
        preferences.Setup(x => x.GetForUsersAsync(It.IsAny<IReadOnlyList<Guid>>(), default)).ReturnsAsync([]);
        var tasks = new Mock<IWorkCenterTaskRepository>();
        tasks.Setup(x => x.CreateAsync(It.IsAny<WorkCenterTask>(), It.IsAny<string?>(),
                It.IsAny<WorkCenterNavigationTargetRecord?>(), It.IsAny<IReadOnlyList<Guid>>(), default))
            .ReturnsAsync((WorkCenterTask item, string? _, WorkCenterNavigationTargetRecord? _, IReadOnlyList<Guid> _, CancellationToken _) =>
                new WorkCenterTaskCreateResult(item.Id, true, 1));
        var notifications = new Mock<INotificationService>();
        var service = new WorkCenterTaskService(new RecordingUnitOfWork(), tasks.Object,
            RecipientResolver(preferences, users, definitions: registry), new FixedTimeProvider(Now),
            new TaskCreationNotification(registry, notifications.Object));
        var user = Guid.NewGuid();
        var result = await service.CreateAsync(TaskRequest(user, null, "open"), default);

        notifications.Verify(x => x.CreateAsync(It.Is<CreateNotificationRequest>(n =>
            n.DeduplicationKey == $"task.created:{result.ItemId:N}" && n.RecipientUserIds!.Single() == user), default),
            linked ? Times.Once() : Times.Never());
        notifications.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task External_only_notification_keeps_active_candidates_without_in_app_recipients()
    {
        var users = new Mock<IPlatformUserRepository>();
        SetupActiveUsers(users);
        var registry = Registry(Notice with { SupportedChannels = new HashSet<NotificationChannel>() });
        var resolver = RecipientResolver(users: users, definitions: registry);
        var id = Guid.NewGuid();

        var recipients = await resolver.ResolveAsync(Notice.Code, Notice.Kind, [id], default);

        recipients.Should().BeEmpty();
        resolver.Candidates.Single().UserId.Should().Be(id);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Preference_routes_require_both_the_service_and_the_feature(bool supported, bool featureService)
    {
        var query = new Mock<IWorkCenterQueryService>();
        if (supported)
            query.As<IDeliveryPreferences>();

        var services = new ServiceCollection();
        if (featureService)
            services.AddSingleton(Mock.Of<INgbFeatureService>());

        using var provider = services.BuildServiceProvider();
        var controller = new PreferenceController(query.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { RequestServices = provider } }
        };

        (await controller.GetDeliveryPreferences(default)).Result.Should().BeOfType<NotFoundResult>();
        (await controller.UpdateDeliveryPreferences(new([]), default)).Should().BeOfType<NotFoundResult>();
        query.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Preferences_reject_missing_dependencies_invalid_updates_and_concurrent_writes()
    {
        var user = Guid.NewGuid();
        var snapshots = new Mock<IPermissionSnapshotProvider>();
        snapshots.Setup(x => x.GetCurrentAsync(default)).ReturnsAsync(new PermissionSnapshot(user, "user", true, true, false, 1, []));
        var roles = new Mock<IPlatformUserRoleRepository>();
        roles.Setup(x => x.GetRolesForUserAsync(user, default)).ReturnsAsync([]);
        var settings = new Mock<IDeliveryPreferenceRepository>();
        settings.Setup(x => x.ReadAsync(It.IsAny<IReadOnlyList<Guid>>(), default)).ReturnsAsync([]);
        var users = new Mock<IPlatformUserRepository>();
        users.Setup(x => x.GetByIdsAsync(It.IsAny<IReadOnlyList<Guid>>(), default)).ReturnsAsync(new Dictionary<Guid, NGB.Core.AuditLog.PlatformUser>());
        var channels = new WorkCenterDeliveryChannels(new CommunicationProviders([
            new(NotificationDeliveryChannel.Email, "mail", "sender@example.org")
        ]), []);
        var registry = Registry(Notice, Definition("required", true, mandatory: true, canDisable: false),
            Definition("fixed", true, canDisable: false));

        WorkCenterQueryService Create(int dependencies) => new(
            new RecordingUnitOfWork(), Mock.Of<IWorkCenterReadRepository>(), Mock.Of<IWorkCenterTaskRepository>(),
            Mock.Of<INotificationRepository>(), Mock.Of<INotificationPreferenceRepository>(), roles.Object, snapshots.Object,
            registry, new FixedTimeProvider(Now), Mock.Of<IWorkCenterRealtimeNotifier>(),
            dependencies > 0 ? settings.Object : null, dependencies > 1 ? channels : null, dependencies > 2 ? users.Object : null);

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => Create(i).GetDeliveryPreferencesAsync(default));

        var service = Create(3);
        var email = new UpdateDeliveryPreferenceDto("created", "Email", false, 0);
        var rows = await service.GetDeliveryPreferencesAsync(default);
        rows.Single(x => x.Channel == "Email").UnavailableReason.Should().Be("missing_email");
        foreach (var request in new UpdateDeliveryPreferencesDto[]
        {
            new(null!), new(new UpdateDeliveryPreferenceDto[WorkCenterQueryService.MaxPreferenceUpdates + 1]),
            new([null!]), new([email, email]), new([email with { IsEnabled = true }]), new([email with { Version = -1 }]),
            new([new("required", "InApp", false, 0)]), new([new("fixed", "InApp", false, 0)])
        })
        {
            await Assert.ThrowsAsync<NgbArgumentInvalidException>(() => service.UpdateDeliveryPreferencesAsync(request, default));
        }

        await Assert.ThrowsAsync<CommunicationConflictException>(() => service.UpdateDeliveryPreferencesAsync(new([email]), default));
        settings.Verify(x => x.SaveAsync(It.IsAny<IReadOnlyList<DeliverySetting>>(), Now, default), Times.Once);
    }

    private sealed class PreferenceController(IWorkCenterQueryService query) : WorkCenterControllerBase(query);
}
