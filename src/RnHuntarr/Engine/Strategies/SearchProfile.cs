using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Engine.Strategies;

/// <summary>
/// LPROF-01: an *arr judges every release by the quality profile of the show, movie or artist, and a search can't name
/// another, so what is about to be searched is moved to the instance's chosen profile first. It stays there: the import
/// checks it too.
/// </summary>
public static class SearchProfile
{
    /// <summary>For a hunt: nothing is moved once the hourly cap is used up, as nothing is searched then.</summary>
    public static Task Apply(HuntContext hunt, IEnumerable<(int Id, int Profile)> items, CancellationToken ct) =>
        hunt.Instance.QualityProfileId is null || !hunt.CanSendCommand() ? Task.CompletedTask : Apply(hunt.Client, hunt.Instance, items, ct);

    /// <param name="items">The shows, movies or artists (by the instance's app), each with the profile it has now.</param>
    public static async Task Apply(ArrClient client, Instance instance, IEnumerable<(int Id, int Profile)> items, CancellationToken ct)
    {
        if (instance.QualityProfileId is not { } profile) return;
        var ids = items.Where(i => i.Profile != profile).Select(i => i.Id).Distinct().ToArray();
        if (ids.Length == 0) return;
        // Searching anyway would download at the quality the user wanted to avoid, so a deleted profile stops the search.
        if ((await client.Get<List<RadarrProfile>>("qualityprofile", ct)).All(p => p.Id != profile)) throw new MissingQualityProfile(instance.App);
        var (path, key) = instance.App switch
        {
            ArrApp.Sonarr => ("series/editor", "seriesIds"),
            ArrApp.Radarr => ("movie/editor", "movieIds"),
            _ => ("artist/editor", "artistIds"),
        };
        await client.Put(path, new Dictionary<string, object> { [key] = ids, ["qualityProfileId"] = profile }, ct);
    }
}

/// <summary>LPROF-01: the chosen quality profile is gone from the *arr.</summary>
public sealed class MissingQualityProfile(ArrApp app)
    : Exception($"The quality profile chosen for searches is no longer in {app}. Pick another one on the {app} page.");
