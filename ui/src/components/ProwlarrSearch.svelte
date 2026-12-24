<script lang="ts">
  import { untrack, type Snippet } from 'svelte';
  import { get, post, message } from '../lib/api';
  import { bytes, type SabInstance } from '../lib/sabnzbd';
  import IconButton from './IconButton.svelte';
  import Tabs from './Tabs.svelte';
  import ProwlarrSent from './ProwlarrSent.svelte';
  import * as icons from '../lib/icons';
  import { toast } from '../lib/toast.svelte';
  import Count from './Count.svelte';
  import LoadError from './LoadError.svelte';

  // PSRCH-01..05: search Prowlarr's usenet indexers from its Home card and send a result to the primary SABnzbd
  // (SAB-06) in a chosen category. The category is kept in this browser, so several searches queue quickly.
  // `children` is the Home card's header: with it, the tabs get their own card and it heads the one below, with `numbers` (the tiles) above both.
  // PSRCH-11: `track` is a missing track ("artist title") to search for at once, in Prowlarr's Audio category. Its choices are
  // saved apart from the main search's, so neither changes the other.
  // `numbers` gets this search's Sent and History tiles (HOME-07) to put among its own.
  let { sab, children, numbers, track }: { sab: SabInstance; children?: Snippet; numbers?: Snippet<[Snippet]>; track?: string } = $props();
  const forTrack = untrack(() => track);
  const store = (name: string) => `rn-huntarr.prowlarr.${forTrack ? 'track.' : ''}${name}`;

  // sent_at (PSRCH-06): when a release with this title was last sent to SABnzbd, so it isn't downloaded twice.
  interface Result { id: string; title: string; indexer: string; size: number; publish_date: string | null; grabs: number | null; sent_at?: string | null;
    category?: string | null; category_id?: number | null } // category: PSRCH-08, category_id: PSRCH-09
  const categoryKey = store('category');

  const queryKey = store('query');
  let query = $state(forTrack ?? localStorage.getItem(queryKey) ?? '');
  $effect(() => localStorage.setItem(queryKey, query));
  // The last results, kept in this browser while the server can still send them (ResultLifetime: 2 h).
  const resultsKey = store('results');
  const resultLifetime = 2 * 3_600_000;
  type Saved = { at: number; searched: string; results: Result[]; sent: Record<string, true> };
  const saved = (() => {
    if (forTrack) return null;
    try {
      const v = JSON.parse(localStorage.getItem(resultsKey) ?? 'null') as Saved | null;
      return v && Array.isArray(v.results) && Date.now() - v.at < resultLifetime ? v : null;
    } catch { return null; }
  })();
  let results = $state<Result[] | null>(saved?.results ?? null);
  let searched = $state(saved?.searched ?? '');
  let searchedAt = saved?.at ?? 0;
  let searching = $state(false);
  let error = $state('');
  let sending = $state<string | null>(null);
  let sent = $state<Record<string, true>>(saved?.sent ?? {});
  $effect(() => {
    if (results) localStorage.setItem(resultsKey, JSON.stringify({ at: searchedAt, searched, results, sent } satisfies Saved));
    else localStorage.removeItem(resultsKey);
  });
  let categories = $state<string[]>([]);
  let category = $state(localStorage.getItem(categoryKey) ?? '*');
  // Prowlarr's own (Newznab) categories narrow the search; none chosen searches them all.
  let searchCats = $state<{ id: number; name: string }[]>([]);
  const searchCatKey = store('search-category');
  let searchCat = $state(forTrack ? 'Audio' : localStorage.getItem(searchCatKey) ?? '');
  $effect(() => localStorage.setItem(searchCatKey, searchCat));
  const searchCatId = $derived(searchCats.find((c) => c.name.toLowerCase() === searchCat.trim().toLowerCase())?.id);
  // One indexer to search, or all of them ('').
  let indexers = $state<{ id: number; name: string }[]>([]);
  const indexerKey = store('search-indexer');
  let indexer = $state(forTrack ? '' : localStorage.getItem(indexerKey) ?? '');
  $effect(() => localStorage.setItem(indexerKey, indexer));
  const badCat = $derived(searchCat.trim() !== '' && searchCatId === undefined);
  const noCategory = localStorage.getItem(categoryKey) === null;
  $effect(() => localStorage.setItem(categoryKey, category));

  // The lists to choose from; the search's own errors are apart, as it clears them.
  let listError = $state('');
  const loadLists = () => Promise.all([
    get<{ online: boolean; error: string | null; categories: string[] | null }>(untrack(() => `/api/sabnzbd/instances/${sab.id}/categories`))
      .then((r) => {
        categories = r.categories ?? [];
        // a first track search: the category Lidarr most likely watches
        if (forTrack && noCategory) category = categories.find((c) => /music|lidarr|audio/i.test(c)) ?? category;
        if (!r.online) listError = `SABnzbd categories: ${r.error}`;
        else if (categories.length && !categories.includes(category)) category = categories[0]; // the saved one was removed in SABnzbd
      })
      .catch((e) => (listError = `SABnzbd categories: ${message(e)}`)),
    get<{ id: number; name: string }[]>('/api/prowlarr/indexers')
      .then((r) => {
        indexers = r;
        if (!r.some((x) => String(x.id) === indexer)) indexer = ''; // the saved one was removed or disabled in Prowlarr
      })
      .catch((e) => (listError = `Prowlarr indexers: ${message(e)}`)),
    get<{ id: number; name: string }[]>('/api/prowlarr/categories')
      .then((r) => {
        searchCats = r;
        if (forTrack && !results) run();
      })
      .catch((e) => (listError = `Prowlarr categories: ${message(e)}`)),
  ]);
  loadLists();

  // Click a heading to sort (as LIB-20): size and grabs biggest first, age newest first, text A–Z; a third click returns to newest first.
  type Column = 'title' | 'category' | 'indexer' | 'size' | 'grabs' | 'age';
  const columns: [Column, string][] = [['title', 'Title'], ['category', 'Category'], ['indexer', 'Indexer'], ['size', 'Size'], ['grabs', 'Grabs'], ['age', 'Age']];
  const key: Record<Column, (r: Result) => string | number> = {
    title: (r) => r.title.toLowerCase(),
    category: (r) => (r.category ?? '').toLowerCase(),
    indexer: (r) => r.indexer.toLowerCase(),
    size: (r) => r.size,
    grabs: (r) => r.grabs ?? -1,
    age: (r) => -(r.publish_date ? Date.parse(r.publish_date) : 0),
  };
  const text = (c: Column) => c !== 'size' && c !== 'grabs';
  const sortKey = 'rn-huntarr.prowlarr.sort';
  const savedSort = (() => {
    try { return JSON.parse(localStorage.getItem(sortKey) ?? 'null') as { sort?: unknown; desc?: unknown } | null; } catch { return null; }
  })();
  let sort = $state<Column | null>(columns.some(([c]) => c === savedSort?.sort) ? (savedSort!.sort as Column) : null);
  let desc = $state(savedSort?.desc === true);
  $effect(() => localStorage.setItem(sortKey, JSON.stringify({ sort, desc })));
  function sortBy(c: Column) {
    if (sort !== c) [sort, desc] = [c, !text(c)];
    else if (desc === text(c)) sort = null; // both directions seen: back to the server's order
    else desc = !desc;
  }
  const ariaSort = (c: Column) => (sort !== c ? 'none' : desc ? 'descending' : 'ascending');
  // PSRCH-12: narrow the results by words in the name or indexer
  let words = $state('');
  const kept = $derived.by(() => {
    const w = words.toLowerCase().split(/\s+/).filter(Boolean);
    return (results ?? []).filter((r) => w.every((x) => `${r.title} ${r.indexer}`.toLowerCase().includes(x)));
  });
  const shown = $derived.by(() => {
    if (!sort) return kept;
    const k = key[sort];
    return [...kept].sort((a, b) => (k(a) < k(b) ? -1 : k(a) > k(b) ? 1 : 0) * (desc ? -1 : 1));
  });

  // No term: allowed with a category, which lists that category's latest releases.
  const canSearch = $derived(!badCat && (query.trim() !== '' || searchCatId !== undefined));

  const searchTabs = [['search', 'Search'], ['history', 'History'], ['sent', 'Sent']] as const; // Sent: PSRCH-06
  // HOME-07: always opens on Search, the common case
  let searchTab = $state<(typeof searchTabs)[number][0]>('search');
  let sentCount = $state<number | null>(null);
  const loadSentCount = () => get<number>('/api/prowlarr/sent/count').then((n) => (sentCount = n)).catch(() => {});
  if (untrack(() => numbers)) loadSentCount();

  // Search history, newest first, kept in this browser; a repeat search moves to the top.
  interface Past { query: string; category: string; indexer: string; indexer_name: string; results: number; at: number }
  const historyKey = 'rn-huntarr.prowlarr.history';
  const historyMax = 50;
  let history = $state<Past[]>((() => {
    try {
      const v = JSON.parse(localStorage.getItem(historyKey) ?? '[]');
      return Array.isArray(v) ? v.filter((h) => h && typeof h.query === 'string' && typeof h.at === 'number') : [];
    } catch { return []; }
  })());
  $effect(() => localStorage.setItem(historyKey, JSON.stringify(history)));
  const same = (a: Past, b: Pick<Past, 'query' | 'category' | 'indexer'>) =>
    a.query.toLowerCase() === b.query.toLowerCase() && a.category === b.category && a.indexer === b.indexer;
  function remember(found: number) {
    const entry: Past = { query: query.trim(), category: searchCat.trim(), indexer,
      indexer_name: indexers.find((x) => String(x.id) === indexer)?.name ?? '', results: found, at: Date.now() };
    history = [entry, ...history.filter((h) => !same(h, entry))].slice(0, historyMax);
  }
  function rerun(h: Past) {
    [query, searchCat, indexer] = [h.query, h.category, h.indexer];
    searchTab = 'search';
    run();
  }
  // PSRCH-14: Undo here and for the results, as Clear history has
  function forget(h: Past) {
    history = history.filter((x) => x !== h);
    toast(`Deleted ${h.query ? `“${h.query}”` : 'the search'} from the search history.`, true,
      { label: 'Undo', run: () => (history = [...history.filter((x) => !same(x, h)), h].sort((a, b) => b.at - a.at)) });
  }
  // UI-46: cleared at once, with Undo, as elsewhere (no confirm box)
  function clearHistory() {
    const was = history;
    history = [];
    toast('Cleared the search history.', true, { label: 'Undo', run: () => (history = was) });
  }

  function search(e: SubmitEvent) {
    e.preventDefault();
    run();
  }

  async function run() {
    if (!canSearch || searching) return;
    searching = true;
    error = '';
    try {
      results = await get<Result[]>(`/api/prowlarr/search?query=${encodeURIComponent(query.trim())}${searchCatId !== undefined ? `&category=${searchCatId}` : ''}${indexer ? `&indexer=${indexer}` : ''}`);
      searched = query.trim() ? `“${query.trim()}”` : `the latest in ${searchCat.trim()}`;
      searchedAt = Date.now();
      sent = {};
      words = '';
      remember(results.length);
    } catch (err) {
      error = message(err);
    } finally {
      searching = false;
    }
  }

  // PSRCH-09: a result's category, as one of the filter's entries (by id; results kept from before ids, by name).
  const filterFor = (r: Result) =>
    searchCats.find((c) => c.id === r.category_id) ?? searchCats.find((c) => c.name.toLowerCase() === r.category?.toLowerCase());
  function narrowTo(name: string) {
    searchCat = name;
    run();
  }

  async function send(r: Result) {
    sending = r.id;
    try {
      const res = await post<{ message: string }>('/api/prowlarr/send', { id: r.id, category });
      sent[r.id] = true;
      if (numbers) loadSentCount();
      const now = new Date().toISOString();
      for (const other of results ?? []) if (other.title === r.title) other.sent_at = now; // the same release from other indexers
      toast(`${r.title}: ${res.message}`);
    } catch (err) {
      toast(message(err), false);
    } finally {
      sending = null;
    }
  }

  // Back to a blank form: term, search category, indexer and results. The SABnzbd category stays, for quick queueing.
  function reset() {
    const was = [query, searchCat, indexer];
    [query, searchCat, indexer] = ['', '', ''];
    clear('Cleared the search.', () => ([query, searchCat, indexer] = was));
  }
  const dirty = $derived(query !== '' || searchCat !== '' || indexer !== '' || results !== null);

  function clear(text: string, also?: () => void) {
    const was = [results, searched, sent, words, searchedAt] as const;
    [results, searched, error, sent, words] = [null, '', '', {}, ''];
    toast(text, true, { label: 'Undo', run: () => {
      [results, searched, sent, words, searchedAt] = was;
      also?.();
    } });
  }

  const label = (c: string) => (c === '*' ? 'Default' : c);
  function age(iso: string | null) {
    if (!iso) return '—';
    const days = Math.floor((Date.now() - Date.parse(iso)) / 86_400_000);
    return days < 1 ? 'today' : days < 365 ? `${days} d` : `${(days / 365).toFixed(1)} y`;
  }
