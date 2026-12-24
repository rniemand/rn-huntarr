<script module lang="ts">
  /** What the mini player needs from the player bar, which owns the <audio> element. */
  export interface MiniControls { readonly time: number; readonly duration: number; seek: (t: number) => void; dislike: () => void; back: () => void;
    volume: number; muted: boolean }
  const MINI_HEIGHT = 175, LYRICS_HEIGHT = 520;
  const openKey = 'rn-huntarr.mini-lyrics'; // LYR-02: whether the lyrics were open, kept in this browser
  const wasOpen = () => localStorage.getItem(openKey) === 'true';
  /** The height to open the window at: room for the lyrics when they were open last time. */
  export const miniHeight = () => (wasOpen() ? LYRICS_HEIGHT : MINI_HEIGHT);
</script>

<script lang="ts">
  import { player, current, next } from '../lib/player.svelte';
  import { isLiked, toggleLike } from '../lib/likes.svelte';
  import { message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { playingLyrics, replaceLyrics, searchingLyrics } from '../lib/lyrics.svelte';
  import { session } from '../lib/session.svelte';
  import Lyrics from './Lyrics.svelte';
  import { toSaved } from '../lib/savedTracks';
  import { ownPlaylists, playlists, loadPlaylists, addToPlaylist } from '../lib/playlists.svelte';
  import { isAlbumSkipped, isArtistSkipped, toggleAlbum, toggleArtist } from '../lib/skipped.svelte';
  import RadioChoices from './RadioChoices.svelte';
  import RatingStars from './RatingStars.svelte';
  import Count from './Count.svelte';
  import LoadError from './LoadError.svelte';

  // PLAY-15: the pop-out mini player, mounted in a Document Picture-in-Picture window that floats above other windows. It
  // shares the app's player state; the music keeps playing in the RnHuntarr tab. Plain buttons with titles: the app's
  // tooltips draw in the main window.
  let { ctl }: { ctl: MiniControls } = $props();

  const track = $derived(current());
  let noCover = $state<string | null>(); // UI-81: it couldn't load
  const art = $derived(track?.cover && track.cover !== noCover ? track.cover : null);
  const clock = (s: number) => `${Math.floor(s / 60)}:${String(Math.floor(s % 60)).padStart(2, '0')}`;
  const percent = $derived(ctl.duration ? Math.min(100, (ctl.time / ctl.duration) * 100) : 0);
  const liked = $derived(track ? isLiked(track) : false);
  const like = () => track && toggleLike(track).catch((e) => (player.error = message(e)));

  // PLAY-16: the volume and Add to playlist open small panels over the player, so they take no room until wanted.
  let pop = $state<'volume' | 'playlist' | 'more' | null>(null);
  let note = $state<{ ok: boolean; text: string } | null>(null);
  $effect(() => {
    if (!note?.ok) return; // a failure stays until the next action
    const timer = setTimeout(() => (note = null), 5000);
    return () => clearTimeout(timer);
  });
  function toggle(which: 'volume' | 'playlist' | 'more') {
    pop = pop === which ? null : which;
    note = null;
    if (pop === 'playlist') loadPlaylists();
  }
  async function addTo(p: { id: number; name: string }) {
    const song = track && toSaved(track);
    if (!song) return;
    try {
      note = { ok: true, text: await addToPlaylist(p, [song]) };
      pop = null;
    } catch (e) {
      note = { ok: false, text: message(e) };
    }
  }

  // SKIP-01/02: the ⋮ panel's switches. Their toast shows in the main window, so a failure is said here too.
  async function skip(change: Promise<string | undefined>) {
    note = null;
    const error = await change;
    if (error) note = { ok: false, text: error };
  }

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

{#snippet skipRow(name: string, kind: string, on: boolean, onclick: () => void)}
  <li><button type="button" aria-pressed={on} {onclick}><span class="name"><span class="muted">{kind}:</span> {name}</span><span class={on ? 'skipping' : 'muted'}>{on ? 'On' : 'Off'}</span></button></li>
{/snippet}

{#if track}
  <!-- svelte-ignore a11y_no_noninteractive_element_interactions, a11y_click_events_have_key_events -->
  <main class="mini" class:open onkeydown={(e) => e.key === 'Escape' && (pop = null)}
    onclick={(e) => { if (pop && !(e.target as Element).closest('.pop, .toggle')) pop = null; }}>
    <div class="art" class:blank={!art}>
      {#if art}<img src={art} alt="" onerror={() => (noCover = art)} />{:else}<span class="icon" aria-hidden="true" style:mask-image={`url("${icons.music}")`}></span>{/if}
      {#if track.trackId != null}
        <div class="stars"><RatingStars overlay item={track} onerror={(text) => (player.error = text)} /></div><!-- RATE-01 -->
      {/if}
    </div>
    <div class="body">
      <div class="top">
        <div class="what">
          <strong title={track.title}>{track.title}</strong>
          <span class="muted" title={`${track.artist} – ${track.album}`}>{track.artist} – {track.album}</span>
        </div>
        {#if track.artistId || track.albumId}
          {@render button(icons.more, 'Start a radio, or skip the artist or album in shuffle', () => toggle('more'), false, pop === 'more' ? 'toggle active' : 'toggle')}
        {/if}
      </div>
      <div class="controls">
        {#if track.trackId != null}
          {@render button(icons.dislike, `Dislike ${track.title}: skip it and leave it out of Shuffle`, ctl.dislike)}
        {/if}
        {@render button(icons.skipBack, ctl.time > 3 ? 'Restart the song' : 'Previous track', ctl.back, player.index === 0 && ctl.time <= 3)}<!-- PLAY-19 -->
        <button type="button" class="play" title={player.paused ? 'Play' : 'Pause'} aria-label={player.paused ? 'Play' : 'Pause'}
          onclick={() => (player.paused = !player.paused)}>
          <span class="icon" aria-hidden="true" style:mask-image={`url("${player.paused ? icons.play : icons.pause}")`}></span>
        </button>
        {@render button(icons.skipForward, 'Next track', next, player.index >= player.queue.length - 1)}
        {#if track.trackId != null}
          {@render button(liked ? icons.liked : icons.like, `${liked ? 'Unlike' : 'Like'} ${track.title}`, like, false, liked ? 'on' : '')}
        {/if}
        {#if track.trackId != null}
          {@render button(icons.playlistAdd, `Add ${track.title} to a playlist`, () => toggle('playlist'), false, pop === 'playlist' ? 'toggle active' : 'toggle')}
        {/if}
        <span class="volume-wrap">
          {@render button(ctl.muted || ctl.volume === 0 ? icons.volumeMute : icons.volume, 'Volume', () => toggle('volume'), false,
            pop === 'volume' ? 'toggle active' : 'toggle')}
          {#if pop === 'volume'}
            <div class="pop volume">
              {@render button(ctl.muted || ctl.volume === 0 ? icons.volumeMute : icons.volume, ctl.muted ? 'Unmute' : 'Mute', () => (ctl.muted = !ctl.muted))}
              <!-- svelte-ignore a11y_autofocus -->
              <input type="range" min="0" max="1" step="0.01" value={ctl.muted ? 0 : ctl.volume} aria-label="Volume" autofocus
                style:--p={`${(ctl.muted ? 0 : ctl.volume) * 100}%`} oninput={(e) => { ctl.volume = Number(e.currentTarget.value); ctl.muted = false; }} />
            </div>
          {/if}
        </span>
        {#if open && lyrics.length}
          {#if session.role === 'admin'}{@render button(icons.refresh, 'Wrong lyrics? Search for others', () => replaceLyrics(track, ctl.duration), searchingLyrics())}{/if}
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
      {#if player.error}<p class="error" role="alert">{player.error}</p>{:else if note}<p class="note" class:error={!note.ok} role="status">{note.text}</p>{/if}
    </div>
    {#if pop === 'playlist'}
      <div class="pop playlists" role="dialog" aria-label="Add to playlist">
        <div class="pop-head">
          <strong>Add to playlist</strong>
          {@render button(icons.clear, 'Close', () => (pop = null))}
        </div>
        {#if playlists.error}<LoadError text={playlists.error} retry={loadPlaylists} />{/if}
        {#if playlists.list && !ownPlaylists().length}<p class="muted small">No playlists yet: make one in My Songs.</p>{/if}
        <ul>
          {#each ownPlaylists() as p (p.id)}
            <li><button type="button" onclick={() => addTo(p)}>{p.name} <span class="muted"><Count n={p.track_count} /></span></button></li>
          {/each}
        </ul>
      </div>
    {/if}
    {#if pop === 'more'}
      <div class="pop playlists" role="dialog" aria-label="Radio and skipping">
        <div class="pop-head">
          <strong>Start a radio</strong>
          {@render button(icons.clear, 'Close', () => (pop = null))}
        </div>
        {#if note}<p class="error" role="alert">{note.text}</p>{/if}
        <div class="scroll">
        <RadioChoices {track} onstart={() => (pop = null)} /><!-- PLAY-33 -->
        <strong class="section">Skip in shuffle</strong>
        <ul>
          {#if track.artistId}{@render skipRow(track.artist, 'Artist', isArtistSkipped(track.instanceId, track.artistId), () => skip(toggleArtist(track.instanceId, track.artistId!, track.artist)))}{/if}
          {#if track.albumId}{@render skipRow(track.album, 'Album', isAlbumSkipped(track.instanceId, track.albumId), () => skip(toggleAlbum(track.instanceId, track.albumId!, track.album, track.artistId ?? 0, track.artist)))}{/if}
        </ul>
        </div>
      </div>
    {/if}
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
  .art { position: relative; flex: none; height: min(100%, 7.5rem); aspect-ratio: 1; border-radius: var(--radius-sm); background: var(--panel-2);
    box-shadow: 0 4px 14px rgb(0 0 0 / 0.35); overflow: hidden; }
  .art img { display: block; width: 100%; height: 100%; object-fit: cover; }
  .blank { display: grid; place-items: center; color: var(--muted); }
  .blank > .icon { width: 40%; height: 40%; }
  /* RATE-01: the rating centred on the cover; unrated, it shows on hover */
  .stars { position: absolute; top: 50%; left: 50%; translate: -50% -50%; }
  .art:hover .stars :global(.rating) { opacity: 1; }
  .body { flex: 1; min-width: 0; display: grid; grid-template-columns: minmax(0, 1fr); gap: 0.35rem; }
  .top { display: flex; align-items: center; gap: 0.25rem; min-width: 0; }
  .name { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .skipping { color: var(--accent); }
  .what { flex: 1; display: grid; min-width: 0; line-height: 1.3; }
  .what > * { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .what .muted { font-size: 0.8rem; }
  .controls { display: flex; align-items: center; justify-content: center; gap: 0.1rem; }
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
  .btn.active { background: var(--hover); }
  /* PLAY-16: panels over the player */
  .volume-wrap { position: relative; flex: 0 1 2rem; min-width: 0; }
  .volume-wrap > .btn { width: 100%; }
  .controls > .btn { flex: 0 1 2rem; min-width: 0; } /* they narrow to fit the window, with the lyrics' buttons too */
  .controls .play, .top > .btn { flex: none; }
  .pop { z-index: 2; background: var(--panel); border: 1px solid var(--border); border-radius: var(--radius-sm); box-shadow: 0 6px 18px rgb(0 0 0 / 0.4); }
  .pop.volume { position: absolute; top: calc(100% + 0.25rem); right: 0; display: flex; align-items: center; gap: 0.35rem; width: 10rem; padding: 0.25rem 0.5rem; }
  .pop.volume .btn { width: 1.5rem; height: 1.5rem; }
  .playlists { position: fixed; inset: 0.5rem; display: flex; flex-direction: column; padding: 0.5rem; }
  .pop-head { display: flex; align-items: center; justify-content: space-between; margin-bottom: 0.25rem; }
  .scroll { min-height: 0; overflow: auto; }
  .section { display: block; margin: 0.5rem 0 0.25rem; }
  .playlists ul { list-style: none; margin: 0; padding: 0; overflow: auto; }
  .playlists li button { display: flex; justify-content: space-between; width: 100%; min-height: 0; padding: 0.35rem 0.5rem; border: none; background: none;
    color: var(--text); text-align: left; }
  .playlists li button:hover { background: var(--hover); }
  .note { margin: 0; font-size: 0.75rem; color: var(--ok, var(--muted)); overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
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
