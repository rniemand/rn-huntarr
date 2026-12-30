<script module lang="ts">
  export const filters: Record<string, string> = {}; // kept while the app is open, so coming back from an item keeps the search
  export const missingOnly: Record<string, boolean> = {}; // LIB-48, the same
  export const statuses: Record<string, string> = {}; // LIB-54, the same
  export const favoritesOnly: Record<string, boolean> = {}; // LIB-103, the same
  type Sortable = { year: number; statistics: { episode_file_count: number; episode_count: number; size_on_disk?: number } | null };
  const gaps = (s: Sortable) => Math.max(0, (s.statistics?.episode_count ?? 0) - (s.statistics?.episode_file_count ?? 0));
  // UI-43: the gallery's sorts
  export const sorts: Record<string, [string, (s: Sortable) => number]> = {
    year: ['Newest', (s) => s.year], episodes: ['Most episodes', (s) => s.statistics?.episode_file_count ?? 0],
    missing: ['Most missing', gaps], size: ['Largest', (s) => s.statistics?.size_on_disk ?? 0],
  };
  /** Whether the gallery's filters keep a show (the show page's Prev and Next go by it too). */
  export const keep = (s: Sortable & { title: string; status: string | null; favorite: boolean }, filter = '', missing = false, status = '', favorites = false) =>
    matches(s.title, filter) && (!missing || gaps(s) > 0) && (!status || s.status === status) && (!favorites || s.favorite);
  type Tab = 'browser' | 'monitored' | 'encoded' | 'subtitles' | 'non-english' | 'non-english-audio' | 'containers';
  const openTabs: Record<string, Tab> = {}; // the same, for the tab
</script>

