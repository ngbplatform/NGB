using NGB.OpenTelemetry;
using NGB.Watchdog.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);

builder.AddNgbWatchdog("NGB: Agency Billing - Health");

var app = builder.Build();

app.UseNgbWatchdog();
app.MapNgbWatchdog();

app.Run();

public partial class Program;
