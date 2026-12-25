using System.Text.Json;
using RnHuntarr.Data;

namespace RnHuntarr.Cast;

/// <summary>CAST-14: when a device is left alone: Ask: whoever starts something there is asked first; From and Until: nothing can be started between them.</summary>
public sealed record CastRule(bool Ask = false, TimeOnly? From = null, TimeOnly? Until = null)
{
    public bool Fine => From is null == Until is null && (From is null || From != Until);

    /// <summary>Until when nothing can be started now; null: it can.</summary>
    public string? Closed(DateTime local) => NotificationTarget.QuietLeft(From, Until, local) is null ? null : $"{Until:HH\\:mm}";

    public static Dictionary<string, CastRule> Read(string saved) => saved.Length == 0 ? [] : JsonSerializer.Deserialize<Dictionary<string, CastRule>>(saved) ?? [];
    public static string Write(Dictionary<string, CastRule> rules) => rules.Count == 0 ? "" : JsonSerializer.Serialize(rules);
}