<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { untrack } from 'svelte';
  import { message } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { cover, gallerySortKey, instanceName, matches, savedGallerySort, showStatus, sortGallery, type ArrImage, type Tone } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import BulkEdit from '../../components/BulkEdit.svelte';
  import { Picker } from '../../lib/pick.svelte';
  import Scrubber from '../../components/Scrubber.svelte';
  import Tabs from '../../components/Tabs.svelte';
  import MonitoredTable, { type Column } from '../../components/MonitoredTable.svelte';
  import MissingSubs from '../../components/MissingSubs.svelte';
  import NonEnglishTracks from '../../components/NonEnglishTracks.svelte';
  import OtherContainers from '../../components/OtherContainers.svelte';
  import { encoding } from '../../lib/encoding.svelte';
  import SonarrEncoded, { type EncodedShow } from '../../components/SonarrEncoded.svelte';
  import { bytes } from '../../lib/sabnzbd';
  import { byTitle } from '../../lib/titleSort';
  import { formatCount } from '../../lib/count';

  // LIB-02: a Sonarr instance's shows as a gallery of posters. LIB-18: each poster shows its season count (specials not counted).
  interface Season { season_number: number; monitored: boolean; statistics: { episode_file_count: number; episode_count: number; size_on_disk: number } | null }
  interface Series {
    id: number; title: string; year: number; favorite: boolean; network: string | null; status: string | null; overview: string | null; monitored: boolean; quality_profile_id: number; images: ArrImage[] | null;
    seasons: Season[] | null;
    statistics: { episode_file_count: number; episode_count: number; size_on_disk: number } | null;
  }

  function seasonCount(s: Series) {
    const n = s.seasons?.filter((x) => x.season_number > 0).length ?? 0;
    return n ? `${formatCount(n)} season${n === 1 ? '' : 's'}` : '';
  }

  let { id }: { id: string } = $props();
  let name = $state('');
  let series = $state<Series[] | null>(null);
  let error = $state('');
  let filter = $state(untrack(() => filters[id] ?? '')); // the page is re-created for each id
  $effect(() => {
    filters[id] = filter;
  });
  let missing = $state(untrack(() => missingOnly[id] ?? false)); // LIB-48
  $effect(() => {
    missingOnly[id] = missing;
  });
  let status = $state(untrack(() => statuses[id] ?? '')); // LIB-54
  $effect(() => {
    statuses[id] = status;
  });
  let favorites = $state(untrack(() => favoritesOnly[id] ?? false)); // LIB-103
  $effect(() => {
    favoritesOnly[id] = favorites;
  });
  const found = $derived([...new Set([...(series ?? []).map((s) => s.status ?? ''), status])].filter(Boolean).sort()); // the statuses this library has
  let sort = $state(savedGallerySort('sonarr', sorts));
  $effect(() => localStorage.setItem(gallerySortKey('sonarr'), sort));

  $effect(() => {
    instanceName(id, 'Sonarr').then((n) => (name = n)).catch(() => {});
    data.load().catch(failed);
  });
  // CACHE-02: painted from RnHuntarr's cache, then from Sonarr when that was stale.
  const data = new Cached<Series[]>(() => `/api/instances/${id}/series`, (s) => (series = s));
  // a gallery already shown stays when a reload fails (UI-48)
  const failed = (e: unknown) => (series ? toast(message(e), false) : (error = message(e)));
  const reload = () => data.load(true).catch(failed);
  let subs = $state<MissingSubs>(); // SUBS-01
  let foreign = $state<NonEnglishTracks>(); // SUBS-07/11: of the one open
  let others = $state<OtherContainers>(); // VENC-27
  let gallery = $state<HTMLDivElement>();
  const picker = new Picker(); // LIB-68
  const narrowed = $derived(!!(filter.trim() || status || missing || favorites));
  const everything = () => { filter = ''; status = ''; missing = favorites = false; };
  const shown = $derived(sortGallery(visible(series ?? []).filter((s) => keep(s, filter, missing, status, favorites)), sorts[sort]?.[1], (s) => s.title));

  // LIB-53: the Browser tab (the gallery), and a table of the monitored seasons of monitored shows.
  let tab = $state<Tab>(untrack(() => openTabs[id] ?? 'browser'));
  $effect(() => {
    openTabs[id] = tab;
  });
  const tabs = $derived<[Tab, string][]>([['browser', 'Browser'], ['monitored', 'Monitored'], ['encoded', 'Encoded'], ['subtitles', 'Missing Subs'], ['non-english', 'Non-EN Subs'], ['non-english-audio', 'Non-EN Audio'], ['containers', `Non-${encoding.container.toUpperCase()}`]]);
  // LIB-56: the encoded episodes, read when their tab opens.
  let encoded = $state<EncodedShow[] | null>(null);
  let encodedError = $state('');
  const tree = new Cached<EncodedShow[]>(() => `/api/instances/${id}/encoded-episodes`, (e) => { encoded = e; encodedError = ''; }, true);
  const loadTree = (refresh = false) => tree.load(refresh).catch((e) => (encoded ? toast(message(e), false) : (encodedError = message(e))));
  $effect(() => {
    if (tab === 'encoded') untrack(() => loadTree());
  });
  interface Row { show: Series; season: Season }
  const monitored = $derived((series ?? []).filter((s) => s.monitored)
    .flatMap((show) => (show.seasons ?? []).filter((s) => s.monitored).map((season): Row => ({ show, season })))
    .sort((a, b) => byTitle(a.show.title, b.show.title) || a.season.season_number - b.season.season_number));
  const seasonName = (r: Row) => (r.season.season_number === 0 ? 'Specials' : `Season ${r.season.season_number}`);
  // Sonarr's episode count leaves out episodes that haven't aired
  function stateOf({ season: { statistics: s } }: Row): [string, Tone] {
    if (!s?.episode_count) return ['Unaired', 'muted'];
    return s.episode_file_count >= s.episode_count ? ['Downloaded', 'good'] : s.episode_file_count > 0 ? ['Partial', 'warn'] : ['Missing', 'bad'];
  }
  const columns: Column<Row>[] = [
    { id: 'show', label: 'Show', text: (r) => r.show.title, href: (r) => `/sonarr/${id}/${r.show.id}` },
    // LIB-54: whether more episodes are coming, to decide on monitoring
    { id: 'show-status', label: 'Show status', text: (r) => (r.show.status ? showStatus(r.show.status)[0] : '—'), tone: (r) => showStatus(r.show.status ?? '')[1] },
    { id: 'season', label: 'Season', text: seasonName, by: (r) => r.season.season_number, href: (r) => `/sonarr/${id}/${r.show.id}/${r.season.season_number}` },
    { id: 'episodes', label: 'Episodes', num: true, text: ({ season: { statistics: s } }) => (s ? `${formatCount(s.episode_file_count)} / ${formatCount(s.episode_count)}` : '—'),
      by: (r) => r.season.statistics?.episode_file_count ?? -1 },
    { id: 'size', label: 'Size', num: true, text: (r) => (r.season.statistics?.size_on_disk ? bytes(r.season.statistics.size_on_disk) : '—'),
      by: (r) => r.season.statistics?.size_on_disk ?? -1 },
    { id: 'status', label: 'Status', text: (r) => stateOf(r)[0], tone: (r) => stateOf(r)[1],
      by: ({ season: { statistics: s } }) => (s?.episode_count ? s.episode_file_count / s.episode_count : -1) },
  ];
</script>

