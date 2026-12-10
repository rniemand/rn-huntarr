<script lang="ts">
  import { untrack } from 'svelte';
  import { api, get, message } from '../lib/api';
  import Tabs from '../components/Tabs.svelte';

  // HIST-04: filters, search, page size, table, pagination and Clear over GET/DELETE /api/history. HIST-06: one tab per app.
  interface Entry {
    id: number;
    timestamp: string;
    display_name: string;
    entity_key: string;
    instance_name: string;
    app: string;
    operation: 'missing' | 'upgrade';
    how_long_ago: string;
  }
  interface Page { entries: Entry[]; total_entries: number; total_pages: number; current_page: number }

  const apps = [['all', 'All'], ['sonarr', 'Sonarr'], ['radarr', 'Radarr'], ['lidarr', 'Lidarr']] as const;
  const sizes = [10, 20, 30, 50, 100, 250, 1000];
  const operations: Record<Entry['operation'], string> = { missing: 'Missing', upgrade: 'Upgrade' };

  let app = $state<(typeof apps)[number][0]>('all');
  let search = $state('');
  let pageSize = $state(20);
  let pageNo = $state(1);
  let data = $state<Page | null>(null);
  let loading = $state(true);
  let error = $state('');
  let note = $state('');

  function query(withPaging: boolean): string {
    const q = new URLSearchParams();
    if (app !== 'all') q.set('app', app);
    if (withPaging) {
      if (search.trim()) q.set('search', search.trim());
      q.set('page', String(pageNo));
      q.set('page_size', String(pageSize));
    }
    const s = q.toString();
    return s ? `?${s}` : '';
  }

  let request = 0;
  async function load() {
    const mine = ++request;
    loading = true;
    try {
      const page = await get<Page>(`/api/history${query(true)}`);
      if (mine !== request) return; // a newer request is on its way
      data = page;
      pageNo = page.current_page; // the server clamps
      error = '';
    } catch (e) {
      if (mine === request) error = message(e);
    } finally {
      if (mine === request) loading = false;
    }
  }

  // Loads on the first run and whenever the tab changes.
  $effect(() => {
    void app;
    untrack(refilter);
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

  async function clear() {
    const scope = app !== 'all' ? `all ${apps.find(([v]) => v === app)![1]} history` : 'all history';
    if (!confirm(`Clear ${scope}? This cannot be undone.`)) return;
    try {
      const r = await api<{ deleted: number }>('DELETE', `/api/history${query(false)}`);
      note = `Cleared ${r.deleted} ${r.deleted === 1 ? 'entry' : 'entries'}.`;
    } catch (e) {
      note = message(e);
    }
    pageNo = 1;
    load();
  }
</script>

<div class="page-head">
  <h1>History</h1>
  <button class="danger" onclick={clear} disabled={!data || data.total_entries === 0}>Clear</button>
</div>
{#if note}<p class="small" role="status">{note}</p>{/if}

<Tabs tabs={apps} bind:active={app} label="History by app" />

<div role="tabpanel" id={`panel-${app}`} aria-labelledby={`tab-${app}`}>
<div class="history-controls">
  <label class="grow">
    <span class="small muted">Search</span>
    <input type="search" bind:value={search} oninput={searched} placeholder="Title, instance or ID" />
  </label>
  <label>
    <span class="small muted">Per page</span>
    <select bind:value={pageSize} onchange={refilter}>
      {#each sizes as size (size)}<option value={size}>{size}</option>{/each}
    </select>
  </label>
</div>

{#if error}
  <p class="error">{error}</p>
{:else if !data}
  <p class="muted">Loading…</p>
{:else if data.total_entries === 0}
  <p class="muted card">{search.trim() ? 'No history matches this search.' : `No ${app === 'all' ? '' : `${apps.find(([v]) => v === app)![1]} `}history yet. Searches show up here once a cycle has run.`}</p>
{:else}
  <div class="table-wrap card" class:busy={loading}>
    <table>
      <thead>
        <tr><th>Processed information</th><th>Operation</th><th>ID</th><th>Instance</th><th>How long ago</th></tr>
      </thead>
      <tbody>
        {#each data.entries as entry (entry.id)}
          <tr>
            <td>{entry.display_name}</td>
            <td><span class="badge {entry.operation === 'upgrade' ? 'good' : 'muted'}">{operations[entry.operation] ?? entry.operation}</span></td>
            <td class="muted small">{entry.entity_key}</td>
            <td>{entry.instance_name}</td>
            <td class="muted" title={new Date(entry.timestamp).toLocaleString()}>{entry.how_long_ago}</td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  <div class="pager">
    <button onclick={() => go(data!.current_page - 1)} disabled={loading || data.current_page <= 1}>Previous</button>
    <span class="muted small">Page {data.current_page} of {data.total_pages} · {data.total_entries} {data.total_entries === 1 ? 'entry' : 'entries'}</span>
    <button onclick={() => go(data!.current_page + 1)} disabled={loading || data.current_page >= data.total_pages}>Next</button>
  </div>
{/if}
</div>

<style>
  .history-controls { display: flex; flex-wrap: wrap; align-items: flex-end; gap: 0.75rem 1rem; margin-bottom: 1rem; }
  .history-controls .grow { flex: 1; min-width: 14rem; }
  .table-wrap { padding: 0; overflow-x: auto; }
  .table-wrap.busy { opacity: 0.6; }
  .pager { display: flex; align-items: center; justify-content: center; gap: 1rem; margin-top: 1rem; }
</style>
