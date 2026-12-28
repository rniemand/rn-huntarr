<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { toast } from '../lib/toast.svelte';
  import { get, message } from '../lib/api';
  import { date } from '../lib/library';
  import { dislike, undislike } from '../lib/likes.svelte';
  import { matches } from '../lib/library';
  import { current, player, playNow } from '../lib/player.svelte';
  import { toItem, type SavedTrack } from '../lib/savedTracks';
  import * as icons from '../lib/icons';
  import IconButton from '../components/IconButton.svelte';
  import RatingStars from '../components/RatingStars.svelte';
  import PlayCount from '../components/PlayCount.svelte';
  import SongPager from '../components/SongPager.svelte';
  import { Paged, listView } from '../lib/paged.svelte';
  import { formatCount } from '../lib/count';

  // LIKE-03: the disliked songs, newest first; each can be heard again and have its dislike removed.
  interface Song extends SavedTrack { disliked_at: string }

  let songs = $state<Song[] | null>(null);
  let error = $state('');

  let errors = $state<string[]>([]);
  const playingHere = (s: Song) => current()?.instanceId === s.instance_id && current()?.trackFileId === s.track_file_id;
  function play(s: Song) {
    if (playingHere(s)) player.paused = !player.paused;
    else playNow([toItem(s)]); // only this one: the others are disliked too
  }

  get<{ tracks: Song[]; errors: string[] }>('/api/dislikes/tracks').then((r) => ([songs, errors] = [r.tracks, r.errors])).catch((e) => (error = message(e)));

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
  const view = listView('disliked'); // QUEUE-19
  let search = $state(view.query);
  $effect(() => void (view.query = search));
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
  const paged = new Paged(() => shown, () => [search, sort], view); // QUEUE-17
</script>

{#if error}
  <LoadError text={error} />
{:else if songs === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else if songs.length === 0}
  <p class="muted">No disliked songs. Use the thumbs down in the player to skip a song and leave it out of Shuffle.</p>
{:else}
  {#each errors as e (e)}<LoadError small text={e} />{/each}
  <div class="tools">
    <input type="search" placeholder="Filter songs" aria-label="Filter disliked songs" bind:value={search} />
    <select aria-label="Sort disliked songs" bind:value={sort}>
      <option value="">Newest first</option>
      {#each Object.entries(sorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
    </select>
  </div>
  <p class="muted small">{search.trim() ? `${formatCount(shown.length)} of ${formatCount(songs.length)}` : formatCount(songs.length)} {songs.length === 1 ? 'song' : 'songs'}, skipped by Shuffle and continuous play.</p>
  <div class="card table-wrap">
    <table class="stack">
      <thead><tr><th class="play" aria-label="Play"></th><th>Title</th><th>Artist</th><th>Album</th><th class="extra">Rating</th><th class="extra">Plays</th><th>Disliked</th><th aria-label="Actions"></th></tr></thead>
      <tbody>
        {#each paged.rows as song (`${song.instance_id}:${song.track_id}`)}
          {@const on = playingHere(song) && !player.paused}
          <tr class:current={playingHere(song)}>
            <td class="play">{#if song.track_file_id > 0}<IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${song.title}`} onclick={() => play(song)} />{/if}</td>
            <td class="primary">{song.title || 'Track'}{#if !song.track_file_id} <span class="badge bad">Can't play</span>{/if}</td>
            <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}`}>{song.artist}</a></td>
            <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}/${song.album_id}`}>{song.album}</a></td>
            <td class="rate extra"><RatingStars item={{ instanceId: song.instance_id, trackId: song.track_id }} onerror={(text) => toast(text, false)} /></td><!-- RATE-01 -->
            <td class="muted extra" data-label="Plays"><PlayCount item={{ instanceId: song.instance_id, trackId: song.track_id }} /></td>
            <td class="muted" data-label="Disliked">{date(song.disliked_at)}</td>
            <td class="row-actions">
              <IconButton plain icon={icons.clear} text="Remove" label={`Remove the dislike from ${song.title}`} onclick={() => remove(song)} />
            </td>
          </tr>
        {:else}
          <tr><td colspan="8" class="muted">No disliked song matches. <button type="button" class="link" onclick={() => (search = '')}>Clear the filter</button></td></tr>
        {/each}
      </tbody>
    </table>
  </div>
  <SongPager {paged} />
{/if}

<style>
  .row-actions { white-space: nowrap; text-align: right; width: 1%; }
  .rate, .play { white-space: nowrap; width: 1%; }
  @media (max-width: 600px) { table.stack td.play:not(:empty) ~ td.primary { flex: 1 1 calc(100% - 4rem); } }
  /* beside the menu on a small window there is no room for all of it; stacked (MOB-10) there is */
  .table-wrap { container-type: inline-size; }
  @media (min-width: 601px) { @container (max-width: 680px) { .extra { display: none; } } }
  .tools { display: flex; flex-wrap: wrap; gap: 0.5rem; margin-bottom: 0.5rem; }
</style>
