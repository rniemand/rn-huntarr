using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RnHuntarr;
using RnHuntarr.Data;
using Serilog;
using Serilog.Core;

var builder = WebApplication.CreateBuilder(args);

// ARCH-04: all config/state under one directory; ./config while developing.
var configDir = builder.Configuration["CONFIG_DIR"]
    ?? (builder.Environment.IsDevelopment() ? "config" : "/config");
configDir = Path.GetFullPath(configDir, builder.Environment.ContentRootPath);
Directory.CreateDirectory(configDir);

var port = builder.Configuration.GetValue("PORT", 9705);
builder.WebHost.UseUrls($"http://*:{port}");

var levelSwitch = new LoggingLevelSwitch();
builder.Services.AddSingleton(levelSwitch);
builder.Services.AddSerilog(lc => Logging.Configure(lc, Path.Combine(configDir, "logs"), levelSwitch), preserveStaticLogger: true);

builder.Services.AddSingleton(new AppPaths(configDir));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new StartupInfo(sp.GetRequiredService<TimeProvider>().GetUtcNow()));
builder.Services.AddDbContext<HuntarrDb>(o => o.UseSqlite($"Data Source={Path.Combine(configDir, "rn-huntarr.db")}"));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

var app = builder.Build();
app.Services.GetRequiredService<StartupInfo>(); // pin the start time now, not at first request

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
    db.Initialize();
    levelSwitch.ApplyDebugMode(db.GeneralSettings.Single().DebugMode);
}
app.Logger.LogInformation("rn-huntarr {Version} started; config dir {ConfigDir}", SystemEndpoints.Version, configDir);

app.MapSystemEndpoints();

app.Run();

public partial class Program;
