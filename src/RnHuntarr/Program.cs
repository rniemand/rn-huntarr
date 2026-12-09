using System.Text.Json;
using RnHuntarr;

var builder = WebApplication.CreateBuilder(args);

// ARCH-04: all config/state under one directory; ./config while developing.
var configDir = builder.Configuration["CONFIG_DIR"]
    ?? (builder.Environment.IsDevelopment() ? "config" : "/config");
configDir = Path.GetFullPath(configDir, builder.Environment.ContentRootPath);
Directory.CreateDirectory(configDir);

var port = builder.Configuration.GetValue("PORT", 9705);
builder.WebHost.UseUrls($"http://*:{port}");

builder.Services.AddSingleton(new AppPaths(configDir));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(sp => new StartupInfo(sp.GetRequiredService<TimeProvider>().GetUtcNow()));
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);

var app = builder.Build();
app.Services.GetRequiredService<StartupInfo>(); // pin the start time now, not at first request

app.MapSystemEndpoints();

app.Run();

public partial class Program;
