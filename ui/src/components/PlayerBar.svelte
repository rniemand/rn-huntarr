<script lang="ts">
  import { player, current, save, next, previous, playAt, remove, move, clear, finished, topUp, setContinuous, LIKED } from '../lib/player.svelte';
  import * as icons from '../lib/icons';
  import IconButton from './IconButton.svelte';
  import LikeButton from './LikeButton.svelte';
  import { dislike } from '../lib/likes.svelte';
  import { message } from '../lib/api';
  import Modal from './Modal.svelte';

  // PLAY-02/05: the app-wide player, the first card of every page while the queue has tracks. It sits in the layout,
  // so navigating doesn't stop the music.
  let audio = $state<HTMLAudioElement>();
  let showQueue = $state(false);
  let savedAt = 0;
  // PLAY-08: phones get a slim seek bar in place of the browser's audio controls.
  let time = $state(0); // read from <audio>, never bound to it: a binding would carry it into the next song's element
  let duration = $state(0);
  $effect(() => {
    if (track?.key) time = 0; // a new song starts at 0 on the seek bar too
  });
  // PLAY-11: in continuous mode, a queue down to its last song gets a random one added.
  $effect(() => {
    if (player.continuous && player.queue.length && player.index >= player.queue.length - 1) topUp();
  });
  // PLAY-09: keyboard media keys and the system's media controls (Windows' media flyout, phone lock screens) drive the player.
  $effect(() => {
    if (!('mediaSession' in navigator)) return;
    const session = navigator.mediaSession;
    session.metadata = track
      ? new MediaMetadata({ title: track.title, artist: track.artist, album: track.album, artwork: track.cover ? [{ src: track.cover }] : [] })
      : null;
  });
  $effect(() => {
    if (!('mediaSession' in navigator)) return;
    const handlers: [MediaSessionAction, MediaSessionActionHandler][] = [
      ['play', () => (player.paused = false)],
      ['pause', () => (player.paused = true)],
      ['previoustrack', () => player.index > 0 && previous()],
      ['nexttrack', () => player.index < player.queue.length - 1 && next()],
      ['seekto', (d) => { if (audio && d.seekTime !== undefined) audio.currentTime = d.seekTime; }],
    ];
    for (const [action, handler] of handlers) navigator.mediaSession.setActionHandler(action, handler);
    return () => { for (const [action] of handlers) navigator.mediaSession.setActionHandler(action, null); };
  });
  // LIKE-03: dislike the current song and go straight on to the next one (it leaves the queue, as a finished song does).
  function dislikeCurrent() {
    const item = track;
    if (!item) return;
    player.paused = false;
    finished();
    dislike(item).catch((e) => (player.error = message(e)));
  }
  const clock = (s: number) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
  const track = $derived(current());
  $effect(() => {
    if (!track) showQueue = false; // the queue emptied
  });

  // Back where it was after a reload; later loads start at 0 (go() resets position).
  function loaded() {
    if (audio && player.position > 0) audio.currentTime = player.position;
    player.position = 0;
    time = audio?.currentTime ?? 0;
  }
  function progress() {
    if (audio) time = audio.currentTime;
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

{#snippet dislikeButton()}
  {#if track?.trackId != null}
    <IconButton plain icon={icons.dislike} label={`Dislike ${track.title}: skip it and leave it out of Shuffle`} onclick={dislikeCurrent} />
  {/if}
{/snippet}

{#if track}
  <div class="card player" role="region" aria-label="Player">
    <div class="now">
      {#if track.cover}<img src={track.cover} alt="" />{/if}
      <div class="row">
      <div class="what small">
        <strong>{track.title}</strong>
        <a class="muted" href={track.albumUrl}>{track.artist} – {track.album}</a>
      </div>
      <div class="controls like"><LikeButton item={track} onerror={(text) => (player.error = text)} />{@render dislikeButton()}</div>
      <div class="controls main">
        <IconButton icon={icons.skipBack} label="Previous track" disabled={player.index === 0} onclick={previous} />
        <IconButton icon={player.paused ? icons.play : icons.pause} label={player.paused ? 'Play' : 'Pause'} onclick={() => (player.paused = !player.paused)} />
        <IconButton icon={icons.skipForward} label="Next track" disabled={player.index >= player.queue.length - 1} onclick={next} />
        <IconButton icon={icons.queue} label="Show the queue" onclick={() => (showQueue = true)} />
        <IconButton icon={icons.continuous} tone={player.continuous ? 'primary' : ''}
          label={player.continuous ? `Continuous play is on: random ${player.continuous === LIKED ? 'liked ' : ''}songs keep playing. Turn it off` : 'Continuous play: keep playing random songs when the queue runs out'}
          onclick={() => setContinuous(player.continuous ? null : track.instanceId)} />
      </div>
      </div>
      <div class="row">
      <div class="seek small muted">
        <span>{clock(time)}</span>
        <input type="range" min="0" max={duration || 0} step="1" value={time} disabled={!duration} aria-label="Seek"
          oninput={(e) => audio && (audio.currentTime = Number(e.currentTarget.value))} />
        <span>{clock(duration || 0)}</span>
      </div>
      <div class="controls side">
        <span class="narrow-only"><LikeButton item={track} onerror={(text) => (player.error = text)} />{@render dislikeButton()}</span>
        <IconButton icon={icons.saveFile} label={`Download ${track.title}`} href={`/api/instances/${track.instanceId}/trackfiles/${track.trackFileId}/stream?download=true`} />
        <span class="wide-only">
          <IconButton icon={icons.library} label="Browse the Lidarr library" href={`/lidarr/${track.instanceId}`} sameTab />
          <IconButton icon={icons.playlist} label="My songs" href="/liked" sameTab />
        </span>
        <!-- PLAY-13: stops the music and empties the queue, which hides the player until a song is played again -->
        <IconButton icon={icons.clear} label="Close the player" onclick={clear} />
      </div>
      </div>
      {#key track.key}
        <audio bind:this={audio} bind:paused={player.paused} bind:duration controls preload="metadata" autoplay={!player.paused}
          src={`/api/instances/${track.instanceId}/trackfiles/${track.trackFileId}/stream`}
          onloadedmetadata={loaded} ontimeupdate={progress} onpause={() => audio && save(audio.currentTime)} onended={finished} onerror={failed}></audio>
      {/key}
    </div>
    {#if player.error}<p class="error small" role="alert">{player.error}</p>{/if}
  </div>
{/if}

<!-- The queue, in a modal. -->
<Modal bind:open={showQueue} title={`Queue · ${player.queue.length} ${player.queue.length === 1 ? 'song' : 'songs'}`} wide>
  <div class="queue-head">
    <span class="muted small">Click a song to play it. A song leaves the queue once it has played.{#if player.continuous} Continuous play is on: when the queue runs out, a random song is added.{/if}</span>
    <span class="head-actions">
      <a class="small" href="/queues" onclick={() => (showQueue = false)}>Save or load a playlist…</a>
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
  /* PLAY-07: it sticks to the top while the page scrolls, below the phone top bar. */
  .player { position: sticky; top: var(--topbar-height, 0px); z-index: 1; margin: 0 0 1rem; display: grid; gap: 0.5rem;
    box-shadow: 0 4px 12px rgb(0 0 0 / 0.15); }
  .now { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; }
  .now img { width: 44px; height: 44px; object-fit: cover; border-radius: 3px; }
  .what { display: grid; min-width: 8rem; flex: 1; }
  .what > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .controls { display: flex; align-items: center; gap: 0.25rem; }
  .like { margin-right: -0.5rem; } /* as close to previous as the other controls are to each other */
  .seek, .narrow-only { display: none; }
  .row, .wide-only { display: contents; } /* on desktop one line; on phones each .row is a line of its own */
  /* PLAY-08: on phones two rows, the track and its main controls, then a slim seek bar with like and download. The cover,
     the browser's audio controls (the element still plays) and the Liked songs link (it's in the menu) are left out. */
  @media (max-width: 600px) {
    .player { padding: 0.5rem 0.75rem; margin-bottom: 0.75rem; gap: 0.25rem; }
    .now { display: grid; gap: 0; }
    .row { display: flex; align-items: center; gap: 0.25rem; }
    .now img, audio, .like, .wide-only { display: none; }
    .narrow-only { display: contents; }
    .what { min-width: 0; }
    .main, .side { gap: 0; }
    .seek { flex: 1; min-width: 0; display: flex; align-items: center; gap: 0.4rem; font-variant-numeric: tabular-nums; }
    .seek input { flex: 1; min-width: 0; min-height: 0; padding: 0; border: none; background: none; accent-color: var(--accent); }
  }
  audio { flex: 2 1 16rem; min-width: 12rem; height: 2.25rem; }
  .queue { max-height: 60vh; overflow-y: auto; margin: 0; padding-left: 1.75rem; }
  .queue-head { display: flex; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 0.5rem; margin-bottom: 0.5rem; }
  .queue li { display: flex; align-items: center; gap: 0.5rem; }
  .queue li.current { font-weight: 600; }
  .queue .link { flex: 1; text-align: left; background: none; border: none; padding: 0.2rem 0; color: inherit; font: inherit; cursor: pointer; }
  .row-actions { display: flex; white-space: nowrap; }
  .head-actions { display: flex; align-items: center; gap: 0.75rem; }
</style>
