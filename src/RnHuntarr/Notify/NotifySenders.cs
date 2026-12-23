using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Notify;

/// <summary>NOTIFY-02/06/08: each kind's request for a message.</summary>
public static class NotifySenders
{
    private static readonly JsonSerializerOptions Snake = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static string Title(NotifyKind kind) => kind switch { NotifyKind.Ntfy => "ntfy", _ => kind.ToString() };

    public static HttpRequestMessage Request(NotificationTarget t, NotifyMessage m)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, t.Url);
        switch (t.Kind)
        {
            case NotifyKind.Discord:
                req.Content = JsonContent.Create(new
                {
                    username = "RnHuntarr",
                    embeds = new[]
                    {
                        new
                        {
                            title = Cut(m.Title, 256), description = Cut(m.Body, 4096), url = m.Link,
                            color = m.Level switch { NotifyLevel.Error => 0xE5484D, NotifyLevel.Warning => 0xF5A524, _ => 0x3B82F6 },
                            timestamp = m.At.UtcDateTime.ToString("O"),
                        },
                    },
                }, options: new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });
                break;
            case NotifyKind.Ntfy:
                req.Content = new StringContent(m.Body);
                req.Headers.Add("Title", Header(m.Title));
                req.Headers.Add("Priority", m.Level switch { NotifyLevel.Error => "5", NotifyLevel.Warning => "4", _ => "3" });
                req.Headers.Add("Tags", m.Level switch { NotifyLevel.Error => "rotating_light", NotifyLevel.Warning => "warning", _ => "information_source" });
                if (m.Link is not null) req.Headers.Add("Click", m.Link);
                if (t.Token.Length > 0) req.Headers.Authorization = new("Bearer", t.Token);
                break;
            case NotifyKind.Apprise:
                // the Apprise API's /notify/{key} (its saved config), or /notify with the Apprise URLs in Token
                req.Content = JsonContent.Create(new Dictionary<string, string>
                {
                    ["title"] = m.Title, ["body"] = m.Body,
                    ["type"] = m.Level switch { NotifyLevel.Error => "failure", NotifyLevel.Warning => "warning", _ => "info" },
                }.Concat(t.Token.Length > 0 ? [new("urls", t.Token)] : Array.Empty<KeyValuePair<string, string>>()).ToDictionary());
                break;
            case NotifyKind.Webhook:
                req.Content = JsonContent.Create(new { m.Event, m.Level, m.Title, m.Body, m.Link, m.Instance, at = m.At.UtcDateTime }, options: Snake);
                if (t.Token.Length > 0) req.Headers.Authorization = new("Bearer", t.Token);
                break;
        }
        return req;
    }

    /// <summary>NOTIFY-03: what went wrong, never the URL or token.</summary>
    public static string Describe(Exception e, NotifyKind kind) => e switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized } => "Unauthorized (401): check the token.",
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => "Not found (404): check the URL.",
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "Rate limited (429).",
        HttpRequestException { StatusCode: { } c } when (int)c is >= 400 and < 500 => $"Rejected ({(int)c}).",
        _ => ArrErrors.Describe(e, Title(kind)),
    };

    /// <summary>A header takes only ASCII; ntfy reads anything else ("Amélie") as RFC 2047.</summary>
    private static string Header(string s) => System.Text.Ascii.IsValid(s) ? s : $"=?UTF-8?B?{Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(s))}?=";

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";
}
