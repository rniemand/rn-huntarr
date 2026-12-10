<script lang="ts">
  import { get, message } from '../lib/api';
  import type { SabHistoryResult, SabInstance } from '../lib/sabnzbd';

  // SAB-08: the History tab of the Home SABnzbd card. Mounted only while the tab is open, like AppHistory.
  let { instance }: { instance: SabInstance } = $props();

  let result = $state<SabHistoryResult | null>(null);
  let loading = $state(false);

  async function load(page: number) {
    loading = true;
    try {
      result = await get<SabHistoryResult>(`/api/sabnzbd/instances/${instance.id}/history?page=${page}&page_size=10`);
    } catch (e) {
      result = { online: false, error: message(e), history: null };
    } finally {
      loading = false;
    }
  }
  load(1);

  const tone = (status: string) => (status === 'Completed' ? 'good' : status === 'Failed' ? 'bad' : 'muted');
  const data = $derived(result?.history ?? null);
</script>

{#if !result}
  <p class="muted small">Loading…</p>
{:else if !data}
  <p class="error small">{result.error ?? 'SABnzbd could not be read.'}</p>
{:else if data.total_entries === 0}
  <p class="muted small">SABnzbd has no history yet.</p>
{:else}
  <div class="table-wrap" class:busy={loading}>
    <table class="small">
      <thead>
        <tr><th>Name</th><th>Status</th><th>Size</th><th>Category</th><th>Completed</th></tr>
      </thead>
      <tbody>
        {#each data.entries as item (item.id)}
          <tr>
            <td class="name">{item.name}</td>
            <td><span class="badge {tone(item.status)}" title={item.fail_message ?? undefined}>{item.status}</span></td>
            <td>{item.size}</td>
            <td>{item.category ?? '—'}</td>
            <td class="muted" title={item.completed ? new Date(item.completed).toLocaleString() : undefined}>{item.how_long_ago || '—'}</td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  <div class="pager small">
    <button onclick={() => load(data!.current_page - 1)} disabled={loading || data.current_page <= 1}>Previous</button>
    <span class="muted">Page {data.current_page} of {data.total_pages}</span>
    <button onclick={() => load(data!.current_page + 1)} disabled={loading || data.current_page >= data.total_pages}>Next</button>
  </div>
{/if}

<style>
  .table-wrap.busy { opacity: 0.6; }
  .pager { display: flex; align-items: center; gap: 0.75rem; margin-top: 0.75rem; }
</style>
