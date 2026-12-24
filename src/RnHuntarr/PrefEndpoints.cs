using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr;

public sealed record PrefsOut(int User, Dictionary<string, string> Prefs);

/// <summary>UI-24: the signed-in user's UI preferences, so they follow the user to any browser (and stay apart from other users').</summary>
public static class PrefEndpoints
{
    public const string Prefix = "rn-huntarr.";
    public const int MaxKeyLength = 150, MaxValueLength = 2 * 1024 * 1024 /* a play queue of about 5000 songs */, MaxKeys = 300, MaxPerSave = 50;

    public static void MapPrefEndpoints(this WebApplication app)
    {
        // QUEUE-26: only: just these, with commas between them, for a page that is open already.
        app.MapGet("/api/prefs", (string? only, HttpContext ctx, HuntarrDb db) =>
        {
            var (user, keys) = (LikeEndpoints.UserId(ctx), only?.Split(',').ToList());
            return new PrefsOut(user, db.UserPrefs.AsNoTracking().Where(p => p.UserId == user && (keys == null || keys.Contains(p.Key))).ToDictionary(p => p.Key, p => p.Value));
        });

        // Sets each key to its value; a null value removes the key.
        app.MapPut("/api/prefs", (Dictionary<string, string?> body, HttpContext ctx, HuntarrDb db, TimeProvider clock) =>
        {
            string? problem = body.Count > MaxPerSave ? $"At most {MaxPerSave} preferences at once."
                : body.Keys.Any(k => !k.StartsWith(Prefix, StringComparison.Ordinal) || k.Length > MaxKeyLength) ? $"A preference key starts with \"{Prefix}\" and is at most {MaxKeyLength} characters."
                : body.Values.Any(v => v?.Length > MaxValueLength) ? $"A preference is at most {MaxValueLength / 1024 / 1024} MB."
                : null;
            if (problem is not null) return Results.ValidationProblem(new Dictionary<string, string[]> { ["prefs"] = [problem] });
            var user = LikeEndpoints.UserId(ctx);
            var have = db.UserPrefs.Where(p => p.UserId == user).ToList();
            var now = clock.GetUtcNow().UtcDateTime;
            foreach (var (key, value) in body)
            {
                var pref = have.Find(p => p.Key == key);
                if (value is null)
                {
                    if (pref is not null) db.UserPrefs.Remove(pref);
                    continue;
                }
                if (pref is null)
                {
                    if (have.Count >= MaxKeys)
                        return Results.ValidationProblem(new Dictionary<string, string[]> { ["prefs"] = [$"At most {MaxKeys} preferences."] });
                    db.UserPrefs.Add(pref = new UserPref { UserId = user, Key = key });
                    have.Add(pref);
                }
                (pref.Value, pref.UpdatedAt) = (value, now);
            }
            db.SaveChanges();
            return Results.NoContent();
        });
    }
}
