<script module lang="ts">
  import type { Tone } from '../lib/library';

  /** A column: what it shows, and what it sorts by (default: the text). `tone` makes it a badge, `href` a link. */
  export interface Column<T> { id: string; label: string; text: (row: T) => string; by?: (row: T) => string | number; href?: (row: T) => string;
    tone?: (row: T) => Tone; num?: boolean }

  // LIB-89: each table's filter, order and page, by table and instance, kept while the app is open.
  const views: Record<string, { filter: string; page: number; sort: string; desc: boolean }> = {};
</script>

<script lang="ts" generics="T">
  import { onDestroy, untrack } from 'svelte';
  import { post, put, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';
  import Pager from './Pager.svelte';
  import ReleasePicker, { type ReleaseSearch } from './ReleasePicker.svelte';
  import { matches } from '../lib/library';
  import { searchNote, type SearchAnswer } from '../lib/history';
  import { pickPage, pickRows } from '../lib/pick';
  import { BatchSearch } from '../lib/batchSearch.svelte';
  import * as icons from '../lib/icons';
  import { sortName } from '../lib/titleSort';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // LIB-37/46/53: the table of the library pages' Monitored tabs, to filter, sort, search for, open or unmonitor. `rows` come in the
  // order that ties keep. `item` names a row and gives its address in RnHuntarr's API, which its search, releases and monitored hang off; the filter looks in its `parts`.
  // LIB-63: `selectable` adds tick boxes, to search for several rows.
  let { id, app, rows, columns, item, what, noun, placeholder, sizeKey, sort: first, desc: firstDesc = false, setMonitored, selectable = false }: {
    id: string; app: 'Sonarr' | 'Radarr' | 'Lidarr'; rows: T[]; columns: Column<T>[];
    item: (row: T) => { url: string; name: string; parts: string[]; monitored: boolean };
    what: string; noun: string; placeholder: string; sizeKey: string; sort: string; desc?: boolean; setMonitored: (row: T, on: boolean) => void; selectable?: boolean } = $props();

  // LIB-46: sortable columns (ascending first, a second click reverses) and a page size, kept in this browser.
  const sizes = [25, 50, 100];
  const savedSize = Number(localStorage.getItem(untrack(() => sizeKey)));
  let pageSize = $state(sizes.includes(savedSize) ? savedSize : 25);
  const viewKey = $derived(`${sizeKey} ${id}`);
  const kept = untrack(() => views[viewKey]);
  let sort = $state(untrack(() => kept?.sort ?? first));
  let desc = $state(untrack(() => kept?.desc ?? firstDesc));
  let filter = $state(kept?.filter ?? '');
  let page = $state(kept?.page ?? 1);
  $effect(() => void (views[viewKey] = { filter, page, sort, desc }));
  const shown = $derived.by(() => {
    const c = columns.find((x) => x.id === sort)!;
    const key = c.by ?? ((r: T) => sortName(c.text(r)).toLocaleLowerCase());
    const by = (a: T, b: T) => {
      const [x, y] = [key(a), key(b)];
      return typeof x === 'string' ? x.localeCompare(y as string) : x - (y as number);
    };
    return rows.filter((r) => matches(item(r).parts.join(' '), filter)).sort((a, b) => (desc ? -by(a, b) : by(a, b)));
  });
  const pages = $derived(Math.max(1, Math.ceil(shown.length / pageSize)));
  const paged = $derived(shown.slice((Math.min(page, pages) - 1) * pageSize, Math.min(page, pages) * pageSize));

  function sortBy(column: string) {
    desc = sort === column ? !desc : false;
    sort = column;
    page = 1;
  }
  const ariaSort = (column: string) => (sort !== column ? 'none' : desc ? 'descending' : 'ascending');

  let working = $state<Record<string, 'search' | 'unmonitor'>>({});
  let picking = $state<ReleaseSearch | null>(null);

  async function act(row: T, kind: 'search' | 'unmonitor', run: () => Promise<unknown>, done: string | ((answer: SearchAnswer) => string)) {
    const { url } = item(row);
    working[url] = kind;
    try {
      const answer = (await run()) as SearchAnswer;
      if (kind === 'unmonitor') setMonitored(row, false);
      toast(typeof done === 'string' ? done : done(answer), true, kind === 'unmonitor' ? { label: 'Undo', run: () => monitor(row) } : undefined);
    } catch (e) {
      toast(message(e), false);
    } finally {
      delete working[url];
    }
  }

  // LIB-93: Undo of Unmonitor
  async function monitor(row: T) {
    try {
      await put(`${item(row).url}/monitored`, { monitored: true });
      setMonitored(row, true);
    } catch (e) {
      toast(message(e), false);
    }
  }

  // LIB-63: ticked rows, by url (shift-click ticks a range); Search goes through them one after another, as MISS-04.
  let picked = $state(new Set<string>());
  let lastPick: string | null = null;
  const pickedRows = $derived(rows.filter((r) => picked.has(item(r).url)));
  function pick(url: string, e: MouseEvent) {
    [picked, lastPick] = [pickRows(picked, shown.map((r) => item(r).url), url, lastPick, e.shiftKey), url];
  }
  const batch = new BatchSearch();
  onDestroy(batch.stop); // leaving the tab
  const searchPicked = () => batch.run(pickedRows, async (row) => {
    const { url } = item(row);
    working[url] = 'search';
    try {
      const r = await post(`${url}/search`);
      picked = new Set([...picked].filter((u) => u !== url)); // what's left ticked wasn't searched, or failed
      return r;
    } finally {
      delete working[url];
    }
  }, (n) => `${formatCount(n)} ${noun}${n === 1 ? '' : 's'}`);
</script>

<div class="section-head">
  <input type="search" class="filter" {placeholder} aria-label={`Filter ${what}${noun}s`} bind:value={filter} oninput={() => (page = 1)} />
  <span class="muted small" role="status">{filter.trim() ? `${formatCount(shown.length)} of ${formatCount(rows.length)}` : formatCount(rows.length)} {what}{noun}{rows.length === 1 ? '' : 's'}</span>
</div>
{#if pickedRows.length || batch.progress}
  <div class="bulk" role="toolbar" aria-label={`Selected ${noun}s`}>
    {#if batch.progress}
      <span class="spinner" aria-hidden="true"></span>
      <strong class="small" role="status">Searching <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
      <button type="button" class="small" onclick={batch.stop}>Stop after this one</button>
    {:else}
      <strong class="small"><Count n={pickedRows.length} /> selected</strong>
      <IconButton plain icon={icons.search} text="Search" label={`Search for the selected ${noun}s, one after another`} onclick={searchPicked} />
      <button type="button" class="link small" onclick={() => (picked = new Set())}>Clear selection</button>
    {/if}
  </div>
{/if}
<div class="card table-wrap">
  <table class="small">
    <thead>
      <tr>
        {#if selectable}
          {@const page = paged.map((r) => item(r).url)}
          <th class="tick"><input type="checkbox" checked={page.length > 0 && page.every((u) => picked.has(u))} onclick={() => (picked = pickPage(picked, page))}
            aria-label={`Select the ${noun}s on this page`} /></th>
        {/if}
        {#each columns as c (c.id)}
          <th aria-sort={ariaSort(c.id)} class:num={c.num}><button type="button" class="link" onclick={() => sortBy(c.id)}>{c.label}</button></th>
        {/each}
        <th aria-label="Actions"></th>
      </tr>
    </thead>
    <tbody>
      {#each paged as r (item(r).url)}
        {@const { url, name, parts, monitored } = item(r)}
        <tr aria-busy={url in working}>
          {#if selectable}<td class="tick"><input type="checkbox" checked={picked.has(url)} onclick={(e) => pick(url, e)} aria-label={`Select ${name}`} /></td>{/if}
          {#each columns as c (c.id)}
            <td class:num={c.num} class:muted={!c.href && !c.tone}>
              {#if c.href}<a href={c.href(r)}>{c.text(r)}</a>{:else if c.tone}<span class="badge {c.tone(r)}">{c.text(r)}</span>{:else}{c.text(r)}{/if}
            </td>
          {/each}
          <td class="row-action">
            <IconButton icon={icons.search} text="Search" label={`Search for ${name}`} busy={working[url] === 'search'} disabled={url in working}
              onclick={() => act(r, 'search', () => post(`${url}/search`), (r) => searchNote(name, r))} />
            <IconButton icon={icons.releases} text="Pick" label={`Interactive search for ${name}: pick the release`} disabled={url in working}
              onclick={() => (picking = { url: `${url}/releases`, title: parts.join(' – '), what: name })} />
            {#if monitored}
              <IconButton icon={icons.ignore} tone="danger" text="Unmonitor" label={`Unmonitor ${name} in ${app}`} busy={working[url] === 'unmonitor'}
                disabled={url in working} onclick={() => act(r, 'unmonitor', () => put(`${url}/monitored`, { monitored: false }), `Unmonitored ${name}.`)} />
            {/if}
          </td>
        </tr>
      {:else}
        <tr><td colspan={columns.length + (selectable ? 2 : 1)} class="muted">{#if rows.length}No {what}{noun} matches. <button type="button" class="link" onclick={() => (filter = '')}>Clear the filter</button>{:else}No {what}{noun}s.{/if}</td></tr>
      {/each}
    </tbody>
  </table>
</div>
<div class="foot">
  <Pager bind:page pages={pages} />
  <label class="inline small">Per page
    <select bind:value={pageSize} onchange={() => { page = 1; localStorage.setItem(sizeKey, String(pageSize)); }}>
      {#each sizes as n (n)}<option value={n}>{formatCount(n)}</option>{/each}
    </select>
  </label>
</div>

<ReleasePicker instanceId={id} {app} bind:search={picking} ongrabbed={(text) => toast(text)} />

<style>
  .filter { flex: 1 1 16rem; min-width: 0; max-width: 32rem; }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; text-transform: inherit; letter-spacing: inherit; text-decoration: none; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  .tick { width: 1%; }
  .foot { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.5rem 1rem; }
  .foot label { margin-top: 0.6rem; }
  .foot select { min-height: 0; padding-block: 0.15rem; }
</style>
