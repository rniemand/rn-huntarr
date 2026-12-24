using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using RnHuntarr.Notify;

namespace RnHuntarr.Data;

public enum NotifyKind { Discord, Ntfy, Apprise, Webhook }

/// <summary>NOTIFY-01/02: where notifications go. <see cref="Url"/> and <see cref="Token"/> are secrets, write-only (NOTIFY-03).</summary>
public sealed class NotificationTarget : IValidatableObject
{
    public Guid Id { get; set; } = Guid.NewGuid();
    [Required(ErrorMessage = "Required."), StringLength(100, ErrorMessage = "At most {1} characters.")]
    public string Name { get; set; } = "";
    public NotifyKind Kind { get; set; }
    /// <summary>Discord webhook, ntfy topic, Apprise notify endpoint or webhook URL.</summary>
    [JsonIgnore, StringLength(2000, ErrorMessage = "At most {1} characters.")] public string Url { get; set; } = "";
    /// <summary>ntfy access token, Apprise <c>urls</c>, or the webhook's bearer token.</summary>
    [JsonIgnore, StringLength(2000, ErrorMessage = "At most {1} characters.")] public string Token { get; set; } = "";
    public bool HasUrl => Url.Length > 0;
    public bool HasToken => Token.Length > 0;
    public bool Enabled { get; set; } = true;
    /// <summary>NOTIFY-04: the events it receives.</summary>
    public List<string> Events { get; set; } = [.. NotifyEvents.Defaults];
    /// <summary>NOTIFY-10 (N3): a daily local-time window that holds messages below error.</summary>
    public TimeOnly? QuietStart { get; set; }
    public TimeOnly? QuietEnd { get; set; }
    /// <summary>NOTIFY-07: the last failed send after its retries (sanitised); cleared by a successful send.</summary>
    public string? LastError { get; set; }
    public DateTime? LastErrorAt { get; set; }

    /// <summary>NOTIFY-10: how long until the quiet window ends, or null outside it (or with none). A window may cross midnight.</summary>
    public TimeSpan? QuietLeft(DateTime local) => QuietLeft(QuietStart, QuietEnd, local);
    public static TimeSpan? QuietLeft(TimeOnly? from, TimeOnly? until, DateTime local)
    {
        if (from is not { } start || until is not { } end || start == end) return null;
        var now = TimeOnly.FromDateTime(local);
        if (!(start < end ? now >= start && now < end : now >= start || now < end)) return null;
        var left = end.ToTimeSpan() - now.ToTimeSpan();
        return left > TimeSpan.Zero ? left : left + TimeSpan.FromDays(1);
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext context)
    {
        if (Url.Length == 0) yield return new("Required.", [nameof(Url)]);
        else if (!Instance.IsHttpUrl(Url)) yield return new("Must be an http:// or https:// URL.", [nameof(Url)]);
        if (Events.FirstOrDefault(e => !NotifyEvents.All.Contains(e)) is { } unknown)
            yield return new($"Unknown event: {unknown}.", [nameof(Events)]);
        if (!Enum.IsDefined(Kind)) yield return new("Unknown kind.", [nameof(Kind)]);
        if (QuietStart.HasValue != QuietEnd.HasValue) yield return new("Set both the start and the end, or neither.", [nameof(QuietEnd)]);
        else if (QuietStart == QuietEnd && QuietStart.HasValue) yield return new("The end must differ from the start.", [nameof(QuietEnd)]);
    }
}
