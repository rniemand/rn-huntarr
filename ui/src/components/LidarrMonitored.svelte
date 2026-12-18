<script lang="ts">
  import { urlParam, setUrlParam } from '../lib/url';
  import { untrack } from 'svelte';
  import { post, put, message } from '../lib/api';
  import { Cached } from '../lib/cache.svelte';
  import CacheNotice from './CacheNotice.svelte';
  import IconButton from './IconButton.svelte';
  import Pager from './Pager.svelte';
  import ReleasePicker, { type ReleaseSearch } from './ReleasePicker.svelte';
  import { albumState, date, matches, type Album } from '../lib/library';
  import { bytes } from '../lib/sabnzbd';
  import * as icons from '../lib/icons';

  // LIB-37: the library's Monitored tab: every monitored album, to search for, open or unmonitor.
  // `refresh` goes up when the page's Reload is pressed on this tab. LIB-47: `recent` makes it the Recently added tab: every
  // album, newest added first, with an Added column.
  let { id, refresh = 0, recent = false }: { id: string; refresh?: number; recent?: boolean } = $props();
  type Row = Album & { artist_id: number; artist_name: string | null };

  let albums = $state<Row[] | null>(null);
  let error = $state('');
  const data = new Cached<Row[]>(() => `/api/instances/${id}/albums`, (a) => (albums = recent ? a : a.filter((x) => x.monitored)));
  $effect(() => {
    data.load(refresh > 0).catch((e) => (error = message(e)));
  });

  // LIB-46: sortable columns (ascending first, a second click reverses) and a page size, kept in this browser.
  type Column = 'album' | 'artist' | 'added' | 'released' | 'tracks' | 'size' | 'status';
  const sizes = [25, 50, 100];
  const sizeKey = `rn-huntarr.library.lidarr-${untrack(() => (recent ? 'recent' : 'monitored'))}-size`;
  let pageSize = $state(sizes.includes(Number(localStorage.getItem(sizeKey))) ? Number(localStorage.getItem(sizeKey)) : 25);
  let sort = $state<Column>(untrack(() => (recent ? 'added' : 'artist')));
  let desc = $state(untrack(() => recent));
  const param = untrack(() => `lidarr-${recent ? 'recent' : 'monitored'}`); // UI-28
  let filter = $state(urlParam(param) ?? '');
  $effect(() => setUrlParam(param, filter.trim()));
  let page = $state(1);
  const text = (a: string | null | undefined) => (a ?? '').toLocaleLowerCase();
  const done = (a: Row) => (a.statistics?.track_count ? a.statistics.track_file_count / a.statistics.track_count : -1);
  const key: Record<Column, (a: Row) => string | number> = {
    album: (a) => text(a.title),
    artist: (a) => text(a.artist_name),
    added: (a) => (a.added ? Date.parse(a.added) : 0),
    released: (a) => (a.release_date ? Date.parse(a.release_date) : 0),
    tracks: (a) => a.statistics?.track_file_count ?? -1,
    size: (a) => a.statistics?.size_on_disk ?? -1,
    status: done,
  };
  const shown = $derived.by(() => {
    const k = key[sort];
    const by = (a: Row, b: Row) => {
      const [x, y] = [k(a), k(b)];
      return typeof x === 'string' ? x.localeCompare(y as string) : x - (y as number);
    };
    // ties keep artist, then album order
    return (albums ?? [])
      .filter((a) => matches(`${a.artist_name ?? ''} ${a.title}`, filter))
      .sort((a, b) => (desc ? -by(a, b) : by(a, b)) || text(a.artist_name).localeCompare(text(b.artist_name)) || text(a.title).localeCompare(text(b.title)));
  });
  const pages = $derived(Math.max(1, Math.ceil(shown.length / pageSize)));
  const rows = $derived(shown.slice((Math.min(page, pages) - 1) * pageSize, Math.min(page, pages) * pageSize));

  function sortBy(column: Column) {
    desc = sort === column ? !desc : false;
    sort = column;
    page = 1;
  }
  const ariaSort = (column: Column) => (sort !== column ? 'none' : desc ? 'descending' : 'ascending');

  let working = $state<Record<number, 'search' | 'unmonitor'>>({});
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let picking = $state<ReleaseSearch | null>(null);

  async function search(a: Row) {
    working[a.id] = 'search';
    try {
      await post(`/api/instances/${id}/albums/${a.id}/search`);
      note = { ok: true, text: `Search finished for ${a.title}.` };
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      delete working[a.id];
    }
  }

  async function unmonitor(a: Row) {
    working[a.id] = 'unmonitor';
    try {
      await put(`/api/instances/${id}/albums/${a.id}/monitored`, { monitored: false });
      albums = recent ? (albums?.map((x) => (x.id === a.id ? { ...x, monitored: false } : x)) ?? null) : (albums?.filter((x) => x.id !== a.id) ?? null);
      note = { ok: true, text: `Unmonitored ${a.title}.` };
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      delete working[a.id];
    }
  }
