using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NGB.BackgroundJobs.Communications;
using NGB.BackgroundJobs.Contracts;
using NGB.BackgroundJobs.DependencyInjection;
using NGB.BackgroundJobs.Tests.TestDoubles;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Runtime.DependencyInjection;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.Tests.Communications;

public sealed class WorkerRegistrationTests
{
    [Theory]
    [InlineData("BatchSize", 1, 100)]
    [InlineData("Parallelism", 1, 32)]
    [InlineData("PollIntervalSeconds", 1, 300)]
    [InlineData("TimeoutSeconds", 1, 900)]
    [InlineData("MaxAttempts", 1, 20)]
    [InlineData("RateLimitPerMinute", 0, 100000)]
    [InlineData("MaxAttachments", 0, 100)]
    [InlineData("MaxAttachmentsSizeBytes", 0, 100 * 1024 * 1024)]
    public void Delivery_limits_are_inclusive_and_enforced_before_startup(string key, int minimum, int maximum)
    {
        var configuration = Enabled();
        var path = "Communications:Email:" + key;
        foreach (var accepted in new[] { minimum, maximum })
        {
            configuration[path] = accepted.ToString();
            var services = new ServiceCollection().AddNgbCommunicationWorker(configuration);
            using var provider = services.BuildServiceProvider();
            var settings = provider.GetRequiredService<CommunicationWorkerSettings>();
            settings.Channels[NotificationDeliveryChannel.Email].Should()
                .BeEquivalentTo(configuration.GetSection("Communications:Email").Get<DeliveryOptions>());
        }

        foreach (var rejected in new[] { minimum - 1, maximum + 1 })
        {
            configuration[path] = rejected.ToString();
            var register = () => new ServiceCollection().AddNgbCommunicationWorker(configuration);

            register.Should().Throw<NgbConfigurationViolationException>().WithMessage("*Email*");
        }
    }

    [Theory]
    [InlineData(NotificationDeliveryChannel.Sms)]
    [InlineData(NotificationDeliveryChannel.Push)]
    [InlineData(NotificationDeliveryChannel.Messenger)]
    public void Non_email_providers_cannot_advertise_files(NotificationDeliveryChannel channel)
    {
        var provider = new CommunicationProvider(channel, "fixture", "sender", AllowsAttachments: true);
        var register = () => new ServiceCollection().AddSingleton(provider).AddNgbCommunications(Enabled());

        register.Should().Throw<NgbConfigurationViolationException>().WithMessage($"*{channel}*attachments*");
    }

