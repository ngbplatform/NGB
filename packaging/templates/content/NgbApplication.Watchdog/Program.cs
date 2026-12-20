using NGB.OpenTelemetry;
using NGB.Watchdog.Hosting;
using NgbApplication.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddNgbOpenTelemetry(builder.Configuration, builder.Environment);

builder.AddNgbWatchdog("NgbApplication - Health");
builder.Services.ConfigureOperationalConsole(builder.Configuration["Operations:PublicOrigin"]);

var app = builder.Build();
app.UseNgbWatchdog();
app.MapNgbWatchdog();
app.Run();

public partial class Program
{
}
