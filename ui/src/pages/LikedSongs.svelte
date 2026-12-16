<script lang="ts">
  import { get, message } from '../lib/api';
  import { cover, date, type ArrImage } from '../lib/library';
  import * as icons from '../lib/icons';
  import { player, current, entry, playNow, enqueue, type QueueItem } from '../lib/player.svelte';
  import IconButton from '../components/IconButton.svelte';
  import LikeButton from '../components/LikeButton.svelte';

  // LIKE-02: the Liked songs playlist, newest like first. Songs whose track has no file (or whose Lidarr didn't answer) are
  // listed but can't be played.
  interface Song { instance_id: string; track_id: number; track_file_id: number; title: string; artist: string; album: string;
    artist_id: number; album_id: number; album_images: ArrImage[] | null; liked_at: string }

  let songs = $state<{ song: Song; item: QueueItem }[] | null>(null);
  let errors = $state<string[]>([]);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);

  get<{ tracks: Song[]; errors: string[] }>('/api/likes/tracks')
    .then((r) => {
      errors = r.errors;
      songs = r.tracks.map((s) => ({ song: s, item: entry({
        instanceId: s.instance_id, trackFileId: s.track_file_id, trackId: s.track_id, artistId: s.artist_id, albumId: s.album_id,
        title: s.title || 'Track', artist: s.artist, album: s.album, albumUrl: `/lidarr/${s.instance_id}/${s.artist_id}/${s.album_id}`,
        cover: cover(s.instance_id, s.album_images, 'cover'),
      }) }));
    })
    .catch((e) => (error = message(e)));

  const playable = $derived((songs ?? []).filter((s) => s.song.track_file_id > 0).map((s) => s.item));
  // Fresh keys each time: the same song can be in the queue more than once.
  const fresh = (items: QueueItem[]) => items.map(({ key: _, ...rest }) => entry(rest));
  const shuffled = (items: QueueItem[]) => {
    const a = [...items];
    for (let i = a.length - 1; i > 0; i--) {
      const j = Math.floor(Math.random() * (i + 1));
      [a[i], a[j]] = [a[j], a[i]];
    }
    return a;
  };
  const playingHere = (item: QueueItem) => current()?.instanceId === item.instanceId && current()?.trackFileId === item.trackFileId;
  function play(item: QueueItem) {
    if (playingHere(item)) player.paused = !player.paused;
    else playNow(fresh(playable), playable.indexOf(item)); // the playlist from this song on, like an album
  }
</script>

<div class="page-head">
  <h1>Liked songs{#if songs} <span class="muted">· {songs.length}</span>{/if}</h1>
</div>

{#if error}
  <p class="error">{error}</p>
{:else if songs === null}
  <p class="muted">Loading…</p>
{:else}
  {#each errors as e (e)}<p class="error small">{e}</p>{/each}
  {#if songs.length === 0}
    <p class="muted">No liked songs yet. Use the heart in the player, or next to a track on an album page.</p>
  {:else}
    <div class="icon-row tight">
      <IconButton plain icon={icons.play} text="Play" label="Play the liked songs" disabled={!playable.length} onclick={() => playNow(fresh(playable))} />
      <IconButton plain icon={icons.shuffle} text="Shuffle" label="Play the liked songs in random order" disabled={!playable.length}
        onclick={() => playNow(shuffled(fresh(playable)))} />
      <IconButton plain icon={icons.queue} text="Queue" label="Add the liked songs to the queue" disabled={!playable.length}
        onclick={() => { enqueue(fresh(playable)); note = { ok: true, text: `Added ${playable.length} ${playable.length === 1 ? 'song' : 'songs'} to the queue.` }; }} />
      {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
    </div>
    <div class="card table-wrap">
      <table>
        <thead><tr><th class="play" aria-label="Play"></th><th>Title</th><th>Artist</th><th>Album</th><th>Liked</th></tr></thead>
        <tbody>
          {#each songs as { song, item } (`${song.instance_id}:${song.track_id}`)}
            {@const here = playingHere(item)}
            {@const on = here && !player.paused}
            <tr class:current={here} class:gone={song.track_file_id === 0}>
              <td class="play">
                <span class="track-actions">
                  {#if song.track_file_id > 0}
                    <IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${item.title}`} onclick={() => play(item)} />
                  {:else}
                    <span class="spacer" title="No file in Lidarr, or Lidarr didn't answer"></span>
                  {/if}
                  <LikeButton {item} onerror={(text) => (note = { ok: false, text })} />
                </span>
              </td>
              <td>{item.title}{#if song.track_file_id === 0} <span class="badge bad">Can't play</span>{/if}</td>
              <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}`}>{song.artist}</a></td>
              <td><a href={item.albumUrl}>{song.album}</a></td>
              <td class="muted">{date(song.liked_at)}</td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
{/if}

<style>
  .play { width: 1%; white-space: nowrap; }
  .track-actions { display: inline-flex; }
  .spacer { display: inline-block; width: 1.6rem; }
  tr.current td { font-weight: 600; }
  tr.gone td { color: var(--muted); }
</style>
