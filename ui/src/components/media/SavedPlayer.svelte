<script lang="ts">
  import { onMount, untrack } from 'svelte';
  import { player } from '../../lib/player.svelte';
  import { keepPlace, nextSaved, placeFor, savedVideos, type SavedVideo } from '../../lib/savedVideos.svelte';
  import { autoNext, languageOf, preferred, savedCueSize } from '../../lib/watch';

  // MEDIA-75: plays a video that is on this device, with the browser's own controls: the player of WATCH-01 needs the server.
  let { video: v, onclose, onnext }: { video: SavedVideo; onclose: () => void; onnext: (to: SavedVideo) => void } = $props();
  let dialog: HTMLDialogElement;
  let el: HTMLVideoElement;
  let tracks = $state(false);
  let failed = $state(false);
  let last = 0;
  const show = $derived(v.url.includes('/show/') ? `${v.instance}/${v.url.split('/').pop()}` : null);

  function save() {
    if (!el || !el.duration || Math.abs(el.currentTime - last) < 1) return;
    keepPlace(v.id, (last = el.currentTime), el.duration);
  }
  // MEDIA-81: the next episode, in the same <video>: it stays full screen, and may play without a tap
  const next = $derived(nextSaved(savedVideos(), v));
  let left = $state<number | null>(null); // seconds until it starts, once this one ended; 0: not by itself
  $effect(() => {
    if (!left) return;
    const t = setTimeout(() => (left! > 1 ? void left!-- : onnext(next!.video)), 1000);
    return () => clearTimeout(t);
  });
  function load() {
    const [mine, start] = [v.id, placeFor(v)];
    [tracks, failed, left, last] = [false, false, null, 0];
    el.addEventListener('loadedmetadata', async () => {
      const at = await start;
      if (mine !== v.id) return;
      tracks = !el.textTracks.length; // Safari shows those inside the file itself
      el.currentTime = last = at;
      el.play().catch(() => {}); // a browser that wants a tap first
    }, { once: true });
    el.src = `${v.file}?saved`;
  }
  onMount(() => {
    player.paused = true; // the music stops
    dialog.showModal();
    const timer = setInterval(() => { if (!el.paused) save(); }, 10_000);
    addEventListener('pagehide', save);
    return () => { clearInterval(timer); removeEventListener('pagehide', save); };
  });
  const id = $derived(v.id);
  $effect(() => { void id; untrack(load); });
  function close() {
    save();
    el.pause();
    onclose();
  }
  const first = $derived.by(() => {
    const all = v.subtitles.map((s, i) => ({ ...s, key: String(i), picture: false }));
    return preferred(all, languageOf('subtitles', show))?.key;
  });
</script>

<dialog bind:this={dialog} aria-label={v.title} data-cues={savedCueSize()} oncancel={(e) => { e.preventDefault(); close(); }} onclose={close}>
  <header><button type="button" onclick={close}>← Back</button><strong>{v.title}</strong></header>
  {#if failed}<p class="error" role="alert">This video can't be played. The browser may have thrown it away to make room: remove it, and save it again.</p>{/if}
  <!-- svelte-ignore a11y_media_has_caption -->
  <video bind:this={el} controls playsinline onpause={save} onerror={() => (failed = true)} onplaying={() => (left = null)} onseeking={() => (left = null)}
    onended={() => { save(); if (next) left = next.follows && autoNext() ? 10 : 0; }}>
    {#if tracks}{#each v.subtitles as s, i (i)}<track kind="subtitles" src={`${v.file}/subtitles/${i}?saved`} srclang={s.language ?? undefined} label={s.label} default={first === String(i)} />{/each}{/if}
  </video>
  {#if left !== null && next}
    <div class="next">
      <p role="status">Next: <strong>{next.video.title}</strong></p>
      {#if left}<p class="muted">Starts in {left} s</p>{/if}
      <button type="button" class="primary" onclick={() => onnext(next.video)} {@attach (b) => b.focus()}>Play now</button> <button type="button" onclick={() => (left ? (left = null) : close())}>{left ? 'Cancel' : 'Close'}</button>
    </div>
  {/if}
</dialog>

<style>
  dialog { width: 100vw; height: 100dvh; max-width: none; max-height: none; margin: 0; padding: env(safe-area-inset-top) env(safe-area-inset-right) env(safe-area-inset-bottom) env(safe-area-inset-left); border: 0; background: #000; color: #fff; }
  dialog[open] { display: flex; flex-direction: column; }
  header { display: flex; align-items: center; gap: 0.75rem; padding: 0.5rem 0.75rem; }
  header strong { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  header button { flex: none; }
  p { margin: 1rem; }
  .next { position: absolute; inset: 50% auto auto 50%; transform: translate(-50%, -50%); width: min(24rem, 100% - 2rem); padding: 1rem; border-radius: var(--radius); text-align: center; overflow-wrap: anywhere; background: rgb(0 0 0 / 0.85); }
  .next p { margin: 0 0 0.75rem; }
  video { flex: 1; min-height: 0; width: 100%; }
  video::cue { background: rgb(0 0 0 / 0.6); }
  dialog[data-cues='small'] video::cue { font-size: 75%; }
  dialog[data-cues='large'] video::cue { font-size: 135%; }
  dialog[data-cues='larger'] video::cue { font-size: 175%; }
</style>
