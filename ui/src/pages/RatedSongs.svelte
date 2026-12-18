<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { urlParam, setUrlParam } from '../lib/url';
  import { toast } from '../lib/toast.svelte';
  import { get, message } from '../lib/api';
  import { date } from '../lib/library';
  import { toItem, fresh, shuffled, type SavedTrack } from '../lib/savedTracks';
  import * as icons from '../lib/icons';
  import { openSongMenu } from '../lib/songMenu.svelte';
  import { player, current, playNow, enqueue, playNext, type QueueItem } from '../lib/player.svelte';
  import IconButton from '../components/IconButton.svelte';
  import RatingStars from '../components/RatingStars.svelte';
  import LikeButton from '../components/LikeButton.svelte';

  // RATE-03: Top rated, a list that keeps itself: the songs rated at least `min` stars, best first, then the latest rated.
  interface Song extends SavedTrack { rating: number; rated_at: string }

  const minKey = 'rn-huntarr.rated.min';
  let min = $state([3, 4, 5].find((n) => n === Number(urlParam('min') ?? localStorage.getItem(minKey))) ?? 4);
  $effect(() => setUrlParam('min', min === 4 ? null : min)); // UI-27
  let songs = $state<{ song: Song; item: QueueItem }[] | null>(null);
  let errors = $state<string[]>([]);
  let error = $state('');

  $effect(() => {
    localStorage.setItem(minKey, String(min));
    songs = null;
    get<{ tracks: Song[]; errors: string[] }>(`/api/ratings/tracks?min=${min}`)
      .then((r) => {
        errors = r.errors;
        songs = r.tracks.map((s) => ({ song: s, item: toItem(s) }));
      })
      .catch((e) => (error = message(e)));
  });

  const playable = $derived((songs ?? []).filter((s) => s.song.track_file_id > 0).map((s) => s.item));
  const playingHere = (item: QueueItem) => current()?.instanceId === item.instanceId && current()?.trackFileId === item.trackFileId;
  function play(item: QueueItem) {
    if (playingHere(item)) player.paused = !player.paused;
    else playNow(fresh(playable), playable.indexOf(item));
  }
</script>

<div class="icon-row tight">
  <label class="small">Rated <select bind:value={min} aria-label="Lowest rating to list">
    <option value={5}>5 stars</option><option value={4}>4 stars and up</option><option value={3}>3 stars and up</option>
  </select></label>
  <IconButton plain icon={icons.play} text="Play" label="Play the top rated songs" disabled={!playable.length} onclick={() => playNow(fresh(playable))} />
  <IconButton plain icon={icons.shuffle} text="Shuffle" label="Play the top rated songs in random order" disabled={!playable.length}
    onclick={() => playNow(shuffled(fresh(playable)))} />
  <IconButton plain icon={icons.queue} text="Queue" label="Add the top rated songs to the queue" disabled={!playable.length}
    onclick={() => { enqueue(fresh(playable)); toast(`Added ${playable.length} ${playable.length === 1 ? 'song' : 'songs'} to the queue.`); }} />
</div>

{#if error}
  <LoadError text={error} />
{:else if songs === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {#each errors as e (e)}<p class="error small">{e}</p>{/each}
  {#if songs.length === 0}
    <p class="muted">No songs rated {min === 5 ? '5 stars' : `${min} stars or more`} yet. Rate songs with the stars in the player, an album page or your lists.</p>
    <p><a href="/liked">Go to Liked songs</a></p>
  {:else}
    <p class="muted small">{songs.length} {songs.length === 1 ? 'song' : 'songs'}</p>
    <div class="card table-wrap">
      <table>
        <thead><tr><th class="play" aria-label="Play"></th><th>Title</th><th>Artist</th><th>Album</th><th>Rating</th><th>Rated</th></tr></thead>
        <tbody>
          {#each songs as { song, item } (`${song.instance_id}:${song.track_id}`)}
            {@const here = playingHere(item)}
            {@const on = here && !player.paused}
            <tr class:current={here} class:gone={song.track_file_id === 0} oncontextmenu={(e) => openSongMenu(e, item)}>
              <td class="play">
                <span class="track-actions">
                  {#if song.track_file_id > 0}
                    <IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${item.title}`} onclick={() => play(item)} />
                    <IconButton plain icon={icons.playNext} label={`Play ${item.title} next`}
                      onclick={() => { playNext(fresh([item])); toast(`${item.title} plays next.`); }} />
                  {:else}
                    <span class="spacer" title="No file in Lidarr, or Lidarr didn't answer"></span>
                  {/if}
                  <LikeButton {item} onerror={(text) => toast(text, false)} />
                  <IconButton plain icon={icons.more} label={`More for ${item.title}`} onclick={(e) => openSongMenu(e, item)} />
                </span>
              </td>
              <td>{item.title}{#if song.track_file_id === 0} <span class="badge bad">Can't play</span>{/if}</td>
              <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}`}>{song.artist}</a></td>
              <td><a href={item.albumUrl}>{song.album}</a></td>
              <td class="rate"><RatingStars {item} onerror={(text) => toast(text, false)} /></td>
              <td class="muted">{date(song.rated_at)}</td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
{/if}

<style>
  .play, .rate { width: 1%; white-space: nowrap; }
  .track-actions { display: inline-flex; }
  .spacer { display: inline-block; width: 3.2rem; }
  tr.gone td { color: var(--muted); }
  label select { width: auto; margin-left: 0.3rem; }
</style>
