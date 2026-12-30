using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NGB.Communications.Configuration;
using NGB.Communications.Delivery;
using NGB.Communications.Destinations;
using NGB.Communications.Providers;
using NGB.Communications.Smtp.Configuration;
using NGB.Tools.Exceptions;

namespace NGB.Communications.Smtp.DependencyInjection;

public static class SmtpRegistration
{
    private const string SmtpSection = CommunicationConfiguration.Section + ":Smtp";
    private const string ProviderCode = "smtp";
    private const int MaxStageTimeoutSeconds = 900;

    public static IServiceCollection AddNgbSmtp(this IServiceCollection services,
        IConfiguration configuration,
        bool worker)
    {
        var feature = configuration[CommunicationConfiguration.FeatureKey];
        if (feature is null)
            return services;

        if (!bool.TryParse(feature, out var enabled))
            throw new NgbConfigurationViolationException($"Invalid {CommunicationConfiguration.FeatureKey}.");

        if (!enabled || services.Any(x => x.ServiceType == typeof(Registration)))
            return services;

        var email = configuration.GetSection(CommunicationConfiguration.EmailSection);
        var provider = email["Provider"] ?? ProviderCode;
        if (!string.Equals(provider, ProviderCode, StringComparison.OrdinalIgnoreCase))
            throw new NgbConfigurationViolationException($"Invalid {CommunicationConfiguration.EmailSection}:Provider.");

        var smtp = configuration.GetSection(SmtpSection);
        var options = ReadOptions(smtp);
        var from = email["FromAddress"]?.Trim();
        var name = Optional(email["FromName"]);
        var replyTo = Optional(email["ReplyTo"]);

        if (!Enum.IsDefined(options.Security)
            || options.Port is < 1 or > IPEndPoint.MaxPort
            || !ValidTimeout(options.ConnectTimeoutSeconds)
            || !ValidTimeout(options.StreamTimeoutSeconds)
            || !ValidTimeout(options.FinalResponseTimeoutSeconds)
            || (!string.IsNullOrWhiteSpace(options.Host) && Uri.CheckHostName(options.Host) == UriHostNameType.Unknown)
            || (!string.IsNullOrEmpty(from) && !CommunicationAddress.IsMailbox(from))
            || (replyTo is not null && !CommunicationAddress.IsMailbox(replyTo))
            || !CommunicationAddress.IsDisplayName(name))
        {
            throw new NgbConfigurationViolationException("Invalid SMTP endpoint, timeout, security or sender configuration.");
        }

        var hasUsername = !string.IsNullOrWhiteSpace(options.Username)
            || (!worker && IsConfigured(smtp["UsernameConfigured"]));
        var hasPassword = !string.IsNullOrEmpty(options.Password)
            || (!worker && IsConfigured(smtp["PasswordConfigured"]));
        if (options.Anonymous && (hasUsername || hasPassword))
        {
            throw new NgbConfigurationViolationException("Anonymous SMTP cannot be combined with credentials.");
        }

        services.AddSingleton(new Registration());

        if (string.IsNullOrWhiteSpace(options.Host)
            || string.IsNullOrEmpty(from)
            || (!options.Anonymous && !(hasUsername && hasPassword)))
        {
            services.AddSingleton(new CommunicationConfigurationIssue(
                NotificationDeliveryChannel.Email,
                SmtpReasonCodes.ConfigurationIncomplete));

            return services;
        }

        services.AddSingleton(new CommunicationProvider(
            NotificationDeliveryChannel.Email,
            ProviderCode,
            from,
            name,
            replyTo,
            AllowsAttachments: true));

        if (worker)
        {
            services.TryAddSingleton(options);
            services.AddScoped<IEmailSender, SmtpEmailSender>();
        }

        return services;
    }

    private static SmtpOptions ReadOptions(IConfigurationSection smtp)
    {
        try
        {
            return smtp.Get<SmtpOptions>() ?? new SmtpOptions();
        }
        catch (InvalidOperationException)
        {
            // The binder's exception can contain the supplied configuration value.
            throw new NgbConfigurationViolationException($"Invalid {SmtpSection} configuration.");
        }
    }

    private static bool IsConfigured(string? value) => bool.TryParse(value, out var configured) && configured;

    private static bool ValidTimeout(int seconds) => seconds is >= 1 and <= MaxStageTimeoutSeconds;

    private static string? Optional(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private sealed class Registration;
}
