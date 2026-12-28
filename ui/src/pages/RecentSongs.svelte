<script lang="ts">
  import { toast } from '../lib/toast.svelte';
  import * as icons from '../lib/icons';
  import { openSongMenu } from '../lib/songMenu.svelte';
  import { player, current, playNow, enqueue, playNext, entry, type QueueItem } from '../lib/player.svelte';
  import { fresh, shufflePlay } from '../lib/savedTracks';
  import { recent, clearRecent } from '../lib/recent.svelte';
  import { Picker } from '../lib/pick.svelte';
  import { pickPage } from '../lib/pick';
  import SongBulk from '../components/SongBulk.svelte';
  import IconButton from '../components/IconButton.svelte';
  import RatingStars from '../components/RatingStars.svelte';
  import PlayCount from '../components/PlayCount.svelte';
  import LikeButton from '../components/LikeButton.svelte';
  import { loadRatings } from '../lib/ratings.svelte';
  import { matches } from '../lib/library';
  import { listView } from '../lib/paged.svelte';
  import { formatCount } from '../lib/count';

  // UI-40: Recently played, newest first.
  loadRatings();
  // UI-45: a search box, as playlists have
  const view = listView('recent'); // QUEUE-19
  let query = $state(view.query);
  $effect(() => void (view.query = query));
  const found = (i: QueueItem) => matches(`${i.title} ${i.artist} ${i.album}`, query);
  const all = $derived(recent.list.map((p) => ({ at: p.at, item: entry(p.item) })));
  const songs = $derived(all.filter((s) => found(s.item)));
  const items = $derived(songs.map((s) => s.item));
  const playingHere = (item: QueueItem) => current()?.instanceId === item.instanceId && current()?.trackFileId === item.trackFileId;
  function play(item: QueueItem) {
    if (playingHere(item)) player.paused = !player.paused;
    else playNow(fresh(items), items.indexOf(item));
  }
  // UI-72: ticked songs, as in Liked songs (QUEUE-12)
  const picker = new Picker<string>();
  const keyOf = (i: QueueItem) => `${i.instanceId}:${i.trackFileId}`;
  const order = $derived(items.map(keyOf));
  const when = (iso: string) => new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });
</script>

<div class="icon-row tight">
  <IconButton plain icon={icons.play} text="Play" label="Play the recently played songs again" disabled={!items.length} onclick={() => playNow(fresh(items))} />
  <IconButton plain icon={icons.shuffle} text="Shuffle" label="Play the recently played songs in random order" disabled={!items.length} onclick={() => shufflePlay(fresh(items))} />
  <IconButton plain icon={icons.queue} text="Queue" label="Add the recently played songs to the queue" disabled={!items.length}
    onclick={() => { enqueue(fresh(items)); toast(`Added ${formatCount(items.length)} ${items.length === 1 ? 'song' : 'songs'} to the queue.`); }} />
  <IconButton plain icon={icons.clear} text="Clear" label="Clear the recently played list" disabled={!items.length}
    onclick={() => toast('Cleared the recently played list.', true, { label: 'Undo', run: clearRecent() })} />
  <IconButton plain icon={icons.calendar} text="Day by day" label="What you played, day by day" sameTab href="/media/listening/days" />
  {#if all.length}<input type="search" class="small" placeholder="Search title, artist or album" aria-label="Search recently played songs" bind:value={query} />{/if}
</div>

{#if all.length && !songs.length}
  <p class="muted">No recently played song matches. <button type="button" class="link" onclick={() => (query = '')}>Clear the search</button></p>
{:else if !songs.length}
  <p class="muted">Nothing played yet. The last 50 songs you play show up here.</p>
{:else}
  <SongBulk items={items.filter((i) => picker.ids.has(keyOf(i)))} onclear={() => picker.clear()} />
  <div class="card table-wrap">
    <table class="stack headed">
      <thead><tr><th class="act"><input type="checkbox" checked={order.every((k) => picker.ids.has(k))} onclick={() => (picker.ids = pickPage(picker.ids, order))} aria-label="Select every song shown" /></th><th class="play" aria-label="Play"></th><th>Title</th><th>Artist</th><th>Album</th><th>Rating</th><th>Plays</th><th>Played</th></tr></thead>
      <tbody>
        {#each songs as { at, item } (keyOf(item))}
          {@const here = playingHere(item)}
          {@const on = here && !player.paused}
          <tr class:current={here} oncontextmenu={(e) => openSongMenu(e, item)}>
            <td class="act"><input type="checkbox" checked={picker.ids.has(keyOf(item))} onclick={(e) => picker.pick(order, keyOf(item), e.shiftKey)} aria-label={`Select ${item.title}`} /></td>
            <td class="play">
              <span class="track-actions">
                <IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${item.title}`} onclick={() => play(item)} />
                <IconButton plain icon={icons.playNext} label={`Play ${item.title} next`}
                  onclick={() => { playNext(fresh([item])); toast(`${item.title} plays next.`); }} />
                <LikeButton {item} onerror={(text) => toast(text, false)} />
                <IconButton plain icon={icons.more} label={`More for ${item.title}`} onclick={(e) => openSongMenu(e, item)} />
              </span>
            </td>
            <td class="primary">{item.title}</td>
            <td>{#if item.artistId != null}<a href={`/lidarr/${item.instanceId}/${item.artistId}`}>{item.artist}</a>{:else}{item.artist}{/if}</td>
            <td><a href={item.albumUrl}>{item.album}</a></td>
            <td class="rate">{#if item.trackId != null}<RatingStars {item} onerror={(text) => toast(text, false)} />{/if}</td>
            <td class="muted" data-label="Plays">{#if item.trackId != null}<PlayCount {item} />{/if}</td>
            <td class="muted" data-label="Played">{when(at)}</td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}

<style>
  .act input[type='checkbox'] { margin: 0; vertical-align: middle; }
  .play, .rate, .act { width: 1%; white-space: nowrap; }
  .track-actions { display: inline-flex; }
</style>
