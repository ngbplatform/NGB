using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Moq;
using NGB.Api.Communications;
using NGB.Application.Abstractions.Services;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Communications.Providers;
using NGB.Core.AuditLog;
using NGB.Core.Security;
using NGB.Core.WorkCenter;
using NGB.Definitions.WorkCenter;
using NGB.Persistence.Communications;
using NGB.Runtime.Communications;
using NGB.Runtime.DependencyInjection;
using NGB.Runtime.Security;
using NGB.Runtime.WorkCenter;
using NGB.Tools.Exceptions;
using Xunit;

namespace NGB.Runtime.Tests.Communications;

public sealed class WorkCenterDeliveryChannelTests
{
    [Fact]
    public void Native_email_rejects_a_custom_resolver_and_no_definitions_need_no_resolvers()
    {
        var providers = new CommunicationProviders([]);
        new WorkCenterDeliveryChannels(providers, []).Validate(null);
        Assert.Throws<NgbConfigurationViolationException>(() =>
            new WorkCenterDeliveryChannels(providers, [new Resolver(NotificationDeliveryChannel.Email)]));
    }

    [Fact]
    public async Task Projection_discards_missing_and_unrelated_contacts_before_enqueue()
    {
        const NotificationDeliveryChannel channel = NotificationDeliveryChannel.Sms;
        var providers = new CommunicationProviders([new(channel, "sms", "sender")]);
        var user = new PlatformUser(Guid.NewGuid(), "user", null, "Name", true, DateTime.UtcNow, DateTime.UtcNow);
        var resolver = new Mock<ICommunicationDestinationResolver>();
        resolver.SetupGet(x => x.Channel).Returns(channel);
        resolver.Setup(x => x.ResolveAsync(It.IsAny<IReadOnlyList<Guid>>(), default))
            .ReturnsAsync([new(user.UserId, "blank", " "), new(Guid.NewGuid(), "other", "+12025550101")]);
        var definition = new Definitions(channel).GetDefinitions().Single() with
        {
            ExternalChannels = new Dictionary<NotificationDeliveryChannel, NotificationChannelMode>
            {
                [channel] = NotificationChannelMode.Mandatory
            }
        };
        var request = new CreateNotificationRequest(definition.Code,
            new WorkCenterSourceReference("document", "invoice", Guid.NewGuid(), "Invoice", null),
            "Invoice", null, null, [user.UserId], null, "event", null, null);
        var settings = new Mock<IDeliveryPreferenceRepository>();
        settings.SetupSequence(x => x.SelectAuthorizedAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<NgbPermissionKey>(),
                It.IsAny<IReadOnlyCollection<string>>(), default))
            .ReturnsAsync(new HashSet<Guid>()).ReturnsAsync(new HashSet<Guid> { user.UserId });
        var queue = new Mock<ICommunicationQueue>(MockBehavior.Strict);
        var service = new ExternalNotificationService(settings.Object, Options.Create(new NgbAdministratorOptions()),
            new WorkCenterDeliveryChannels(providers, [resolver.Object]), queue.Object);

        await service.ProjectAsync(new Definitions(NotificationDeliveryChannel.Push).GetDefinitions().Single(), request, [user], default);
        await service.ProjectAsync(definition, request, [], default);
        await service.ProjectAsync(definition, request, [user], default);
        await service.ProjectAsync(definition, request, [user], default);

