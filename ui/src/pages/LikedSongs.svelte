<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import SongBulk from '../components/SongBulk.svelte';
  import { pickRows, pickPage } from '../lib/pick';
  import { toast } from '../lib/toast.svelte';
  import { get, message } from '../lib/api';
  import { session } from '../lib/session.svelte';
  import { date, matches } from '../lib/library';
  import { toItem, savedOf, fresh, shufflePlay, type SavedTrack } from '../lib/savedTracks';
  import { dragSongs } from '../lib/playlists.svelte';
  import * as icons from '../lib/icons';
  import { openSongMenu } from '../lib/songMenu.svelte';
  import { player, current, playNow, enqueue, playNext, playContinuous, LIKED, type QueueItem } from '../lib/player.svelte';
  import IconButton from '../components/IconButton.svelte';
  import RatingStars from '../components/RatingStars.svelte';
  import PlayCount from '../components/PlayCount.svelte';
  import SongPager from '../components/SongPager.svelte';
  import { Paged, songView } from '../lib/paged.svelte';
  import { ratingOf, loadRatings } from '../lib/ratings.svelte';
  import LikeButton from '../components/LikeButton.svelte';
  import { formatCount } from '../lib/count';

  // LIKE-02: the Liked songs playlist, newest like first. Songs whose track has no file (or whose Lidarr didn't answer) are
  // listed but can't be played.
  interface Song extends SavedTrack { liked_at: string }

  let songs = $state<{ song: Song; item: QueueItem }[] | null>(null);
  let errors = $state<string[]>([]);
  let error = $state('');

  get<{ tracks: Song[]; errors: string[] }>('/api/likes/tracks')
    .then((r) => {
      errors = r.errors;
      songs = r.tracks.map((s) => ({ song: s, item: toItem(s) }));
    })
    .catch((e) => (error = message(e)));

  // RATE-03: show only some of the liked songs: by rating, or the latest likes.
  type Filter = 'all' | 'unrated' | '3' | '4' | '5' | 'recent';
  const filterKey = 'rn-huntarr.liked.filter';
  const filters: [Filter, string][] = [['all', 'All'], ['unrated', 'Not rated yet'], ['5', 'Rated 5 stars'], ['4', 'Rated 4 stars and up'],
    ['3', 'Rated 3 stars and up'], ['recent', 'Liked in the last 30 days']];
  let filter = $state<Filter>(filters.find(([f]) => f === localStorage.getItem(filterKey))?.[0] ?? 'all');
  $effect(() => localStorage.setItem(filterKey, filter));
  loadRatings();
  const monthAgo = Date.now() - 30 * 86_400_000;
  const keep = (s: { song: Song; item: QueueItem }) => filter === 'all' ? true
    : filter === 'unrated' ? ratingOf(s.item) === 0
    : filter === 'recent' ? Date.parse(s.song.liked_at) >= monthAgo
    : ratingOf(s.item) >= Number(filter);
  // UI-45: a search box, as playlists have
  const view = songView('liked'); // QUEUE-19
  let query = $state(view.query);
  $effect(() => void (view.query = query));
  const found = (i: QueueItem) => matches(`${i.title} ${i.artist} ${i.album}`, query);
  const filtered = $derived((songs ?? []).filter((s) => keep(s) && found(s.item)));

  // RATE-01: the Rating heading sorts: best rated first, then lowest first, then newest like first again (unrated count as 0).
  const sortKey = 'rn-huntarr.liked.sort'; // UI-32: remembered
  let byRating = $state<'descending' | 'ascending' | null>((['descending', 'ascending'] as const).find((d) => d === localStorage.getItem(sortKey)) ?? null);
  $effect(() => localStorage.setItem(sortKey, byRating ?? ''));
  const sortRating = () => (byRating = byRating === null ? 'descending' : byRating === 'descending' ? 'ascending' : null);
  const shown = $derived(byRating === null ? filtered
    : [...filtered].sort((a, b) => (ratingOf(a.item) - ratingOf(b.item)) * (byRating === 'descending' ? -1 : 1)));
  const paged = new Paged(() => shown, () => [query, filter, byRating], view); // QUEUE-17

  const playable = $derived(shown.filter((s) => s.song.track_file_id > 0).map((s) => s.item));
  const playingHere = (item: QueueItem) => current()?.instanceId === item.instanceId && current()?.trackFileId === item.trackFileId;
  function play(item: QueueItem) {
    if (playingHere(item)) player.paused = !player.paused;
    else playNow(fresh(playable), playable.indexOf(item)); // the playlist from this song on, like an album
  }

  // PLAY-12: Continuous play: a random liked song now, then random liked songs for as long as it's on.
  let starting = $state(false);
  async function continuous() {
    starting = true;
    await playContinuous(LIKED);
    starting = false;
  }

  // QUEUE-12: tick songs (shift-click ticks a range) for Play next, Add to queue, Add to playlist or Rate on them all.
  const keyOf = (i: QueueItem) => `${i.instanceId}:${i.trackId}`;
  let picked = $state(new Set<string>());
  let lastPick: string | null = null;
  const order = $derived((shown ?? []).map((s) => keyOf(s.item)));
  const pickedItems = $derived((shown ?? []).map((s) => s.item).filter((i) => picked.has(keyOf(i))));
  function pick(item: QueueItem, e: MouseEvent) {
    [picked, lastPick] = [pickRows(picked, order, keyOf(item), lastPick, e.shiftKey), keyOf(item)];
  }
  const onPage = $derived(paged.rows.map((s) => keyOf(s.item)));
  const allPicked = $derived(onPage.length > 0 && onPage.every((k) => picked.has(k)));
  const pickAll = () => (picked = pickPage(picked, onPage));

  // QUEUE-15: drag a song onto a playlist in the side panel to add it there; dragging a ticked song takes all the ticked ones.
  let dragging = $state(new Set<string>());
  function start(e: DragEvent, item: QueueItem) {
    dragging = picked.has(keyOf(item)) ? picked : new Set([keyOf(item)]);
    dragSongs(e, shown.filter((s) => dragging.has(keyOf(s.item))).map((s) => savedOf(s.song)));
  }
