<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { toast } from '../lib/toast.svelte';
  import { get, message } from '../lib/api';
  import { date } from '../lib/library';
  import { skippedArtists, skippedAlbums, loadSkipped, toggleAlbum, toggleArtist } from '../lib/skipped.svelte';
  import { dislike, undislike } from '../lib/likes.svelte';
  import { matches } from '../lib/library';
  import * as icons from '../lib/icons';
  import IconButton from '../components/IconButton.svelte';
  import RatingStars from '../components/RatingStars.svelte';
  import PlayCount from '../components/PlayCount.svelte';
  import SongPager from '../components/SongPager.svelte';
  import { Paged } from '../lib/paged.svelte';

  // LIKE-03: the disliked songs, newest first, as saved (no Lidarr call); each can have its dislike removed.
  interface Song { instance_id: string; track_id: number; title: string; artist: string; album: string; artist_id: number; album_id: number; disliked_at: string }

  let songs = $state<Song[] | null>(null);
  let error = $state('');

  get<Song[]>('/api/dislikes').then((s) => (songs = s)).catch((e) => (error = message(e)));

  // SKIP-01/02: the artists and albums skipped, listed under the songs
  loadSkipped();
  const artists = $derived(Object.values(skippedArtists).sort((a, b) => a.artist.localeCompare(b.artist)));
  const albums = $derived(Object.values(skippedAlbums).sort((a, b) => a.artist.localeCompare(b.artist) || a.album.localeCompare(b.album)));

  async function remove(song: Song) {
    try {
      await undislike(song.instance_id, song.track_id);
      const at = songs!.indexOf(song);
      songs = songs!.filter((s) => s !== song);
      // UI-44: Undo dislikes it again and puts it back where it was
      toast(`Removed the dislike from ${song.title || 'the song'}.`, true, { label: 'Undo', run: () => restore(song, at) });
    } catch (e) {
      toast(message(e), false);
    }
  }
  async function restore(song: Song, at: number) {
    try {
      await dislike({ key: '', instanceId: song.instance_id, trackFileId: 0, trackId: song.track_id, artistId: song.artist_id, albumId: song.album_id, title: song.title, artist: song.artist, album: song.album, albumUrl: '', cover: null });
      if (songs && !songs.includes(song)) songs = [...songs.slice(0, at), song, ...songs.slice(at)];
    } catch (e) {
      toast(message(e), false);
    }
  }
  // UI-44: a filter and a sort, as the other song lists have; the sort is remembered
  let search = $state('');
  const sortKey = 'rn-huntarr.disliked.sort';
  const sorts: Record<string, [string, (a: Song, b: Song) => number]> = {
    title: ['Title', (a, b) => a.title.localeCompare(b.title)],
    artist: ['Artist', (a, b) => a.artist.localeCompare(b.artist) || a.album.localeCompare(b.album) || a.title.localeCompare(b.title)],
  };
  const savedSort = localStorage.getItem(sortKey) ?? '';
  let sort = $state(savedSort in sorts ? savedSort : '');
  $effect(() => localStorage.setItem(sortKey, sort));
  const shown = $derived.by(() => {
    const list = (songs ?? []).filter((s) => matches(`${s.title} ${s.artist} ${s.album}`, search));
    return sort ? list.sort(sorts[sort][1]) : list;
  });
  const paged = new Paged(() => shown, () => [search, sort]); // QUEUE-17
</script>

