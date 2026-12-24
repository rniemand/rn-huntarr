<script lang="ts">
  import { get, message } from '../lib/api';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import HistoryTable, { type HistoryPage } from './HistoryTable.svelte';
  import Pager from './Pager.svelte';
  import LoadError from './LoadError.svelte';

  // STAT-06: the History tab of a Home app card. Mounted only while the tab is open, so it loads on first view
  // and again each time the tab is reopened.
  // instance (HOME-15): only its searches; left out, the whole app's.
  // onall: opens Home's History tab (HOME-17)
  let { app, instance, onall }: { app: AppName; instance?: InstanceStatus; onall: () => void } = $props();

  let data = $state<HistoryPage | null>(null);
  let error = $state('');
  let loading = $state(false);
  let asked = 1;

  async function load(page: number) {
    loading = true;
    asked = page;
    try {
      data = await get<HistoryPage>(`/api/history?app=${app}${instance ? `&instance_id=${instance.instance_id}` : ''}&page=${page}&page_size=10`);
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
  <LoadError small text={error} retry={() => load(asked)} />
{:else if !data}
  <div class="skeleton small" role="status" aria-label="Loading"></div>
{:else if data.total_entries === 0}
  <p class="muted small">No {instance?.name ?? appTitles[app]} history yet. Searches show up here once a cycle has run.</p>
{:else}
  <div class="table-wrap" class:busy={loading}><HistoryTable entries={data.entries} /></div>
  <Pager page={data.current_page} pages={data.total_pages} onpage={load} disabled={loading}>
    <span class="spacer"></span>
    <button type="button" class="link" onclick={onall}>All history</button>
  </Pager>
{/if}

<style>
  .table-wrap.busy { opacity: 0.6; }
</style>
