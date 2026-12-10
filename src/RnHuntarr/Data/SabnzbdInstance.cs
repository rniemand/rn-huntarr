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

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (ApiUrl.Length > 0 && !Instance.IsHttpUrl(ApiUrl))
            yield return new("Must be an http:// or https:// URL.", [nameof(ApiUrl)]);
    }
}
