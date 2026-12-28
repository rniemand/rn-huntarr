<script module lang="ts">
  export const filters: Record<string, string> = {}; // kept while the app is open, so coming back from an item keeps the search
  export const missingOnly: Record<string, boolean> = {}; // LIB-48, the same
  export const favoritesOnly: Record<string, boolean> = {}; // LIB-103, the same
  type Sortable = { statistics?: { size_on_disk: number; album_count: number; track_count: number; track_file_count: number } | null };
  export const gaps = (a: Sortable) => Math.max(0, (a.statistics?.track_count ?? 0) - (a.statistics?.track_file_count ?? 0));
  // UI-43: the gallery's sorts (the artist page's Next follows the same order)
  export const sorts: Record<string, [string, (a: Sortable) => number]> = {
    size: ['Largest', (a) => a.statistics?.size_on_disk ?? 0], albums: ['Most albums', (a) => a.statistics?.album_count ?? 0],
    missing: ['Most missing', gaps],
  };
  type Tab = 'browser' | 'recent' | 'monitored' | 'missing' | 'encode' | 'backups';
  const openTabs: Record<string, Tab> = {}; // the same, for the tab
</script>

<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { untrack } from 'svelte';
  import { message } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';
  import { Cached, worst } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { cover, gallerySortKey, instanceName, matches, savedGallerySort, sortGallery, type ArrImage, type LidarrStats } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import { bytes } from '../../lib/sabnzbd';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import BulkEdit from '../../components/BulkEdit.svelte';
  import { Picker } from '../../lib/pick.svelte';
  import { encoding } from '../../lib/encoding.svelte';
  import { enqueue, randomTracks, startContinuous, player } from '../../lib/player.svelte';
  import Tabs from '../../components/Tabs.svelte';
  import Scrubber from '../../components/Scrubber.svelte';
  import ArrWanted from '../../components/ArrWanted.svelte';
  import LidarrMonitored from '../../components/LidarrMonitored.svelte';
  import LidarrEncodeCandidates from '../../components/LidarrEncodeCandidates.svelte';
  import LidarrBackups from '../../components/LidarrBackups.svelte';
  import SongPicker from '../../components/SongPicker.svelte';
  import type { InstanceStatus } from '../../lib/settings';
  import Count from '../../components/Count.svelte';
  import { formatCount } from '../../lib/count';

  // LIB-06: a Lidarr instance's artists as a gallery.
  interface Artist { id: number; artist_name: string; favorite: boolean; monitored: boolean; quality_profile_id: number; statistics: LidarrStats | null; images: ArrImage[] | null }

  let { id }: { id: string } = $props();
  let name = $state('');
  let artists = $state<Artist[] | null>(null);
  let error = $state('');
  let filter = $state(untrack(() => filters[id] ?? '')); // the page is re-created for each id
  $effect(() => {
    filters[id] = filter;
  });
  let missing = $state(untrack(() => missingOnly[id] ?? false)); // LIB-48
  $effect(() => {
    missingOnly[id] = missing;
  });
  let favorites = $state(untrack(() => favoritesOnly[id] ?? false)); // LIB-103
  $effect(() => {
    favoritesOnly[id] = favorites;
  });
  let sort = $state(savedGallerySort('lidarr', sorts));
  $effect(() => localStorage.setItem(gallerySortKey('lidarr'), sort));

  $effect(() => {
    instanceName(id, 'Lidarr').then((n) => (name = n)).catch(() => {});
    data.load().catch(failed);
  });
  // CACHE-02: painted from RnHuntarr's cache, then from Lidarr when that was stale.
  const data = new Cached<Artist[]>(() => `/api/instances/${id}/artists`, (a) => (artists = a));
  const fmt = new Cached<Record<string, boolean>>(() => `/api/instances/${id}/artists/formats`, (f) => (formats = f), true);
  // LIB-37: the Browser tab (the gallery), then tables of the monitored albums, the missing ones and (ENC-18) the files to encode, and (ENC-30) the backed up originals.
  let tab = $state<Tab>(untrack(() => openTabs[id] ?? 'browser'));
  $effect(() => {
    openTabs[id] = tab;
  });
  const tabs = $derived<[Tab, string][]>([['browser', 'Browser'], ['recent', 'Recently added'], ['monitored', 'Monitored'], ['missing', 'Missing'],
    ...(encoding.enabled ? [['encode', 'Encode candidates'] as [Tab, string]] : []), ['backups', 'Backups']]);
  $effect(() => {
    if (tab === 'encode' && !encoding.enabled) tab = 'browser';
  });
  let refreshed = $state(0); // Reload on a table tab reloads that tab
  let missingKey = $state(0);
  let view = $state<{ reloading: () => boolean }>(); // the open table tab, for Reload's spinner
  // a gallery already shown stays when a reload fails (UI-48)
  const failed = (e: unknown) => (artists ? toast(message(e), false) : (error = message(e)));
  const reload = () => {
    if (tab === 'recent' || tab === 'monitored' || tab === 'encode' || tab === 'backups') return void refreshed++;
    if (tab === 'missing') return void missingKey++;
    Promise.all([data.load(true), encoding.enabled ? fmt.load(true) : null]).catch(failed);
  };
  // ENC-14: which artists have every file in the encoding format; asked for after the gallery shows (one Lidarr call per artist).
  let formats = $state<Record<string, boolean> | null>(null);
  let todoOnly = $state(false);
  $effect(() => {
    if (!encoding.enabled || !artists || tab !== 'browser') return; // only the gallery shows them
    untrack(() => fmt.load().catch(() => {}));
  });
  const todo = (a: Artist) => formats?.[a.id] === false;
  const narrowed = $derived(!!(filter.trim() || missing || todoOnly || favorites));
  const everything = () => { filter = ''; missing = todoOnly = favorites = false; };
  const shown = $derived(sortGallery(visible(artists ?? []).filter((a) => matches(a.artist_name, filter) && (!todoOnly || todo(a)) && (!missing || gaps(a) > 0) && (!favorites || a.favorite)), sorts[sort]?.[1], (a) => a.artist_name));
  const albums = (n: number) => `${formatCount(n)} album${n === 1 ? '' : 's'}`;

  // LIB-40: the library in numbers, above the gallery.
  const stats = $derived.by(() => {
    const all = artists ?? [];
    const sum = (f: (s: LidarrStats) => number) => all.reduce((n, a) => n + (a.statistics ? f(a.statistics) : 0), 0);
    return { artists: all.length, monitored: all.filter((a) => a.monitored).length, albums: sum((s) => s.album_count),
      songs: sum((s) => s.track_file_count), tracks: sum((s) => s.track_count), size: sum((s) => s.size_on_disk) };
  });

  let gallery = $state<HTMLDivElement>();
  const picker = new Picker(); // LIB-68
  // LIB-30: the downloaded songs and their size on disk, under the album count.
  const songs = (s: LidarrStats | null) => (s?.track_file_count ? `${formatCount(s.track_file_count)} song${s.track_file_count === 1 ? '' : 's'} · ${bytes(s.size_on_disk)}` : '');

  // PLAY-04: Shuffle adds this many random downloaded tracks, from random artists, to the queue. The count is remembered.
  const countKey = 'rn-huntarr.shuffle-count';
  let count = $state(Number(localStorage.getItem(countKey)) || 25);
  let shuffling = $state(false);

  async function shuffle() {
    const n = Math.min(200, Math.max(1, Math.round(count) || 25));
    [count, shuffling] = [n, true];
    localStorage.setItem(countKey, String(n));
    try {
      const tracks = await randomTracks(id, n);
      enqueue(tracks);
      if (tracks.length) toast(`Added ${formatCount(tracks.length)} random ${tracks.length === 1 ? 'track' : 'tracks'} to the queue.`);
      else toast('No downloaded tracks to shuffle.', false);
    } catch (e) {
      toast(message(e), false);
    } finally {
      shuffling = false;
    }
  }

  // PLAY-11: Continuous play: a random song now, then random songs for as long as it's on.
  let starting = $state(false);
  async function continuous() {
    starting = true;
    try {
      if (!(await startContinuous(id))) toast('No downloaded tracks to play.', false);
    } catch (e) {
      toast(message(e), false);
    } finally {
      starting = false;
    }
  }
