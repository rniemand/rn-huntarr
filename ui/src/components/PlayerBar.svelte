<script lang="ts">
  import { onMount } from 'svelte';
  import { player, current, save, next, previous, playAt, remove, move, clear, dockPlayer, finished } from '../lib/player.svelte';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import LikeButton from './LikeButton.svelte';
  import Modal from './Modal.svelte';

  // PLAY-02: the app-wide player, docked at the bottom of every page while the queue has tracks. It sits in the layout,
  // so navigating doesn't stop the music.
  let audio = $state<HTMLAudioElement>();
  let showQueue = $state(false);
  let home: HTMLElement;
  let box: HTMLElement;
  onMount(() => dockPlayer(box, home));
  let savedAt = 0;
  const track = $derived(current());
  $effect(() => {
    if (!track) showQueue = false; // the queue emptied
  });
  // Other bars docked at the bottom (Settings' save bar) sit above the player: --player-height is its height, or 0.
  let height = $state(0);
  $effect(() => {
    document.documentElement.style.setProperty('--player-height', `${track ? height : 0}px`);
  });

  // Back where it was after a reload; later loads start at 0 (go() resets position).
  function loaded() {
    if (audio && player.position > 0) audio.currentTime = player.position;
    player.position = 0;
  }
  function progress() {
    if (audio && Date.now() - savedAt > 5000) {
      savedAt = Date.now();
      save(audio.currentTime);
    }
  }
  // <audio> can't read the endpoint's JSON error, so ask for one byte to learn why the file wouldn't play.
  async function failed() {
    if (!track) return;
    player.paused = true;
    try {
      const r = await fetch(`/api/instances/${track.instanceId}/trackfiles/${track.trackFileId}/stream`, { headers: { Range: 'bytes=0-0' } });
      player.error = r.ok ? "Your browser can't play this file." : ((await r.json().catch(() => null))?.error ?? `Can't play this file (${r.status}).`);
    } catch {
      player.error = "Can't reach RnHuntarr.";
    }
  }
</script>

<div class="player-home" bind:this={home}></div>
<div class="player-box" bind:this={box}>
{#if track}
  <div class="card player" role="region" aria-label="Player" bind:offsetHeight={height}>
    <div class="now">
      {#if track.cover}<img src={track.cover} alt="" />{/if}
      <div class="what small">
        <strong>{track.title}</strong>
        <a class="muted" href={track.albumUrl}>{track.artist} – {track.album}</a>
      </div>
      <div class="controls">
        <LikeButton item={track} onerror={(text) => (player.error = text)} />
        <IconButton icon={icons.skipBack} label="Previous track" disabled={player.index === 0} onclick={previous} />
        <IconButton icon={player.paused ? icons.play : icons.pause} label={player.paused ? 'Play' : 'Pause'} onclick={() => (player.paused = !player.paused)} />
        <IconButton icon={icons.skipForward} label="Next track" disabled={player.index >= player.queue.length - 1} onclick={next} />
        <IconButton icon={icons.queue} label="Show the queue" onclick={() => (showQueue = true)} />
        <IconButton icon={icons.saveFile} label={`Download ${track.title}`} href={`/api/instances/${track.instanceId}/trackfiles/${track.trackFileId}/stream?download=true`} />
        <IconButton icon={icons.playlist} label="Liked songs" href="/liked" sameTab />
      </div>
      {#key track.key}
        <audio bind:this={audio} bind:paused={player.paused} controls preload="metadata" autoplay={!player.paused}
          src={`/api/instances/${track.instanceId}/trackfiles/${track.trackFileId}/stream`}
          onloadedmetadata={loaded} ontimeupdate={progress} onpause={() => audio && save(audio.currentTime)} onended={finished} onerror={failed}></audio>
      {/key}
    </div>
    {#if player.error}<p class="error small" role="alert">{player.error}</p>{/if}
  </div>
{/if}
</div>

<!-- The queue, in a modal. It's a dialog in the top layer, outside the moving player box, so it stays open wherever the player is. -->
<Modal bind:open={showQueue} title={`Queue · ${player.queue.length} ${player.queue.length === 1 ? 'song' : 'songs'}`} wide>
  <div class="queue-head">
    <span class="muted small">Click a song to play it. A song leaves the queue once it has played.</span>
    <span class="head-actions">
      <a class="small" href="/queues" onclick={() => (showQueue = false)}>Save or load a queue…</a>
      <button type="button" class="small" onclick={() => { clear(); showQueue = false; }}>Clear queue</button>
    </span>
  </div>
  <ol class="queue">
    {#each player.queue as q, i (q.key)}
      <li class:current={i === player.index}>
        <button type="button" class="link" onclick={() => playAt(i)} aria-current={i === player.index || undefined}>
          {q.title} <span class="muted">· {q.artist} – {q.album}</span>
        </button>
        <span class="row-actions">
          <IconButton plain icon={icons.moveUp} label={`Move ${q.title} up`} disabled={i === 0} onclick={() => move(i, -1)} />
          <IconButton plain icon={icons.moveDown} label={`Move ${q.title} down`} disabled={i === player.queue.length - 1} onclick={() => move(i, 1)} />
          <IconButton plain icon={icons.clear} label={`Remove ${q.title} from the queue`} onclick={() => remove(i)} />
        </span>
      </li>
    {/each}
  </ol>
</Modal>

<style>
  /* On the dashboard (PLAY-05) the player is a card at the top, not docked at the bottom. */
  :global(.player-slot) .player { position: static; margin: 0 0 1rem; box-shadow: none; }
  .player { position: sticky; bottom: 0; z-index: 5; margin-top: 1rem; display: grid; gap: 0.5rem;
    padding-bottom: calc(0.75rem + env(safe-area-inset-bottom)); box-shadow: 0 -4px 12px rgb(0 0 0 / 0.15); }
  .now { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; }
  .now img { width: 44px; height: 44px; object-fit: cover; border-radius: 3px; }
  .what { display: grid; min-width: 8rem; flex: 1; }
  .what > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .controls { display: flex; align-items: center; gap: 0.25rem; }
  audio { flex: 2 1 16rem; min-width: 12rem; height: 2.25rem; }
  .queue { max-height: 60vh; overflow-y: auto; margin: 0; padding-left: 1.75rem; }
  .queue-head { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 0.5rem; margin-bottom: 0.5rem; }
  .queue li { display: flex; align-items: center; gap: 0.5rem; }
  .queue li.current { font-weight: 600; }
  .queue .link { flex: 1; text-align: left; background: none; border: none; padding: 0.2rem 0; color: inherit; font: inherit; cursor: pointer; }
  .row-actions { display: flex; white-space: nowrap; }
  .head-actions { display: flex; align-items: center; gap: 0.75rem; }
</style>
