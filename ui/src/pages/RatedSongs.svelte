<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import SongBulk from '../components/SongBulk.svelte';
  import { pickRows, pickPage } from '../lib/pick';
  import { toast } from '../lib/toast.svelte';
  import { get, message } from '../lib/api';
  import { date, matches } from '../lib/library';
  import { toItem, fresh, shufflePlay, type SavedTrack } from '../lib/savedTracks';
  import * as icons from '../lib/icons';
  import { openSongMenu } from '../lib/songMenu.svelte';
  import { player, current, playNow, enqueue, playNext, type QueueItem } from '../lib/player.svelte';
  import IconButton from '../components/IconButton.svelte';
  import RatingStars from '../components/RatingStars.svelte';
  import PlayCount from '../components/PlayCount.svelte';
  import SongPager from '../components/SongPager.svelte';
  import { Paged, listView } from '../lib/paged.svelte';
  import { SongSort, songColumns } from '../lib/songSort.svelte';
  import LikeButton from '../components/LikeButton.svelte';
  import { formatCount } from '../lib/count';

  // RATE-03: Top rated, a list that keeps itself: the songs rated at least `min` stars, best first, then the latest rated.
  interface Song extends SavedTrack { rating: number; rated_at: string }

  const minKey = 'rn-huntarr.rated.min';
  let min = $state([3, 4, 5].find((n) => n === Number(localStorage.getItem(minKey))) ?? 4);
  let songs = $state<{ song: Song; item: QueueItem }[] | null>(null);
  let errors = $state<string[]>([]);
  let error = $state('');

  $effect(() => {
    localStorage.setItem(minKey, String(min));
    [songs, errors, error] = [null, [], ''];
    let stale = false; // other stars were picked before this answer came
    get<{ tracks: Song[]; errors: string[] }>(`/api/ratings/tracks?min=${min}`)
      .then((r) => {
        if (stale) return;
        errors = r.errors;
        songs = r.tracks.map((s) => ({ song: s, item: toItem(s) }));
      })
      .catch((e) => { if (!stale) error = message(e); });
    return () => (stale = true);
  });

  // UI-45: a search box, as playlists have
  const view = listView('rated'); // QUEUE-19
  let query = $state(view.query);
  $effect(() => void (view.query = query));
  const found = (i: QueueItem) => matches(`${i.title} ${i.artist} ${i.album}`, query);
  const sorting = new SongSort('rn-huntarr.rated.sort'); // LIKE-05; without one, best first, then the latest rated
  const shown = $derived(sorting.apply((songs ?? []).filter((s) => found(s.item))));
  const paged = new Paged(() => shown, () => [query, min, sorting.column, sorting.desc], view); // QUEUE-17
  const playable = $derived(shown.filter((s) => s.song.track_file_id > 0).map((s) => s.item));
  const playingHere = (item: QueueItem) => current()?.instanceId === item.instanceId && current()?.trackFileId === item.trackFileId;
  function play(item: QueueItem) {
    if (playingHere(item)) player.paused = !player.paused;
    else playNow(fresh(playable), playable.indexOf(item));
  }

  // QUEUE-12: tick songs (shift-click ticks a range) for Play next, Add to queue, Add to playlist or Rate on them all.
  const keyOf = (i: QueueItem) => `${i.instanceId}:${i.trackId}`;
  let picked = $state(new Set<string>());
  let lastPick: string | null = null;
  const order = $derived(shown.map((s) => keyOf(s.item)));
  const pickedItems = $derived(shown.map((s) => s.item).filter((i) => picked.has(keyOf(i))));
  function pick(item: QueueItem, e: MouseEvent) {
    [picked, lastPick] = [pickRows(picked, order, keyOf(item), lastPick, e.shiftKey), keyOf(item)];
  }
  const onPage = $derived(paged.rows.map((s) => keyOf(s.item)));
  const allPicked = $derived(onPage.length > 0 && onPage.every((k) => picked.has(k)));
  const pickAll = () => (picked = pickPage(picked, onPage));
