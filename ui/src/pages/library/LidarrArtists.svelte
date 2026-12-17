<script module lang="ts">
  export const filters: Record<string, string> = {}; // kept while the app is open, so coming back from an item keeps the search
  type Tab = 'browser' | 'monitored' | 'missing' | 'encode';
  const openTabs: Record<string, Tab> = {}; // the same, for the tab
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { message } from '../../lib/api';
  import { Cached, worst } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { cover, instanceName, matches, type ArrImage, type LidarrStats } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import { bytes } from '../../lib/sabnzbd';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import { encoding } from '../../lib/encoding.svelte';
  import { enqueue, randomTracks, startContinuous, player } from '../../lib/player.svelte';
  import Tabs from '../../components/Tabs.svelte';
  import ArrWanted from '../../components/ArrWanted.svelte';
  import LidarrMonitored from '../../components/LidarrMonitored.svelte';
  import LidarrEncodeCandidates from '../../components/LidarrEncodeCandidates.svelte';
  import type { InstanceStatus } from '../../lib/settings';

  // LIB-06: a Lidarr instance's artists as a gallery.
  interface Artist { id: number; artist_name: string; monitored: boolean; statistics: LidarrStats | null; images: ArrImage[] | null }

  let { id }: { id: string } = $props();
  let name = $state('');
  let artists = $state<Artist[] | null>(null);
  let error = $state('');
  let filter = $state(untrack(() => filters[id] ?? '')); // the page is re-created for each id
  $effect(() => {
    filters[id] = filter;
  });

  $effect(() => {
    instanceName(id, 'Lidarr').then((n) => (name = n)).catch(() => {});
    data.load().catch((e) => (error = message(e)));
  });
  // CACHE-02: painted from RnHuntarr's cache, then from Lidarr when that was stale.
  const data = new Cached<Artist[]>(() => `/api/instances/${id}/artists`, (a) => (artists = a));
  const fmt = new Cached<Record<string, boolean>>(() => `/api/instances/${id}/artists/formats`, (f) => (formats = f));
  // LIB-37: the Browser tab (the gallery), then tables of the monitored albums, the missing ones and (ENC-18) the files to encode.
  let tab = $state<Tab>(untrack(() => openTabs[id] ?? 'browser'));
  $effect(() => {
    openTabs[id] = tab;
  });
  const tabs = $derived<[Tab, string][]>([['browser', 'Browser'], ['monitored', 'Monitored'], ['missing', 'Missing'],
    ...(encoding.enabled ? [['encode', 'Encode candidates'] as [Tab, string]] : [])]);
  $effect(() => {
    if (tab === 'encode' && !encoding.enabled) tab = 'browser';
  });
  let refreshed = $state(0); // Reload on a table tab reloads that tab
  let missingKey = $state(0);
  const reload = () => {
    if (tab === 'monitored' || tab === 'encode') return void refreshed++;
    if (tab === 'missing') return void missingKey++;
    Promise.all([data.load(true), encoding.enabled ? fmt.load(true) : null]).catch((e) => (error = message(e)));
  };
  // ENC-14: which artists have every file in the encoding format; asked for after the gallery shows (one Lidarr call per artist).
  let formats = $state<Record<string, boolean> | null>(null);
  let todoOnly = $state(false);
  $effect(() => {
    if (!encoding.enabled || !artists) return;
    untrack(() => fmt.load().catch(() => {}));
  });
  const todo = (a: Artist) => formats?.[a.id] === false;
  const shown = $derived(visible(artists ?? []).filter((a) => matches(a.artist_name, filter) && (!todoOnly || todo(a))));
  const albums = (n: number) => `${n} album${n === 1 ? '' : 's'}`;

  // LIB-40: the library in numbers, above the gallery.
  const stats = $derived.by(() => {
    const all = artists ?? [];
    const sum = (f: (s: LidarrStats) => number) => all.reduce((n, a) => n + (a.statistics ? f(a.statistics) : 0), 0);
    return { artists: all.length, monitored: all.filter((a) => a.monitored).length, albums: sum((s) => s.album_count),
      songs: sum((s) => s.track_file_count), tracks: sum((s) => s.track_count), size: sum((s) => s.size_on_disk) };
  });

  // LIB-41: an A–Z bar beside the gallery (# for anything else): click or drag along it to jump to the first artist with that letter.
  const LETTERS = ['#', ...'ABCDEFGHIJKLMNOPQRSTUVWXYZ'];
  const letterOf = (name: string) => {
    const c = name.normalize('NFD').charAt(0).toUpperCase();
    return c >= 'A' && c <= 'Z' ? c : '#';
  };
  const firstAt = $derived.by(() => {
    const at = new Map<string, number>();
    shown.forEach((a, i) => {
      const l = letterOf(a.artist_name);
      if (!at.has(l)) at.set(l, i);
    });
    return at;
  });
  let gallery = $state<HTMLDivElement>();
  let jumped = $state('');
  function jump(letter: string) {
    const i = firstAt.get(letter);
    if (i === undefined || !gallery) return;
    jumped = letter;
    gallery.children[i]?.scrollIntoView({ block: 'start' });
  }
  function drag(e: PointerEvent) {
    if (e.type === 'pointerdown') (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
    else if (!(e.buttons & 1)) return;
    const el = document.elementFromPoint(e.clientX, e.clientY)?.closest<HTMLElement>('[data-letter]');
    if (el && el.dataset.letter !== jumped) jump(el.dataset.letter!);
  }
  // LIB-30: the downloaded songs and their size on disk, under the album count.
  const songs = (s: LidarrStats | null) => (s?.track_file_count ? `${s.track_file_count} song${s.track_file_count === 1 ? '' : 's'} · ${bytes(s.size_on_disk)}` : '');

  // PLAY-04: Shuffle adds this many random downloaded tracks, from random artists, to the queue. The count is remembered.
  const countKey = 'rn-huntarr.shuffle-count';
  let count = $state(Number(localStorage.getItem(countKey)) || 25);
  let shuffling = $state(false);
  let note = $state<{ ok: boolean; text: string } | null>(null);

  async function shuffle() {
    const n = Math.min(200, Math.max(1, Math.round(count) || 25));
    [count, shuffling, note] = [n, true, null];
    localStorage.setItem(countKey, String(n));
    try {
      const tracks = await randomTracks(id, n);
      enqueue(tracks);
      note = tracks.length
        ? { ok: true, text: `Added ${tracks.length} random ${tracks.length === 1 ? 'track' : 'tracks'} to the queue.` }
        : { ok: false, text: 'No downloaded tracks to shuffle.' };
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      shuffling = false;
    }
  }

  // PLAY-11: Continuous play: a random song now, then random songs for as long as it's on.
  let starting = $state(false);
  async function continuous() {
    [starting, note] = [true, null];
    try {
      if (!(await startContinuous(id))) note = { ok: false, text: 'No downloaded tracks to play.' };
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      starting = false;
    }
  }
</script>

<div class="page-head">
  <h1>Lidarr library{#if name} <span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    {#if artists && tab === 'browser'}
      <UnmonitoredToggle />
      {#if formats}<label class="check small"><input type="checkbox" bind:checked={todoOnly} /> Not all {encoding.format.toUpperCase()}</label>{/if}
      <input type="search" placeholder="Filter artists" aria-label="Filter artists" bind:value={filter} />
    {/if}
    <IconButton icon={icons.playlist} label="My songs: liked, disliked and playlists" href="/liked" sameTab />
    <IconButton icon={icons.refresh} label="Reload from Lidarr" busy={data.reloading || fmt.reloading} onclick={reload} />
    <IconButton icon={icons.calendar} label="Calendar" href={`/lidarr/${id}/calendar`} sameTab />
  </div>
</div>
<Tabs {tabs} bind:active={tab} label="Library views" prefix="lib-" />

{#if tab === 'monitored'}
  <div role="tabpanel" id="lib-panel-monitored" aria-labelledby="lib-tab-monitored"><LidarrMonitored {id} refresh={refreshed} /></div>
{:else if tab === 'missing'}
  <div role="tabpanel" id="lib-panel-missing" aria-labelledby="lib-tab-missing">
    {#key missingKey}<ArrWanted app="lidarr" instance={{ instance_id: id, name: name || 'Lidarr' } as InstanceStatus} list="missing" />{/key}
  </div>
{:else if tab === 'encode'}
  <div role="tabpanel" id="lib-panel-encode" aria-labelledby="lib-tab-encode"><LidarrEncodeCandidates {id} refresh={refreshed} /></div>
{:else}
<div id="lib-panel-browser" aria-labelledby="lib-tab-browser">
<CacheNotice meta={worst(data.meta, fmt.meta)} app="Lidarr" />

{#if error}
  <p class="error">{error}</p>
{:else if artists === null}
  <p class="muted">Loading…</p>
{:else}
  <dl class="stats card">
    <div><dt>Artists</dt><dd>{stats.artists.toLocaleString()}</dd><dd class="muted small">{stats.monitored.toLocaleString()} monitored</dd></div>
    <div><dt>Albums</dt><dd>{stats.albums.toLocaleString()}</dd></div>
    <div><dt>Songs</dt><dd>{stats.songs.toLocaleString()}</dd><dd class="muted small">of {stats.tracks.toLocaleString()} tracks</dd></div>
    <div><dt>Missing</dt><dd>{Math.max(0, stats.tracks - stats.songs).toLocaleString()}</dd><dd class="muted small">tracks</dd></div>
    <div><dt>Size</dt><dd>{bytes(stats.size)}</dd></div>
  </dl>
  {#if artists.some((a) => a.statistics?.track_file_count)}
    <form class="shuffle" onsubmit={(e) => { e.preventDefault(); shuffle(); }}>
      <button type="submit" disabled={shuffling} aria-describedby="shuffle-hint" title="Add random songs from random artists to the queue">{shuffling ? 'Shuffling…' : 'Shuffle'}</button>
      <input type="number" min="1" max="200" bind:value={count} aria-label="How many random songs" />
      <span id="shuffle-hint" class="muted small">random songs</span>
      <button type="button" disabled={starting} onclick={continuous} title="Play random songs from random artists, non-stop, until you turn it off in the player">
        {starting ? 'Starting…' : player.continuous === id ? 'Restart continuous play' : 'Continuous play'}
      </button>
      {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
    </form>
  {/if}
  <p class="muted small">{filter.trim() || todoOnly || !libraryPrefs.showUnmonitored ? `${shown.length} of ${artists.length}` : artists.length} artists</p>
  <div class="browse">
  {#if shown.length}
    <nav class="scrubber" aria-label="Jump to artists by letter" onpointerdown={drag} onpointermove={drag}>
      {#each LETTERS as l (l)}
        <button type="button" data-letter={l} disabled={!firstAt.has(l)} onclick={() => jump(l)} aria-label={`Artists starting with ${l === '#' ? 'a number or symbol' : l}`}>{l}</button>
      {/each}
    </nav>
  {/if}
  <div class="gallery" bind:this={gallery}>
    {#each shown as a (a.id)}
      <PosterTile href={`/lidarr/${id}/${a.id}`} src={cover(id, a.images, 'poster')} title={a.artist_name} square
        subtitle={a.statistics ? albums(a.statistics.album_count) : ''} detail={songs(a.statistics)} badge={a.monitored ? null : ['Unmonitored', 'warn']}
        have={a.statistics?.track_file_count} total={a.statistics?.track_count}
        check={formats?.[a.id] ? `Every file is ${encoding.format.toUpperCase()}` : ''} />
    {/each}
  </div>
  </div>
  {#if !shown.length}<p class="muted">No artists match.</p>{/if}
{/if}
</div>
{/if}

<style>
  .stats { display: flex; flex-wrap: wrap; gap: 0.75rem 2rem; margin: 0 0 1rem; padding: 0.75rem 1rem; }
  .stats dt { font-size: 0.75rem; text-transform: uppercase; letter-spacing: 0.04em; color: var(--muted); }
  .stats dd { margin: 0; font-size: 1.25rem; font-weight: 600; font-variant-numeric: tabular-nums; }
  .stats dd.small { font-size: 0.75rem; font-weight: normal; }
  .gallery > :global(*) { scroll-margin-top: 1rem; }
  /* LIB-41: a column beside the gallery that sticks while it scrolls, so it never covers the page's head. */
  .browse { display: flex; flex-direction: row-reverse; align-items: flex-start; gap: 0.5rem; }
  .browse > .gallery { flex: 1; min-width: 0; }
  .scrubber { position: sticky; top: 1rem; display: flex; flex-direction: column; touch-action: none; user-select: none; }
  @media (max-width: 768px) { .scrubber { top: 4.5rem; } .gallery > :global(*) { scroll-margin-top: 4.5rem; } } /* below the sticky top bar */
  .scrubber button { min-height: 0; height: min(1.35rem, 3.2vh); width: 1.5rem; padding: 0; border: none; background: none; color: var(--accent);
    font-size: min(0.7rem, 2.4vh); font-weight: 600; line-height: 1; }
  .scrubber button:disabled { color: var(--muted); opacity: 0.4; }
  @media not ((hover: none) and (pointer: coarse)) { .scrubber button:hover:not(:disabled) { color: var(--text); } }

  /* A row, not the app's column form; wraps only on narrow screens, the note going last. */
  .shuffle { flex-direction: row; flex-wrap: wrap; align-items: center; gap: 0.4rem 0.6rem; margin-bottom: 0.75rem; }
  .shuffle input { width: 4.5rem; text-align: right; }
</style>
