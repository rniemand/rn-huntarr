<script lang="ts">
  import { get, message } from '../lib/api';
  import { eventName, MAX_TARGETS, type NotifyTarget, type SentNotification } from '../lib/notify';
  import { poller } from '../lib/poll';
  import NotifyTargetCard from './NotifyTargetCard.svelte';
  import LoadError from './LoadError.svelte';

  // NOTIFY-01: up to 5 targets, each its own card and form (outside the settings form, so its own Save).
  let targets = $state<NotifyTarget[] | null>(null);
  let newDraft = $state<NotifyTarget | null>(null);
  let recent = $state<SentNotification[]>([]);
  let error = $state('');

  const load = () => get<NotifyTarget[]>('/api/notifications/targets').then((t) => { targets = t; error = ''; }).catch((e) => (error = message(e)));
  load();
  // NOTIFY-11: the last 50 sends, kept in memory on the server
  const recentPoll = poller(() => get<SentNotification[]>('/api/notifications/recent').then((r) => (recent = r)), 15000);
  recentPoll.run();
  $effect(() => recentPoll.start());

  function add() {
    const names = new Set(targets!.map((t) => t.name.toLowerCase()));
    let n = 1;
    while (names.has(`target ${n}`)) n++;
    newDraft = { id: null, name: `Target ${n}`, kind: 'discord', has_url: false, has_token: false, enabled: true,
      events: ['media_ready', 'media_request', 'problem_report', 'item_failing', 'encode_failed', 'encode_finished', 'download_limit', 'app_offline', 'health_issue', 'backup_failed', 'sign_in_failed'],
      quiet_start: null, quiet_end: null, last_error: null, last_error_at: null };
  }
  const time = (iso: string) => new Date(iso).toLocaleString([], { month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit' });
</script>

{#if error}
  <LoadError text={error} retry={load} />
{:else if targets === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <div class="targets">
    {#if targets.length === 0 && !newDraft}
      <p class="muted">No notification targets. Add one to be told about new episodes and movies, failed encodes, apps going down, health issues and more.</p>
    {/if}
    {#each targets as target (target.id)}
      <NotifyTargetCard {target} ontested={() => recentPoll.run()} onsaved={(s) => (targets = targets!.map((t) => (t.id === s.id ? s : t)))} onremoved={load} />
    {/each}
    {#if newDraft}
      <NotifyTargetCard target={newDraft} onsaved={(s) => { targets = [...targets!, s]; newDraft = null; }} onremoved={() => (newDraft = null)} />
    {:else if targets.length < MAX_TARGETS}
      <div><button class="primary" onclick={add}>Add target</button></div>
    {:else}
      <p class="muted small">You have the maximum of {MAX_TARGETS} targets.</p>
    {/if}

    <section class="card">
      <h2>Recent</h2>
      {#if recent.length === 0}
        <p class="muted small">Nothing sent since RnHuntarr started.</p>
      {:else}
        <div class="table-wrap"><table class="small">
          <thead><tr><th>Time</th><th>Event</th><th>Target</th><th>Result</th></tr></thead>
          <tbody>
            {#each recent as r, n (n)}
              <tr>
                <td>{time(r.at)}</td>
                <td title={r.title}>{eventName(r.event)}</td>
                <td>{r.target}</td>
                <td class:error={!r.ok}>{r.ok ? 'Sent' : r.error}</td>
              </tr>
            {/each}
          </tbody>
        </table></div>
      {/if}
    </section>
  </div>
{/if}

<style>
  .targets { display: grid; gap: 1rem; max-width: 60rem; margin-bottom: 1rem; } /* the settings form follows right after */
  table { width: 100%; border-collapse: collapse; }
  th, td { text-align: left; padding: 0.3rem 0.5rem; border-bottom: 1px solid var(--border); }
</style>
