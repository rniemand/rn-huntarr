<script lang="ts">
  import * as icons from '../lib/icons';
  import { matches } from '../lib/library';
  import { removeSongs, savedSongs, sizeText, toEntry, type SavedSong } from '../lib/offline.svelte';
  import { current, player, playNow } from '../lib/player.svelte';
  import { shufflePlay } from '../lib/savedTracks';
  import { songCount } from '../lib/playlists.svelte';
  import { message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';

  // PLAY-42: the songs on this device. away: RnHuntarr is out of reach, so what it knows of skipped and disliked songs is too.
  let { away = false }: { away?: boolean } = $props();
  const songs = $derived([...savedSongs()].sort((a, b) => a.artist.localeCompare(b.artist) || a.album.localeCompare(b.album)));
  let find = $state('');
  const shown = $derived(songs.filter((s) => matches(`${s.title} ${s.artist} ${s.album}`, find)));
  const here = (s: SavedSong) => current()?.instanceId === s.instanceId && current()?.trackFileId === s.trackFileId;
  function play(s: SavedSong) {
    if (here(s)) player.paused = !player.paused;
    else playNow(shown.map(toEntry), shown.indexOf(s));
  }
  function shuffle() {
    if (!away) return void shufflePlay(shown.map(toEntry)).catch((e) => toast(message(e), false));
    const items = shown.map(toEntry);
    for (let i = items.length - 1; i > 0; i--) {
      const j = Math.floor(Math.random() * (i + 1));
      [items[i], items[j]] = [items[j], items[i]];
    }
    playNow(items);
  }
  let sure = $state(false);
  const remove = (list: SavedSong[]) => { sure = false; removeSongs(list).catch((e) => toast(message(e), false)); };
</script>

<p class="muted">{songCount(songs.length)} · {sizeText(songs.reduce((n, s) => n + s.size, 0))}</p>
<div class="acts">
  <IconButton labelled tone="primary" icon={icons.play} text="Play" label="Play the songs on this device" disabled={!shown.length} onclick={() => playNow(shown.map(toEntry))} />
  <IconButton labelled icon={icons.shuffle} text="Shuffle" label="Shuffle the songs on this device" disabled={!shown.length} onclick={shuffle} />
  {#if songs.length > 10}<input type="search" bind:value={find} placeholder="Find a song" aria-label="Find a song on this device" />{/if}
  {#if sure}<button type="button" class="danger" onclick={() => remove(songs)}>Remove all {songCount(songs.length)}</button> <button type="button" onclick={() => (sure = false)}>Keep them</button>
  {:else}<button type="button" onclick={() => (sure = true)}>Remove all…</button>{/if}
</div>
<ul>
  {#each shown as s (`${s.instanceId}/${s.trackFileId}`)}
    {@const on = here(s) && !player.paused}
    <li class:current={here(s)}>
      <IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${s.title}`} onclick={() => play(s)} />
      <span class="what"><strong>{s.title}</strong><span class="muted small">{s.artist} – {s.album}</span></span>
      <IconButton plain icon={icons.clear} label={`Remove ${s.title} from this device`} onclick={() => remove([s])} />
    </li>
  {:else}<li class="muted">No song matches.</li>{/each}
</ul>

<style>
  .acts { display: flex; flex-wrap: wrap; align-items: center; gap: 0.6rem; margin-bottom: 1rem; }
  .acts input { flex: 0 1 15rem; min-width: 0; }
  ul { list-style: none; margin: 0; padding: 0; }
  li { display: flex; align-items: center; gap: 0.5rem; padding: 0.35rem 0; border-bottom: 1px solid var(--border); }
  .current strong { color: var(--accent); }
  .what { flex: 1; min-width: 0; display: grid; }
  .what > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
</style>
