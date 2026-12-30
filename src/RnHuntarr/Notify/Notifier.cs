using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using RnHuntarr.Arr;
using RnHuntarr.Data;

namespace RnHuntarr.Notify;

/// <summary>NOTIFY-04: the events a target can receive.</summary>
public static class NotifyEvents
{
    public const string EncodeFailed = "encode_failed", EncodeFinished = "encode_finished", DownloadLimit = "download_limit",
        AppOffline = "app_offline", AppOnline = "app_online", DatabaseBack = "database_back", HealthIssue = "health_issue", SignInFailed = "sign_in_failed",
        HuntCommandFailed = "hunt_command_failed", ItemFailing = "item_failing", BackupFailed = "backup_failed", ScheduleFailed = "schedule_failed", MediaReady = "media_ready", WeeklySummary = "weekly_summary", MediaRequest = "media_request", ProblemReport = "problem_report", Test = "test", QuietSummary = "quiet_summary";
    /// <summary>What a target can pick; <c>app_online</c> and <c>database_back</c> ride on <c>app_offline</c>, <c>schedule_failed</c> on <c>backup_failed</c>.</summary>
    public static readonly string[] All = [MediaReady, WeeklySummary, MediaRequest, ProblemReport, ItemFailing, EncodeFailed, EncodeFinished, DownloadLimit, AppOffline, HealthIssue, BackupFailed, SignInFailed, HuntCommandFailed];
    public static readonly string[] Defaults = [.. All.Except([HuntCommandFailed, WeeklySummary])];

    /// <summary>The target setting that lets this event through.</summary>
    public static string Setting(string ev) => ev is AppOnline or DatabaseBack ? AppOffline : ev is ScheduleFailed ? BackupFailed : ev;
}

public enum NotifyLevel { Info, Warning, Error }

public sealed record NotifyInstance(Guid Id, string App, string Name);

/// <summary>NOTIFY-06/08: one message, as every sender maps it.</summary>
public sealed record NotifyMessage(string Event, NotifyLevel Level, string Title, string Body, string? Link, NotifyInstance? Instance, DateTimeOffset At);

/// <summary>NOTIFY-11: a send, kept in memory.</summary>
public sealed record SentNotification(DateTimeOffset At, string Event, string Title, Guid TargetId, string Target, bool Ok, string? Error);

