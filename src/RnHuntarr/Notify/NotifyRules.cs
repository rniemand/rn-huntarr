using Microsoft.EntityFrameworkCore;
using RnHuntarr.Data;
using RnHuntarr.Health;

namespace RnHuntarr.Notify;

/// <summary>
/// NOTIFY-04/05: what the event sources report, turned into messages: encode failures grouped, sign-in failures
/// counted, an outage sent only once it has lasted, and a health issue only once the next check still sees it.
/// Every method returns at once and never throws; timers run on <see cref="TimeProvider"/>.
/// </summary>
public sealed class NotifyRules(Notifier notifier, IServiceScopeFactory scopes, HealthChanged healthChanged, HealthMonitor monitor,
    TimeProvider clock, ILogger<NotifyRules> log)
{
    public static readonly TimeSpan EncodeGroup = TimeSpan.FromMinutes(2);
    public const int SignInThreshold = 5;
    public static readonly TimeSpan SignInWindow = TimeSpan.FromMinutes(15), SignInRepeat = TimeSpan.FromHours(1);
    /// <summary>Past the next scheduled health check, so it has run.</summary>
    public static readonly TimeSpan IssueWait = HealthMonitor.Interval + TimeSpan.FromMinutes(1);
    private const int Listed = 5;

    private readonly Lock _gate = new();
    private readonly List<(string File, string Message)> _failed = [];
    private readonly Dictionary<string, (List<DateTimeOffset> Fails, DateTimeOffset? SentAt)> _signIns = [];
    private readonly Dictionary<Guid, long> _down = []; // instance → outage number, so a timer knows its outage is still on
    private readonly HashSet<Guid> _offlineSent = [];
    private readonly Dictionary<(Guid, string), DateTimeOffset> _pendingIssues = []; // → the check that first saw it
    private readonly HashSet<(Guid, string)> _sentIssues = [];
    private long _outages;

    public void Start() => healthChanged.Changed += OnHealth;
    public void Stop() => healthChanged.Changed -= OnHealth;

    // ---- encodes

    /// <summary>NOTIFY-05: failures within 2 minutes of the first are one message.</summary>
    public void EncodeFailed(string sourcePath, string? message)
    {
        bool first;
        lock (_gate)
        {
            first = _failed.Count == 0;
            _failed.Add((Path.GetFileName(sourcePath), message ?? "Failed."));
        }
        if (first) Later(EncodeGroup, async () =>
        {
            List<(string File, string Message)> failed;
            lock (_gate) { failed = [.. _failed]; _failed.Clear(); }
            var lines = failed.Take(Listed).Select(f => $"{f.File}: {f.Message}").ToList();
            if (failed.Count > Listed) lines.Add($"and {failed.Count - Listed} more");
            await Raise(NotifyEvents.EncodeFailed, NotifyLevel.Error,
                failed.Count == 1 ? "1 file failed to encode" : $"{failed.Count} files failed to encode", string.Join("\n", lines), "/jobs");
        });
    }

    /// <summary>The encode queue ran dry after encoding at least one file.</summary>
    public void EncodeFinished(int encoded, int failed, long savedBytes) => Fire(() => Raise(NotifyEvents.EncodeFinished,
        failed > 0 ? NotifyLevel.Warning : NotifyLevel.Info, "Encoding finished",
        $"{encoded} encoded, {failed} failed" + (savedBytes > 0 ? $", {Size(savedBytes)} saved." : "."), "/jobs"));

    // ---- hunting

    public void DownloadLimitReached(string text) => Fire(() => Raise(NotifyEvents.DownloadLimit, NotifyLevel.Warning,
        "Daily download limit reached", text + ".", "/"));

    public void HuntCommandFailed(Instance instance, string outcome, string items) => Fire(() => Raise(NotifyEvents.HuntCommandFailed,
        NotifyLevel.Warning, $"{instance.Name}: a search {outcome}", items, "/history",
        new(instance.Id, instance.App.ToString().ToLowerInvariant(), instance.Name)));

    /// <summary>NOTIFY-15: one message for what one look at an instance's history found. A season pack fails for each of its episodes.</summary>
    public void ItemsKeepFailing(Instance instance, IReadOnlyCollection<Engine.FailingItem> items)
    {
        if (items.Count == 0) return;
        var names = items.Select(i => i.Name).Distinct().ToList();
        var lines = names.Take(Listed).ToList();
        if (names.Count > Listed) lines.Add($"and {names.Count - Listed} more");
        lines.Add($"The last {Engine.SearchWait.Failing} downloads failed. Pick another release by hand, or take {(names.Count == 1 ? "it" : "them")} out of hunting.");
        var app = instance.App.ToString().ToLowerInvariant();
        Fire(() => Raise(NotifyEvents.ItemFailing, NotifyLevel.Warning,
            $"{instance.Name}: {(names.Count == 1 ? "1 item keeps" : $"{names.Count} items keep")} failing to download", string.Join("\n", lines),
            $"/?app={app}&{app}={(items.All(i => i.Upgrade) ? "upgrades" : "missing")}", new(instance.Id, app, instance.Name)));
    }

    // ---- backups

    /// <summary>REQ-05</summary>
    /// <param name="added">REQ-14: by itself, so nobody has to answer.</param>
    public void MediaRequested(string username, string title, Instance instance, string? note = null, bool added = false) => Fire(() => Raise(NotifyEvents.MediaRequest, NotifyLevel.Info,
        $"{username} asks for {title}", (note is null ? "" : $"“{note}”\n") + (added ? $"It was added to {instance.Name} and is being searched for." : "Approve or decline it in My Media, under Requests."), "/media/requests", new(instance.Id, instance.App.ToString().ToLowerInvariant(), instance.Name)));

    /// <summary>PROB-03</summary>
    public void ProblemReported(string title, string text, Instance instance) => Fire(() => Raise(NotifyEvents.ProblemReport, NotifyLevel.Info, title, text, "/media/problems",
        new(instance.Id, instance.App.ToString().ToLowerInvariant(), instance.Name)));

    /// <summary>NOTIFY-16: a scheduled backup failed. A warning, so quiet hours hold it: backups run at night.</summary>
    public void BackupFailed(string message, string title = "Scheduled backup failed") => Fire(() => Raise(NotifyEvents.BackupFailed, NotifyLevel.Warning, title, message, "/scheduling"));

    /// <summary>NOTIFY-28: any other schedule failed, so what it was to change is as it was.</summary>
    public void ScheduleFailed(string message) => Fire(() => Raise(NotifyEvents.ScheduleFailed, NotifyLevel.Warning, "A schedule failed", message, "/scheduling"));

    /// <summary>NOTIFY-27: told once it is back, as the targets are in the database. Shorter than the offline delay: nothing.</summary>
    public void DatabaseBack(TimeSpan away) => Fire(async () =>
    {
        if (away < TimeSpan.FromMinutes(await Setting(s => s.NotifyOfflineMinutes))) return;
        await Raise(NotifyEvents.DatabaseBack, NotifyLevel.Warning, "RnHuntarr's database is back",
            $"It couldn't be reached for about {away.TotalMinutes:0} minutes. RnHuntarr did nothing meanwhile, and goes on by itself.", "/jobs");
    });

    // ---- sign-in

    /// <summary>NOTIFY-05: the 5th failure from one address within 15 minutes, then at most once an hour per address.</summary>
    public void SignInFailed(string address)
    {
        var now = clock.GetUtcNow();
        int count;
        lock (_gate)
        {
            foreach (var gone in _signIns.Where(s => s.Value.Fails.All(f => now - f > SignInWindow) && !(now - s.Value.SentAt < SignInRepeat))
                         .Select(s => s.Key).ToList())
                _signIns.Remove(gone);
            var entry = _signIns.GetValueOrDefault(address, ([], null));
            entry.Fails.RemoveAll(f => now - f > SignInWindow);
            entry.Fails.Add(now);
            count = entry.Fails.Count;
            var send = count >= SignInThreshold && !(now - entry.SentAt < SignInRepeat);
            _signIns[address] = send ? (entry.Fails, now) : entry;
            if (!send) return;
        }
        Fire(() => Raise(NotifyEvents.SignInFailed, NotifyLevel.Warning, "Failed sign-ins",
            $"{count} failed sign-ins from {address} in the last {SignInWindow.TotalMinutes:0} minutes.", "/logs"));
    }

    // ---- health

    private void OnHealth(HealthChange change)
    {
        var h = change.Health;
        var who = new NotifyInstance(h.InstanceId, h.App, h.Name);
        if (change.Online == false)
        {
            long outage;
            lock (_gate) _down[h.InstanceId] = outage = ++_outages;
            Fire(async () =>
            {
                var minutes = await Setting(s => s.NotifyOfflineMinutes);
                Later(TimeSpan.FromMinutes(minutes), async () =>
                {
                    lock (_gate)
                    {
                        if (_down.GetValueOrDefault(h.InstanceId) != outage) return; // back already
                        _offlineSent.Add(h.InstanceId);
                    }
                    await Raise(NotifyEvents.AppOffline, NotifyLevel.Error, $"{h.Name} is unreachable",
                        $"{h.Name} hasn't answered for {minutes} minutes: {h.Error}", "/", who);
                });
            });
            return;
        }
        if (change.Online == true)
        {
            bool sent;
            lock (_gate) { _down.Remove(h.InstanceId); sent = _offlineSent.Remove(h.InstanceId); }
            if (sent) Fire(() => Raise(NotifyEvents.AppOnline, NotifyLevel.Info, $"{h.Name} is back", $"{h.Name} answers again.", "/", who));
        }
        foreach (var issue in change.Cleared.Where(i => i.Level != HealthLevel.Notice))
        {
            var key = (h.InstanceId, HealthMonitor.Key(issue.Source, issue.Message));
            bool sent;
            lock (_gate) { _pendingIssues.Remove(key); sent = _sentIssues.Remove(key); } // a blip that cleared before the next check: nothing
            if (sent) Fire(() => Raise(NotifyEvents.HealthIssue, NotifyLevel.Info, $"{h.Name}: resolved", issue.Message, "/", who));
        }
        foreach (var issue in change.Appeared.Where(i => i.Level != HealthLevel.Notice))
        {
            var key = (h.InstanceId, HealthMonitor.Key(issue.Source, issue.Message));
            lock (_gate) _pendingIssues[key] = h.CheckedAt;
            ConfirmLater(key, issue, who, tries: 3);
        }
    }

    /// <summary>NOTIFY-05: sent once a later check still reports it (not hidden, HEALTH-07).</summary>
    private void ConfirmLater((Guid Id, string Key) key, HealthIssue issue, NotifyInstance who, int tries) => Later(IssueWait, async () =>
    {
        DateTimeOffset seenAt;
        lock (_gate) if (!_pendingIssues.TryGetValue(key, out seenAt)) return; // cleared
        if (monitor.Current.FirstOrDefault(c => c.InstanceId == key.Id) is not { } now) { Drop(); return; }
        if (now.CheckedAt <= seenAt || !now.Online) // not looked at again yet, or down: wait for the next check
        {
            if (tries > 1) ConfirmLater(key, issue, who, tries - 1);
            else Drop();
            return;
        }
        if (!now.Issues.Any(i => HealthMonitor.Key(i.Source, i.Message) == key.Key) || await Hidden(key)) { Drop(); return; }
        lock (_gate) { if (!_pendingIssues.Remove(key)) return; _sentIssues.Add(key); }
        await Raise(NotifyEvents.HealthIssue, issue.Level == HealthLevel.Error ? NotifyLevel.Error : NotifyLevel.Warning,
            $"{who.Name} reports {(issue.Level == HealthLevel.Error ? "an error" : "a warning")}", issue.Message, "/", who);
        void Drop() { lock (_gate) _pendingIssues.Remove(key); }
    });

    private async Task<bool> Hidden((Guid Id, string Key) key)
    {
        using var scope = scopes.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<HuntarrDb>().HealthHidden.AnyAsync(h => h.InstanceId == key.Id && h.Key == key.Key);
    }

    // ---- plumbing

    internal async Task Raise(string ev, NotifyLevel level, string title, string body, string page, NotifyInstance? instance = null)
    {
        var url = await Setting(s => s.PublicUrl);
        notifier.Raise(new(ev, level, title, body, url.Length > 0 ? url + page : null, instance, clock.GetUtcNow()));
    }

    private async Task<T> Setting<T>(Func<GeneralSettings, T> read)
    {
        using var scope = scopes.CreateScope();
        return read(await scope.ServiceProvider.GetRequiredService<HuntarrDb>().GeneralSettings.AsNoTracking().SingleAsync());
    }

    private void Later(TimeSpan after, Func<Task> then) => Fire(async () =>
    {
        await Task.Delay(after, clock);
        await then();
    });

    private void Fire(Func<Task> work) => _ = Task.Run(async () =>
    {
        try { await work(); }
        catch (Exception e) { log.LogError(e, "Preparing a notification failed"); }
    });

    private static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / (double)(1L << 30):0.#} GB" : $"{bytes / (double)(1L << 20):0} MB";
}
