using System.Net.Http.Json;
using System.Text.Json;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

/// <summary>A GET to a non-hunting service's JSON API (Profilarr, Prowlarr) with an <c>X-Api-Key</c> header.</summary>
public static class KeyedApi
{
    /// <summary>
    /// TLS verification and redirects come from the *arr HttpClients (DEF-06); <c>api_timeout</c> applies.
    /// A non-2xx answer throws <see cref="HttpRequestException"/> with its status code, a body that isn't <paramref name="expect"/> <see cref="JsonException"/>.
    /// </summary>
    public static async Task<JsonElement> GetJson(IHttpClientFactory factory, string url, string apiKey, GeneralSettings general,
        TimeProvider clock, CancellationToken ct, JsonValueKind expect = JsonValueKind.Object)
    {
        var http = factory.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified);
        var timeout = TimeSpan.FromSeconds(general.ApiTimeout);
        using var timeoutCts = new CancellationTokenSource(timeout, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-Api-Key", apiKey);
        try
        {
            using var response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, linked.Token);
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} {response.ReasonPhrase}", null, response.StatusCode);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(linked.Token);
            return json.ValueKind == expect ? json : throw new JsonException($"Not a JSON {expect}.");
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"No response within {timeout.TotalSeconds:0} s.");
        }
    }
}