</script>

{#snippet strip()}<Tabs tabs={searchTabs} bind:active={searchTab} label="Prowlarr search" prefix="prowlarr-" />{/snippet}
{#snippet panels()}
{#if searchTab === 'search'}
<div role="tabpanel" id="prowlarr-panel-search" aria-labelledby="prowlarr-tab-search">
<form class="psearch" onsubmit={search}>
  <input type="search" class="small" bind:value={query} placeholder="Search Prowlarr" aria-label="Search Prowlarr" maxlength="200" />
  <!-- a datalist gives the browser's own type-to-filter list -->
  <input type="search" class="small pcat" list="prowlarr-cats" bind:value={searchCat} placeholder="All categories"
    aria-label="Prowlarr category to search" aria-invalid={badCat} title={badCat ? 'Pick a category from the list' : 'Prowlarr category to search'} />
  <select class="small pidx" bind:value={indexer} aria-label="Prowlarr indexer to search" title="Prowlarr indexer to search">
    <option value="">All indexers</option>
    {#each indexers as x (x.id)}<option value={String(x.id)}>{x.name}</option>{/each}
  </select>
  <datalist id="prowlarr-cats">{#each searchCats as c (c.id)}<option value={c.name}></option>{/each}</datalist>
  <select class="small" bind:value={category} aria-label={`SABnzbd category for ${sab.name}`} title={`SABnzbd category (${sab.name})`}>
    {#each categories.length ? categories : [category] as c (c)}<option value={c}>{label(c)}</option>{/each}
  </select>
  <button class="primary small" disabled={searching || !canSearch}
    title={canSearch ? undefined : 'Enter a search term, or choose a category to list its latest releases'}>{searching ? 'Searching…' : 'Search'}</button>
  {#if results}<button type="button" class="small" onclick={() => clear('Cleared the results.')}>Clear results</button>{/if}
  {#if dirty}<button type="button" class="small" onclick={reset} title="Clear the search term, category, indexer and results">Reset</button>{/if}
</form>

{#if listError}<LoadError small text={listError} retry={() => { listError = ''; return loadLists(); }} />{/if}
{#if error}<p class="error small" role="alert">{error}</p>{/if}

{#if results}
  {#if results.length === 0}
    <p class="muted small">No usenet results for {searched}.</p>
  {:else}
    {#if results.length > 1}
      <input type="search" class="small narrow" bind:value={words} placeholder="Filter by name or indexer" aria-label="Filter the results by name or indexer" />
    {/if}
    <div class="table-wrap presults">
      <table class="small">
        <thead>
          <tr>
            {#each columns as [c, label] (c)}
              <th aria-sort={ariaSort(c)}><button type="button" class="link" onclick={() => sortBy(c)}>{label}</button></th>
            {/each}
            <th></th>
          </tr>
        </thead>
        <tbody>
          {#each shown as r (r.id)}
            <tr>
              <td class="title">
                {r.title}
                {#if r.sent_at}<span class="badge warn" title={`Sent to SABnzbd ${new Date(r.sent_at).toLocaleString()}`}>Sent {age(r.sent_at) === 'today' ? 'today' : `${age(r.sent_at)} ago`}</span>{/if}
              </td>
              <td class="muted">
                {#if filterFor(r) && filterFor(r)!.name !== searchCat.trim()}
                  <button type="button" class="link cat" disabled={searching} title={`Search again in ${filterFor(r)!.name}`}
                    onclick={() => narrowTo(filterFor(r)!.name)}>{r.category}</button>
                {:else}{r.category ?? '—'}{/if}
              </td>
              <td class="muted">{r.indexer}</td>
              <td class="muted nowrap">{bytes(r.size)}</td>
              <td class="muted"><Count n={r.grabs} /></td>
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
          {:else}
            <tr><td colspan="7" class="muted">No result matches. <button type="button" class="link" onclick={() => (words = '')}>Clear the filter</button></td></tr>
          {/each}
        </tbody>
      </table>
    </div>
    <p class="muted small" role="status">{#if words.trim()}<Count n={shown.length} /> of{' '}{/if}<Count n={results.length} /> usenet {results.length === 1 ? 'result' : 'results'} for {searched}</p>
  {/if}
{/if}
</div>
{:else if searchTab === 'sent'}
<div role="tabpanel" id="prowlarr-panel-sent" aria-labelledby="prowlarr-tab-sent" class="psent">
  <ProwlarrSent />
</div>
{:else}
<div role="tabpanel" id="prowlarr-panel-history" aria-labelledby="prowlarr-tab-history" class="phistory">
  {#if history.length}
    <div class="table-wrap">
      <table class="small">
        <thead><tr><th>Search</th><th>Category</th><th>Indexer</th><th>Results</th><th>When</th><th></th></tr></thead>
        <tbody>
          {#each history as h (h.at)}
            <tr>
              <td class="title">{h.query || '(latest)'}</td>
              <td class="muted">{h.category || 'All'}</td>
              <td class="muted">{h.indexer ? h.indexer_name || `#${h.indexer}` : 'All'}</td>
              <td class="muted"><Count n={h.results} /></td>
              <td class="muted nowrap" title={new Date(h.at).toLocaleString()}>{age(new Date(h.at).toISOString())}</td>
              <td class="row-action">
                <IconButton icon={icons.search} label={`Search again for ${h.query || `the latest in ${h.category}`}`}
                  disabled={searching} onclick={() => rerun(h)} />
                <IconButton icon={icons.trash} tone="danger" label="Delete from the search history" onclick={() => forget(h)} />
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
    <button type="button" class="small danger clear-history" onclick={clearHistory}>Clear history</button>
  {:else}
    <p class="muted small">No searches yet.</p>
  {/if}
</div>
{/if}
{/snippet}

{#snippet tiles()}
  <div class="warn" title="Releases sent to SABnzbd from a search"><dt><button type="button" onclick={() => (searchTab = 'sent')}>Sent</button></dt><dd><Count n={sentCount} /></dd></div>
  <div class="upgrades" title="Searches kept in this browser"><dt><button type="button" onclick={() => (searchTab = 'history')}>History</button></dt><dd><Count n={history.length} /></dd></div>
{/snippet}

{#if children}
  {@render numbers?.(tiles)}
  <div class="card app-card tab-card">{@render strip()}</div>
  <section class="card app-card">
    {@render children()}
    {@render panels()}
  </section>
{:else}
  {@render strip()}
  {@render panels()}
{/if}

<style>
  button.cat { font: inherit; padding: 0; min-height: 0; text-align: left; }
  /* row: the global form style (app.css) is a column, which stretched the search box into a tall block */
  .psearch { display: flex; flex-direction: row; flex-wrap: wrap; gap: 0.5rem; align-items: center; margin-top: 0.6rem; }
  .psearch input { flex: 1 1 12rem; min-width: 0; }
  .psearch .pcat { flex: 0 1 11rem; }
  .phistory, .psent { margin-top: 0.5rem; }
  .clear-history { margin-top: 0.6rem; }
  .phistory .table-wrap { max-height: 16rem; overflow: auto; margin-top: 0.4rem; }
  .phistory td { padding-block: 0.15rem; }
  .narrow { width: min(20rem, 100%); margin-top: 0.6rem; }
  .presults { max-height: 22rem; overflow: auto; margin-top: 0.5rem; }
  .title { word-break: break-word; }
  .title .badge { margin-left: 0.35rem; }
  .nowrap { white-space: nowrap; }
  .row-action { width: 1%; text-align: right; white-space: nowrap; }
  .presults thead th { position: sticky; top: 0; background: var(--panel); }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; white-space: nowrap; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
</style>
