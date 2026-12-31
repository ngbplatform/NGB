using System.Net;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Features;
using NGB.Attachments;
using NGB.Core.Features;
using NGB.IntegrationTests.Security;
using NGB.Testing.Communications;
using Xunit;

namespace NGB.AgencyBilling.Api.IntegrationTests.Infrastructure;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AgencyBillingApiProgramEnvironmentCollection
{
    public const string Name = "Agency Billing API Program environment";
}

[Collection(AgencyBillingApiProgramEnvironmentCollection.Name)]
public sealed class AgencyBillingApiProgramFullCoverageTests
{
    [Theory]
    [InlineData(false, true, "ngb-admin")]
    [InlineData(true, true, "ngb-admin")]
    [InlineData(true, false, "ngb-admin")]
    [InlineData(false, true, "Administrator")]
    [InlineData(true, true, "ngb-user")]
    public async Task Program_CurrentAccess_UsesAuthenticatedAdministratorRoleAndAccountStatus(
        bool platformUserExists,
        bool accountActive,
        string role)
    {
        using var environment = new EnvironmentVariableScope(ValidConfiguration("Production"));
        await using var factory = new WebApplicationFactory<Program>();

        await CurrentAccessHttpAssertions.VerifyAsync(factory, platformUserExists, accountActive, role);
    }

    [Theory]
    [InlineData("Development", HttpStatusCode.OK)]
    [InlineData("Production", HttpStatusCode.NotFound)]
    public async Task Program_WithValidConfiguration_StartsAndMapsEnvironmentSpecificSwagger(
        string environmentName,
        HttpStatusCode expectedStatusCode)
    {
        using var environment = new EnvironmentVariableScope(ValidConfiguration(environmentName));
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });

        var response = await client.GetAsync("/swagger/index.html");

        response.StatusCode.Should().Be(expectedStatusCode);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Program_RegistersStorageOnlyForEnabledAttachments(bool attachments, bool notes)
    {
        var configuration = ValidConfiguration("Production");
        configuration["FeatureManagement__Attachments"] = attachments.ToString();
        configuration["FeatureManagement__Notes"] = notes.ToString();
        configuration["Attachments__UploadExpirationEnabled"] = bool.FalseString;
        if (!attachments)
        {
            configuration["Attachments__MinIO__AccessKey"] = "";
            configuration["Attachments__MinIO__SecretKey"] = "";
        }

        using var environment = new EnvironmentVariableScope(configuration);
        await using var factory = new WebApplicationFactory<Program>();
        await using var scope = factory.Services.CreateAsyncScope();
        var features = scope.ServiceProvider.GetRequiredService<INgbFeatureService>();

        (await features.IsEnabledAsync(NgbFeatures.Attachments, default)).Should().Be(attachments);
        (await features.IsEnabledAsync(NgbFeatures.Notes, default)).Should().Be(notes);
        (scope.ServiceProvider.GetService<IAttachmentObjectStorage>() is not null).Should().Be(attachments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Program_WithoutUsableConnectionString_RejectsConfiguration(string? connectionString)
    {
        var configuration = ValidConfiguration("Production");
        configuration["ConnectionStrings__DefaultConnection"] = connectionString;
        using var environment = new EnvironmentVariableScope(configuration);
        using var factory = new WebApplicationFactory<Program>();

        var act = () => _ = factory.Services;

        act.Should().Throw<Exception>()
            .Where(exception => FindException(exception, "Please provide PostgreSQL connection string"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Communications_host_respects_the_feature_flag_and_sender_boundary(bool enabled, bool useDefaults)
    {
        var configuration = CommunicationHostAssertions.Configuration(enabled);
        if (useDefaults)
            configuration["Communications__Bucket"] = null;

        using var environment = new EnvironmentVariableScope(configuration);
        await CommunicationHostAssertions.VerifyAsync<Program>(enabled, jobs: false);
    }

    private static Dictionary<string, string?> ValidConfiguration(string environmentName) => new(StringComparer.Ordinal)
    {
        ["ASPNETCORE_ENVIRONMENT"] = environmentName,
        ["DOTNET_ENVIRONMENT"] = environmentName,
        ["ConnectionStrings__DefaultConnection"] =
            "Host=127.0.0.1;Port=1;Database=ngb_program_test;Username=postgres;Password=postgres;Timeout=1;Command Timeout=1;Pooling=false",
        ["Attachments__MinIO__InternalEndpoint"] = "https://storage.example.test",
        ["Attachments__MinIO__PublicEndpoint"] = "https://storage.example.test",
        ["Attachments__MinIO__AccessKey"] = "test-access",
        ["Attachments__MinIO__SecretKey"] = "test-secret",
        ["KeycloakSettings__Issuer"] = "https://example.invalid/realms/ngb",
        ["KeycloakSettings__RequireHttpsMetadata"] = bool.FalseString,
        ["KeycloakSettings__ClientIds__0"] = "ngb-api-tests",
        ["ExternalLinksSettings__HealthUiUrl"] = "https://example.invalid/health-ui",
        ["ExternalLinksSettings__BackgroundJobsUiUrl"] = "https://example.invalid/hangfire",
        ["Serilog__WriteTo__1__Args__serverUrl"] = "http://127.0.0.1:5341"
    };

    private static bool FindException(Exception exception, string messageFragment)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current.Message.Contains(messageFragment, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private sealed class EnvironmentVariableScope : IDisposable
    {
        private readonly Dictionary<string, string?> _previousValues = new(StringComparer.Ordinal);

        public EnvironmentVariableScope(IReadOnlyDictionary<string, string?> values)
        {
            foreach (var pair in values)
            {
                _previousValues[pair.Key] = Environment.GetEnvironmentVariable(pair.Key);
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
            }
        }

        public void Dispose()
        {
            foreach (var pair in _previousValues)
                Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }
    }
}
