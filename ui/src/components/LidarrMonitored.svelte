<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { Cached } from '../lib/cache.svelte';
  import CacheNotice from './CacheNotice.svelte';
  import LoadError from './LoadError.svelte';
  import MonitoredTable, { type Column } from './MonitoredTable.svelte';
  import { albumState, date, day, type Album } from '../lib/library';
  import { bytes } from '../lib/sabnzbd';
  import { byTitle } from '../lib/titleSort';
  import { formatCount } from '../lib/count';

  // LIB-37: the library's Monitored tab: every monitored album, to search for, open or unmonitor.
  // `refresh` goes up when the page's Reload is pressed on this tab. LIB-47: `recent` makes it the Recently added tab: every
  // album, newest added first, with an Added column.
  let { id, refresh = 0, recent = false }: { id: string; refresh?: number; recent?: boolean } = $props();
  type Row = Album & { artist_id: number; artist_name: string | null; artist_quality_profile_id: number | null };

  let albums = $state<Row[] | null>(null);
  let error = $state('');
  const name = (a: Row) => a.artist_name ?? '';
  // ties keep artist, then album order
  const data = new Cached<Row[]>(() => `/api/instances/${id}/albums`, (a) => {
    albums = [...a].sort((x, y) => byTitle(name(x), name(y)) || byTitle(x.title, y.title));
    error = '';
  });
  const rows = $derived((albums ?? []).filter((x) => recent || x.monitored));
  export const reloading = () => data.reloading; // for the page's Reload button (UI-65)
  const opened = untrack(() => refresh); // a Reload before this tab was opened isn't one of it
  $effect(() => {
    data.load(refresh > opened).catch((e) => (albums ? toast(message(e), false) : (error = message(e)))); // a table already shown stays (UI-48)
  });

  // LIB-62: the names of the artists' quality profiles. Without them the column shows a dash; the table works on.
  let profiles = $state<Record<number, string>>({});
  $effect(() => {
    void refresh;
    if (!recent) get<{ id: number; name: string }[]>(`/api/instances/${id}/quality-profiles`)
      .then((list) => (profiles = Object.fromEntries(list.map((p) => [p.id, p.name])))).catch(() => {});
  });

  const time = (iso: string | null | undefined) => (iso ? Date.parse(iso) : 0);
  const columns: Column<Row>[] = [
    { id: 'album', label: 'Album', text: (a) => a.title, href: (a) => `/lidarr/${id}/${a.artist_id}/${a.id}` },
    { id: 'artist', label: 'Artist', text: name, href: (a) => `/lidarr/${id}/${a.artist_id}` },
    untrack(() => recent) ? { id: 'added', label: 'Added', text: (a) => date(a.added ?? null), by: (a) => time(a.added) }
      : { id: 'quality', label: 'Artist quality', text: (a) => profiles[a.artist_quality_profile_id ?? 0] ?? '—' },
    { id: 'released', label: 'Released', text: (a) => day(a.release_date), by: (a) => time(a.release_date) },
    { id: 'tracks', label: 'Tracks', num: true, text: (a) => (a.statistics ? `${formatCount(a.statistics.track_file_count)} / ${formatCount(a.statistics.track_count)}` : '—'),
      by: (a) => a.statistics?.track_file_count ?? -1 },
    { id: 'size', label: 'Size', num: true, text: (a) => (a.statistics?.size_on_disk ? bytes(a.statistics.size_on_disk) : '—'), by: (a) => a.statistics?.size_on_disk ?? -1 },
    { id: 'status', label: 'Status', text: (a) => albumState(a)[0], tone: (a) => albumState(a)[1],
      by: (a) => (a.statistics?.track_count ? a.statistics.track_file_count / a.statistics.track_count : -1) },
  ];
</script>

<CacheNotice meta={data.meta} app="Lidarr" />
{#if error}
  <LoadError text={error} />
{:else if albums === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <MonitoredTable {id} app="Lidarr" selectable={!recent} {rows} {columns} what={recent ? '' : 'monitored '} noun="album" placeholder="Filter albums or artists"
    sizeKey={`rn-huntarr.library.lidarr-${recent ? 'recent' : 'monitored'}-size`} sort={recent ? 'added' : 'artist'} desc={recent}
    item={(a) => ({ url: `/api/instances/${id}/albums/${a.id}`, name: a.title, parts: [name(a), a.title], monitored: a.monitored })}
    setMonitored={(a, on) => (albums = (albums ?? []).map((x) => (x.id === a.id ? { ...x, monitored: on } : x)))} />
{/if}
