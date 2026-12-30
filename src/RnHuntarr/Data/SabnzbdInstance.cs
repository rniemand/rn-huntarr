using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace RnHuntarr.Data;

/// <summary>A settings row whose API key is write-only over the API (SEC-07).</summary>
public interface IHasApiKey
{
    string ApiKey { get; set; }
}

/// <summary>A SABnzbd download client (SAB-01). Not an *arr: no search settings and no hunt loop.</summary>
public sealed class SabnzbdInstance : IValidatableObject, IHasApiKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required(ErrorMessage = "Required."), StringLength(100, ErrorMessage = "At most {1} characters.")]
    public string Name { get; set; } = "";
    /// <summary>Trimmed, trailing / and \ stripped, like an *arr URL.</summary>
    public string ApiUrl { get; set => field = Instance.NormalizeUrl(value); } = "";
    [JsonIgnore, StringLength(200, ErrorMessage = "At most {1} characters.")] public string ApiKey { get; set; } = "";
    public bool HasApiKey => ApiKey.Length > 0;
    public bool Enabled { get; set; } = true;
    /// <summary>The one whose queue shows on Home (SAB-06). Set only by POST .../primary, never by a save.</summary>
    public bool Primary { get; set; }
    /// <summary>SAB-27: the speed limit while someone watches a video, in KB/s; 0: none.</summary>
    public int WatchingLimitKb { get; set; }
    /// <summary>SAB-27: the limit set for that and the one there was before; null while nothing is slowed down. Never set by a save.</summary>
    [JsonIgnore] public int? SlowedToKb { get; set; }
    [JsonIgnore] public int SlowedFromKb { get; set; }
    public bool Slowed => SlowedToKb is not null;

    public const int LeastLimitKb = 100, MostLimitKb = 10_000_000;
    /// <summary>0 (none), or a limit SABnzbd can work with.</summary>
    public static bool IsLimit(int kb) => kb is 0 or >= LeastLimitKb and <= MostLimitKb;

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (ApiUrl.Length > 0 && !Instance.IsHttpUrl(ApiUrl))
            yield return new("Must be an http:// or https:// URL.", [nameof(ApiUrl)]);
        if (!IsLimit(WatchingLimitKb)) yield return new("From 100 KB/s, or 0 for no limit.", [nameof(WatchingLimitKb)]);
    }
}
