using System.Net;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using RnHuntarr.Engine;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

/// <summary>
/// One instance with a database of its own, fake clock and fake *arr, for hunt bookkeeping and strategy tests.
/// The fake answers <c>POST command</c> with a new id and <c>command/{id}</c> with "completed"; everything else goes to
/// <see cref="Route"/> (null = 404).
/// </summary>
public sealed class HuntHarness : IDisposable
{
    private readonly string _database = $"rnh_hunt_{Guid.NewGuid():N}";
    private readonly ServiceProvider _services;
    private int _commandId;

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 9, 10, 15, 0, TimeSpan.Zero));
    public FakeArr Arr { get; }
    public ListLogger Log { get; } = new();
    public Instance Instance { get; }
    public GeneralSettings General { get; } = new();
    public Func<string, HttpResponseMessage?> Route { get; set; } = _ => null;

    public HuntHarness(ArrApp app = ArrApp.Sonarr)
    {
        Clock.SetLocalTimeZone(TimeZoneInfo.Utc);
        MariaDb.Clone(_database).GetAwaiter().GetResult();
        var connection = MariaDb.ConnectionString(_database, maxPool: 10).GetAwaiter().GetResult();
        _services = new ServiceCollection().AddDbContext<HuntarrDb, MariaDbHuntarrDb>(o => o.UseMariaDb(connection)).BuildServiceProvider();
        Db().Initialize();

        Instance = AppDefaults.BuiltIn(app).NewInstance($"{app} 1");
        (Instance.ApiUrl, Instance.ApiKey) = ($"http://{app.ToString().ToLowerInvariant()}:1234", "key");
        var db = Db();
        db.Instances.Add(Instance);
        db.SaveChanges();

        Arr = new FakeArr(Clock)
        {
            Respond = (path, _) => Task.FromResult(path switch
            {
                "command" => Json($$"""{"id":{{Interlocked.Increment(ref _commandId)}},"status":"queued"}"""),
                _ when path.StartsWith("command/") => Json("""{"id":1,"status":"completed"}"""),
                _ => Route(path) ?? Status(HttpStatusCode.NotFound),
            }),
        };
    }

    public IServiceScopeFactory Scopes => _services.GetRequiredService<IServiceScopeFactory>();

    public HuntarrDb Db() => _services.CreateScope().ServiceProvider.GetRequiredService<HuntarrDb>();

    public ArrClient Client() => new(new HttpClient(Arr), Instance.App, Instance.ApiUrl, "key", TimeSpan.FromSeconds(30), Clock);

    public HuntContext Hunt(Random? random = null) => new(Db(), Instance, General, Client(), Clock, random ?? new Random(1), Log);

    /// <summary>STATE-11: "Don't search this" on an item.</summary>
    public void Skip(string type, params int[] ids)
    {
        var db = Db();
        db.HuntSkips.AddRange(ids.Select(i => new HuntSkip { InstanceId = Instance.Id, EntityType = type, EntityKey = i.ToString() }));
        db.SaveChanges();
    }

    /// <summary>Bodies of the commands POSTed so far.</summary>
    public List<JsonObject> Commands =>
        Arr.Requests.Where(r => r.Method == HttpMethod.Post && r.Url.EndsWith("/command")).Select(r => JsonNode.Parse(r.Body!)!.AsObject()).ToList();

    /// <summary>Paths (after /api/vN/) of the GET requests so far.</summary>
    public List<string> Gets => Arr.Requests.Where(r => r.Method == HttpMethod.Get).Select(r => r.Url[(r.Url.IndexOf("/api/v") + 8)..]).ToList();

    public void Dispose()
    {
        _services.Dispose();
        MariaDb.Drop(_database).GetAwaiter().GetResult();
    }
}