        resolver.Verify(x => x.ResolveAsync(It.IsAny<IReadOnlyList<Guid>>(), default), Times.Once);
        queue.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Missing_resolver_stops_api_startup_before_other_hosted_services_start()
    {
        var worker = new Mock<IHostedService>();
        using var host = new HostBuilder().ConfigureServices(services =>
        {
            services.AddSingleton(worker.Object);
            services.AddSingleton<WorkCenterPreferenceDefinitionRegistry>();
            services.AddSingleton<IWorkCenterPreferenceDefinitionSource>(new Definitions(NotificationDeliveryChannel.Sms));
            services.AddSingleton(new CommunicationProvider(NotificationDeliveryChannel.Sms, "fixture", "sender"));
            var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FeatureManagement:Communications"] = "true"
            }).Build();
            services.AddNgbCommunicationsApi(settings);
        }).Build();

        var start = () => host.StartAsync();

        await start.Should().ThrowAsync<NgbConfigurationViolationException>().WithMessage("*fixture.notice*Sms*");
        worker.Verify(x => x.StartAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(NotificationDeliveryChannel.Sms)]
    [InlineData(NotificationDeliveryChannel.Push)]
    [InlineData(NotificationDeliveryChannel.Messenger)]
    public async Task Declared_work_center_channel_requires_one_scoped_resolver(NotificationDeliveryChannel channel)
    {
        var services = Services(channel);
        services.AddSingleton<IWorkCenterPreferenceDefinitionSource>(new Definitions(channel));
        await using (var missing = services.BuildServiceProvider(validateScopes: true))
        {
            await using var scope = missing.CreateAsyncScope();
            var validate = () => scope.ServiceProvider.ValidateCommunicationDefinitions();
            validate.Should().Throw<NgbConfigurationViolationException>().WithMessage($"*fixture.notice*{channel}*");
            scope.ServiceProvider.GetRequiredService<WorkCenterDeliveryChannels>().IsAvailable(channel).Should().BeFalse();
        }

        services.AddScoped<ICommunicationDestinationResolver>(_ => new Resolver(channel));
        await using (var valid = services.BuildServiceProvider(validateScopes: true))
        {
            await using var scope = valid.CreateAsyncScope();
            scope.ServiceProvider.ValidateCommunicationDefinitions();
            var channels = scope.ServiceProvider.GetRequiredService<WorkCenterDeliveryChannels>();
            channels.IsAvailable(channel).Should().BeTrue();
            var user = Guid.NewGuid();
            var destinations = await channels.ResolveAsync(channel, [user], default);
            destinations.Should().ContainSingle().Which.UserId.Should().Be(user);
        }

        services.AddScoped<ICommunicationDestinationResolver>(_ => new Resolver(channel));
        await using var duplicate = services.BuildServiceProvider(validateScopes: true);
        await using var duplicateScope = duplicate.CreateAsyncScope();
        var start = () => duplicateScope.ServiceProvider.ValidateCommunicationDefinitions();
        start.Should().Throw<NgbConfigurationViolationException>().WithMessage($"*duplicate*{channel}*");
    }

    [Fact]
    public async Task Business_sms_and_native_email_do_not_require_a_work_center_resolver()
    {
        var services = Services(NotificationDeliveryChannel.Sms, NotificationDeliveryChannel.Email);
        services.AddSingleton<IWorkCenterPreferenceDefinitionSource>(new Definitions(NotificationDeliveryChannel.Email));
        services.AddSingleton<IWorkCenterPreferenceDefinitionSource>(new Definitions(NotificationDeliveryChannel.Push));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        scope.ServiceProvider.ValidateCommunicationDefinitions();

        var channels = scope.ServiceProvider.GetRequiredService<WorkCenterDeliveryChannels>();
        channels.IsAvailable(NotificationDeliveryChannel.Email).Should().BeTrue();
        channels.IsAvailable(NotificationDeliveryChannel.Sms).Should().BeFalse();
        channels.IsAvailable(NotificationDeliveryChannel.Push).Should().BeFalse();
        scope.ServiceProvider.GetRequiredService<CommunicationProviders>().Find(NotificationDeliveryChannel.Sms)
            .Should().NotBeNull();
    }

    [Theory]
    [InlineData(NotificationChannelMode.Mandatory)]
    [InlineData(NotificationChannelMode.EnabledByDefault)]
    public async Task Projection_authorizes_all_channels_and_reads_only_applicable_preferences(NotificationChannelMode mode)
    {
        const NotificationDeliveryChannel email = NotificationDeliveryChannel.Email;
        const NotificationDeliveryChannel sms = NotificationDeliveryChannel.Sms;
        var providers = new CommunicationProviders([new(email, "mail", "sender@example.org"), new(sms, "sms", "sender")]);
        var channels = new WorkCenterDeliveryChannels(providers, [new Resolver(sms)]);
        var definition = new Definitions(email).GetDefinitions().Single() with
        {
            ExternalChannels = new Dictionary<NotificationDeliveryChannel, NotificationChannelMode>
            {
                [email] = mode,
                [sms] = NotificationChannelMode.Mandatory,
                [NotificationDeliveryChannel.Push] = NotificationChannelMode.EnabledByDefault
            }
        };
        var now = DateTime.UtcNow;
        var allowed = new PlatformUser(Guid.NewGuid(), "first", "first@example.org", "First", true, now, now);
        var denied = new PlatformUser(Guid.NewGuid(), "other", "other@example.org", "Other", true, now, now);
        var source = new WorkCenterSourceReference("document", "invoice", Guid.NewGuid(), "Invoice", null);
        var request = new CreateNotificationRequest(definition.Code, source, "Invoice", null, null,
            [allowed.UserId, denied.UserId], null, "event", null, null);
        var settings = new Mock<IDeliveryPreferenceRepository>(MockBehavior.Strict);
        settings.Setup(x => x.SelectAuthorizedAsync(request.RecipientUserIds,
                new NgbPermissionKey(source.ResourceKind, source.ResourceCode, NgbPermissionActions.View),
                It.IsAny<IReadOnlyCollection<string>>(), default))
            .ReturnsAsync(new HashSet<Guid> { allowed.UserId });
        if (mode != NotificationChannelMode.Mandatory)
        {
            settings.Setup(x => x.ReadForNotificationAsync(new[] { allowed.UserId }, definition.Code, new[] { email }, default))
                .ReturnsAsync([new DeliverySetting(allowed.UserId, definition.Code, email, false, 1)]);
        }

        var queue = new Mock<ICommunicationQueue>();
        var service = new ExternalNotificationService(settings.Object, Options.Create(new NgbAdministratorOptions()),
            channels, queue.Object);
        await service.ProjectAsync(definition, request, [allowed, denied], default);

        settings.VerifyAll();
        queue.Verify(x => x.EnqueueAsync(It.Is<EnqueueCommunicationRequest>(command =>
            command.Channel == sms && command.Recipients.Single().UserId == allowed.UserId), default), Times.Once);
        queue.Verify(x => x.EnqueueAsync(It.Is<EnqueueCommunicationRequest>(command =>
                command.Channel == email && command.Recipients.Single().UserId == allowed.UserId), default),
            mode == NotificationChannelMode.Mandatory ? Times.Once() : Times.Never());
        queue.VerifyNoOtherCalls();
    }

    private static IServiceCollection Services(params NotificationDeliveryChannel[] channels)
    {
        var services = new ServiceCollection();
        services.AddSingleton<WorkCenterPreferenceDefinitionRegistry>();
        foreach (var channel in channels)
            services.AddSingleton(new CommunicationProvider(channel, "fixture", "sender@example.org"));

        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FeatureManagement:Communications"] = "true"
        }).Build();

        return services.AddNgbCommunications(settings).AddNgbBusinessCommunications(new DeliveryOptions());
    }

    private sealed class Definitions(NotificationDeliveryChannel channel) : IWorkCenterPreferenceDefinitionSource
    {
        public IReadOnlyList<WorkCenterPreferenceDefinition> GetDefinitions() =>
        [
            new($"fixture.notice.{channel.ToString().ToLowerInvariant()}", WorkCenterPreferenceKind.Notification,
                "Notice", "Fixture", true, true, NotificationSeverity.Information,
                new HashSet<NotificationChannel> { NotificationChannel.InApp }, null)
            {
                ExternalChannels = new Dictionary<NotificationDeliveryChannel, NotificationChannelMode>
                {
                    [channel] = NotificationChannelMode.DisabledByDefault
                }
            }
        ];
    }

    private sealed class Resolver(NotificationDeliveryChannel channel) : ICommunicationDestinationResolver
    {
        public NotificationDeliveryChannel Channel => channel;

        public Task<IReadOnlyList<CommunicationDestination>> ResolveAsync(IReadOnlyList<Guid> users, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<CommunicationDestination>>([new(users.Single(), "device", "destination")]);
    }
}
