using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog;
using NGB.AiAssistant.AspNetCore;
using NGB.AiAssistant.Ollama;
using NGB.Api;
using NGB.Api.Attachments;
using NGB.Api.Communications;
using NGB.Api.Reporting;
using NGB.Api.WorkCenter;
using NGB.Application.Abstractions.Services;
using NGB.Attachments.MinIO;
using NGB.Hosting.AspNetCore;
using NGB.Hosting.AspNetCore.ErrorHandling;
using NGB.Hosting.AspNetCore.Identity;
using NGB.Mcp.AspNetCore;
using NGB.OpenTelemetry;
using NGB.PostgreSql.AspNetCore.DependencyInjection;
using NGB.PostgreSql.DependencyInjection;
using NGB.PropertyManagement.Api.Services;
using NGB.PropertyManagement.DependencyInjection;
using NGB.PropertyManagement.PostgreSql.DependencyInjection;
using NGB.PropertyManagement.Runtime.Communications;
using NGB.PropertyManagement.Runtime.DependencyInjection;
using NGB.PropertyManagement.Security;
using NGB.Communications.Smtp.DependencyInjection;
using NGB.Runtime.DependencyInjection;
using NGB.Runtime.Hosting;
using NGB.Tools.Exceptions;

const string projectName = "NGB: Property Management - API";

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);

builder.Host.AddSerilog();

var cs = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(cs))
    throw new NgbConfigurationViolationException("Please provide PostgreSQL connection string in 'ConnectionStrings:DefaultConnection'.");

builder.Services.AddSingleton(new PropertyManagementDemoAdministratorOptions(
    builder.Configuration["KEYCLOAK_DEMO_ADMIN_ID"],
    builder.Configuration["KEYCLOAK_DEMO_ADMIN_EMAIL"],
    builder.Configuration["KEYCLOAK_DEMO_ADMIN_FIRST_NAME"],
    builder.Configuration["KEYCLOAK_DEMO_ADMIN_LAST_NAME"]));

builder.Services.AddNgbPostgresExceptionMapping();
builder.Services.AddHealthChecks()
    .AddWebApplication()
    .AddNgbPostgresHealthCheck(cs)
    .AddKeycloak()
    .AddNgbWorkCenterHealth();

builder.Services.AddInfrastructure(builder.Configuration, projectName);

builder.Services
    .AddNgbRuntime()
    .AddNgbRuntimeStartupValidation()
    .AddNgbRuntimeAuthorization()
    .AddNgbPostgres(cs)
    .AddPropertyManagementModule()
    .AddPropertyManagementRuntimeModule()
    .AddPropertyManagementPostgresModule();

builder.Services.AddMemoryCache();
builder.Services.AddHttpClient();
builder.Services.AddControllersApi();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddExternalLinks(builder.Configuration);
builder.Services.AddGlobalErrorHandling();
builder.Services.AddNgbWorkCenterRealtime();
builder.Services.AddNgbWorkCenterOutboxProcessing(builder.Configuration);
builder.Services.AddNgbAttachmentsNotesApi(builder.Configuration, services =>
    services.AddNgbMinioAttachments(builder.Configuration.GetSection("Attachments:MinIO").Bind));

builder.Services.AddScoped<IMainMenuContributor, PropertyManagementMainMenuContributor>();
builder.Services.AddScoped<ICommandPaletteSearchService, CommandPaletteSearchService>();

builder.Services.RemoveAll<IReportVariantAccessContext>();
builder.Services.AddScoped<IReportVariantAccessContext, HttpReportVariantAccessContext>();

builder.Services.AddNgbMcp(builder.Configuration);
builder.Services.AddNgbAiAssistant(builder.Configuration, services =>
    services.AddNgbOllamaChatClient(builder.Configuration.GetSection(OllamaAssistantOptions.SectionName).Bind));

builder.Services.AddNgbSmtp(builder.Configuration, worker: false);
builder.Services.AddNgbCommunicationsApi(builder.Configuration);
if (builder.Configuration.IsNgbCommunicationsEnabled())
{
    builder.Services.AddLeaseCommunications(builder.Configuration["PropertyManagement:Currency"] ?? "USD");
    builder.Services.AddNgbMinioCommunications(
        builder.Configuration.GetSection("Attachments:MinIO").Bind,
        builder.Configuration[MinioCommunicationExtensions.BucketKey] ?? MinioCommunicationExtensions.DefaultBucket);
}

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger(projectName);
}

app
    .UseSerilogRequestLogging()
    .UseHttpsRedirection()
    .UseCompletelyAllowedCorsPolicy()
    .UseHealthChecks();

app.UseExceptionHandler();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapNgbMcp();
app.MapNgbAiAssistant();
app.MapNgbWorkCenterHub();

app.Run();

public partial class Program; // workaround for Integration Tests: class must be `public`