    [Fact]
    public void Invalid_provider_descriptors_and_attachment_limits_fail_at_registration()
    {
        var valid = new CommunicationProvider(NotificationDeliveryChannel.Email, "my.smtp-v2_1", "sender@example.test");
        foreach (var provider in new[]
        {
            valid with { Channel = NotificationDeliveryChannel.InApp },
            valid with { Channel = (NotificationDeliveryChannel)99 },
            valid with { Code = "" },
            valid with { Code = new string('x', 101) },
            valid with { Code = "invalid!" },
            valid with { SenderKey = " " },
            valid with { SenderKey = new string('x', 513) },
            valid with { SenderKey = "sender\r\nBCC" }
        })
        {
            var register = () => new ServiceCollection().AddSingleton(provider).AddNgbCommunications(Enabled());
            register.Should().Throw<NgbConfigurationViolationException>();
        }

        var duplicate = () => new ServiceCollection().AddSingleton(valid).AddSingleton(valid).AddNgbCommunications(Enabled());
        duplicate.Should().Throw<NgbConfigurationViolationException>();
        var factory = () => new ServiceCollection().AddSingleton(_ => valid).AddNgbCommunications(Enabled());
        factory.Should().Throw<NgbConfigurationViolationException>();
        var missing = () => new ServiceCollection().AddSingleton(valid).AddNgbCommunicationWorker(Enabled());
        missing.Should().Throw<NgbConfigurationViolationException>();
        var limits = () => new ServiceCollection().AddNgbBusinessCommunications(new DeliveryOptions { MaxAttachments = -1 });
        limits.Should().Throw<NgbConfigurationViolationException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" , , ")]
    [InlineData("operator@example.test,broken")]
    [InlineData("operator@example.test\nBcc: other@example.test")]
    public void Job_notifications_require_valid_recipients(string? recipients)
    {
        var config = Notifications(recipients);
        var register = () => new ServiceCollection().AddNgbCommunicationWorker(config);

        register.Should().Throw<NgbConfigurationViolationException>().WithMessage("*recipients*");
    }

    [Fact]
    public void Recipient_limit_counts_distinct_mailboxes_and_registration_only_replaces_the_default_notifier()
    {
        var recipients = Enumerable.Range(0, 100).Select(i => $"person{i}@example.test").ToArray();
        var config = Notifications(string.Join(", ", recipients.Append("PERSON0@example.test")));
        config["Communications:JobNotifications:IncludeCancelled"] = "true";
        var services = new ServiceCollection().AddSingleton<IPlatformJobNotifier, NullPlatformJobNotifier>()
            .AddNgbCommunicationWorker(config);

        using var provider = services.BuildServiceProvider();
        provider.GetServices<IPlatformJobNotifier>().Should().ContainSingle().Which.Should().BeOfType<CommunicationJobNotifier>();
        var settings = provider.GetRequiredService<JobNotificationSettings>();
        settings.Recipients.Should().Equal(recipients);
        settings.IncludeCancelled.Should().BeTrue();
        settings.IncludeSkippedOverlap.Should().BeFalse();

        config["Communications:JobNotifications:Recipients"] += ",extra@example.test";
        var overflow = () => new ServiceCollection().AddNgbCommunicationWorker(config);
        overflow.Should().Throw<NgbConfigurationViolationException>();
    }

    [Fact]
    public void Binds_maintenance_limits_and_registers_the_notifier_once_without_a_default()
    {
        var config = Notifications("operator@example.test");
        config["Communications:RetentionDays"] = "0";
        config["Communications:Maintenance:BatchSize"] = "25";
        config["Communications:Maintenance:BatchesPerRun"] = "3";
        config["Communications:Maintenance:IntervalMinutes"] = "120";
        config["Communications:Maintenance:TemporaryAgeHours"] = "48";
        var services = new ServiceCollection().AddNgbCommunicationWorker(config).AddNgbCommunicationWorker(config);

        using var provider = services.BuildServiceProvider();
        provider.GetServices<IPlatformJobNotifier>().Should().ContainSingle().Which.Should().BeOfType<CommunicationJobNotifier>();
        var options = provider.GetServices<CommunicationMaintenanceOptions>().Should().ContainSingle().Which;
        options.RetentionDays.Should().Be(0);
        options.BatchSize.Should().Be(25);
        options.BatchesPerRun.Should().Be(3);
        options.TemporaryAgeHours.Should().Be(48);
        options.Schedule().Should().Be("0 */2 * * *");
    }

    [Fact]
    public void Custom_job_notifier_stays_registered_once()
    {
        var config = Notifications("operator@example.test");
        var notifier = new RecordingPlatformJobNotifier();
        var services = new ServiceCollection().AddSingleton<IPlatformJobNotifier>(notifier)
            .AddNgbCommunicationWorker(config).AddNgbCommunicationWorker(config);

        using var provider = services.BuildServiceProvider();
        provider.GetServices<IPlatformJobNotifier>().Should().ContainSingle().Which.Should().BeSameAs(notifier);
        provider.GetServices<JobNotificationSettings>().Should().BeEmpty();
    }

    private static ConfigurationManager Notifications(string? recipients)
    {
        var config = Enabled();
        config["Communications:JobNotifications:Enabled"] = "true";
        config["Communications:JobNotifications:Recipients"] = recipients;
        return config;
    }

    private static ConfigurationManager Enabled()
        => new() { ["FeatureManagement:Communications"] = "true" };
}
