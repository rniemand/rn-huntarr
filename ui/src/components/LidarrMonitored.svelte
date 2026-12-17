<script lang="ts">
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
  // `refresh` goes up when the page's Reload is pressed on this tab.
  let { id, refresh = 0 }: { id: string; refresh?: number } = $props();
  type Row = Album & { artist_id: number; artist_name: string | null };

  let albums = $state<Row[] | null>(null);
  let error = $state('');
  const data = new Cached<Row[]>(() => `/api/instances/${id}/albums`, (a) => (albums = a.filter((x) => x.monitored)));
  $effect(() => {
    data.load(refresh > 0).catch((e) => (error = message(e)));
  });

  const PAGE_SIZE = 25;
  let filter = $state('');
  let page = $state(1);
  const shown = $derived((albums ?? []).filter((a) => matches(`${a.artist_name ?? ''} ${a.title}`, filter)));
  const pages = $derived(Math.max(1, Math.ceil(shown.length / PAGE_SIZE)));
  const rows = $derived(shown.slice((Math.min(page, pages) - 1) * PAGE_SIZE, Math.min(page, pages) * PAGE_SIZE));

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
      albums = albums?.filter((x) => x.id !== a.id) ?? null;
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
  <p class="muted">Loading…</p>
{:else}
  <div class="section-head">
    <input type="search" class="filter" placeholder="Filter albums or artists" aria-label="Filter monitored albums" bind:value={filter} oninput={() => (page = 1)} />
    <span class="muted small" role="status">{filter.trim() ? `${shown.length} of ${albums.length}` : albums.length} monitored albums</span>
  </div>
  <div class="card table-wrap">
    <table class="small">
      <thead><tr><th>Album</th><th>Artist</th><th>Released</th><th class="num">Tracks</th><th class="num">Size</th><th>Status</th><th></th></tr></thead>
      <tbody>
        {#each rows as a (a.id)}
          {@const [label, tone] = albumState(a)}
          <tr aria-busy={a.id in working}>
            <td><a href={`/lidarr/${id}/${a.artist_id}/${a.id}`}>{a.title}</a></td>
            <td><a href={`/lidarr/${id}/${a.artist_id}`}>{a.artist_name ?? ''}</a></td>
            <td class="muted">{date(a.release_date)}</td>
            <td class="muted num">{a.statistics ? `${a.statistics.track_file_count} / ${a.statistics.track_count}` : '—'}</td>
            <td class="muted num">{a.statistics?.size_on_disk ? bytes(a.statistics.size_on_disk) : '—'}</td>
            <td><span class="badge {tone}">{label}</span></td>
            <td class="row-action">
              <IconButton icon={icons.search} text="Search" label={`Search for ${a.title}`} busy={working[a.id] === 'search'} disabled={a.id in working}
                onclick={() => search(a)} />
              <IconButton icon={icons.releases} text="Pick" label={`Interactive search for ${a.title}: pick the release`} disabled={a.id in working}
                onclick={() => (picking = { url: `/api/instances/${id}/albums/${a.id}/releases`, title: `${a.artist_name ?? ''} – ${a.title}`, what: a.title })} />
              <IconButton icon={icons.ignore} tone="danger" text="Unmonitor" label={`Unmonitor ${a.title} in Lidarr`} busy={working[a.id] === 'unmonitor'}
                disabled={a.id in working} onclick={() => unmonitor(a)} />
            </td>
          </tr>
        {:else}
          <tr><td colspan="7" class="muted">{albums.length ? 'No monitored album matches.' : 'No monitored albums.'}</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
  <Pager bind:page pages={pages} />
  {#if note}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}
{/if}

<ReleasePicker instanceId={id} app="Lidarr" bind:search={picking} ongrabbed={(text) => (note = { ok: true, text })} />

<style>
  .filter { width: min(20rem, 100%); }
</style>
