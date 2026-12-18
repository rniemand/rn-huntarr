<script lang="ts">
  import { get, message } from '../lib/api';
  import { appTitles, type AppName } from '../lib/settings';
  import HistoryTable, { type HistoryPage } from './HistoryTable.svelte';
  import Pager from './Pager.svelte';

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
  <div class="skeleton small" role="status" aria-label="Loading"></div>
{:else if data.total_entries === 0}
  <p class="muted small">No {appTitles[app]} history yet. Searches show up here once a cycle has run.</p>
{:else}
  <div class="table-wrap" class:busy={loading}><HistoryTable entries={data.entries} /></div>
  <Pager page={data.current_page} pages={data.total_pages} onpage={load} disabled={loading}>
    <span class="spacer"></span>
    <a href="/history">All history</a>
  </Pager>
{/if}

<style>
  .table-wrap.busy { opacity: 0.6; }
</style>
