<script lang="ts">
  import { onDestroy } from 'svelte';
  import { get, post, message } from '../lib/api';
  import { speed, type SabInstance, type SabQueueResult } from '../lib/sabnzbd';

  // SAB-02..04, SAB-06: the queue of one saved instance, polled every 3 s while shown.
  let { instance }: { instance: SabInstance } = $props();

  let result = $state<SabQueueResult | null>(null);
  let busy = $state(false);
  let actionError = $state('');

  async function refresh() {
    try {
      result = await get<SabQueueResult>(`/api/sabnzbd/instances/${instance.id}/queue`);
    } catch (e) {
      result = { online: false, error: message(e), queue: null };
    }
  }

  refresh();
  const timer = setInterval(refresh, 3000);
  onDestroy(() => clearInterval(timer));

  /** Pause or resume the whole queue, or one item. */
  async function setPaused(paused: boolean, itemId?: string) {
    actionError = '';
    busy = true;
    try {
      const target = itemId ? `queue/${encodeURIComponent(itemId)}/` : '';
      await post(`/api/sabnzbd/instances/${instance.id}/${target}${paused ? 'pause' : 'resume'}`);
      await refresh();
    } catch (e) {
      actionError = message(e);
    } finally {
      busy = false;
    }
  }

  const queue = $derived(result?.queue ?? null);
  const statusLine = $derived.by(() => {
    if (!instance.enabled) return 'Disabled.';
    if (!result) return 'Connecting…';
    if (!result.online || !queue) return `Offline: ${result.error ?? 'unknown error'}`;
    const parts = [`Online${queue.version ? ` (v${queue.version})` : ''}`, queue.paused ? 'Paused' : queue.status];
    const active = !queue.paused && queue.kb_per_sec > 0;
    if (active) parts.push(speed(queue.kb_per_sec));
    if (queue.total_items > 0) parts.push(`${queue.total_items} in queue`);
    if (queue.size_left && queue.size_left !== '0 B') parts.push(`${queue.size_left} left`);
    if (active) parts.push(`ETA ${queue.time_left}`);
    return parts.join(' · ');
  });
</script>

<section class="card app-card sab">
  <header>
    <h2><a href="/apps/sabnzbd">{instance.name}</a></h2>
    <span class="status small" class:error={result?.online === false && instance.enabled}>{statusLine}</span>
    <span class="spacer"></span>
    {#if instance.api_url}<a class="button" href={instance.api_url} target="_blank" rel="noopener noreferrer">Open</a>{/if}
    {#if queue}
      {#if queue.paused}
        <button class="primary" disabled={busy} onclick={() => setPaused(false)}>Resume all</button>
      {:else}
        <button disabled={busy} onclick={() => setPaused(true)}>Pause all</button>
      {/if}
    {/if}
  </header>
  {#if actionError}<p class="error small" role="alert">{actionError}</p>{/if}

  {#if queue}
    {#if queue.items.length === 0}
      <p class="muted small">The queue is empty.</p>
    {:else}
      <div class="table-wrap">
        <table class="small">
          <thead>
            <tr><th>Name</th><th>Status</th><th>Progress</th><th>Left</th><th>ETA</th><th>Category</th><th></th></tr>
          </thead>
          <tbody>
            {#each queue.items as item (item.id)}
              <tr>
                <td class="name">{item.name}</td>
                <td>{item.status}</td>
                <td class="progress">
                  <div class="bar good" role="progressbar" aria-label="Downloaded" aria-valuemin="0" aria-valuemax="100"
                    aria-valuenow={item.percentage}>
                    <span style:width={`${Math.min(100, Math.max(0, item.percentage))}%`}></span>
                  </div>
                  <span class="muted">{item.percentage}% of {item.size}</span>
                </td>
                <td>{item.size_left}</td>
                <td>{item.time_left}</td>
                <td>{item.category ?? '—'}</td>
                <td>
                  {#if item.status === 'Paused'}
                    <button disabled={busy} onclick={() => setPaused(false, item.id)}>Resume</button>
                  {:else}
                    <button disabled={busy} onclick={() => setPaused(true, item.id)}>Pause</button>
                  {/if}
                </td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
      {#if queue.total_items > queue.items.length}
        <p class="muted small">Showing the first {queue.items.length} of {queue.total_items} items.</p>
      {/if}
    {/if}
  {/if}
</section>
