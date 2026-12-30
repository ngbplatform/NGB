using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Providers;
using NGB.Communications.Smtp.Configuration;
using NGB.Communications.Smtp.DependencyInjection;
using NGB.Tools.Exceptions;

namespace NGB.BackgroundJobs.Tests.Communications;

public sealed class ProviderOptionsTests
{
    [Theory]
    [InlineData("Email:Provider", "unexpected")]
    [InlineData("Email:FromAddress", "x <user@example.test>")]
    [InlineData("Email:FromAddress", "test@test.example\r\nBcc: x@y.test")]
    [InlineData("Email:ReplyTo", "missing-address")]
    [InlineData("Email:FromName", "First\nSecond")]
    [InlineData("Smtp:Port", "synthetic-invalid-port")]
    [InlineData("Smtp:Security", "synthetic-invalid-security")]
    [InlineData("Smtp:Anonymous", "synthetic-invalid-flag")]
    [InlineData("Smtp:Port", "0")]
    [InlineData("Smtp:Port", "65536")]
    [InlineData("Smtp:Host", "not a hostname")]
    [InlineData("Smtp:Security", "3")]
    [InlineData("Smtp:ConnectTimeoutSeconds", "0")]
    [InlineData("Smtp:ConnectTimeoutSeconds", "901")]
    [InlineData("Smtp:StreamTimeoutSeconds", "0")]
    [InlineData("Smtp:StreamTimeoutSeconds", "901")]
    [InlineData("Smtp:FinalResponseTimeoutSeconds", "0")]
    [InlineData("Smtp:FinalResponseTimeoutSeconds", "901")]
    [InlineData("Smtp:Anonymous", "true")]
    public void Enabled_configuration_rejects_inconsistent_settings(string key, string value)
    {
        var config = Settings();
        config["Communications:" + key] = value;

        var register = () => new ServiceCollection().AddNgbSmtp(config, worker: true);

        var error = register.Should().Throw<NgbConfigurationViolationException>().Which;
        error.ErrorCode.Should().Be(NgbConfigurationViolationException.Code);
        error.ToString().Should().NotContain("synthetic");
    }

    [Theory]
    [InlineData("FeatureManagement:Communications", "synthetic-invalid")]
    [InlineData("Communications:Smtp:Port", "synthetic-invalid")]
    [InlineData("Communications:Smtp:Security", "synthetic-invalid")]
    [InlineData("Communications:Smtp:Port", "0")]
    [InlineData("Communications:Smtp:Anonymous", "true")]
    public void Invalid_configuration_does_not_mark_the_provider_as_registered(string key, string value)
    {
        var config = Settings();
        config[key] = value;
        var services = new ServiceCollection();
        var register = () => services.AddNgbSmtp(config, worker: true);

        register.Should().Throw<NgbConfigurationViolationException>().Which.ToString().Should().NotContain("synthetic");
        services.Should().BeEmpty();

        using var provider = services.AddNgbSmtp(Settings(), worker: true).BuildServiceProvider();
        provider.GetServices<CommunicationProvider>().Should().ContainSingle();
    }

    [Theory]
    [InlineData("Smtp:Host")]
    [InlineData("Smtp:Username")]
    [InlineData("Smtp:Password")]
    [InlineData("Email:FromAddress")]
    public void Incomplete_configuration_exposes_one_issue_and_no_dispatcher(string key)
    {
        var config = Settings();
        config["Communications:" + key] = key == "Smtp:Password" ? null : " ";

        var services = new ServiceCollection().AddNgbSmtp(config, true).AddNgbSmtp(config, true);

        using var provider = services.BuildServiceProvider();
        provider.GetServices<CommunicationConfigurationIssue>().Should().ContainSingle()
            .Which.Reason.Should().Be("smtp_configuration_incomplete");
        provider.GetServices<IEmailSender>().Should().BeEmpty();
        provider.GetServices<CommunicationProvider>().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, "true")]
    [InlineData(false, "True")]
    [InlineData(true, "true")]
    [InlineData(true, "True")]
    public void Api_can_observe_credential_presence_but_jobs_requires_the_credentials(bool worker, string configured)
    {
        var config = Settings();
        config["Communications:Smtp:Username"] = null;
        config["Communications:Smtp:Password"] = null;
        config["Communications:Smtp:UsernameConfigured"] = configured;
        config["Communications:Smtp:PasswordConfigured"] = configured;

        var services = new ServiceCollection().AddNgbSmtp(config, worker);

        using var provider = services.BuildServiceProvider();
        provider.GetServices<CommunicationConfigurationIssue>().Should().HaveCount(worker ? 1 : 0);
        provider.GetServices<CommunicationProvider>().Should().HaveCount(worker ? 0 : 1);
        provider.GetServices<IEmailSender>().Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Registration_normalizes_identity_without_transport_secrets(bool worker)
    {
        var config = Settings();
        var services = new ServiceCollection().AddNgbSmtp(config, worker).AddNgbSmtp(config, worker);

        await using var provider = services.BuildServiceProvider();
        var identity = provider.GetServices<CommunicationProvider>().Should().ContainSingle().Which;
        identity.Should().Be(new CommunicationProvider(NotificationDeliveryChannel.Email, "smtp",
            "test@example.test", "Team", "reply@example.test", true));
        provider.GetServices<IEmailSender>().Should().HaveCount(worker ? 1 : 0);
        provider.GetServices<SmtpOptions>().Should().HaveCount(worker ? 1 : 0);
        provider.GetServices<CommunicationConfigurationIssue>().Should().BeEmpty();
    }

    [Fact]
    public void Sender_name_accepts_the_bound_and_rejects_overflow()
    {
        var config = Settings();
        config["Communications:Email:FromName"] = new string('x', 256);
        using var provider = new ServiceCollection().AddNgbSmtp(config, false).BuildServiceProvider();
        provider.GetRequiredService<CommunicationProvider>().FromName.Should().HaveLength(256);

        config["Communications:Email:FromName"] += "x";

        var register = () => new ServiceCollection().AddNgbSmtp(config, false);
        register.Should().Throw<NgbConfigurationViolationException>();
    }

    private static IConfiguration Settings() => new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string, string?>
        {
            ["FeatureManagement:Communications"] = "true",
            ["Communications:Smtp:Host"] = "mail.example.test",
            ["Communications:Smtp:Username"] = "synthetic",
            ["Communications:Smtp:Password"] = "synthetic",
            ["Communications:Email:FromAddress"] = " test@example.test ",
            ["Communications:Email:FromName"] = " Team ",
            ["Communications:Email:ReplyTo"] = " reply@example.test "
        }).Build();
}
