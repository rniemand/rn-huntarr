<script module lang="ts">
  // HIST-16: kept while the app is open
  const kept = { app: 'all' as 'all' | 'sonarr' | 'radarr' | 'lidarr', search: '', operation: '', result: '', instance: '', days: 0 };
</script>

<script lang="ts">
  import LoadError from './LoadError.svelte';
  import { untrack } from 'svelte';
  import { api, get, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { appTitles, type InstanceStatus } from '../lib/settings';
  import Tabs from './Tabs.svelte';
  import Pager from './Pager.svelte';
  import Modal from './Modal.svelte';
  import HistoryTable, { type HistoryPage as Page } from './HistoryTable.svelte';
  import Count from './Count.svelte';
  import IconButton from './IconButton.svelte';
  import { saveFile } from '../lib/icons';
  import { formatCount } from '../lib/count';
  import { poller } from '../lib/poll';

  // HOME-17: Home's History tab.
  // HIST-04: filters, search, page size, table, pagination and Clear over GET/DELETE /api/history. HIST-06: one tab per app.
  const apps = [['all', 'All'], ['sonarr', 'Sonarr'], ['radarr', 'Radarr'], ['lidarr', 'Lidarr']] as const;
  const sizes = [10, 20, 30, 50, 100, 250, 1000];

  let app = $state<(typeof apps)[number][0]>(kept.app);
  let search = $state(kept.search);
  const sizeKey = 'rn-huntarr.history.page-size'; // UI-51
  let pageSize = $state(sizes.find((n) => n === Number(localStorage.getItem(sizeKey))) ?? 20);
  let pageNo = $state(1);
  let data = $state<Page | null>(null);
  let loading = $state(true);
  let error = $state('');

  // HIST-09: by operation, instance and age
  const ages = [[1, 'Last 24 hours'], [7, 'Last 7 days'], [30, 'Last 30 days']] as const;
  let operation = $state(kept.operation);
  let result = $state(kept.result); // HIST-10
  let instance = $state(kept.instance);
  let days = $state(kept.days);
  $effect(() => void Object.assign(kept, { app, search, operation, result, instance, days }));
  let instances = $state<InstanceStatus[] | null>(null);
  const choices = $derived((instances ?? []).filter((i) => app === 'all' || i.app === app));
  get<InstanceStatus[]>('/api/status').then((s) => (instances = s)).catch(() => {});
  const filtered = $derived(!!search.trim() || !!operation || !!result || !!instance || !!days);
  function showAll() {
    [search, operation, result, instance, days] = ['', '', '', '', 0];
    refilter();
  }

  function query(): URLSearchParams {
    const q = new URLSearchParams();
    if (app !== 'all') q.set('app', app);
    if (search.trim()) q.set('search', search.trim());
    if (operation) q.set('operation', operation);
    if (result) q.set('result', result);
    if (instance) q.set('instance_id', instance);
    if (days) q.set('since', new Date(Date.now() - days * 86_400_000).toISOString());
    return q;
  }
  // HIST-12: the filters of the list on screen. Clear uses these, not the fields, which may have changed since.
  let listed = $state({ query: '', filtered: false });

  let request = 0;
  /** quiet: HIST-14's own look: the list stays as it is meanwhile, and if it fails. */
  async function load(quiet = false) {
    const mine = ++request;
    loading = !quiet;
    try {
      const [q, narrowed] = [query().toString(), filtered];
      const page = await get<Page>(`/api/history?${q}&page=${pageNo}&page_size=${pageSize}`);
      if (mine !== request) return; // a newer request is on its way
      data = page;
      listed = { query: q, filtered: narrowed };
      pageNo = page.current_page; // the server clamps
      error = '';
    } catch (e) {
      if (mine === request && !quiet) error = message(e);
    } finally {
      if (mine === request) loading = false;
    }
  }

  // HIST-14
  $effect(() => poller(() => { if (!loading && !clearing && !error) return load(true); }, 30_000).start());

  // Loads on the first run and whenever the tab changes.
  $effect(() => {
    void app;
    untrack(() => {
      if (instances && instance && !choices.some((i) => i.instance_id === instance)) instance = ''; // another app's
      refilter();
    });
  });

  let typing: ReturnType<typeof setTimeout> | undefined;
  function searched() {
    clearTimeout(typing);
    typing = setTimeout(() => {
      pageNo = 1;
      load();
    }, 300);
  }

  function refilter() {
    pageNo = 1;
    load();
  }

  function go(page: number) {
    pageNo = page;
    load();
  }

  let clearing = $state(false); // MOB-27: asked in the app's Modal (UI-06)
  const appName = $derived(app !== 'all' ? `${apps.find(([v]) => v === app)![1]} ` : '');

  async function clear(e: SubmitEvent) {
    e.preventDefault();
    clearing = false;
    try {
      const r = await api<{ deleted: number }>('DELETE', `/api/history?${listed.query}`);
      toast(`Cleared ${formatCount(r.deleted)} ${r.deleted === 1 ? 'entry' : 'entries'}.`);
    } catch (e) {
      toast(message(e), false);
    }
    pageNo = 1;
    load();
  }
</script>

<div class="card app-card tab-card"><Tabs tabs={apps} bind:active={app} label="History by app" /></div>

<section class="card app-card">
<header>
  <h2>History</h2>
  <span class="spacer"></span>
  {#if data?.total_entries}
    <IconButton labelled icon={saveFile} text="Save as CSV" label={listed.filtered ? 'Save the entries that match the filters, on every page, for a spreadsheet' : 'Save every entry, for a spreadsheet'}
      href={`/api/history/export?${listed.query}`} /><!-- HIST-17 -->
  {/if}
  <button class="danger" onclick={() => (clearing = true)} disabled={!data || loading || !!error || data.total_entries === 0}>{listed.filtered ? 'Clear these' : 'Clear'}</button>
</header>
<div role="tabpanel" id={`panel-${app}`} aria-labelledby={`tab-${app}`}>
<div class="history-controls">
  <label class="grow">
    <span class="small muted">Search</span>
    <input type="search" bind:value={search} oninput={searched} placeholder="Title or instance" />
  </label>
  <label>
    <span class="small muted">Operation</span>
    <select bind:value={operation} onchange={refilter}>
      <option value="">All</option><option value="missing">Missing</option><option value="upgrade">Upgrade</option>
    </select>
  </label>
  <label>
    <span class="small muted">Result</span>
    <select bind:value={result} onchange={refilter}>
      <option value="">All</option><option value="imported">Imported</option><option value="grabbed">Grabbed</option><option value="failed">Failed</option>
      <option value="none">Nothing found</option><option value="waiting">Waiting</option>
    </select>
  </label>
  {#if choices.length > 1 || instance}
    <label>
      <span class="small muted">Instance</span>
      <select bind:value={instance} onchange={refilter}>
        <option value="">All instances</option>
        {#each choices as i (i.instance_id)}<option value={i.instance_id}>{app === 'all' && i.name !== appTitles[i.app] ? `${appTitles[i.app]} · ${i.name}` : i.name}</option>{/each}
      </select>
    </label>
  {/if}
  <label>
    <span class="small muted">When</span>
    <select bind:value={days} onchange={refilter}>
      <option value={0}>Any time</option>
      {#each ages as [d, label] (d)}<option value={d}>{label}</option>{/each}
    </select>
  </label>
  <label>
    <span class="small muted">Per page</span>
    <select bind:value={pageSize} onchange={() => { localStorage.setItem(sizeKey, String(pageSize)); refilter(); }}>
      {#each sizes as size (size)}<option value={size}>{formatCount(size)}</option>{/each}
    </select>
  </label>
</div>

{#if error}<LoadError text={data ? `${error} Showing the list from before.` : error} retry={() => load()} />{/if}<!-- HIST-15 -->
{#if !data}
  {#if !error}<div class="skeleton" role="status" aria-label="Loading"></div>{/if}
{:else if data.total_entries === 0}
  <!-- UI-34: an empty list says what to do next -->
  {#if filtered}
    <p class="muted">No history matches these filters. <button type="button" class="link" onclick={showAll}>Clear the filters</button></p>
  {:else}
    <p class="muted">No {app === 'all' ? '' : `${apps.find(([v]) => v === app)![1]} `}history yet. Searches show up here once a cycle has run:
      start one from an app's tab above, or set when cycles run in <a href="/scheduling">Scheduling</a>.</p>
  {/if}
{:else}
  <div class="table-wrap" class:busy={loading}>
    <HistoryTable entries={data.entries} />
  </div>
  <Pager page={data.current_page} pages={data.total_pages} onpage={go} disabled={loading}>
    <span class="muted"><Count n={data.total_entries} /> {data.total_entries === 1 ? 'entry' : 'entries'}</span>
  </Pager>
{/if}
</div>
</section>

<Modal bind:open={clearing} title="Clear history">
  <form onsubmit={clear}>
    {#if listed.filtered}
      <p>Clear the {data?.total_entries === 1 ? '1' : formatCount(data?.total_entries)} {appName}{data?.total_entries === 1 ? 'entry that matches' : 'entries that match'} the filters? The rest is kept. This cannot be undone.</p>
    {:else}
      <p>Clear all {appName}history? This cannot be undone.</p>
    {/if}
    <div class="actions">
      <button type="button" onclick={() => (clearing = false)}>Cancel</button>
      <button class="danger">Clear</button>
    </div>
  </form>
</Modal>

<style>
  .history-controls { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 0.75rem 1rem; margin-bottom: 1rem; }
  .history-controls .grow { flex: 1; min-width: 14rem; }
  header { justify-content: space-between; }
  .table-wrap.busy { opacity: 0.6; }
</style>
