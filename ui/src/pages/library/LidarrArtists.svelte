<script module lang="ts">
  const filters: Record<string, string> = {}; // kept while the app is open, so coming back from an item keeps the search
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message } from '../../lib/api';
  import { cover, instanceName, matches, type ArrImage, type LidarrStats } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import { entry, enqueue } from '../../lib/player.svelte';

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
    get<Artist[]>(`/api/instances/${id}/artists`).then((a) => (artists = a)).catch((e) => (error = message(e)));
  });
  const shown = $derived(visible(artists ?? []).filter((a) => matches(a.artist_name, filter)));
  const albums = (n: number) => `${n} album${n === 1 ? '' : 's'}`;

  // PLAY-04: Shuffle adds this many random downloaded tracks, from random artists, to the queue. The count is remembered.
  interface ShuffleTrack { track_id: number; track_file_id: number; title: string | null; artist_id: number; artist_name: string;
    album_id: number; album_title: string | null; album_images: ArrImage[] | null }
  const countKey = 'rn-huntarr.shuffle-count';
  let count = $state(Number(localStorage.getItem(countKey)) || 25);
  let shuffling = $state(false);
  let note = $state<{ ok: boolean; text: string } | null>(null);

  async function shuffle() {
    const n = Math.min(200, Math.max(1, Math.round(count) || 25));
    [count, shuffling, note] = [n, true, null];
    localStorage.setItem(countKey, String(n));
    try {
      const tracks = await get<ShuffleTrack[]>(`/api/instances/${id}/shuffle?count=${n}`);
      enqueue(tracks.map((t) => entry({
        instanceId: id, trackFileId: t.track_file_id, trackId: t.track_id, artistId: t.artist_id, albumId: t.album_id,
        title: t.title ?? 'Track', artist: t.artist_name, album: t.album_title ?? '', albumUrl: `/lidarr/${id}/${t.artist_id}/${t.album_id}`,
        cover: cover(id, t.album_images, 'cover'),
      })));
      note = tracks.length
        ? { ok: true, text: `Added ${tracks.length} random ${tracks.length === 1 ? 'track' : 'tracks'} to the queue.` }
        : { ok: false, text: 'No downloaded tracks to shuffle.' };
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      shuffling = false;
    }
  }
</script>

<div class="page-head">
  <h1>Lidarr library{#if name} <span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    {#if artists}
      <UnmonitoredToggle />
      <input type="search" placeholder="Filter artists" aria-label="Filter artists" bind:value={filter} />
    {/if}
    <IconButton icon={icons.playlist} label="Liked songs" href="/liked" sameTab />
    <IconButton icon={icons.savedQueues} label="Saved queues" href="/queues" sameTab />
    <IconButton icon={icons.calendar} label="Calendar" href={`/lidarr/${id}/calendar`} sameTab />
  </div>
</div>

{#if error}
  <p class="error">{error}</p>
{:else if artists === null}
  <p class="muted">Loading…</p>
{:else}
  {#if artists.some((a) => a.statistics?.track_file_count)}
    <form class="shuffle" onsubmit={(e) => { e.preventDefault(); shuffle(); }}>
      <button type="submit" disabled={shuffling} aria-describedby="shuffle-hint" title="Add random songs from random artists to the queue">{shuffling ? 'Shuffling…' : 'Shuffle'}</button>
      <input type="number" min="1" max="200" bind:value={count} aria-label="How many random songs" />
      <span id="shuffle-hint" class="muted small">random songs</span>
      {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
    </form>
  {/if}
  <p class="muted small">{filter.trim() || !libraryPrefs.showUnmonitored ? `${shown.length} of ${artists.length}` : artists.length} artists</p>
  <div class="gallery">
    {#each shown as a (a.id)}
      <PosterTile href={`/lidarr/${id}/${a.id}`} src={cover(id, a.images, 'poster')} title={a.artist_name} square
        subtitle={a.statistics ? albums(a.statistics.album_count) : ''} badge={a.monitored ? null : ['Unmonitored', 'warn']}
        have={a.statistics?.track_file_count} total={a.statistics?.track_count} />
    {/each}
  </div>
  {#if !shown.length}<p class="muted">No artists match.</p>{/if}
{/if}

<style>
  /* A row, not the app's column form; wraps only on narrow screens, the note going last. */
  .shuffle { flex-direction: row; flex-wrap: wrap; align-items: center; gap: 0.4rem 0.6rem; margin-bottom: 0.75rem; }
  .shuffle input { width: 4.5rem; text-align: right; }
</style>
