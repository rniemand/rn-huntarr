<script lang="ts">
  import { untrack } from 'svelte';
  import { api, get, message, post } from '../lib/api';
  import type { SabHistoryItem, SabHistoryResult, SabInstance } from '../lib/sabnzbd';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';
  import Pager from './Pager.svelte';
  import Modal from './Modal.svelte';
  import * as icons from '../lib/icons';
  import { poller } from '../lib/poll';
  import { every } from '../lib/refresh.svelte';
  import LoadError from './LoadError.svelte';

  // SAB-08: the History tab of the Home SABnzbd card. Mounted only while the tab is open, like AppHistory.
  // ontotal: the entry count after each load, for the tab's count (SAB-10). polling: reload the page shown every
  // sabnzbd_history_refresh seconds (REFRESH-01) while true (the card on screen in a visible browser tab).
  let { instance, polling = false, ontotal }: { instance: SabInstance; polling?: boolean; ontotal?: (total: number) => void } = $props();

  let result = $state<SabHistoryResult | null>(null);
  let failed = $state(''); // HIST-15: the last look failed; the page before it stays
  let loading = $state(false);

  // Filters (SABnzbd's own search, one category, failed only), kept in this browser.
  const filtersKey = 'rn-huntarr.home.sab-history-filters';
  type Filters = { search: string; category: string; failed: boolean };
  const savedFilters = (() => {
    try { return JSON.parse(localStorage.getItem(filtersKey) ?? 'null') as Partial<Filters> | null; } catch { return null; }
  })();
  let filters = $state<Filters>({
    search: typeof savedFilters?.search === 'string' ? savedFilters.search : '',
    category: typeof savedFilters?.category === 'string' ? savedFilters.category : '',
    failed: savedFilters?.failed === true,
  });
  $effect(() => localStorage.setItem(filtersKey, JSON.stringify(filters)));
  const filtered = $derived(filters.search.trim() !== '' || filters.category !== '' || filters.failed);
  let categories = $state<string[]>([]);
  get<{ categories: string[] | null }>(untrack(() => `/api/sabnzbd/instances/${instance.id}/categories`))
    .then((r) => (categories = (r.categories ?? []).filter((c) => c !== '*')))
    .catch(() => {}); // the filter just offers no categories

  let typing: ReturnType<typeof setTimeout> | undefined;
  function searchChanged() {
    clearTimeout(typing);
    typing = setTimeout(() => load(1), 300);
  }
  function clearFilters() {
    filters = { search: '', category: '', failed: false };
    load(1);
  }

  let latest = 0; // a slow answer to an older filter must not replace a newer one
  let asked = 1;
  async function load(page: number) {
    asked = page;
    const mine = ++latest;
    loading = true;
    try {
      const q = new URLSearchParams({ page: String(page), page_size: '10' });
      if (filters.search.trim()) q.set('search', filters.search.trim());
      if (filters.category) q.set('category', filters.category);
      if (filters.failed) q.set('failed_only', 'true');
      const r = await get<SabHistoryResult>(`/api/sabnzbd/instances/${instance.id}/history?${q}`);
      if (mine !== latest) return;
      // The history shrank past the saved page: show its last page instead.
      if (r.history && r.history.entries.length === 0 && page > 1 && r.history.total_entries > 0) return load(r.history.total_pages);
      if (r.history || !data) result = r;
      failed = r.history || !data ? '' : (r.error ?? 'SABnzbd could not be read.');
      if (r.history) localStorage.setItem(pageKey, String(r.history.current_page));
      if (r.history) ontotal?.(r.history.total_entries);
    } catch (e) {
      if (mine !== latest) return;
      if (data) failed = message(e);
      else result = { online: false, error: message(e), history: null };
    } finally {
      if (mine === latest) loading = false;
    }
  }
  const pageKey = 'rn-huntarr.home.sab-history-page'; // kept in this browser; a filter change starts again at 1
  load(Math.max(1, Number(localStorage.getItem(pageKey)) || 1));
  // Not while a load is under way (paging, a filter change) or an entry is being deleted.
  const poll = poller(() => !loading && !deleting && load(data?.current_page ?? 1), every('sabnzbd_history_refresh'));
  $effect(() => {
    if (polling) return untrack(() => poll.start());
  });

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
    const item = deleting; // the dialog may be closed before the answer
    busy = true;
    try {
      await api('DELETE', `/api/sabnzbd/instances/${instance.id}/history/${encodeURIComponent(item.id)}`);
      toast(`Deleted ${item.name} from ${instance.name}'s history.`);
      // The last entry of a later page takes the page with it.
      const page = data.entries.length === 1 && data.current_page > 1 ? data.current_page - 1 : data.current_page;
      if (deleting === item) deleting = null;
      await load(page);
    } catch (e) {
      if (deleting) deleteError = message(e);
      else toast(message(e), false);
    } finally {
      busy = false;
    }
  }

  // SAB-23: SABnzbd takes a failed download out of its history and back into its queue.
  let retrying = $state('');
  async function retry(item: SabHistoryItem) {
    retrying = item.id;
    try {
      await post(`/api/sabnzbd/instances/${instance.id}/history/${encodeURIComponent(item.id)}/retry`);
      toast(`${item.name} is back in SABnzbd's queue.`);
    } catch (e) {
      toast(message(e), false);
    } finally {
      retrying = '';
    }
    await load(data?.current_page ?? 1);
  }

  const tone = (status: string) => (status === 'Completed' ? 'good' : status === 'Failed' ? 'bad' : 'muted');
  const data = $derived(result?.history ?? null);
