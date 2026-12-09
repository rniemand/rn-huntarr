using System.ComponentModel.DataAnnotations;
using System.Text.Json;

namespace RnHuntarr.Data;

/// <summary>CFG-01 / SEC-11: validates a settings object, returning errors keyed by snake_case field name.</summary>
public static class SettingsValidator
{
    public static Dictionary<string, string[]> Validate(object settings)
    {
        var results = new List<ValidationResult>();
        var context = new ValidationContext(settings);
        if (!Validator.TryValidateObject(settings, context, results, validateAllProperties: true)
            && settings is IValidatableObject v)
            results.AddRange(v.Validate(context)); // DataAnnotations skips IValidatableObject once an attribute fails

        return results
            .SelectMany(r => r.MemberNames.Select(m => (Field: JsonNamingPolicy.SnakeCaseLower.ConvertName(m), r.ErrorMessage ?? "Invalid.")))
            .GroupBy(e => e.Field)
            .ToDictionary(g => g.Key, g => g.Select(e => e.Item2).Distinct().ToArray());
    }
}
