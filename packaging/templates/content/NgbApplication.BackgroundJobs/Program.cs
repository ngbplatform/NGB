using NGB.Attachments.MinIO;
using NGB.BackgroundJobs.DependencyInjection;
using NGB.BackgroundJobs.Hosting;
using NGB.BackgroundJobs.PostgreSql;
using NGB.BackgroundJobs.PostgreSql.DependencyInjection;
using NGB.Communications.Smtp.DependencyInjection;
using NGB.OpenTelemetry;
using NGB.PostgreSql.AspNetCore.DependencyInjection;
using NGB.PostgreSql.DependencyInjection;
using NGB.Runtime.DependencyInjection;
using NGB.Runtime.Hosting;
using NgbApplication.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);
var bootstrap = builder.AddNgbBackgroundJobs(PostgresHangfireJobStorageFactory.Create);
builder.Services.ConfigureOperationalConsole(builder.Configuration["Operations:PublicOrigin"]);
builder.Services.AddNgbRuntime()
    .AddNgbRuntimeStartupValidation()
    .AddNgbPostgres(bootstrap.ApplicationConnectionString)
    .AddNgbPostgresBackgroundJobsAdapter();
builder.Services.AddNgbPostgresExceptionMapping();
builder.Services.AddHealthChecks().AddNgbPostgresHealthCheck(bootstrap.ApplicationConnectionString);

builder.Services.AddNgbSmtp(builder.Configuration, worker: true);
builder.Services.AddNgbCommunicationWorker(builder.Configuration);
if (builder.Configuration.GetValue<bool>("FeatureManagement:Communications"))
{
    builder.Services.AddNgbMinioCommunications(
        builder.Configuration.GetSection("Attachments:MinIO").Bind,
        builder.Configuration["Communications:Bucket"] ?? "ngb-communications");
}

var app = builder.Build();
app.UseNgbBackgroundJobs();
app.MapNgbBackgroundJobs();
app.Run();

public partial class Program
{
}
