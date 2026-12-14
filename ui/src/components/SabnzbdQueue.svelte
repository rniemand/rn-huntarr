<script lang="ts">
  import { onDestroy } from 'svelte';
  import { get, post, message } from '../lib/api';
  import { bytes, speed, type SabInstance, type SabQueueResult, type SabStats, type SabStatsResult, type SabHistoryResult, type DailyLimit } from '../lib/sabnzbd';
  import IconButton from './IconButton.svelte';
  import Tabs from './Tabs.svelte';
  import SabnzbdHistory from './SabnzbdHistory.svelte';
  import * as icons from '../lib/icons';

  // SAB-02..04, SAB-06: the queue of one saved instance, polled every 3 s while shown.
  // collapsed: only the header (status, pause/resume, open, expand); Home keeps it in the browser.
  let { instance, collapsed = $bindable(false) }: { instance: SabInstance; collapsed?: boolean } = $props();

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

  // SAB-07: totals change slowly, so once a minute is enough.
  let stats = $state<SabStats | null>(null);
  let historyCount = $state(0);
  let historyFailed = $state(false); // turns the History count red
  async function refreshStats() {
    try {
      stats = (await get<SabStatsResult>(`/api/sabnzbd/instances/${instance.id}/stats`)).stats;
    } catch {
      stats = null; // the queue's status line already says why
    }
    try {
      // SAB-10: the History tab's count; page 1 is enough, it carries the total.
      const h = await get<SabHistoryResult>(`/api/sabnzbd/instances/${instance.id}/history?page=1&page_size=10`);
      historyCount = h.history?.total_entries ?? 0;
      const f = await get<SabHistoryResult>(`/api/sabnzbd/instances/${instance.id}/history?page=1&page_size=10&failed_only=true`);
      historyFailed = (f.history?.total_entries ?? 0) > 0;
    } catch {
      historyCount = 0;
      historyFailed = false;
    }
    try {
      limit = await get<DailyLimit>('/api/sabnzbd/daily-limit');
    } catch {
      limit = null;
    }
  }

  // LIMIT-03: today's downloads against the daily limit, shown only while a limit is set.
  let limit = $state<DailyLimit | null>(null);
  const limitBytes = $derived(limit ? limit.limit_gb * 1024 ** 3 : 0);
  const limitPct = $derived(limit && limitBytes ? Math.min(100, (100 * (limit.downloaded ?? 0)) / limitBytes) : 0);

  refresh();
  refreshStats();
  const timer = setInterval(refresh, 3000);
  const statsTimer = setInterval(refreshStats, 60_000);
  onDestroy(() => { clearInterval(timer); clearInterval(statsTimer); });

  // SAB-08: Queue and History tabs, as on the *arr cards (STAT-06); history loads when its tab opens.
  const tabs = [['queue', 'Queue'], ['history', 'History']] as const;
  const tabKey = 'rn-huntarr.home.sab-tab';
  let tab = $state<(typeof tabs)[number][0]>(localStorage.getItem(tabKey) === 'history' ? 'history' : 'queue');
  $effect(() => localStorage.setItem(tabKey, tab));

  const periods: [keyof SabStats, string][] = [['day', 'Today'], ['week', 'This week'], ['month', 'This month'], ['total', 'All time']];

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
    <div class="icon-row">
      {#if queue}
        {#if queue.paused}
          <IconButton icon={icons.play} tone="primary" label="Resume the whole queue" disabled={busy} onclick={() => setPaused(false)} />
        {:else}
          <IconButton icon={icons.pause} label="Pause the whole queue" disabled={busy} onclick={() => setPaused(true)} />
        {/if}
      {/if}
      {#if instance.api_url}<IconButton icon={icons.open} label={`Open ${instance.name} in a new tab`} href={instance.api_url} />{/if}
      <IconButton icon={collapsed ? icons.expand : icons.collapse} label={`${collapsed ? 'Expand' : 'Collapse'} the ${instance.name} card`}
        onclick={() => (collapsed = !collapsed)} />
    </div>
  </header>
  {#if actionError}<p class="error small" role="alert">{actionError}</p>{/if}
  {#if !collapsed}
  {#if limit && limit.limit_gb > 0 && limit.downloaded !== null}
    <div class="cap small daily-limit">
      <span>
        {bytes(limit.downloaded)} of {limit.limit_gb} GB daily limit{#if limit.reached}: searching paused until
          {limit.resumes_at ? new Date(limit.resumes_at).toLocaleString([], { weekday: 'short', hour: '2-digit', minute: '2-digit' }) : 'tomorrow'}{/if}
      </span>
      <div class="bar {limit.reached ? 'bad' : limitPct >= 80 ? 'warn' : 'good'}" role="meter" aria-label="Downloaded today against the daily limit"
        aria-valuemin="0" aria-valuemax={limitBytes} aria-valuenow={limit.downloaded}>
        <span style:width={`${limitPct}%`}></span>
      </div>
    </div>
  {/if}

  <Tabs {tabs} bind:active={tab} label={`${instance.name} card`} prefix="sab-" counts={{ history: historyCount }}
    alerts={historyFailed ? ['history'] : []} />
  <div role="tabpanel" id="sab-panel-queue" aria-labelledby="sab-tab-queue" hidden={tab !== 'queue'}>
  {#if queue}
    {#if queue.items.length === 0}
      <p class="muted small">The queue is empty.</p>
    {:else}
      <div class="table-wrap">
        <table class="small queue stack">
          <thead>
            <tr><th>Name</th><th>Status</th><th>Progress</th><th>Left</th><th>ETA</th><th>Category</th><th></th></tr>
          </thead>
          <tbody>
            {#each queue.items as item (item.id)}
              <tr>
                <td class="name primary">{item.name}</td>
                <td>{item.status}</td>
                <td class="progress full">
                  <div class="bar good" role="progressbar" aria-label="Downloaded" aria-valuemin="0" aria-valuemax="100"
                    aria-valuenow={item.percentage}>
                    <span style:width={`${Math.min(100, Math.max(0, item.percentage))}%`}></span>
                  </div>
                  <span class="muted">{item.percentage}% of {item.size}</span>
                </td>
                <td data-label="Left">{item.size_left}</td>
                <td data-label="ETA">{item.time_left}</td>
                <td data-label="Category">{item.category ?? '—'}</td>
                <td>
                  {#if item.status === 'Paused'}
                    <IconButton icon={icons.play} label="Resume this download" disabled={busy} onclick={() => setPaused(false, item.id)} />
                  {:else}
                    <IconButton icon={icons.pause} label="Pause this download" disabled={busy} onclick={() => setPaused(true, item.id)} />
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
  </div>
  {#if tab === 'history'}
    <div role="tabpanel" id="sab-panel-history" aria-labelledby="sab-tab-history"><SabnzbdHistory {instance} ontotal={(n) => (historyCount = n)} /></div>
  {/if}

  {#if stats}
    <dl class="card-stats card-foot" aria-label="Downloaded">
      {#each periods as [key, label] (key)}
        <div><dt>{label}</dt><dd>{bytes(stats[key])}</dd></div>
      {/each}
    </dl>
  {/if}
  {/if}
</section>
