<script lang="ts">
  import { api, get, message } from '../lib/api';
  import type { SabHistoryItem, SabHistoryResult, SabInstance } from '../lib/sabnzbd';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';
  import * as icons from '../lib/icons';

  // SAB-08: the History tab of the Home SABnzbd card. Mounted only while the tab is open, like AppHistory.
  // ontotal: the entry count after each load, for the tab's count (SAB-10).
  let { instance, ontotal }: { instance: SabInstance; ontotal?: (total: number) => void } = $props();

  let result = $state<SabHistoryResult | null>(null);
  let loading = $state(false);

  async function load(page: number) {
    loading = true;
    try {
      result = await get<SabHistoryResult>(`/api/sabnzbd/instances/${instance.id}/history?page=${page}&page_size=10`);
      if (result.history) ontotal?.(result.history.total_entries);
    } catch (e) {
      result = { online: false, error: message(e), history: null };
    } finally {
      loading = false;
    }
  }
  load(1);

  // SAB-09: delete one entry, after a confirmation modal.
  let deleting = $state<SabHistoryItem | null>(null);
  let deleteError = $state('');
  let busy = $state(false);

  function askDelete(item: SabHistoryItem) {
    deleteError = '';
    deleting = item;
  }

  async function confirmDelete(event: SubmitEvent) {
    event.preventDefault();
    if (!deleting || !data) return;
    busy = true;
    try {
      await api('DELETE', `/api/sabnzbd/instances/${instance.id}/history/${encodeURIComponent(deleting.id)}`);
      // The last entry of a later page takes the page with it.
      const page = data.entries.length === 1 && data.current_page > 1 ? data.current_page - 1 : data.current_page;
      deleting = null;
      await load(page);
    } catch (e) {
      deleteError = message(e);
    } finally {
      busy = false;
    }
  }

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
    <table class="small stack">
      <thead>
        <tr><th>Name</th><th>Status</th><th>Size</th><th>Category</th><th>Completed</th><th></th></tr>
      </thead>
      <tbody>
        {#each data.entries as item (item.id)}
          <tr>
            <td class="name primary">{item.name}{#if item.fail_message}<span class="fail small">{item.fail_message}</span>{/if}</td>
            <td><span class="badge {tone(item.status)}" title={item.fail_message ?? undefined}>{item.status}</span></td>
            <td>{item.size}</td>
            <td data-label="Category">{item.category ?? '—'}</td>
            <td class="muted" title={item.completed ? new Date(item.completed).toLocaleString() : undefined}>{item.how_long_ago || '—'}</td>
            <td class="row-action">
              <IconButton icon={icons.trash} tone="danger" label="Delete this entry from SABnzbd's history" disabled={busy}
                onclick={() => askDelete(item)} />
            </td>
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

<Modal bind:open={() => deleting !== null, (v) => { if (!v) deleting = null; }} title="Delete history entry">
  <form onsubmit={confirmDelete}>
    <p>Delete <strong class="item-name">{deleting?.name}</strong> from {instance.name}'s history?</p>
    <p class="muted small">This only removes the entry; downloaded files stay where they are. It cannot be undone.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (deleting = null)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete</button>
    </div>
  </form>
</Modal>

<style>
  .row-action { width: 1%; text-align: right; }
  .item-name { word-break: break-word; }
  .fail { display: block; font-weight: normal; color: var(--error); } /* was only in the badge's tooltip (MOB-11) */
  .table-wrap.busy { opacity: 0.6; }
  .pager { display: flex; align-items: center; gap: 0.75rem; margin-top: 0.75rem; }
</style>