</script>

<div class="page-head">
  <h1>Lidarr library{#if name}{' '}<span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    <IconButton icon={icons.playlist} label="My songs: liked, disliked and playlists" href="/liked" sameTab />
    <IconButton icon={icons.refresh} label="Reload from Lidarr" busy={data.reloading || fmt.reloading || view?.reloading()} onclick={reload} />
    <IconButton icon={icons.calendar} label="Calendar" href={`/lidarr/${id}/calendar`} sameTab />
  </div>
</div>
<Tabs {tabs} bind:active={tab} label="Library views" prefix="lib-" />
{#if artists && tab === 'browser'}
  <div class="library-filters"><!-- LIB-72 -->
    <UnmonitoredToggle />
    <input type="search" placeholder="Search artists" aria-label="Search artists" bind:value={filter} />
    <label class="check small"><input type="checkbox" bind:checked={missing} /> Missing files</label>
    <label class="check small"><input type="checkbox" bind:checked={favorites} /> Favourites</label>
    {#if formats}<label class="check small"><input type="checkbox" bind:checked={todoOnly} /> Not all {encoding.format.toUpperCase()}</label>{/if}
    <select aria-label="Sort artists" bind:value={sort}>
      <option value="">A–Z</option>
      {#each Object.entries(sorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
    </select>
    {#if narrowed}<button type="button" class="link" onclick={everything}>Clear</button>{/if}
  </div>
{/if}

{#if tab === 'recent'}
  <div role="tabpanel" id="lib-panel-recent" aria-labelledby="lib-tab-recent"><LidarrMonitored bind:this={view} {id} refresh={refreshed} recent /></div>
{:else if tab === 'monitored'}
  <div role="tabpanel" id="lib-panel-monitored" aria-labelledby="lib-tab-monitored"><LidarrMonitored bind:this={view} {id} refresh={refreshed} /></div>
{:else if tab === 'missing'}
  <div role="tabpanel" id="lib-panel-missing" aria-labelledby="lib-tab-missing">
    {#key missingKey}<ArrWanted app="lidarr" instance={{ instance_id: id, name: name || 'Lidarr' } as InstanceStatus} list="missing" />{/key}
  </div>
{:else if tab === 'encode'}
  <div role="tabpanel" id="lib-panel-encode" aria-labelledby="lib-tab-encode"><LidarrEncodeCandidates bind:this={view} {id} refresh={refreshed} /></div>
{:else if tab === 'backups'}
  <div role="tabpanel" id="lib-panel-backups" aria-labelledby="lib-tab-backups"><LidarrBackups bind:this={view} {id} refresh={refreshed} /></div>
{:else}
<div id="lib-panel-browser" aria-labelledby="lib-tab-browser">
<CacheNotice meta={worst(data.meta, fmt.meta)} app="Lidarr" />

{#if error}
  <LoadError text={error} />
{:else if artists === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {@const playable = artists.some((a) => a.statistics?.track_file_count)}
  <!-- LIB-75: only on a phone; elsewhere they always show -->
  <button type="button" class="link small fold" aria-expanded={libraryPrefs.lidarrExtras} aria-controls="lidarr-extras"
    onclick={() => (libraryPrefs.lidarrExtras = !libraryPrefs.lidarrExtras)}>{playable ? 'Stats and shuffle' : 'Stats'}<span class="chev" aria-hidden="true"></span></button>
  <div id="lidarr-extras" class:folded={!libraryPrefs.lidarrExtras}>
  <dl class="stats card">
    <div><dt>Artists</dt><dd><Count n={stats.artists} /></dd><dd class="muted small"><Count n={stats.monitored} /> monitored</dd></div>
    <div><dt>Albums</dt><dd><Count n={stats.albums} /></dd></div>
    <div><dt>Songs</dt><dd><Count n={stats.songs} /></dd><dd class="muted small">of <Count n={stats.tracks} /> tracks</dd></div>
    <div><dt>Missing</dt><dd><Count n={Math.max(0, stats.tracks - stats.songs)} /></dd><dd class="muted small">tracks</dd></div>
    <div><dt>Size</dt><dd>{bytes(stats.size)}</dd></div>
  </dl>
  {#if playable}
    <div class="play">
    <form class="shuffle" onsubmit={(e) => { e.preventDefault(); shuffle(); }}>
      <button type="submit" disabled={shuffling} aria-describedby="shuffle-hint" title="Add random songs from random artists to the queue">{shuffling ? 'Shuffling…' : 'Shuffle'}</button>
      <input type="number" min="1" max="200" bind:value={count} aria-label="How many random songs" />
      <span id="shuffle-hint" class="muted small">random songs</span>
      <button type="button" disabled={starting} onclick={continuous} title="Play random songs from random artists, non-stop, until you turn it off in the player">
        {starting ? 'Starting…' : player.continuous === id ? 'Restart continuous play' : 'Continuous play'}
      </button>
    </form>
    <SongPicker {id} />
    </div>
  {/if}
  </div>
  <p class="muted small">{filter.trim() || todoOnly || missing || favorites || !libraryPrefs.showUnmonitored ? `${formatCount(shown.length)} of ${formatCount(artists.length)}` : formatCount(artists.length)} artists{#if shown.length || picker.on}{' '}· <button type="button" class="link" onclick={() => picker.toggle()}>{picker.on ? 'Done' : 'Select'}</button>{/if}</p>
  <BulkEdit {picker} app="Lidarr" noun="artist" url={`/api/instances/${id}/artists`} {id} items={shown} reload={() => data.load()} />
  <Scrubber names={sort ? [] : shown.map((a) => a.artist_name)} items={gallery} label="Jump to artists by letter">
  <div class="gallery" bind:this={gallery}>
    {#each shown as a (a.id)}
      <PosterTile href={`/lidarr/${id}/${a.id}`} src={cover(id, a.images, 'poster')} title={a.artist_name} square favorite={a.favorite}
        subtitle={a.statistics ? albums(a.statistics.album_count) : ''} detail={songs(a.statistics)} badge={a.monitored ? null : ['Unmonitored', 'warn']}
        have={a.statistics?.track_file_count} total={a.statistics?.track_count}
        check={formats?.[a.id] ? `Every file is ${encoding.format.toUpperCase()}` : ''}
        onpick={picker.on ? (e) => picker.pick(shown.map((x) => x.id), a.id, e.shiftKey) : undefined} picked={picker.on && picker.ids.has(a.id)} />
    {/each}
  </div>
  </Scrubber>
  {#if !shown.length}<p class="muted">No artists match.{#if narrowed} <button type="button" class="link" onclick={everything}>Show all artists</button>{/if}</p>{/if}
{/if}
</div>
{/if}

<style>
  .fold { display: none; }
  @media (max-width: 600px) {
    .fold { display: inline-flex; align-items: center; gap: 0.5rem; margin-bottom: 0.75rem; }
    .fold .chev { width: 0.4rem; height: 0.4rem; border: solid currentColor; border-width: 0 1.5px 1.5px 0; transform: rotate(-45deg); }
    .fold[aria-expanded='true'] .chev { transform: translateY(-0.1rem) rotate(45deg); }
    .folded { display: none; }
  }
  .stats { display: grid; grid-template-columns: repeat(auto-fit, minmax(7rem, 1fr)); gap: 0.75rem 0; margin: 0 0 1rem; padding: 0.75rem 0; overflow: hidden; }
  /* a divider left of each stat; the one starting a row sits just outside the card's edge, where overflow hides it */
  .stats > div { border-left: 1px solid var(--border); margin-left: -1px; padding: 0 0.5rem; text-align: center; }
  .stats dt { font-size: 0.75rem; text-transform: uppercase; letter-spacing: 0.04em; color: var(--muted); }
  .stats dd { margin: 0; font-size: 1.25rem; font-weight: 600; font-variant-numeric: tabular-nums; }
  .stats dd.small { font-size: 0.75rem; font-weight: normal; }

  /* A row, not the app's column form; wraps only on narrow screens. */
  .play, .shuffle { display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 0.4rem 0.6rem; }
  .play { margin-bottom: 0.75rem; }
  .shuffle input { width: 4.5rem; text-align: right; }
</style>
