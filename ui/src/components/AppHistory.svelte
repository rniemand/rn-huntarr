<script lang="ts">
  import { get, message } from '../lib/api';
  import { appTitles, type AppName } from '../lib/settings';
  import HistoryTable, { type HistoryPage } from './HistoryTable.svelte';

  // STAT-06: the History tab of a Home app card. Mounted only while the tab is open, so it loads on first view
  // and again each time the tab is reopened.
  let { app }: { app: AppName } = $props();

  let data = $state<HistoryPage | null>(null);
  let error = $state('');
  let loading = $state(false);

  async function load(page: number) {
    loading = true;
    try {
      data = await get<HistoryPage>(`/api/history?app=${app}&page=${page}&page_size=10`);
      error = '';
    } catch (e) {
      error = message(e);
    } finally {
      loading = false;
    }
  }
  load(1);
</script>

{#if error}
  <p class="error small">{error}</p>
{:else if !data}
  <p class="muted small">Loading…</p>
{:else if data.total_entries === 0}
  <p class="muted small">No {appTitles[app]} history yet. Searches show up here once a cycle has run.</p>
{:else}
  <div class="table-wrap" class:busy={loading}><HistoryTable entries={data.entries} /></div>
  <div class="pager small">
    <button onclick={() => load(1)} disabled={loading || data.current_page <= 1}>First</button>
    <button onclick={() => load(data!.current_page - 1)} disabled={loading || data.current_page <= 1}>Previous</button>
    <span class="muted">Page {data.current_page} of {data.total_pages}</span>
    <button onclick={() => load(data!.current_page + 1)} disabled={loading || data.current_page >= data.total_pages}>Next</button>
    <span class="spacer"></span>
    <a href="/history">All history</a>
  </div>
{/if}

<style>
  .table-wrap.busy { opacity: 0.6; }
  .pager { display: flex; align-items: center; gap: 0.75rem; margin-top: 0.75rem; }
  .spacer { flex: 1; }
</style>
