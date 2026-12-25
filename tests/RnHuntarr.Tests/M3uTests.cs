using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using RnHuntarr.Arr;
using RnHuntarr.Data;
using static RnHuntarr.Tests.FakeArr;

namespace RnHuntarr.Tests;

public sealed class M3uTests // QUEUE-27
{
    private static Song S(int id, string artist, string album, string title, int seconds = 200) => new() { TrackId = id, ArtistId = 1, AlbumId = 1, Artist = artist, Album = album, Title = title, DurationMs = seconds * 1000 };
    private static readonly SongMatcher Library = new([
        S(1, "Portishead", "Dummy", "Roads", 303), S(2, "Portishead", "Roseland NYC Live", "Roads", 350), S(3, "Beyoncé", "Lemonade", "Don't Hurt Yourself (feat. Jack White)"),
        S(4, "Radiohead", "OK Computer", "Airbag"), S(5, "a-ha", "Hunting High and Low", "Take On Me"), S(6, "AC/DC", "Back in Black", "Hells Bells"),
        S(7, "Low - Fi", "One", "Up - Down"), S(8, "Queen", "Jazz", "Mustapha"), S(9, "The Beatles", "Abbey Road", "Something - Remastered 2009"), S(10, "U2", "War", "40"),
    ]);

    [Theory]
    [InlineData("#EXTINF:303,Portishead - Roads\nx.mp3", 1)]
    [InlineData("#EXTINF:351,Portishead - Roads\nx.mp3", 2)] // the nearest in length
    [InlineData("#EXTINF:303,Portishead - Roads\n#EXTALB:Roseland NYC Live\nx.mp3", 2)] // the album says more
    [InlineData("#EXTINF:-1,BEYONCE - Dont Hurt Yourself\nx.mp3", 3)]
    [InlineData("#EXTART:Radiohead\n#EXTINF:1,Airbag\nx.mp3", 4)]
    [InlineData("#EXTINF:1 tvg-id=\"a, b\",a-ha - Take On Me\nx.mp3", 5)]
    [InlineData("#EXTINF:1,Low - Fi - Up - Down\nx.mp3", 7)]
    [InlineData("#EXTINF:1,The Beatles - Something\nx.mp3", 9)]
    [InlineData("#EXTINF:1,U2 - 40\nx.mp3", 10)] // a number that is the title
    [InlineData(@"D:\Music\Portishead\Roseland NYC Live (1998)\07 - Roads.flac", 2)]
    [InlineData("/music/Radiohead/OK Computer/CD 1/1-01 Airbag.mp3", 4)]
    [InlineData("AC_DC/Back in Black/AC_DC - Back in Black - 01 - Hells Bells.flac", 6)]
    [InlineData("file:///home/me/a-ha/Hunting%20High%20and%20Low/01.%20Take%20On%20Me.ogg", 5)]
    [InlineData("#EXTINF:1,Someone Else - Roads\nx.mp3", null)]
    [InlineData("Roads.mp3", null)] // whose?
    public void A_line_finds_its_song(string file, int? track) => Assert.Equal(track, Library.Find(Assert.Single(M3u.Read(file).Songs))?.TrackId);