</script>

{#if error}
  <LoadError text={error} />
{:else if songs === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {#each errors as e (e)}<LoadError small text={e} />{/each}
  {#if songs.length}
    <p class="muted small count">
      <span>{filter === 'all' && !query.trim() ? formatCount(songs.length) : `${formatCount(shown.length)} of ${formatCount(songs.length)}`} {songs.length === 1 ? 'song' : 'songs'}</span>
      <select bind:value={filter} aria-label="Which liked songs to show">{#each filters as [f, text] (f)}<option value={f}>{text}</option>{/each}</select>
      <input type="search" class="small" placeholder="Search title, artist or album" aria-label="Search liked songs" bind:value={query} />
    </p>
  {/if}
  {#if songs.length === 0}
    <p class="muted">No liked songs yet. Use the heart in the player, or next to a track on an album page.</p>
    <p>{#if session.role === 'admin'}<a href="/apps/lidarr">Browse your music in Lidarr</a>{:else}<a href="/media/music">Browse the music</a>{/if}</p>
  {:else}
    <div class="icon-row tight">
      <IconButton plain icon={icons.play} text="Play" label="Play the liked songs" disabled={!playable.length} onclick={() => playNow(fresh(playable))} />
      <IconButton plain icon={icons.shuffle} text="Shuffle" label="Play the liked songs in random order" disabled={!playable.length}
        onclick={() => shufflePlay(fresh(playable))} />
      <IconButton plain icon={icons.continuous} text={player.continuous === LIKED ? 'Restart continuous' : 'Continuous play'} busy={starting}
        label="Continuous play: random liked songs, non-stop, until you turn it off in the player" disabled={!playable.length} onclick={continuous} />
      <IconButton plain icon={icons.queue} text="Queue" label="Add the liked songs to the queue" disabled={!playable.length}
        onclick={() => { enqueue(fresh(playable)); toast(`Added ${formatCount(playable.length)} ${playable.length === 1 ? 'song' : 'songs'} to the queue.`); }} />
    </div>
    <SongBulk items={pickedItems} onclear={() => (picked = new Set())} />
    <div class="card table-wrap">
      <table>
        <thead><tr><th class="act" aria-label="Drag"></th><th class="act"><input type="checkbox" checked={allPicked} onclick={pickAll} aria-label="Select the songs on this page" /></th><th class="play" aria-label="Play"></th><th>Title</th><th>Artist</th><th>Album</th><th aria-sort={byRating ?? 'none'}><button type="button" class="link" onclick={sortRating}>Rating</button></th><th>Plays</th><th>Liked</th></tr></thead>
        <tbody>
          {#each paged.rows as { song, item } (`${song.instance_id}:${song.track_id}`)}
            {@const here = playingHere(item)}
            {@const on = here && !player.paused}
            <tr draggable="true" class:current={here} class:gone={song.track_file_id === 0} class:dragged={dragging.has(keyOf(item))}
              ondragstart={(e) => start(e, item)} ondragend={() => (dragging = new Set())} oncontextmenu={(e) => openSongMenu(e, item)}>
              <td class="act grip" title="Drag onto a playlist on the left to add it there"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.grip}")`}></span></td>
              <td class="act"><input type="checkbox" checked={picked.has(keyOf(item))} onclick={(e) => pick(item, e)} aria-label={`Select ${item.title}`} /></td>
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
              <td class="rate"><RatingStars {item} onerror={(text) => toast(text, false)} /></td><!-- RATE-01 -->
              <td class="muted"><PlayCount {item} /></td>
              <td class="muted">{date(song.liked_at)}</td>
            </tr>
          {:else}
            <tr><td colspan="9" class="muted">No liked songs match. <button type="button" class="link" onclick={() => { filter = 'all'; query = ''; }}>Show all</button></td></tr>
          {/each}
        </tbody>
      </table>
    </div>
    <SongPager {paged} />
  {/if}
{/if}

<style>
  .play, .rate, .act { width: 1%; white-space: nowrap; }
  .act input[type='checkbox'] { margin: 0; vertical-align: middle; }
  .grip { color: var(--muted); }
  .grip .icon { display: inline-block; width: 1rem; height: 1rem; background: currentColor; mask: no-repeat center / contain; vertical-align: middle; }
  tr[draggable='true'] { cursor: grab; }
  tr.dragged { opacity: 0.5; }
  @media (hover: none) and (pointer: coarse) { .grip, th[aria-label='Drag'] { display: none; } } /* touch can't drag rows */
  .track-actions { display: inline-flex; }
  .spacer { display: inline-block; width: 3.2rem; } /* play and play next */
  .count { display: flex; flex-wrap: wrap; align-items: center; gap: 0.75rem; }
  .count select { width: auto; }
  tr.gone td { color: var(--muted); }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; white-space: nowrap; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
</style>