</script>

<div class="icon-row tight">
  <label class="small">Rated <select bind:value={min} aria-label="Lowest rating to list">
    <option value={5}>5 stars</option><option value={4}>4 stars and up</option><option value={3}>3 stars and up</option>
  </select></label>
  <IconButton plain icon={icons.play} text="Play" label="Play the top rated songs" disabled={!playable.length} onclick={() => playNow(fresh(playable))} />
  <IconButton plain icon={icons.shuffle} text="Shuffle" label="Play the top rated songs in random order" disabled={!playable.length}
    onclick={() => shufflePlay(fresh(playable))} />
  <IconButton plain icon={icons.queue} text="Queue" label="Add the top rated songs to the queue" disabled={!playable.length}
    onclick={() => { enqueue(fresh(playable)); toast(`Added ${formatCount(playable.length)} ${playable.length === 1 ? 'song' : 'songs'} to the queue.`); }} />
</div>

{#if error}
  <LoadError text={error} />
{:else if songs === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {#each errors as e (e)}<LoadError small text={e} />{/each}
  {#if songs.length === 0}
    <p class="muted">No songs rated {min === 5 ? '5 stars' : `${min} stars or more`} yet. Rate songs with the stars in the player, an album page or your lists.</p>
    <p><a href="/liked">Go to Liked songs</a></p>
  {:else}
    <p class="muted small count"><span>{query.trim() ? `${formatCount(shown.length)} of ${formatCount(songs.length)}` : formatCount(songs.length)} {songs.length === 1 ? 'song' : 'songs'}</span> <input type="search" class="small" placeholder="Search title, artist or album" aria-label="Search top rated songs" bind:value={query} /></p>
    <SongBulk items={pickedItems} onclear={() => (picked = new Set())} />
    <div class="card table-wrap">
      <table class="stack headed">
        <thead><tr><th class="act"><input type="checkbox" checked={allPicked} onclick={pickAll} aria-label="Select the songs on this page" /></th><th class="play" aria-label="Play"></th>{#each songColumns as [c, label] (c)}<th aria-sort={sorting.aria(c)}><button type="button" class="link" onclick={() => sorting.by(c)}>{label}</button></th>{/each}<th>Rated</th></tr></thead>
        <tbody>
          {#each paged.rows as { song, item } (`${song.instance_id}:${song.track_id}`)}
            {@const here = playingHere(item)}
            {@const on = here && !player.paused}
            <tr class:current={here} class:gone={song.track_file_id === 0} oncontextmenu={(e) => openSongMenu(e, item)}>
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
              <td class="primary">{item.title}{#if song.track_file_id === 0} <span class="badge bad">Can't play</span>{/if}</td>
              <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}`}>{song.artist}</a></td>
              <td><a href={item.albumUrl}>{song.album}</a></td>
              <td class="rate"><RatingStars {item} onerror={(text) => toast(text, false)} /></td>
              <td class="muted" data-label="Plays"><PlayCount {item} /></td>
              <td class="muted" data-label="Rated">{date(song.rated_at)}</td>
            </tr>
          {:else}
            <tr><td colspan="8" class="muted">No top rated song matches. <button type="button" class="link" onclick={() => (query = '')}>Clear the search</button></td></tr>
          {/each}
        </tbody>
      </table>
    </div>
    <SongPager {paged} />
  {/if}
{/if}

<style>
  .count { display: flex; flex-wrap: wrap; align-items: center; gap: 0.75rem; }
  .play, .rate, .act { width: 1%; white-space: nowrap; }
  .act input[type='checkbox'] { margin: 0; vertical-align: middle; }
  .track-actions { display: inline-flex; }
  .spacer { display: inline-block; width: 3.2rem; }
  tr.gone td { color: var(--muted); }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; white-space: nowrap; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  label select { width: auto; margin-left: 0.3rem; }
</style>