    [Fact]
    public async Task A_playlist_goes_out_and_comes_back()
    {
        await using var app = new TestApp();
        var http = app.Api();
        using var made = await http.PostAsJsonAsync("/api/apps/lidarr/instances", new { api_url = "http://lidarr:8686", api_key = "0123456789abcdef0123456789abcdef" });
        var id = (Guid)JsonNode.Parse(await made.Content.ReadAsStringAsync())!["id"]!;
        async Task<(HttpStatusCode Status, JsonNode Body)> Import(byte[] file, string name = "From%20my%20phone", HttpClient? who = null)
        {
            using var res = await (who ?? http).PostAsync($"/api/saved-queues/m3u?name={name}", new ByteArrayContent(file));
            return (res.StatusCode, JsonNode.Parse(await res.Content.ReadAsStringAsync())!);
        }
        Assert.Equal(HttpStatusCode.Conflict, (await Import("a.mp3"u8.ToArray())).Status); // nothing recorded yet
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            foreach (var s in new[] { S(1, "Björk", "Debut", "Venus as a Boy", 281), S(2, "Björk", "Debut", "Crying"), S(3, "Björk", "Debut", "Aeroplane") }) { s.InstanceId = id; db.Songs.Add(s); }
            db.Users.Add(new() { Username = "guest", PasswordHash = RnHuntarr.Auth.HashPassword(TestApp.Password) });
            db.SaveChanges();
        }
        var down = false;
        app.Arr.Respond = (path, _) => Task.FromResult(down ? Status(HttpStatusCode.ServiceUnavailable) : path switch
        {
            _ when path.StartsWith("track?", StringComparison.Ordinal) => Json("""
                [{"id": 1, "albumId": 1, "title": "Venus as a Boy", "hasFile": true, "trackFileId": 11}, {"id": 2, "albumId": 1, "title": "Crying", "hasFile": true, "trackFileId": 12},
                 {"id": 3, "albumId": 1, "title": "Aeroplane", "hasFile": false, "trackFileId": 0}]
                """),
            _ when path.StartsWith("album?", StringComparison.Ordinal) => Json("""[{"id": 1, "title": "Debut", "artistId": 1}]"""),
            "rootfolder" => Json("""[{"path": "/data/music/"}]"""),
            "trackfile?trackFileIds=11&trackFileIds=12" => Json("""[{"id": 11, "path": "/data/music/Björk/Debut/03 Venus as a Boy.flac"}, {"id": 12, "path": "/elsewhere/x/Björk/Debut/07 Crying.flac"}]"""),
            _ => Status(HttpStatusCode.NotFound),
        });

        // an old file in Windows' own encoding, with a song twice and one that isn't here
        var (status, first) = await Import(Encoding.Latin1.GetBytes("#EXTM3U\r\n#EXTINF:281,Björk - Venus as a Boy\r\na.mp3\r\nBjörk\\Debut\\07 Crying.mp3\r\n#EXTINF:1,Björk - Crying\r\nb.mp3\r\n#EXTINF:1,Björk - Aeroplane\r\nc.mp3\r\n#EXTINF:1,Blur - Beetlebum\r\nd.mp3\r\n"));
        Assert.Equal((HttpStatusCode.Created, "From my phone", 3, "[\"Blur - Beetlebum\"]"), (status, (string)first["name"]!, (int)first["track_count"]!, first["missing"]!.ToJsonString()));

        var url = $"/api/saved-queues/{first["id"]}/m3u";
        var sent = JsonNode.Parse(await http.GetStringAsync(url))!;
        Assert.Equal((2, 1), ((int)sent["songs"]!, (int)sent["missing"]!));
        var text = (string)sent["text"]!;
        Assert.Equal("#EXTM3U\n#PLAYLIST:From my phone\n#EXTINF:281,Björk - Venus as a Boy\n#EXTALB:Debut\nBjörk/Debut/03 Venus as a Boy.flac\n#EXTINF:200,Björk - Crying\n#EXTALB:Debut\nBjörk/Debut/07 Crying.flac\n", text);
        var again = (await Import(Encoding.UTF8.GetBytes(text), "other")).Body;
        Assert.Equal(("From my phone (2)", 2, 0), ((string)again["name"]!, (int)again["track_count"]!, again["missing"]!.AsArray().Count));

        Assert.Equal(HttpStatusCode.Conflict, (await Import("#EXTINF:1,Blur - Beetlebum\nd.mp3"u8.ToArray())).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Import("#EXTM3U\n"u8.ToArray())).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Import(Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("a.mp3\n", 2001))))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Import(new byte[4 * 1024 * 1024 + 1])).Status);
        down = true;
        Assert.Equal(HttpStatusCode.BadGateway, (await http.GetAsync(url)).StatusCode);

        // each account its own
        var guest = app.Api(signIn: false);
        (await guest.PostAsJsonAsync("/api/auth/login", new { username = "guest", password = TestApp.Password })).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NotFound, (await guest.GetAsync(url)).StatusCode);
        Assert.Equal((HttpStatusCode.Created, "From my phone"), ((await Import(Encoding.UTF8.GetBytes(text), who: guest)) is var g ? (g.Status, (string)g.Body["name"]!) : default));
    }
}