{#if error}
  <LoadError text={error} />
{:else if songs === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else if songs.length === 0}
  <p class="muted">No disliked songs. Use the thumbs down in the player to skip a song and leave it out of Shuffle.</p>
{:else}
  <div class="tools">
    <input type="search" placeholder="Filter songs" aria-label="Filter disliked songs" bind:value={search} />
    <select aria-label="Sort disliked songs" bind:value={sort}>
      <option value="">Newest first</option>
      {#each Object.entries(sorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
    </select>
  </div>
  <p class="muted small">{search.trim() ? `${shown.length} of ${songs.length}` : songs.length} {songs.length === 1 ? 'song' : 'songs'}, skipped by Shuffle and continuous play.</p>
  <div class="card table-wrap">
    <table>
      <thead><tr><th>Title</th><th>Artist</th><th>Album</th><th>Rating</th><th>Plays</th><th>Disliked</th><th aria-label="Actions"></th></tr></thead>
      <tbody>
        {#each paged.rows as song (`${song.instance_id}:${song.track_id}`)}
          <tr>
            <td>{song.title || 'Track'}</td>
            <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}`}>{song.artist}</a></td>
            <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}/${song.album_id}`}>{song.album}</a></td>
            <td class="rate"><RatingStars item={{ instanceId: song.instance_id, trackId: song.track_id }} onerror={(text) => toast(text, false)} /></td><!-- RATE-01 -->
            <td class="muted"><PlayCount item={{ instanceId: song.instance_id, trackId: song.track_id }} /></td>
            <td class="muted">{date(song.disliked_at)}</td>
            <td class="row-actions">
              <IconButton plain icon={icons.clear} text="Remove" label={`Remove the dislike from ${song.title}`} onclick={() => remove(song)} />
            </td>
          </tr>
        {:else}
          <tr><td colspan="7" class="muted">No disliked song matches. <button type="button" class="link" onclick={() => (search = '')}>Clear the filter</button></td></tr>
        {/each}
      </tbody>
    </table>
  </div>
  <SongPager {paged} />
{/if}

<h2>Skipped artists</h2>
{#if artists.length}
  <p class="muted small">Never picked by Shuffle or continuous play. You can still play and queue them yourself.</p>
  <div class="card table-wrap">
    <table>
      <thead><tr><th>Artist</th><th>Skipped</th><th aria-label="Actions"></th></tr></thead>
      <tbody>
        {#each artists as a (`${a.instance_id}:${a.artist_id}`)}
          <tr>
            <td><a href={`/lidarr/${a.instance_id}/${a.artist_id}`}>{a.artist || 'Artist'}</a></td>
            <td class="muted">{date(a.skipped_at)}</td>
            <td class="row-actions">
              <IconButton plain icon={icons.clear} text="Remove" label={`Stop skipping ${a.artist}`} onclick={() => toggleArtist(a.instance_id, a.artist_id, a.artist)} />
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
{:else}
  <p class="muted">No skipped artists. Use “Skip this artist in shuffle” in the player's ⋮ menu, or the button on an artist's page.</p>
{/if}

<h2>Skipped albums</h2>
{#if albums.length}
  <p class="muted small">Never picked by Shuffle or continuous play. You can still play and queue them yourself.</p>
  <div class="card table-wrap">
    <table>
      <thead><tr><th>Album</th><th>Artist</th><th>Skipped</th><th aria-label="Actions"></th></tr></thead>
      <tbody>
        {#each albums as a (`${a.instance_id}:${a.album_id}`)}
          <tr>
            <td><a href={`/lidarr/${a.instance_id}/${a.artist_id}/${a.album_id}`}>{a.album || 'Album'}</a></td>
            <td><a href={`/lidarr/${a.instance_id}/${a.artist_id}`}>{a.artist}</a></td>
            <td class="muted">{date(a.skipped_at)}</td>
            <td class="row-actions">
              <IconButton plain icon={icons.clear} text="Remove" label={`Stop skipping ${a.album}`} onclick={() => toggleAlbum(a.instance_id, a.album_id, a.album, a.artist_id, a.artist)} />
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
{:else}
  <p class="muted">No skipped albums. Use “Skip this album in shuffle” in the player's ⋮ menu, or the button on an album's page.</p>
{/if}

<style>
  .row-actions { white-space: nowrap; text-align: right; width: 1%; }
  .rate { white-space: nowrap; width: 1%; }
  .tools { display: flex; flex-wrap: wrap; gap: 0.5rem; margin-bottom: 0.5rem; }
</style>