</script>

<CacheNotice meta={data.meta} app="Lidarr" />
{#if error}
  <p class="error">{error}</p>
{:else if albums === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <div class="section-head">
    <input type="search" class="filter" placeholder="Filter albums or artists" aria-label={recent ? 'Filter recently added albums' : 'Filter monitored albums'} bind:value={filter} oninput={() => (page = 1)} />
    <span class="muted small" role="status">{filter.trim() ? `${shown.length} of ${albums.length}` : albums.length} {recent ? 'albums' : 'monitored albums'}</span>
  </div>
  <div class="card table-wrap">
    <table class="small">
      <thead>
        <tr>
          {#each [['album', 'Album'], ['artist', 'Artist'], ...(recent ? [['added', 'Added']] : []), ['released', 'Released'], ['tracks', 'Tracks'], ['size', 'Size'], ['status', 'Status']] as [column, label] (column)}
            <th aria-sort={ariaSort(column as Column)} class:num={column === 'tracks' || column === 'size'}>
              <button type="button" class="link" onclick={() => sortBy(column as Column)}>{label}</button>
            </th>
          {/each}
          <th></th>
        </tr>
      </thead>
      <tbody>
        {#each rows as a (a.id)}
          {@const [label, tone] = albumState(a)}
          <tr aria-busy={a.id in working}>
            <td><a href={`/lidarr/${id}/${a.artist_id}/${a.id}`}>{a.title}</a></td>
            <td><a href={`/lidarr/${id}/${a.artist_id}`}>{a.artist_name ?? ''}</a></td>
            {#if recent}<td class="muted">{date(a.added ?? null)}</td>{/if}
            <td class="muted">{date(a.release_date)}</td>
            <td class="muted num">{a.statistics ? `${a.statistics.track_file_count} / ${a.statistics.track_count}` : '—'}</td>
            <td class="muted num">{a.statistics?.size_on_disk ? bytes(a.statistics.size_on_disk) : '—'}</td>
            <td><span class="badge {tone}">{label}</span></td>
            <td class="row-action">
              <IconButton icon={icons.search} text="Search" label={`Search for ${a.title}`} busy={working[a.id] === 'search'} disabled={a.id in working}
                onclick={() => search(a)} />
              <IconButton icon={icons.releases} text="Pick" label={`Interactive search for ${a.title}: pick the release`} disabled={a.id in working}
                onclick={() => (picking = { url: `/api/instances/${id}/albums/${a.id}/releases`, title: `${a.artist_name ?? ''} – ${a.title}`, what: a.title })} />
              {#if a.monitored}
                <IconButton icon={icons.ignore} tone="danger" text="Unmonitor" label={`Unmonitor ${a.title} in Lidarr`} busy={working[a.id] === 'unmonitor'}
                  disabled={a.id in working} onclick={() => unmonitor(a)} />
              {/if}
            </td>
          </tr>
        {:else}
          <tr><td colspan={recent ? 8 : 7} class="muted">{albums.length ? `No ${recent ? '' : 'monitored '}album matches.` : `No ${recent ? '' : 'monitored '}albums.`}</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
  <div class="foot">
    <Pager bind:page pages={pages} />
    <label class="inline small">Per page
      <select bind:value={pageSize} onchange={() => { page = 1; localStorage.setItem(sizeKey, String(pageSize)); }}>
        {#each sizes as n (n)}<option value={n}>{n}</option>{/each}
      </select>
    </label>
  </div>
  {#if note}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}
{/if}

<ReleasePicker instanceId={id} app="Lidarr" bind:search={picking} ongrabbed={(text) => (note = { ok: true, text })} />

<style>
  .filter { flex: 1 1 16rem; min-width: 0; max-width: 32rem; }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; text-transform: inherit; letter-spacing: inherit; text-decoration: none; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  .foot { display: flex; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 0.5rem 1rem; }
  .foot label { margin-top: 0.6rem; }
  .foot select { min-height: 0; padding-block: 0.15rem; }
</style>
