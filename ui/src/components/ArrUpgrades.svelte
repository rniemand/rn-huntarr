<script lang="ts">
  import { untrack } from 'svelte';
  import { get, post, message } from '../lib/api';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';
  import * as icons from '../lib/icons';

  // UPG-01/02: the Upgrades tab of a Home app card: every item the upgrade hunt will search at some point, searched,
  // sorted and paged here (the API returns the whole list). Mounted only while the tab is open, like AppHistory.
  let { app, instances }: { app: AppName; instances: InstanceStatus[] } = $props();

  interface Item { id: number; name: string; date: string | null; link: string | null }
  const PAGE_SIZE = 10;
  const dateLabel: Record<AppName, string> = { sonarr: 'Aired', radarr: 'Released', lidarr: 'Released' };

  let chosen = $state(untrack(() => instances[0]?.instance_id ?? ''));
  let items = $state<Item[] | null>(null);
  let error = $state('');
  let search = $state('');
  let sort = $state<'name' | 'date'>('name');
  let desc = $state(false);
  let page = $state(1);

  // (Re)loads on mount and whenever another instance is chosen; an answer for an earlier choice is dropped.
  $effect(() => {
    const id = chosen;
    items = null;
    error = '';
    page = 1;
    get<Item[]>(`/api/instances/${id}/upgrades`)
      .then((list) => id === chosen && (items = list))
      .catch((e) => id === chosen && (error = message(e)));
  });

  const shown = $derived.by(() => {
    const q = search.trim().toLowerCase();
    const list = (items ?? []).filter((i) => !q || i.name.toLowerCase().includes(q));
    const key = (i: Item) => (sort === 'name' ? i.name.toLowerCase() : (i.date ?? ''));
    list.sort((a, b) => (key(a) < key(b) ? -1 : key(a) > key(b) ? 1 : 0) * (desc ? -1 : 1));
    return list;
  });
  const pages = $derived(Math.max(1, Math.ceil(shown.length / PAGE_SIZE)));
  const pageItems = $derived(shown.slice((Math.min(page, pages) - 1) * PAGE_SIZE, Math.min(page, pages) * PAGE_SIZE));

  function sortBy(column: 'name' | 'date') {
    desc = sort === column ? !desc : false;
    sort = column;
    page = 1;
  }
  const ariaSort = (column: 'name' | 'date') => (sort !== column ? 'none' : desc ? 'descending' : 'ascending');

  // UPG-02: unmonitor one item, after a confirmation modal.
  let ignoring = $state<Item | null>(null);
  let ignoreError = $state('');
  let busy = $state(false);
  const instanceName = $derived(instances.find((i) => i.instance_id === chosen)?.name ?? appTitles[app]);

  async function confirmIgnore(event: SubmitEvent) {
    event.preventDefault();
    if (!ignoring) return;
    busy = true;
    try {
      await post(`/api/instances/${chosen}/upgrades/${ignoring.id}/ignore`);
      const gone = ignoring.id;
      items = items?.filter((i) => i.id !== gone) ?? null;
      ignoring = null;
    } catch (e) {
      ignoreError = message(e);
    } finally {
      busy = false;
    }
  }

  const day = (iso: string | null) => (iso ? new Date(iso).toLocaleDateString() : '—');
</script>

<div class="upg-head small">
  {#if instances.length > 1}
    <label class="pick">
      <span class="muted">Instance</span>
      <select bind:value={chosen}>
        {#each instances as i (i.instance_id)}<option value={i.instance_id}>{i.name}</option>{/each}
      </select>
    </label>
  {/if}
  <input type="search" class="grow" bind:value={search} oninput={() => (page = 1)} placeholder="Search" aria-label="Search upgrades" />
  {#if items}<span class="muted">{items.length.toLocaleString()} to upgrade</span>{/if}
</div>

{#if error}
  <p class="error small">{error}</p>
{:else if !items}
  <p class="muted small">Loading…</p>
{:else if items.length === 0}
  <p class="muted small">Nothing to upgrade: every monitored item meets its quality cutoff.</p>
{:else if shown.length === 0}
  <p class="muted small">No upgrade matches this search.</p>
{:else}
  <div class="table-wrap">
    <table class="small">
      <thead>
        <tr>
          <th aria-sort={ariaSort('name')}><button type="button" class="link" onclick={() => sortBy('name')}>Name</button></th>
          <th aria-sort={ariaSort('date')}><button type="button" class="link" onclick={() => sortBy('date')}>{dateLabel[app]}</button></th>
          <th></th>
        </tr>
      </thead>
      <tbody>
        {#each pageItems as item (item.id)}
          <tr>
            <td class="name">
              {#if item.link}
                <a href={item.link} target="_blank" rel="noopener noreferrer" title={`Open in ${instanceName}`}>{item.name}</a>
              {:else}{item.name}{/if}
            </td>
            <td class="muted">{day(item.date)}</td>
            <td class="row-action">
              <IconButton icon={icons.ignore} tone="danger" label={`Stop upgrading: unmonitor in ${appTitles[app]}`} disabled={busy}
                onclick={() => { ignoreError = ''; ignoring = item; }} />
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  <div class="pager small">
    <button onclick={() => page--} disabled={page <= 1}>Previous</button>
    <span class="muted">Page {Math.min(page, pages)} of {pages}</span>
    <button onclick={() => page++} disabled={page >= pages}>Next</button>
  </div>
{/if}

<Modal bind:open={() => ignoring !== null, (v) => { if (!v) ignoring = null; }} title="Ignore upgrade">
  <form onsubmit={confirmIgnore}>
    <p>Stop upgrading <strong class="item-name">{ignoring?.name}</strong>?</p>
    <p class="muted small">This unmonitors it in {instanceName}, so neither RnHuntarr nor {appTitles[app]} will search for it again.
      Monitor it in {appTitles[app]} to undo.</p>
    {#if ignoreError}<p class="error small" role="alert">{ignoreError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (ignoring = null)}>Cancel</button>
      <button class="danger" disabled={busy}>Ignore</button>
    </div>
  </form>
</Modal>

<style>
  .upg-head { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; margin-bottom: 0.5rem; }
  .pick { display: flex; flex-direction: row; align-items: center; gap: 0.5rem; }
  .pick select { width: auto; padding-block: 0.2rem; }
  .grow { flex: 1; min-width: 10rem; padding-block: 0.2rem; }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  .row-action { width: 1%; text-align: right; }
  .item-name { word-break: break-word; }
  .table-wrap { overflow-x: auto; }
  .pager { display: flex; align-items: center; gap: 0.75rem; margin-top: 0.75rem; }
</style>