<div class="page-head">
  <h1>Sonarr library{#if name}{' '}<span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    <IconButton icon={icons.refresh} label="Reload from Sonarr" busy={data.reloading || tree.reloading || subs?.reloading() || foreign?.reloading() || others?.reloading()} onclick={() => (tab === 'encoded' ? loadTree(true) : tab === 'subtitles' ? subs?.load(true) : tab.startsWith('non-english') ? foreign?.load(true) : tab === 'containers' ? others?.load(true) : reload())} />
    <IconButton icon={icons.calendar} label="Calendar" href={`/sonarr/${id}/calendar`} sameTab />
  </div>
</div>
<Tabs {tabs} bind:active={tab} label="Library views" prefix="lib-" />
{#if series && tab === 'browser'}
  <div class="library-filters"><!-- LIB-72 -->
    <UnmonitoredToggle />
    <input type="search" placeholder="Search shows" aria-label="Search shows" bind:value={filter} />
    <select aria-label="Status" bind:value={status}>
      <option value="">Any status</option>
      {#each found as s (s)}<option value={s}>{showStatus(s)[0]}</option>{/each}
    </select>
    <label class="check small"><input type="checkbox" bind:checked={missing} /> Missing files</label>
    <label class="check small"><input type="checkbox" bind:checked={favorites} /> Favourites</label>
    <select aria-label="Sort shows" bind:value={sort}>
      <option value="">A–Z</option>
      {#each Object.entries(sorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
    </select>
    {#if narrowed}<button type="button" class="link" onclick={everything}>Clear</button>{/if}
  </div>
{/if}
<CacheNotice meta={tab === 'encoded' ? tree.meta : data.meta} app="Sonarr" />

{#if error}
  <LoadError text={error} />
{:else if series === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else if tab === 'monitored'}
  <div role="tabpanel" id="lib-panel-monitored" aria-labelledby="lib-tab-monitored">
    <MonitoredTable {id} app="Sonarr" selectable rows={monitored} {columns} what="monitored " noun="season" placeholder="Filter shows" sizeKey="rn-huntarr.library.sonarr-monitored-size"
      sort="show" setMonitored={(r, on) => {
        const season = series?.find((s) => s.id === r.show.id)?.seasons?.find((s) => s.season_number === r.season.season_number);
        if (season) season.monitored = on;
      }}
      item={(r) => ({ url: `/api/instances/${id}/series/${r.show.id}/seasons/${r.season.season_number}`, name: `${r.show.title} ${seasonName(r)}`,
        parts: [r.show.title, seasonName(r)], monitored: true })} />
  </div>
{:else if tab === 'encoded'}
  <div role="tabpanel" id="lib-panel-encoded" aria-labelledby="lib-tab-encoded">
    {#if encodedError}
      <LoadError text={encodedError} />
    {:else if encoded === null}
      <div class="skeleton" role="status" aria-label="Loading"></div>
    {:else}
      <SonarrEncoded {id} shows={encoded} reload={loadTree} />
    {/if}
  </div>
{:else if tab === 'subtitles'}
  <div role="tabpanel" id="lib-panel-subtitles" aria-labelledby="lib-tab-subtitles"><MissingSubs bind:this={subs} {id} app="sonarr" /></div>
{:else if tab === 'non-english'}
  <div role="tabpanel" id="lib-panel-non-english" aria-labelledby="lib-tab-non-english"><NonEnglishTracks bind:this={foreign} {id} app="sonarr" kind="subtitles" /></div>
{:else if tab === 'non-english-audio'}
  <div role="tabpanel" id="lib-panel-non-english-audio" aria-labelledby="lib-tab-non-english-audio"><NonEnglishTracks bind:this={foreign} {id} app="sonarr" kind="audio" /></div>
{:else if tab === 'containers'}
  <div role="tabpanel" id="lib-panel-containers" aria-labelledby="lib-tab-containers"><OtherContainers bind:this={others} {id} app="sonarr" /></div>
{:else}
  <div id="lib-panel-browser" aria-labelledby="lib-tab-browser">
  <p class="muted small">{filter.trim() || missing || status || favorites || !libraryPrefs.showUnmonitored ? `${formatCount(shown.length)} of ${formatCount(series.length)}` : formatCount(series.length)} shows{#if shown.length || picker.on}{' '}· <button type="button" class="link" onclick={() => picker.toggle()}>{picker.on ? 'Done' : 'Select'}</button>{/if}</p>
  <BulkEdit {picker} app="Sonarr" noun="show" url={`/api/instances/${id}/series`} {id} items={shown} reload={() => data.load()} />
  <Scrubber names={sort ? [] : shown.map((s) => s.title)} items={gallery} label="Jump to shows by letter">
  <div class="gallery" bind:this={gallery}>
    {#each shown as s (s.id)}
      <PosterTile href={`/sonarr/${id}/${s.id}`} src={cover(id, s.images, 'poster')} title={s.title}
        subtitle={[s.year, s.network].filter(Boolean).join(' · ')} badge={s.monitored ? null : ['Unmonitored', 'warn']}
        have={s.statistics?.episode_file_count} total={s.statistics?.episode_count} corner={seasonCount(s)} size={s.statistics?.size_on_disk ? bytes(s.statistics.size_on_disk) : ''}
        status={s.status ? showStatus(s.status) : null} favorite={s.favorite} text={s.overview ?? ''}
        onpick={picker.on ? (e) => picker.pick(shown.map((x) => x.id), s.id, e.shiftKey) : undefined} picked={picker.on && picker.ids.has(s.id)} />
    {/each}
  </div>
  </Scrubber>
  {#if !shown.length}<p class="muted">No shows match.{#if narrowed} <button type="button" class="link" onclick={everything}>Show all shows</button>{/if}</p>{/if}
  </div>
{/if}