/// <summary>
/// NOTIFY-07: event sources call <see cref="Raise"/>, which never blocks or throws; <see cref="NotifyWorker"/> sends in
/// the background with retries.
/// </summary>
public sealed class Notifier(IServiceScopeFactory scopes, IHttpClientFactory http, TimeProvider clock, ILogger<Notifier> log)
{
    public static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10)];
    private const int Kept = 50;

    private readonly Channel<NotifyMessage> _queue = Channel.CreateUnbounded<NotifyMessage>(new() { SingleReader = true });
    private readonly ConcurrentQueue<SentNotification> _recent = new();
    private readonly Dictionary<Guid, List<NotifyMessage>> _held = []; // NOTIFY-10: per target, until its quiet hours end
    private const int HeldListed = 10;

    internal ChannelReader<NotifyMessage> Queue => _queue.Reader;

    public void Raise(NotifyMessage message) => _queue.Writer.TryWrite(message);

    /// <summary>NOTIFY-11: newest first.</summary>
    public IReadOnlyList<SentNotification> Recent => [.. _recent.Reverse()];

    /// <summary>One message to every enabled target that takes its event, each with its own retries.</summary>
    internal async Task Fan(NotifyMessage message, CancellationToken ct)
    {
        List<NotificationTarget> targets;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
            var setting = NotifyEvents.Setting(message.Event);
            targets = [.. (await db.NotificationTargets.AsNoTracking().Where(t => t.Enabled).ToListAsync(ct)).Where(t => t.Events.Contains(setting))];
        }
        var local = TimeZoneInfo.ConvertTime(clock.GetUtcNow(), clock.LocalTimeZone).DateTime;
        await Task.WhenAll(targets.Select(t =>
            message.Level < NotifyLevel.Error && t.QuietLeft(local) is { } left ? Hold(t, message, left, ct) : SendWithRetries(t, message, ct)));
    }

    /// <summary>NOTIFY-10: kept until the window ends, then sent as one summary (errors are never held).</summary>
    private async Task Hold(NotificationTarget target, NotifyMessage message, TimeSpan left, CancellationToken ct)
    {
        lock (_held)
        {
            var first = !_held.TryGetValue(target.Id, out var list);
            (_held[target.Id] = list ?? []).Add(message);
            if (!first) return;
        }
        try { await Task.Delay(left, clock, ct); }
        catch (OperationCanceledException) { return; }
        List<NotifyMessage> held;
        lock (_held) { _held.Remove(target.Id, out var l); held = l ?? []; }
        NotificationTarget? now;
        using (var scope = scopes.CreateScope())
            now = await scope.ServiceProvider.GetRequiredService<HuntarrDb>().NotificationTargets.AsNoTracking().SingleOrDefaultAsync(t => t.Id == target.Id, ct);
        if (now is not { Enabled: true } || held.Count == 0) return; // removed or turned off meanwhile
        held = [.. held.OrderBy(m => m.At)]; // each message is fanned out on its own task, so they can arrive out of order
        var lines = held.Take(HeldListed).Select(m => $"{m.At.ToOffset(clock.LocalTimeZone.GetUtcOffset(m.At)):HH:mm} {m.Title}").ToList();
        if (held.Count > HeldListed) lines.Add($"and {held.Count - HeldListed} more");
        await SendWithRetries(now, held.Count == 1 ? held[0] : new(NotifyEvents.QuietSummary, held.Max(m => m.Level),
            $"{held.Count} notifications during quiet hours", string.Join("\n", lines), null, null, clock.GetUtcNow()), ct);
    }

    private async Task SendWithRetries(NotificationTarget target, NotifyMessage message, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var error = await Send(target, message, ct);
            if (error is null || attempt == RetryDelays.Length)
            {
                if (error is not null) log.LogWarning("Couldn't send the {Event} notification to {Target}: {Error}", message.Event, target.Name, error);
                await SetLastError(target.Id, error, ct);
                return;
            }
            try { await Task.Delay(RetryDelays[attempt], clock, ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One attempt, recorded in the recent list. Returns the sanitised error, or null when sent (NOTIFY-09 uses it directly).</summary>
    public async Task<string?> Send(NotificationTarget target, NotifyMessage message, CancellationToken ct)
    {
        string? error = null;
        try
        {
            GeneralSettings general;
            using (var scope = scopes.CreateScope())
                general = await scope.ServiceProvider.GetRequiredService<HuntarrDb>().GeneralSettings.AsNoTracking().SingleAsync(ct);
            var client = http.CreateClient(general.SslVerify ? ArrClientFactory.Verified : ArrClientFactory.Unverified);
            var timeout = TimeSpan.FromSeconds(general.ApiTimeout);
            using var timeoutCts = new CancellationTokenSource(timeout, clock);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            using var req = NotifySenders.Request(target, message);
            try
            {
                using var res = await client.SendAsync(req, linked.Token);
                if (!res.IsSuccessStatusCode) throw new HttpRequestException(null, null, res.StatusCode);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new TimeoutException($"No response within {timeout.TotalSeconds:0} s.");
            }
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            error = NotifySenders.Describe(e, target.Kind); // NOTIFY-03: never the URL or token
        }
        _recent.Enqueue(new(clock.GetUtcNow(), message.Event, message.Title, target.Id, target.Name, error is null, error));
        while (_recent.Count > Kept) _recent.TryDequeue(out _);
        return error;
    }

    private async Task SetLastError(Guid id, string? error, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<HuntarrDb>();
        DateTime? at = error is null ? null : clock.GetUtcNow().UtcDateTime;
        await db.NotificationTargets.Where(t => t.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.LastError, error).SetProperty(t => t.LastErrorAt, at), ct);
    }
}

/// <summary>NOTIFY-07: drains <see cref="Notifier"/>'s queue; each message's sends (and their retries) run on their own.</summary>
public sealed class NotifyWorker(Notifier notifier, NotifyRules rules, ILogger<NotifyWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        rules.Start(); // NOTIFY-04: health changes
        using var stop = ct.Register(rules.Stop);
        try
        {
            await foreach (var message in notifier.Queue.ReadAllAsync(ct))
                _ = Task.Run(async () =>
                {
                    try { await notifier.Fan(message, ct); }
                    catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "Sending the {Event} notification failed", message.Event); }
                }, ct);
        }
        catch (OperationCanceledException) { }
    }
}
