namespace RnHuntarr.Notify;

/// <summary>NOTIFY-21: what the messages to an account's devices are about, which each account chooses from. The last two are for admins.</summary>
public static class PushKinds
{
    public const string Requests = "requests", Problems = "problems", Follows = "follows", Leaving = "leaving", Recommended = "recommended", Downloads = "downloads", NewRequests = "new_requests", NewProblems = "new_problems", Lists = "lists", SignIns = "sign_ins", WakeUps = "wake_ups";
    public static readonly string[] ForUsers = [Requests, Problems, Follows, Leaving, Recommended, Lists, Downloads, SignIns, WakeUps], ForAdmins = [NewRequests, NewProblems];
    public static List<string> Muted(string kinds) => [.. kinds.Split(',', StringSplitOptions.RemoveEmptyEntries)];
}
