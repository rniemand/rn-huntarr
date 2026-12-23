using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace RnHuntarr.Data;

/// <summary>PLEX-01: the Plex server and its owner's token; a single row (Id = 1), like <see cref="GeneralSettings"/>.</summary>
public sealed class PlexSettings : IValidatableObject, IHasApiKey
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

/// <summary>PLEX-02: a Plex account whose plays go to an RnHuntarr account. Without a row it isn't synced.</summary>
public sealed class PlexAccount
{
    /// <summary>Plex's number for the account; <see cref="Plex.PlexApi.Owner"/> is the server's owner.</summary>
    public long AccountId { get; set; }
    public int UserId { get; set; }
    /// <summary>PLEX-05: the latest play read so far, as Plex's unix seconds; 0 reads everything.</summary>
    public long SyncedTo { get; set; }
    /// <summary>PLEX-07: plays made here after this are sent to Plex; null sends none.</summary>
    public DateTime? SendFrom { get; set; }
}

/// <summary>PLEX-08: Plex dates what it is sent as watched just then. Kept until read back, so that isn't taken for a new play.</summary>
public sealed class PlexSent
{
    public long AccountId { get; set; }
    public long Key { get; set; } // Plex's ratingKey
    public long At { get; set; } // Plex's unix seconds
}
