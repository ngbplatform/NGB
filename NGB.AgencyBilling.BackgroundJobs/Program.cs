using NGB.BackgroundJobs.DependencyInjection;
using NGB.Attachments.MinIO;
using NGB.AgencyBilling.DependencyInjection;
using NGB.AgencyBilling.PostgreSql.DependencyInjection;
using NGB.AgencyBilling.Runtime.DependencyInjection;
using NGB.BackgroundJobs.Hosting;
using NGB.BackgroundJobs.PostgreSql;
using NGB.BackgroundJobs.PostgreSql.DependencyInjection;
using NGB.OpenTelemetry;
using NGB.PostgreSql.AspNetCore.DependencyInjection;
using NGB.PostgreSql.Bootstrap;
using NGB.PostgreSql.DependencyInjection;
using NGB.Communications.Smtp.DependencyInjection;
using NGB.Runtime.DependencyInjection;
using NGB.Runtime.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);

var bootstrap = builder.AddNgbBackgroundJobs(PostgresHangfireJobStorageFactory.Create, options =>
{
    options.DashboardTitle = "NGB: Agency Billing - Background Jobs";
});

builder.Services.AddNgbPostgresExceptionMapping();
builder.Services.AddHealthChecks()
    .AddNgbPostgresHealthCheck(bootstrap.ApplicationConnectionString, bootstrap.Options.PostgresHealthCheckName);

await bootstrap.EnsureInfrastructureAsync(new PostgresDatabaseProvisioner());

builder.Services
    .AddNgbRuntime()
    .AddNgbRuntimeStartupValidation()
    .AddNgbPostgres(bootstrap.ApplicationConnectionString)
    .AddNgbPostgresBackgroundJobsAdapter()
    .AddAgencyBillingModule()
    .AddAgencyBillingRuntimeModule()
    .AddAgencyBillingPostgresModule();

builder.Services.AddNgbSmtp(builder.Configuration, worker: true);
builder.Services.AddNgbCommunicationWorker(builder.Configuration);
if (builder.Configuration.IsNgbCommunicationsEnabled())
{
    builder.Services.AddNgbMinioCommunications(
        builder.Configuration.GetSection("Attachments:MinIO").Bind,
        builder.Configuration[MinioCommunicationExtensions.BucketKey] ?? MinioCommunicationExtensions.DefaultBucket);
}

var app = builder.Build();

app.UseNgbBackgroundJobs();
app.MapNgbBackgroundJobs();

app.Run();

public partial class Program;
