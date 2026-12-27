using NGB.OpenTelemetry;
using NGB.Watchdog.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);

builder.AddNgbWatchdog("NGB: Property Management - Health");

var app = builder.Build();

app.UseNgbWatchdog();
app.MapNgbWatchdog();

app.Run();

public partial class Program;
