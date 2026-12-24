<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { api, get, post, put, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import IconButton from './IconButton.svelte';
  import Pager from './Pager.svelte';
  import ListSize from './ListSize.svelte';
  import { searchNote, type SearchAnswer } from '../lib/history';
  import { listSize } from '../lib/listSize.svelte';
  import Modal from './Modal.svelte';
  import ReleasePicker, { type ReleaseSearch } from './ReleasePicker.svelte';
  import * as icons from '../lib/icons';
  import { pickPage, pickRows } from '../lib/pick';
  import { poller } from '../lib/poll';
  import { BatchSearch } from '../lib/batchSearch.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';
  import LoadError from './LoadError.svelte';

  // UPG-01/02 and MISS-01/02: the Upgrades and Missing tabs of a Home app card (the card's primary instance, HOME-01):
  // every item that hunt will search at some point, searched, sorted and paged here (the API returns the whole list).
  // Mounted only while the tab is open, and keyed by instance, so a new primary loads afresh.
  let { app, instance, list }: { app: AppName; instance: InstanceStatus; list: 'upgrades' | 'missing' } = $props();

  const words = untrack(() => list === 'upgrades'
    ? { what: 'upgrade', empty: 'Nothing to upgrade: every monitored item meets its quality cutoff.', pending: 'pending upgrade',
        ignore: 'Stop upgrading', title: 'Ignore upgrade' }
    : { what: 'missing item', empty: 'Nothing missing: every monitored item has been downloaded.', pending: 'missing',
        ignore: 'Stop searching', title: 'Ignore missing item' });

  // not_released (Missing): not out yet, so the hunt skips it until it is (skip_future); listed so the tab matches its count.
  // library (LIB-23): the item's page in the library browser, after /{app}/{instance}.
  interface Item { id: number; name: string; date: string | null; link: string | null; not_released?: boolean; library?: string | null;
    quality?: string | null; searches?: number | null; next_search?: string | null; hunt_off?: boolean; failing?: number | null; skipped?: boolean; off_tag?: boolean; tracks?: string | null } // tracks (LIB-39): a Lidarr album's "downloaded / total" // quality (UPG-04): the file on disk, where the app reports it (Sonarr and Radarr upgrades); searches (MISS-03): times the hunt searched it
  const dateLabel: Record<AppName, string> = { sonarr: 'Aired', radarr: 'Released', lidarr: 'Released' };

  const id = untrack(() => instance.instance_id);
  let items = $state<Item[] | null>(null);
  let error = $state('');
  // Search and sort, kept in this browser per instance and list like the page below.
  const viewKey = `rn-huntarr.home.${untrack(() => list)}-view.${id}`;
  const savedView = (() => {
    try { return JSON.parse(localStorage.getItem(viewKey) ?? 'null') as { search?: unknown; sort?: unknown; desc?: unknown } | null; } catch { return null; }
  })();
  let search = $state(typeof savedView?.search === 'string' ? savedView.search : '');
  const columns = ['name', 'date', 'quality', 'searches', 'next'] as const;
  type Column = (typeof columns)[number];
  let sort = $state<Column>(columns.find((c) => c === savedView?.sort) ?? 'name');
  let desc = $state(savedView?.desc === true);
  $effect(() => localStorage.setItem(viewKey, JSON.stringify({ search, sort, desc })));
  // The page, kept in this browser per instance and list; a search or sort change starts again at 1.
  const pageKey = `rn-huntarr.home.${untrack(() => list)}-page.${id}`;
  let page = $state(Math.max(1, Number(localStorage.getItem(pageKey)) || 1));
  $effect(() => localStorage.setItem(pageKey, String(page)));

  const path = untrack(() => `/api/instances/${id}/${list}`);
  const load = () => get<Item[]>(path)
    .then((list) => { items = list; error = ''; })
    .catch((e) => (error = message(e)));
  load();
  // MISS-06: keeps up with what the hunts and imports do. Not while something is changed here, nor with a list asked for before that; one that fails leaves it as it is.
  let changes = 0;
  const idle = () => !!items && !error && !busy && !ignoring && !batch.progress && !Object.keys(working).length;
  $effect(() => poller(async () => {
    const before = changes;
    if (!idle()) return;
    const list = await get<Item[]>(path);
    if (idle() && before === changes) items = list;
  }, 30_000).start());

  // STATE-10: failing is how many of the item's downloads failed in a row, null until that is a few
  const never = (i: Item) => i.skipped || i.off_tag; // STATE-11, HUNT-29
  const isFailing = (i: Item) => !!i.failing && !never(i);
  const failing = $derived((items ?? []).filter(isFailing).length);
  const skipped = $derived((items ?? []).filter((i) => i.skipped).length); // STATE-11
  let only = $state<'failing' | 'skipped' | null>(null);
  const filtering = $derived(only === 'failing' ? failing > 0 : only === 'skipped' && skipped > 0);

  const shown = $derived.by(() => {
    const q = search.trim().toLowerCase();
    const list = (items ?? []).filter((i) => (!filtering || (only === 'failing' ? isFailing(i) : i.skipped)) && (!q || i.name.toLowerCase().includes(q)));
    const key = (i: Item) => (sort === 'name' ? i.name.toLowerCase() : sort === 'quality' ? (i.quality ?? '').toLowerCase()
      : sort === 'searches' ? (i.searches ?? 0) : sort === 'next' ? (never(i) || i.not_released ? '9' : waits(i) ? i.next_search! : '') : (i.date ?? ''));
    list.sort((a, b) => (key(a) < key(b) ? -1 : key(a) > key(b) ? 1 : 0) * (desc ? -1 : 1));
    return list;
  });
  // MISS-05: still waiting since its last search; otherwise the hunt may pick it in any cycle
  const waits = (i: Item) => !!i.next_search && new Date(i.next_search).getTime() > Date.now();
  const showQuality = $derived(items?.some((i) => i.quality) ?? false);
  const showSearches = $derived(items?.some((i) => i.searches != null) ?? false);
  const showTracks = $derived(items?.some((i) => i.tracks) ?? false);
  const pages = $derived(Math.max(1, Math.ceil(shown.length / listSize.n)));
  const current = $derived(Math.min(page, pages));
  const pageItems = $derived(shown.slice((current - 1) * listSize.n, current * listSize.n));

  function sortBy(column: Column) {
    desc = sort === column ? !desc : false;
    sort = column;
    page = 1;
  }
  const ariaSort = (column: Column) => (sort !== column ? 'none' : desc ? 'descending' : 'ascending');
  const plural = (n: number) => `${formatCount(n)} ${n === 1 ? 'item' : 'items'}`;

  // UPG-02 / MISS-02: unmonitor one item, after a confirmation modal.
  let ignoring = $state<Item[] | null>(null); // one row's, or the ticked ones (MISS-04)
  let ignoreError = $state('');
  let busy = $state(false);
  // Rows with an action in flight: a spinner and that row's actions disabled until it finishes. id → what is happening.
  let working = $state<Record<number, string>>({});

  async function confirmIgnore(event: SubmitEvent) {
    event.preventDefault();
    if (!ignoring) return;
    busy = true;
    ignoreError = '';
    changes++;
    const gone: Item[] = [];
    for (const item of ignoring) {
      const row = item.id;
      working[row] = 'Ignoring…';
      try {
        await post(`${path}/${row}/ignore`);
        items = items?.filter((i) => i.id !== row) ?? null;
        gone.push(item);
        if (!ignoring) break; // closed meanwhile: stop there
        ignoring = ignoring.filter((i) => i.id !== row); // what failed stays, to try again
      } catch (e) {
        ignoreError = message(e);
      } finally {
        delete working[row];
      }
    }
    busy = false;
    if (!ignoring?.length) ignoring = null;
    const what = (of: Item[]) => (of.length === 1 ? of[0].name : plural(of.length));
    if (gone.length) toast(`Unmonitored ${what(gone)}.`, true, { label: 'Undo', run: () => monitor(gone) });
  }
  // MISS-07: monitored again, and back in the list
  async function monitor(rows: Item[]) {
    try {
      for (const item of rows) {
        await put(`/api/instances/${id}/${kind[app]}/${item.id}/monitored`, { monitored: true });
        changes++;
        if (items && !items.some((i) => i.id === item.id)) items = [...items, item];
      }
    } catch (e) {
      toast(message(e), false);
    }
  }

  // UPG-03: search for one item now, as the *arrs offer it: an automatic search (the *arr grabs the best release) or a
  // manual one (the release list, LIB-17/19/21). Manual searches: not capped, not in History.
  const kind: Record<AppName, string> = { sonarr: 'episodes', radarr: 'movies', lidarr: 'albums' };
  let picking = $state<ReleaseSearch | null>(null);

  async function searchNow(item: Item) {
    working[item.id] = 'Searching…';
    try {
      toast(searchNote(item.name, await post<SearchAnswer>(`/api/instances/${id}/${kind[app]}/${item.id}/search`)));
    } catch (e) {
      toast(message(e), false);
    } finally {
      delete working[item.id];
    }
  }

  // STATE-11: the hunts leave these alone (or not any more); they stay listed and monitored.
  async function setSkipped(rows: Item[], skip: boolean) {
    busy = true;
    changes++;
    try {
      for (const item of rows) {
        working[item.id] = 'Saving…';
        try {
          await api(skip ? 'PUT' : 'DELETE', `/api/instances/${id}/hunt-skips/${item.id}`);
          item.skipped = skip;
        } finally {
          delete working[item.id];
        }
      }
      const what = rows.length === 1 ? rows[0].name : plural(rows.length);
      toast(skip ? `Hunts won't search for ${what}.` : `Hunts may search for ${what} again.`);
      if (!skipped) only = null;
      if (!skip) get<Item[]>(path).then((list) => (items = list), () => {}); // for when each is next
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }

  // MISS-04: tick rows (shift-click ticks a range) to search or ignore them together. Searches run one after another.
  let picked = $state(new Set<number>());
  let lastPick: number | null = null;
  const pickedItems = $derived((items ?? []).filter((i) => picked.has(i.id)));
  const allPicked = $derived(pageItems.length > 0 && pageItems.every((i) => picked.has(i.id)));
  function pick(item: Item, e: MouseEvent) {
    [picked, lastPick] = [pickRows(picked, shown.map((i) => i.id), item.id, lastPick, e.shiftKey), item.id];
  }
  const batch = new BatchSearch();
  onDestroy(batch.stop); // leaving the tab
  const searchPicked = () => batch.run(pickedItems, async (item) => {
    working[item.id] = 'Searching…';
    try {
      const r = await post<SearchAnswer>(`/api/instances/${id}/${kind[app]}/${item.id}/search`);
      picked = new Set([...picked].filter((i) => i !== item.id)); // what's left ticked wasn't searched, or failed
      return r;
    } finally {
      delete working[item.id];
    }
  }, plural);

  const day = (iso: string | null) => (iso ? new Date(iso).toLocaleDateString() : '—');
</script>

{#if error}
  <LoadError small text={error} retry={load} />
{:else if !items}
  <div class="skeleton small" role="status" aria-label="Loading"></div>
{:else if items.length === 0}
  <p class="muted small">{words.empty}</p>
{:else}
  <input type="search" class="upg-search small" bind:value={search} oninput={() => (page = 1)} placeholder="Search"
    aria-label={`Search ${words.what}s`} />
  {#if failing}
    <p class="small warning">
      {failing === 1 ? '1 item keeps' : `${formatCount(failing)} items keep`} failing to download, so the hunt tries {failing === 1 ? 'it' : 'them'} less often. Pick another release by hand, or ignore {failing === 1 ? 'it' : 'them'}.
      <button type="button" class="link" aria-pressed={filtering && only === 'failing'} onclick={() => { only = only === 'failing' ? null : 'failing'; page = 1; }}>{only === 'failing' ? 'Show all' : 'Show only failing'}</button>
    </p>
  {/if}
  {#if skipped}
    <p class="small muted">
      {plural(skipped)} the hunt doesn't search, as you asked.
      <button type="button" class="link" aria-pressed={filtering && only === 'skipped'} onclick={() => { only = only === 'skipped' ? null : 'skipped'; page = 1; }}>{only === 'skipped' ? 'Show all' : 'Show only these'}</button>
    </p>
  {/if}
  {#if pickedItems.length || batch.progress}
    <div class="bulk" role="toolbar" aria-label="Selected items">
      {#if batch.progress}
        <span class="spinner" aria-hidden="true"></span>
        <strong class="small" role="status">Searching <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
        <button type="button" class="small" onclick={batch.stop}>Stop after this one</button>
      {:else}
        <strong class="small"><Count n={pickedItems.length} /> selected</strong>
        <IconButton plain icon={icons.search} text="Search" label={`Search for the selected ${words.what}s, one after another`} disabled={busy} onclick={searchPicked} />
        {#if pickedItems.every((i) => i.skipped)}
          <IconButton plain icon={icons.reset} text="Unskip" label="Let the hunts search for the selected items again" disabled={busy} onclick={() => setSkipped(pickedItems, false)} />
        {:else}
          <IconButton plain icon={icons.skipHunt} text="Skip" label={`Don't search for the selected items: the hunts leave them alone, and they stay monitored in ${appTitles[app]}`} disabled={busy}
            onclick={() => setSkipped(pickedItems.filter((i) => !i.skipped), true)} />
        {/if}
        <IconButton plain icon={icons.ignore} tone="danger" text="Ignore" label={`${words.ignore} the selected ${words.what}s: unmonitor them in ${appTitles[app]}`} disabled={busy}
          onclick={() => { ignoreError = ''; ignoring = pickedItems; }} />
        <button type="button" class="link small" onclick={() => (picked = new Set())}>Clear selection</button>
      {/if}
    </div>
  {/if}
  {#if shown.length === 0}
    <p class="muted small">No {words.what} {filtering ? 'matches.' : 'matches this search.'} <button type="button" class="link" onclick={() => { search = ''; only = null; page = 1; }}>{filtering ? 'Clear the filters' : 'Clear the search'}</button></p>
  {:else}
    <div class="table-wrap">
      <table class="small upg">
        <thead>
          <tr>
            <th class="tick"><input type="checkbox" checked={allPicked} onclick={() => (picked = pickPage(picked, pageItems.map((i) => i.id)))} aria-label="Select the items on this page" /></th>
            <th aria-sort={ariaSort('name')}><button type="button" class="link" onclick={() => sortBy('name')}>Name</button></th>
            <th aria-sort={ariaSort('date')}><button type="button" class="link" onclick={() => sortBy('date')}>{dateLabel[app]}</button></th>
            {#if showTracks}<th class="num" title="Tracks downloaded / tracks on the album">Tracks</th>{/if}
            {#if showQuality}<th aria-sort={ariaSort('quality')}><button type="button" class="link" onclick={() => sortBy('quality')}>Quality</button></th>{/if}
            {#if showSearches}<th aria-sort={ariaSort('searches')} class="num"><button type="button" class="link" onclick={() => sortBy('searches')}
              title="Times the hunt has searched for it since it was last imported or its download failed; the more, the longer it waits for the next one (manual searches and a state reset aside)">Searches</button></th>
              <th aria-sort={ariaSort('next')}><button type="button" class="link" onclick={() => sortBy('next')}
                title="The earliest the hunt searches for it again; it picks at random among the items that are due">Next search</button></th>{/if}
            <th></th>
          </tr>
        </thead>
        <tbody>
          {#each pageItems as item (item.id)}
            <tr aria-busy={item.id in working}>
              <td class="tick"><input type="checkbox" checked={picked.has(item.id)} onclick={(e) => pick(item, e)} aria-label={`Select ${item.name}`} /></td>
              <td class="name">
                {#if item.link}
                  <a href={item.link} target="_blank" rel="noopener noreferrer" title={`Open in ${instance.name}`}>{item.name}</a>
                {:else}{item.name}{/if}
                {#if item.not_released}<span class="badge muted nr" title="Not released yet (or no release date), so hunting skips it until it is">Not released</span>{/if}
                {#if item.skipped}<span class="badge muted nr" title="You asked the hunts not to search for this">Don't search</span>{/if}
                {#if item.off_tag}<span class="badge muted nr" title={`The tag settings on the ${appTitles[app]} page leave this out of the hunts`}>Off by tag</span>{/if}
                {#if isFailing(item)}<span class="badge warn nr" title={`The last ${formatCount(item.failing)} searches that found a release ended in a failed download`}>Failed {formatCount(item.failing)}×</span>{/if}
              </td>
              <td class="muted">{day(item.date)}</td>
              {#if showTracks}<td class="muted num">{item.tracks ?? '—'}</td>{/if}
              {#if showQuality}<td class="muted">{item.quality ?? '—'}</td>{/if}
              {#if showSearches}<td class="muted num" data-label="Searches" title={`Searched ${formatCount(item.searches ?? 0)} ${item.searches === 1 ? 'time' : 'times'} by the hunt`}><Count n={item.searches ?? 0} /></td>
                <td class="muted" data-label="Next" title={item.skipped ? 'You asked the hunts not to search for this' : item.off_tag ? `The tag settings on the ${appTitles[app]} page leave this out of the hunts` : item.hunt_off ? `${list === 'upgrades' ? 'Upgrades' : 'Missing'} per cycle is 0, so the hunt doesn't search these` : waits(item) ? new Date(item.next_search!).toLocaleString() : undefined}>{never(item) ? 'Never' : item.not_released ? '—' : item.hunt_off ? 'Off' : waits(item) ? day(item.next_search!) : 'Due'}</td>{/if}
              <td class="row-action">
                {#if working[item.id] === 'Ignoring…'}<span class="spinner" role="status" aria-label={`Ignoring… ${item.name}`} title="Ignoring…"></span>{/if}
                {#if item.library}
                  <IconButton icon={icons.library} text="Library" label="Show in the library" href={`/${app}/${id}${item.library}`} sameTab />
                {/if}
                <IconButton icon={icons.search} text="Search" label={`Automatic search: ${appTitles[app]} grabs the best release`}
                  busy={working[item.id] === 'Searching…'} disabled={item.id in working} onclick={() => searchNow(item)} />
                <IconButton icon={icons.releases} text="Pick" label="Manual search: pick the release" disabled={item.id in working}
                  onclick={() => (picking = { url: `/api/instances/${id}/${kind[app]}/${item.id}/releases`, title: item.name, what: item.name })} />
                {#if item.skipped}
                  <IconButton icon={icons.reset} text="Unskip" label="Let the hunts search for this again" busy={working[item.id] === 'Saving…'} disabled={busy || item.id in working} onclick={() => setSkipped([item], false)} />
                {:else}
                  <IconButton icon={icons.skipHunt} text="Skip" label={`Don't search this: the hunts leave it alone, and it stays monitored in ${appTitles[app]}`}
                    busy={working[item.id] === 'Saving…'} disabled={busy || item.id in working} onclick={() => setSkipped([item], true)} />
                {/if}
                <IconButton icon={icons.ignore} tone="danger" text="Ignore" label={`${words.ignore}: unmonitor in ${appTitles[app]}`}
                  disabled={busy || item.id in working} onclick={() => { ignoreError = ''; ignoring = [item]; }} />
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
  <Pager bind:page {pages}>
    <span class="spacer"></span>
    <ListSize total={shown.length} onchange={() => (page = 1)} />
    <span class="muted" role="status">
      {search.trim() || filtering ? `${formatCount(shown.length)} of ${plural(items.length)}` : plural(items.length)} {words.pending}
    </span>
  </Pager>
{/if}

<ReleasePicker instanceId={id} app={appTitles[app] as 'Sonarr' | 'Radarr' | 'Lidarr'} bind:search={picking} ongrabbed={(text) => toast(text)} />

<Modal bind:open={() => ignoring !== null, (v) => { if (!v) ignoring = null; }} title={words.title}>
  <form onsubmit={confirmIgnore}>
    <p>{words.ignore} <strong class="item-name">{ignoring?.slice(0, 5).map((i) => i.name).join(', ')}</strong>{#if ignoring && ignoring.length > 5} and <Count n={ignoring.length - 5} /> more{/if}?</p>
    <p class="muted small">This unmonitors {ignoring?.length === 1 ? 'it' : 'them'} in {instance.name}, so neither RnHuntarr nor {appTitles[app]} will search for {ignoring?.length === 1 ? 'it' : 'them'} again.
      Monitor {ignoring?.length === 1 ? 'it' : 'them'} in {appTitles[app]} to undo.</p>
    {#if ignoreError}<p class="error small" role="alert">{ignoreError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (ignoring = null)}>Cancel</button>
      <button class="danger" disabled={busy}>Ignore</button>
    </div>
  </form>
</Modal>

<style>
  .upg-search { width: 100%; margin-bottom: 0.5rem; padding-block: 0.2rem; }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  /* Compact rows: the icon button sets the row height, so shrink it here. */
  .upg td { padding-block: 0.15rem; }
  .tick { width: 1%; }
  .tick input { margin: 0; vertical-align: middle; }
  .row-action { width: 1%; text-align: right; white-space: nowrap; }
  .row-action .spinner { vertical-align: middle; margin-right: 0.35rem; }
  /* MOB-05: on narrow screens the labelled actions go on their own line under the name and date. */
  @media (max-width: 600px) {
    .upg tr { display: flex; flex-wrap: wrap; align-items: baseline; column-gap: 0.75rem; border-bottom: 1px solid var(--border); }
    .upg th, .upg td { border: none; }
    .upg .name { flex: 1 1 75%; } /* the other columns go under it */
    .upg td[data-label]::before { content: attr(data-label) ' '; }
    .upg .name, .upg .row-action { min-width: 0; white-space: normal; }
    .upg .row-action { flex-basis: 100%; text-align: left; padding-bottom: 0.4rem; }
  }
  .item-name { word-break: break-word; }
  .nr { margin-left: 0.4rem; white-space: nowrap; }
  .num { text-align: right; }
</style>
