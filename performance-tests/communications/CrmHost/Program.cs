using Microsoft.Extensions.DependencyInjection;
using NGB.Application.Abstractions.Services;
using NGB.CRM;
using NGB.CRM.Api.IntegrationTests.Documents;
using NGB.CRM.Api.IntegrationTests.Infrastructure;
using NGB.CRM.Api.IntegrationTests.Support;
using NGB.IntegrationTests.Content;
using NGB.Performance.Communications;

var directory = args.Single();
var fixture = new CrmPostgresFixture();
try
{
    await fixture.InitializeAsync();
    await fixture.ResetDatabaseAsync();
    using var host = CrmHostFactory.Create(fixture.ConnectionString, ContentIntegrationAssertions.Configure);
    await using var setup = host.Services.CreateAsyncScope();
    var seed = await CrmDocuments_Lifecycle_And_Validation_P0Tests.CreatePostedQuoteAsync(setup.ServiceProvider);
    var catalogs = setup.ServiceProvider.GetRequiredService<ICatalogService>();
    var productId = await CrmIntegrationTestHelpers.GetCatalogIdByDisplayAsync(catalogs, CrmCodes.Product, "Platform Subscription");
    await Timings.RunControlAsync(directory, "crm-quote", PostAsync);
    Console.WriteLine("CRM_READY");
    if (await Console.In.ReadLineAsync() != "start")
        return;

    var stop = Task.Run(Console.ReadLine);
    var timings = new Timings();
    while (!stop.IsCompleted)
    {
        await timings.MeasureAsync(PostAsync);
        await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(2)));
    }

    if (timings.Save(directory, "crm-quote-mixed") > 1500)
        throw new InvalidOperationException("CRM posting exceeded the mixed workload budget.");

    async Task PostAsync()
    {
        await using var scope = host.Services.CreateAsyncScope();
        await CrmDocuments_Lifecycle_And_Validation_P0Tests.PostQuoteAsync(
            scope.ServiceProvider.GetRequiredService<IDocumentService>(), seed.Conversion, seed.Account, seed.Contact, productId);
    }
}
finally
{
    await fixture.DisposeAsync();
}
