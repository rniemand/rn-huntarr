using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>MEDIA-47</summary>
public sealed class ListTests : IAsyncLifetime
{
    private readonly TestApp _app = new();
    private HttpClient _admin = null!, _anna = null!, _kid = null!;
    private Guid _radarr;

    public async Task InitializeAsync()
    {
        _app.Arr.Respond = (path, _) => Task.FromResult(path == "movie" ? Json("""[{"id": 1, "title": "Alien", "certification": "R", "hasFile": true}]""") : Json("[]"));
        _admin = _app.Api();
        using var res = await _admin.PostAsJsonAsync("/api/apps/radarr/instances", new { api_url = "http://radarr:1", api_key = "0123456789abcdef0123456789abcdef" });
        _radarr = (await res.Content.ReadFromJsonAsync<JsonNode>())!["id"]!.GetValue<Guid>();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var name in new[] { "anna", "kid" })
                db.Users.Add(new() { Username = name, Role = UserRole.User, MaxAge = name == "kid" ? 10 : null, PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password), CreatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }
        (_anna, _kid) = (await SignIn("anna"), await SignIn("kid"));
    }

    private async Task<HttpClient> SignIn(string username)
    {
        var client = _app.Api(signIn: false);
        (await client.PostAsJsonAsync("/api/auth/login", new { username, password = TestApp.Password })).EnsureSuccessStatusCode();
        return client;
    }

    public async Task DisposeAsync() => await _app.DisposeAsync();

    private static async Task<List<JsonNode>> Lists(HttpClient who) => [.. (await who.GetFromJsonAsync<JsonArray>("/api/media/lists"))!.Select(l => l!)];

    [Fact]
    public async Task A_shared_list_is_filled_by_everyone_and_changed_by_its_owner()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _anna.PostAsJsonAsync("/api/media/lists", new { name = "  " })).StatusCode);
        var id = (long)(await (await _anna.PostAsJsonAsync("/api/media/lists", new { name = " Film night " })).Content.ReadFromJsonAsync<JsonNode>())!["id"]!;
        string list = $"/api/media/lists/{id}", item = $"/api/media/{_radarr}/lists/{id}/1";
        Assert.Empty(await Lists(_admin)); // her own
        Assert.Equal(HttpStatusCode.NotFound, (await _admin.PutAsync(item, null)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await _anna.PutAsJsonAsync(list, new { name = "Film night", shared = true })).StatusCode);
        for (var n = 0; n < 2; n++) Assert.Equal(HttpStatusCode.NoContent, (await _admin.PutAsync(item, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _kid.PutAsync(item, null)).StatusCode); // over the age limit
        var seen = Assert.Single(await Lists(_admin));
        Assert.Equal(("Film night", "anna", 1), ((string)seen["name"]!, (string?)seen["owner"], (int)Assert.Single(seen["items"]!.AsArray())!["item_id"]!));
        Assert.Null(Assert.Single(await Lists(_anna))["owner"]);
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), ((await _admin.PutAsJsonAsync(list, new { name = "Mine" })).StatusCode, (await _admin.DeleteAsync(list)).StatusCode));
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync(item)).StatusCode);
        Assert.Empty(Assert.Single(await Lists(_anna))["items"]!.AsArray());

        await _anna.PutAsync(item, null);
        // MEDIA-85: deleted by mistake
        Assert.Equal(HttpStatusCode.NoContent, (await _anna.DeleteAsync(list)).StatusCode);
        Assert.Empty(await Lists(_anna));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NoContent, HttpStatusCode.NotFound),
            ((await _admin.PostAsync($"{list}/restore", null)).StatusCode, (await _anna.PostAsync($"{list}/restore", null)).StatusCode, (await _anna.PostAsync($"{list}/restore", null)).StatusCode));
        Assert.Equal((id, 1), ((long)Assert.Single(await Lists(_admin))["id"]!, Assert.Single(await Lists(_admin))["items"]!.AsArray().Count));

        var anna = (await _admin.GetFromJsonAsync<JsonArray>("/api/users"))!.Single(u => (string?)u!["username"] == "anna")!["id"];
        Assert.Equal(HttpStatusCode.NoContent, (await _admin.DeleteAsync($"/api/users/{anna}")).StatusCode);
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        Assert.Equal((0, 0), (db.NamedLists.Count(), db.NamedListItems.Count())); // goes with the account, and nothing is spared in Clean up by it
    }
}
