<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { toast } from '../lib/toast.svelte';
  import { get, message } from '../lib/api';
  import { date } from '../lib/library';
  import { undislike } from '../lib/likes.svelte';
  import * as icons from '../lib/icons';
  import IconButton from '../components/IconButton.svelte';
  import RatingStars from '../components/RatingStars.svelte';

  // LIKE-03: the disliked songs, newest first, as saved (no Lidarr call); each can have its dislike removed.
  interface Song { instance_id: string; track_id: number; title: string; artist: string; album: string; artist_id: number; album_id: number; disliked_at: string }

  let songs = $state<Song[] | null>(null);
  let error = $state('');
  let note = $state('');

  get<Song[]>('/api/dislikes').then((s) => (songs = s)).catch((e) => (error = message(e)));

  async function remove(song: Song) {
    note = '';
    try {
      await undislike(song.instance_id, song.track_id);
      songs = songs!.filter((s) => s !== song);
    } catch (e) {
      note = message(e);
    }
  }
</script>

{#if error}
  <LoadError text={error} />
{:else if songs === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else if songs.length === 0}
  <p class="muted">No disliked songs. Use the thumbs down in the player to skip a song and leave it out of Shuffle.</p>
{:else}
  <p class="muted small">{songs.length} {songs.length === 1 ? 'song' : 'songs'}, skipped by Shuffle and continuous play.</p>
  {#if note}<p class="error small" role="alert">{note}</p>{/if}
  <div class="card table-wrap">
    <table>
      <thead><tr><th>Title</th><th>Artist</th><th>Album</th><th>Rating</th><th>Disliked</th><th aria-label="Actions"></th></tr></thead>
      <tbody>
        {#each songs as song (`${song.instance_id}:${song.track_id}`)}
          <tr>
            <td>{song.title || 'Track'}</td>
            <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}`}>{song.artist}</a></td>
            <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}/${song.album_id}`}>{song.album}</a></td>
            <td class="rate"><RatingStars item={{ instanceId: song.instance_id, trackId: song.track_id }} onerror={(text) => toast(text, false)} /></td><!-- RATE-01 -->
            <td class="muted">{date(song.disliked_at)}</td>
            <td class="row-actions">
              <IconButton plain icon={icons.clear} text="Remove" label={`Remove the dislike from ${song.title}`} onclick={() => remove(song)} />
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}

<style>
  .row-actions { white-space: nowrap; text-align: right; width: 1%; }
  .rate { white-space: nowrap; width: 1%; }
</style>
