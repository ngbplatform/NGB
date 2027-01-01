using System.Data;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NGB.Persistence.UnitOfWork;
using NGB.PostgreSql.Catalogs;
using NGB.PostgreSql.DependencyInjection;
using NGB.PostgreSql.Documents;
using NGB.Tools.Exceptions;
using Xunit;

namespace EquipmentInspection.IntegrationTests;

public sealed class PostgresCompositionTests
{
    private const string ConnectionString = "Host=127.0.0.1;Port=1;Database=composition-only;Username=synthetic";

    [Fact]
    public async Task Provider_composition_preserves_the_application_clock_and_scopes_connections_without_opening_them()
    {
        var clock = new ApplicationClock();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddNgbPostgres(ConnectionString);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();

        Assert.Same(clock, provider.GetRequiredService<TimeProvider>());
        var unitOfWork = first.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Assert.Same(unitOfWork, first.ServiceProvider.GetRequiredService<IUnitOfWork>());
        var other = second.ServiceProvider.GetRequiredService<IUnitOfWork>();
        Assert.NotSame(unitOfWork, other);
        Assert.NotSame(unitOfWork.Connection, other.Connection);
        Assert.Equal(ConnectionState.Closed, unitOfWork.Connection.State);
        Assert.Equal(ConnectionState.Closed, other.Connection.State);
        Assert.Equal("composition-only", unitOfWork.Connection.Database);
        Assert.Null(unitOfWork.Transaction);
        Assert.False(unitOfWork.HasActiveTransaction);
        await Assert.ThrowsAsync<NgbInvariantViolationException>(() => unitOfWork.CommitAsync());
        Assert.Throws<NgbInvariantViolationException>(() => unitOfWork.EnsureActiveTransaction());
        Assert.Equal(ConnectionState.Closed, unitOfWork.Connection.State);

        var options = provider.GetRequiredService<IOptions<PostgresOptions>>().Value;
        Assert.Equal(ConnectionString, options.ConnectionString);
        Assert.Equal(30, options.CommandTimeout);
        Assert.Equal(120, options.AdvisoryLockWaitTimeoutSeconds);
        Assert.Equal(5, options.OperationalRegisterPublicationTimeoutSeconds);
        Assert.False(options.EnableDetailedErrors);
    }

    [Fact]
    public async Task DraftString_keeps_SQL_parameters_separate_from_draft_values()
    {
        await using var provider = CreatePostgresProvider();
        await using var scope = provider.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var display = PostgresHeadCatalogTypeStorage.Column.DraftString(
            columnName: "display", parameterName: "display", prefix: "Item-");
        var sku = PostgresHeadCatalogTypeStorage.Column.DraftString(
            columnName: "sku", parameterName: "draft_sku");
        var reference = PostgresHeadDocumentTypeStorage.Column.DraftString(
            columnName: "reference", parameterName: "draft_reference", prefix: "REF-", guidFormat: "D");

        var catalog = new PostgresHeadCatalogTypeStorage(unitOfWork, "example.item", "cat_example_item", [display, sku]);
        var document = new PostgresHeadDocumentTypeStorage(unitOfWork, "example.order", "doc_example_order", [reference]);

        var id = Guid.NewGuid();
        Assert.Equal("example.item", catalog.CatalogCode);
        Assert.Equal("display", display.ParameterName);
        Assert.Equal($"Item-{id:N}", display.ValueFactory(id));
        Assert.Equal("sku", sku.ColumnName);
        Assert.Equal("draft_sku", sku.ParameterName);
        Assert.Equal($"DRAFT-{id:N}", sku.ValueFactory(id));
        Assert.Equal("example.order", document.TypeCode);
        Assert.Equal("reference", reference.ColumnName);
        Assert.Equal("draft_reference", reference.ParameterName);
        Assert.Equal($"REF-{id:D}", reference.ValueFactory(id));
        Assert.Equal(ConnectionState.Closed, unitOfWork.Connection.State);
    }

    [Theory]
    [InlineData("Display")]
    [InlineData("bad-name")]
    [InlineData("1code")]
    [InlineData("@display")]
    public async Task DraftString_invalid_parameter_names_fail_during_storage_construction(string parameterName)
    {
        await using var provider = CreatePostgresProvider();
        await using var scope = provider.CreateAsyncScope();
        var unitOfWork = scope.ServiceProvider.GetRequiredService<IUnitOfWork>();
        var display = PostgresHeadCatalogTypeStorage.Column.DraftString(
            columnName: "display", parameterName: parameterName);
        var reference = PostgresHeadDocumentTypeStorage.Column.DraftString(
            columnName: "reference", parameterName: parameterName);

        Assert.Throws<NgbConfigurationViolationException>(() =>
            new PostgresHeadCatalogTypeStorage(unitOfWork, "example.item", "cat_example_item", [display]));
        Assert.Throws<NgbConfigurationViolationException>(() =>
            new PostgresHeadDocumentTypeStorage(unitOfWork, "example.order", "doc_example_order", [reference]));
        Assert.Equal(ConnectionState.Closed, unitOfWork.Connection.State);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4_294_967)]
    public async Task Valid_options_start_the_host_without_database_provisioning_or_migrations(int publicationTimeout)
    {
        using var host = new HostBuilder()
            .ConfigureServices(services => services.AddPostgres(options =>
            {
                options.ConnectionString = ConnectionString;
                options.CommandTimeout = 17;
                options.AdvisoryLockWaitTimeoutSeconds = 9;
                options.OperationalRegisterPublicationTimeoutSeconds = publicationTimeout;
            }))
            .Build();

        await host.StartAsync();
        try
        {
            var options = host.Services.GetRequiredService<IOptions<PostgresOptions>>().Value;
            Assert.Equal(17, options.CommandTimeout);
            Assert.Equal(9, options.AdvisoryLockWaitTimeoutSeconds);
            Assert.Equal(publicationTimeout, options.OperationalRegisterPublicationTimeoutSeconds);
            await using var scope = host.Services.CreateAsyncScope();
            Assert.Equal(ConnectionState.Closed, scope.ServiceProvider.GetRequiredService<IUnitOfWork>().Connection.State);
        }
        finally
        {
            await host.StopAsync();
        }
    }

    [Theory]
    [InlineData("", 5)]
    [InlineData(" ", 5)]
    [InlineData(ConnectionString, 0)]
    [InlineData(ConnectionString, -1)]
    [InlineData(ConnectionString, 4_294_968)]
    public async Task Invalid_connection_or_publication_timeout_prevents_host_start(string connectionString, int publicationTimeout)
    {
        using var host = new HostBuilder()
            .ConfigureServices(services => services.AddPostgres(options =>
            {
                options.ConnectionString = connectionString;
                options.OperationalRegisterPublicationTimeoutSeconds = publicationTimeout;
            }))
            .Build();

        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    [Fact]
    public void Missing_registration_arguments_fail_immediately()
    {
        var services = new ServiceCollection();
        Assert.Throws<NgbArgumentRequiredException>(() => services.AddNgbPostgres(" "));
        Assert.Throws<NgbArgumentRequiredException>(() => services.AddPostgres(null!));
    }

    private static ServiceProvider CreatePostgresProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddNgbPostgres(ConnectionString);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    }

    private sealed class ApplicationClock : TimeProvider
    {
    }
}
