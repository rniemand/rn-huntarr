using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace RnHuntarr.Data;

/// <summary>The Prowlarr connection; a single row (Id = 1), like <see cref="GeneralSettings"/>.</summary>
public sealed class ProwlarrSettings : IValidatableObject, IHasApiKey
{
    [JsonIgnore] public int Id { get; set; } = 1;
    /// <summary>Trimmed, trailing / and \ stripped, like an *arr URL.</summary>
    public string ApiUrl { get; set => field = Instance.NormalizeUrl(value); } = "";
    [JsonIgnore, StringLength(200, ErrorMessage = "At most {1} characters.")] public string ApiKey { get; set; } = "";
    public bool HasApiKey => ApiKey.Length > 0;
    public bool Enabled { get; set; } = true;

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (ApiUrl.Length > 0 && !Instance.IsHttpUrl(ApiUrl))
            yield return new("Must be an http:// or https:// URL.", [nameof(ApiUrl)]);
    }
}

/// <summary>PSRCH-06: a release sent from Prowlarr to SABnzbd, so a later search can flag it as already downloaded.</summary>
public sealed class ProwlarrGrab
{
    public long Id { get; set; }
    /// <summary>The release title; the same release from another indexer has the same title.</summary>
    public string Title { get; set; } = "";
    public string Indexer { get; set; } = "";
    public string Category { get; set; } = "";
    public string Sabnzbd { get; set; } = "";
    public DateTime SentAt { get; set; }
}
