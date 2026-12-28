namespace RnHuntarr.Data;

/// <summary>MEDIA-91: whom a list or playlist is shared with, as ",2,5,", so one query on both databases finds an account in it.</summary>
public static class SharedWith
{
    public static string Mark(int user) => $",{user},";
    public static List<int> Read(string with) => [.. with.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse)];

    /// <summary>What to keep; <paramref name="users"/> null: as it is, none: everyone. Error: it names nobody there is, which must not come to mean everyone.</summary>
    public static (string With, string? Error) Set(HuntarrDb db, int owner, string now, List<int>? users)
    {
        if (users is null) return (now, null);
        if (users.Count == 0) return ("", null);
        var there = db.Users.Where(u => u.Id != owner && users.Contains(u.Id)).Select(u => u.Id).Order().ToList();
        return there.Count == 0 ? (now, "Pick who it is for.") : ($",{string.Join(',', there)},", null);
    }
}
