<script module lang="ts">
  /** What the mini player needs from the player bar, which owns the <audio> element. */
  export interface MiniControls { readonly time: number; readonly duration: number; seek: (t: number) => void; dislike: () => void;
    volume: number; muted: boolean }
  const MINI_HEIGHT = 175, LYRICS_HEIGHT = 520;
  const openKey = 'rn-huntarr.mini-lyrics'; // LYR-02: whether the lyrics were open, kept in this browser
  const wasOpen = () => localStorage.getItem(openKey) === 'true';
  /** The height to open the window at: room for the lyrics when they were open last time. */
  export const miniHeight = () => (wasOpen() ? LYRICS_HEIGHT : MINI_HEIGHT);
</script>

<script lang="ts">
  import { player, current, next, previous } from '../lib/player.svelte';
  import { isLiked, toggleLike } from '../lib/likes.svelte';
  import { message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { playingLyrics, replaceLyrics, searchingLyrics } from '../lib/lyrics.svelte';
  import Lyrics from './Lyrics.svelte';

  // PLAY-15: the pop-out mini player, mounted in a Document Picture-in-Picture window that floats above other windows. It
  // shares the app's player state; the music keeps playing in the RnHuntarr tab. Plain buttons with titles: the app's
  // tooltips draw in the main window.
  let { ctl }: { ctl: MiniControls } = $props();

  const track = $derived(current());
  const clock = (s: number) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
  const percent = $derived(ctl.duration ? Math.min(100, (ctl.time / ctl.duration) * 100) : 0);
  const liked = $derived(track ? isLiked(track) : false);
  const like = () => track && toggleLike(track).catch((e) => (player.error = message(e)));

  // LYR-02: the expander grows the window (browsers allow that only from a click in it) and shows the lyrics under the song.
  const lyrics = $derived(playingLyrics(track));
  let open = $state(wasOpen());
  function toggleLyrics(e: MouseEvent) {
    open = !open;
    localStorage.setItem(openKey, String(open));
    const win = (e.currentTarget as HTMLElement).ownerDocument.defaultView!;
    const height = open ? Math.max(win.innerHeight, LYRICS_HEIGHT) : MINI_HEIGHT;
    try {
      win.resizeTo(win.outerWidth, height + win.outerHeight - win.innerHeight);
    } catch {
      // the browser won't resize it: the lyrics show in the space there is
    }
  }
</script>

{#snippet button(icon: string, label: string, onclick: (e: MouseEvent) => void, disabled = false, cls = '')}
  <button type="button" class="btn {cls}" title={label} aria-label={label} {disabled} {onclick}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${icon}")`}></span>
  </button>
{/snippet}

{#if track}
  <main class="mini" class:open>
    {#if track.cover}<img class="art" src={track.cover} alt="" />{:else}<span class="art blank" aria-hidden="true"><span class="icon" style:mask-image={`url("${icons.music}")`}></span></span>{/if}
    <div class="body">
      <div class="what">
        <strong title={track.title}>{track.title}</strong>
        <span class="muted" title={`${track.artist} – ${track.album}`}>{track.artist} – {track.album}</span>
      </div>
      <div class="controls">
        {#if track.trackId != null}
          {@render button(icons.dislike, `Dislike ${track.title}: skip it and leave it out of Shuffle`, ctl.dislike)}
        {/if}
        {@render button(icons.skipBack, 'Previous track', previous, player.index === 0)}
        <button type="button" class="play" title={player.paused ? 'Play' : 'Pause'} aria-label={player.paused ? 'Play' : 'Pause'}
          onclick={() => (player.paused = !player.paused)}>
          <span class="icon" aria-hidden="true" style:mask-image={`url("${player.paused ? icons.play : icons.pause}")`}></span>
        </button>
        {@render button(icons.skipForward, 'Next track', next, player.index >= player.queue.length - 1)}
        {#if track.trackId != null}
          {@render button(liked ? icons.liked : icons.like, `${liked ? 'Unlike' : 'Like'} ${track.title}`, like, false, liked ? 'on' : '')}
        {/if}
        {#if open && lyrics.length}
          {@render button(icons.refresh, 'Wrong lyrics? Search for others', () => replaceLyrics(track, ctl.duration), searchingLyrics())}
        {/if}
        {#if lyrics.length || open}
          {@render button(open ? icons.moveUp : icons.moveDown, open ? 'Hide the lyrics' : 'Show the lyrics', toggleLyrics)}
        {/if}
      </div>
      <div class="seek">
        <span>{clock(ctl.time)}</span>
        <input type="range" min="0" max={ctl.duration || 0} step="any" value={ctl.time} disabled={!ctl.duration} aria-label="Seek"
          aria-valuetext={`${clock(ctl.time)} of ${clock(ctl.duration)}`} style:--p={`${percent}%`}
          oninput={(e) => ctl.seek(Number(e.currentTarget.value))} />
        <span>{clock(ctl.duration)}</span>
      </div>
      <div class="seek volume">
        {@render button(ctl.muted || ctl.volume === 0 ? icons.volumeMute : icons.volume, ctl.muted ? 'Unmute' : 'Mute', () => (ctl.muted = !ctl.muted))}
        <input type="range" min="0" max="1" step="0.01" value={ctl.muted ? 0 : ctl.volume} aria-label="Volume" style:--p={`${(ctl.muted ? 0 : ctl.volume) * 100}%`}
          oninput={(e) => { ctl.volume = Number(e.currentTarget.value); ctl.muted = false; }} />
      </div>
      {#if player.error}<p class="error" role="alert">{player.error}</p>{/if}
    </div>
    {#if open && lyrics.length}<Lyrics lines={lyrics} time={ctl.time} seek={ctl.seek} />{/if}
  </main>
{:else}
  <main class="mini empty"><p class="muted">Nothing is playing.</p></main>
{/if}

<style>
  /* Only the pop-out window's page (PlayerBar marks it): Svelte puts these in the main app's stylesheet too. */
  :global(html.mini-player), :global(html.mini-player body) { height: 100%; margin: 0; }
  :global(html.mini-player body) { overflow: hidden; background: linear-gradient(135deg, color-mix(in srgb, var(--accent) 14%, var(--panel)), var(--bg) 70%); }
  .mini { box-sizing: border-box; height: 100%; display: flex; align-items: center; gap: 0.85rem; padding: 0.75rem; }
  .empty { justify-content: center; }
  .art { flex: none; height: min(100%, 7.5rem); aspect-ratio: 1; object-fit: cover; border-radius: var(--radius-sm); background: var(--panel-2);
    box-shadow: 0 4px 14px rgb(0 0 0 / 0.35); }
  .blank { display: grid; place-items: center; color: var(--muted); }
  .blank .icon { width: 40%; height: 40%; background: currentColor; mask: no-repeat center / contain; }
  .body { flex: 1; min-width: 0; display: grid; gap: 0.35rem; }
  .what { display: grid; min-width: 0; line-height: 1.3; }
  .what > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .what .muted { font-size: 0.8rem; }
  .controls { display: flex; align-items: center; justify-content: center; gap: 0.35rem; }
  .btn { display: grid; place-items: center; width: 2rem; height: 2rem; min-height: 0; padding: 0; border: none; border-radius: 50%; background: none; color: var(--text); }
  .btn:hover:not(:disabled) { background: var(--hover); }
  .btn:disabled { opacity: 0.35; }
  .btn.on { color: var(--error); }
  .icon { width: 1.1rem; height: 1.1rem; background: currentColor; mask: no-repeat center / contain; }
  .play { display: grid; place-items: center; width: 2.5rem; height: 2.5rem; min-height: 0; padding: 0; border: none; border-radius: 50%;
    background: var(--accent); color: var(--accent-text); }
  .play:hover { filter: brightness(1.1); background: var(--accent); }
  .play .icon { width: 1.25rem; height: 1.25rem; }
  .seek { display: flex; align-items: center; gap: 0.5rem; font-size: 0.72rem; color: var(--muted); font-variant-numeric: tabular-nums; }
  .seek span { min-width: 2.2rem; text-align: center; }
  .volume { justify-self: center; width: min(100%, 11rem); }
  .volume .btn { width: 1.5rem; height: 1.5rem; }
  input[type='range'] { flex: 1; min-width: 0; height: 1rem; min-height: 0; margin: 0; padding: 0; border: none; background: none; appearance: none; cursor: pointer; }
  input[type='range']::-webkit-slider-runnable-track { height: 4px; border-radius: 2px;
    background: linear-gradient(to right, var(--accent) var(--p, 0%), color-mix(in srgb, var(--muted) 30%, transparent) var(--p, 0%)); }
  input[type='range']::-webkit-slider-thumb { appearance: none; width: 12px; height: 12px; margin-top: -4px; border-radius: 50%; background: var(--text); }
  .error { margin: 0; font-size: 0.75rem; color: var(--error); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  /* a tall window: the cover on top, large */
  @media (min-height: 300px) {
    .mini { flex-direction: column; justify-content: center; }
    .art { height: auto; width: min(100%, calc(100vh - 13rem)); }
    .body { width: 100%; }
    .what { text-align: center; }
  }
  /* LYR-02: the song on top, the lyrics in the rest of the window; the same without lyrics, so it stays put between songs */
  .mini.open { display: grid; grid-template: auto minmax(0, 1fr) / auto minmax(0, 1fr); align-items: center; }
  .open .art { width: auto; height: 6.5rem; }
  .open .what { text-align: left; }
  .open > :global(.lyrics) { grid-column: 1 / -1; height: 100%; box-sizing: border-box; }
</style>
