using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;

namespace RnHuntarr.Tests;

/// <summary>API-01: an error says what is wrong, also where nothing in the code gave it words. As in production: development has its own error page.</summary>
public sealed class ApiErrorTests : IAsyncLifetime
{
    private readonly TestApp _app = new(settings: new() { ["environment"] = "Production" });

    public Task InitializeAsync() => Task.CompletedTask;

    public Task DisposeAsync() => _app.DisposeAsync().AsTask();

    private static async Task<string> Error(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
    }

    [Fact]
    public async Task Every_error_has_words()
    {
        var http = _app.Api();
        Assert.Contains("GET /api/nothing-here", await Error(await http.GetAsync("/api/nothing-here"), HttpStatusCode.NotFound));
        Assert.Contains("can't be found", await Error(await http.GetAsync($"/api/instances/{Guid.NewGuid()}"), HttpStatusCode.NotFound));
        Assert.Contains("couldn't read", await Error(await http.GetAsync("/api/history?since=yesterday"), HttpStatusCode.BadRequest));
        Assert.Contains("Most take application/json", await Error(await http.PostAsync("/api/schedules", new StringContent("x", Encoding.UTF8, "text/plain")), HttpStatusCode.NotFound));

        using (var scope = _app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<HuntarrDb>().Database.ExecuteSqlRawAsync("DROP TABLE history");
        var broken = await http.GetAsync("/api/history");
        Assert.Contains("Its logs may say why", await Error(broken, HttpStatusCode.InternalServerError));
        Assert.Equal("nosniff", broken.Headers.GetValues("X-Content-Type-Options").Single());
    }
}