</script>

{#if data && (data.total_entries > 0 || filtered)}
  <div class="filters small">
    <input type="search" class="small" placeholder="Search names" aria-label="Search SABnzbd history" maxlength="200"
      bind:value={filters.search} oninput={searchChanged} />
    <select class="small" bind:value={filters.category} onchange={() => load(1)} aria-label="SABnzbd history category">
      <option value="">All categories</option>
      {#each categories as c (c)}<option value={c}>{c}</option>{/each}
      {#if filters.category && !categories.includes(filters.category)}<option value={filters.category}>{filters.category}</option>{/if}
    </select>
    <label class="check"><input type="checkbox" bind:checked={filters.failed} onchange={() => load(1)} /> Failed only</label>
    {#if filtered}<button type="button" class="link small" onclick={clearFilters}>Clear filters</button>{/if}
  </div>
{/if}

{#if failed}<LoadError small text={`Couldn't refresh: ${failed} Showing the last known page.`} retry={() => load(asked)} />{/if}
{#if !result}
  <div class="skeleton small" role="status" aria-label="Loading"></div>
{:else if !data}
  <LoadError small text={result.error ?? 'SABnzbd could not be read.'} retry={() => load(asked)} />
{:else if data.total_entries === 0}
  <p class="muted small">{filtered ? 'No history entries match the filters.' : 'SABnzbd has no history yet.'}</p>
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
              {#if item.can_retry}<IconButton icon={icons.refresh} text="Retry" label={`Download ${item.name} again`} busy={retrying === item.id} disabled={!!retrying || busy} onclick={() => retry(item)} />{/if}
              <IconButton icon={icons.trash} tone="danger" label="Delete this entry from SABnzbd's history" disabled={busy}
                onclick={() => askDelete(item)} />
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  <Pager page={data.current_page} pages={data.total_pages} onpage={load} disabled={loading} />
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
  .row-action { width: 1%; text-align: right; white-space: nowrap; }
  .item-name { word-break: break-word; }
  .fail { display: block; font-weight: normal; color: var(--error); } /* was only in the badge's tooltip (MOB-11) */
  .table-wrap.busy { opacity: 0.6; }
  .filters { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; margin-bottom: 0.5rem; }
  .filters input[type='search'] { flex: 1 1 12rem; min-width: 0; }
</style>
