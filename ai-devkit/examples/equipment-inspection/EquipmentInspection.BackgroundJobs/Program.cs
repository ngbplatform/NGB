using EquipmentInspection.PostgreSql;
using EquipmentInspection.Runtime;
using NGB.Attachments.MinIO;
using NGB.BackgroundJobs.DependencyInjection;
using NGB.BackgroundJobs.Hosting;
using NGB.BackgroundJobs.PostgreSql;
using NGB.BackgroundJobs.PostgreSql.DependencyInjection;
using NGB.Communications.Smtp.DependencyInjection;
using NGB.PostgreSql.AspNetCore.DependencyInjection;
using NGB.PostgreSql.DependencyInjection;
using NGB.Runtime.DependencyInjection;
using NGB.Runtime.Hosting;

namespace EquipmentInspection.BackgroundJobs;

public sealed class Program
{
    public static async Task Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        var bootstrap = builder.AddNgbBackgroundJobs(PostgresHangfireJobStorageFactory.Create,
            options => options.WorkerCount = 2);
        builder.Services.ConfigureOperationalConsole(builder.Configuration["Operations:PublicOrigin"]);
        builder.Services.AddNgbRuntime()
            .AddNgbRuntimeStartupValidation()
            .AddNgbPostgres(bootstrap.ApplicationConnectionString)
            .AddNgbPostgresBackgroundJobsAdapter();
        builder.Services.AddNgbPostgresExceptionMapping();
        builder.Services.AddHealthChecks().AddNgbPostgresHealthCheck(bootstrap.ApplicationConnectionString);
        builder.Services.AddEquipmentRuntime();
        builder.Services.AddEquipmentPersistence();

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
        await app.RunAsync();
    }
}
