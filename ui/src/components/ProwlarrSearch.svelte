<script lang="ts">
  import { untrack } from 'svelte';
  import { get, post, message } from '../lib/api';
  import { bytes, type SabInstance } from '../lib/sabnzbd';
  import IconButton from './IconButton.svelte';
  import * as icons from '../lib/icons';

  // PSRCH-01..05: search Prowlarr's usenet indexers from its Home card and send a result to the primary SABnzbd
  // (SAB-06) in a chosen category. The category is kept in this browser, so several searches queue quickly.
  let { sab }: { sab: SabInstance } = $props();

  interface Result { id: string; title: string; indexer: string; size: number; publish_date: string | null; grabs: number | null }
  const categoryKey = 'rn-huntarr.prowlarr.category';

  let query = $state('');
  let results = $state<Result[] | null>(null);
  let searched = $state('');
  let searching = $state(false);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let sending = $state<string | null>(null);
  let sent = $state<Record<string, true>>({});
  let categories = $state<string[]>([]);
  let category = $state(localStorage.getItem(categoryKey) ?? '*');
  // Prowlarr's own (Newznab) categories narrow the search; none chosen searches them all.
  let searchCats = $state<{ id: number; name: string }[]>([]);
  const searchCatKey = 'rn-huntarr.prowlarr.search-category';
  let searchCat = $state(localStorage.getItem(searchCatKey) ?? '');
  $effect(() => localStorage.setItem(searchCatKey, searchCat));
  const searchCatId = $derived(searchCats.find((c) => c.name.toLowerCase() === searchCat.trim().toLowerCase())?.id);
  const badCat = $derived(searchCat.trim() !== '' && searchCatId === undefined);
  $effect(() => localStorage.setItem(categoryKey, category));

  get<{ online: boolean; error: string | null; categories: string[] | null }>(untrack(() => `/api/sabnzbd/instances/${sab.id}/categories`))
    .then((r) => {
      categories = r.categories ?? [];
      if (!r.online) error = `SABnzbd categories: ${r.error}`;
      else if (categories.length && !categories.includes(category)) category = categories[0]; // the saved one was removed in SABnzbd
    })
    .catch((e) => (error = message(e)));
  get<{ id: number; name: string }[]>('/api/prowlarr/categories')
    .then((r) => (searchCats = r))
    .catch((e) => (error = `Prowlarr categories: ${message(e)}`));

  async function search(e: SubmitEvent) {
    e.preventDefault();
    if (!query.trim() || badCat) return;
    searching = true;
    error = '';
    note = null;
    try {
      results = await get<Result[]>(`/api/prowlarr/search?query=${encodeURIComponent(query.trim())}${searchCatId !== undefined ? `&category=${searchCatId}` : ''}`);
      searched = query.trim();
      sent = {};
    } catch (err) {
      error = message(err);
    } finally {
      searching = false;
    }
  }

  async function send(r: Result) {
    sending = r.id;
    note = null;
    try {
      const res = await post<{ message: string }>('/api/prowlarr/send', { id: r.id, category });
      sent[r.id] = true;
      note = { ok: true, text: `${r.title}: ${res.message}` };
    } catch (err) {
      note = { ok: false, text: message(err) };
    } finally {
      sending = null;
    }
  }

  function clear() {
    [results, searched, error, note, sent] = [null, '', '', null, {}];
  }

  const label = (c: string) => (c === '*' ? 'Default' : c);
  function age(iso: string | null) {
    if (!iso) return '—';
    const days = Math.floor((Date.now() - Date.parse(iso)) / 86_400_000);
    return days < 1 ? 'today' : days < 365 ? `${days} d` : `${(days / 365).toFixed(1)} y`;
  }
</script>

<form class="psearch" onsubmit={search}>
  <input type="search" class="small" bind:value={query} placeholder="Search Prowlarr" aria-label="Search Prowlarr" maxlength="200" />
  <!-- a datalist gives the browser's own type-to-filter list -->
  <input type="search" class="small pcat" list="prowlarr-cats" bind:value={searchCat} placeholder="All categories"
    aria-label="Prowlarr category to search" aria-invalid={badCat} title={badCat ? 'Pick a category from the list' : 'Prowlarr category to search'} />
  <datalist id="prowlarr-cats">{#each searchCats as c (c.id)}<option value={c.name}></option>{/each}</datalist>
  <select class="small" bind:value={category} aria-label={`SABnzbd category for ${sab.name}`} title={`SABnzbd category (${sab.name})`}>
    {#each categories.length ? categories : [category] as c (c)}<option value={c}>{label(c)}</option>{/each}
  </select>
  <button class="primary small" disabled={searching || !query.trim() || badCat}>{searching ? 'Searching…' : 'Search'}</button>
  {#if results}<button type="button" class="small" onclick={clear}>Clear results</button>{/if}
</form>

{#if error}<p class="error small" role="alert">{error}</p>{/if}
{#if note}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}

{#if results}
  {#if results.length === 0}
    <p class="muted small">No usenet results for “{searched}”.</p>
  {:else}
    <div class="table-wrap presults">
      <table class="small">
        <thead><tr><th>Title</th><th>Indexer</th><th>Size</th><th>Age</th><th></th></tr></thead>
        <tbody>
          {#each results as r (r.id)}
            <tr>
              <td class="title">{r.title}</td>
              <td class="muted">{r.indexer}</td>
              <td class="muted nowrap">{bytes(r.size)}</td>
              <td class="muted nowrap" title={r.publish_date ? new Date(r.publish_date).toLocaleString() : ''}>{age(r.publish_date)}</td>
              <td class="row-action">
                {#if sent[r.id]}
                  <span class="badge good">Sent</span>
                {:else}
                  <IconButton icon={icons.download} text="Send" label={`Send to ${sab.name} in ${label(category)}`}
                    disabled={sending !== null} onclick={() => send(r)} />
                {/if}
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
    <p class="muted small">{results.length} usenet {results.length === 1 ? 'result' : 'results'} for “{searched}”</p>
  {/if}
{/if}

<style>
  /* row: the global form style (app.css) is a column, which stretched the search box into a tall block */
  .psearch { display: flex; flex-direction: row; flex-wrap: wrap; gap: 0.5rem; align-items: center; margin-top: 0.6rem; }
  .psearch input { flex: 1 1 12rem; min-width: 0; }
  .psearch .pcat { flex: 0 1 11rem; }
  .presults { max-height: 22rem; overflow: auto; margin-top: 0.5rem; }
  .title { word-break: break-word; }
  .nowrap { white-space: nowrap; }
  .row-action { width: 1%; text-align: right; white-space: nowrap; }
  .presults :global(.icon-btn:has(.icon-text)) { width: auto; }
</style>
