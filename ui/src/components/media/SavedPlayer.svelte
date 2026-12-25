<script lang="ts">
  import { onMount } from 'svelte';
  import { player } from '../../lib/player.svelte';
  import { keepPlace, placeFor, type SavedVideo } from '../../lib/savedVideos.svelte';
  import { languageOf, preferred, savedCueSize } from '../../lib/watch';

  // MEDIA-75: plays a video that is on this device, with the browser's own controls: the player of WATCH-01 needs the server.
  let { video: v, onclose }: { video: SavedVideo; onclose: () => void } = $props();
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
  onMount(() => {
    player.paused = true; // the music stops
    dialog.showModal();
    const start = placeFor(v);
    el.addEventListener('loadedmetadata', async () => {
      tracks = !el.textTracks.length; // Safari shows those inside the file itself
      el.currentTime = last = await start;
      el.play().catch(() => {}); // a browser that wants a tap first
    }, { once: true });
    el.src = `${v.file}?saved`;
    const timer = setInterval(() => { if (!el.paused) save(); }, 10_000);
    addEventListener('pagehide', save);
    return () => { clearInterval(timer); removeEventListener('pagehide', save); };
  });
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
  <video bind:this={el} controls playsinline onpause={save} onended={save} onerror={() => (failed = true)}>
    {#if tracks}{#each v.subtitles as s, i (i)}<track kind="subtitles" src={`${v.file}/subtitles/${i}?saved`} srclang={s.language ?? undefined} label={s.label} default={first === String(i)} />{/each}{/if}
  </video>
</dialog>

<style>
  dialog { width: 100vw; height: 100dvh; max-width: none; max-height: none; margin: 0; padding: env(safe-area-inset-top) env(safe-area-inset-right) env(safe-area-inset-bottom) env(safe-area-inset-left); border: 0; background: #000; color: #fff; }
  dialog[open] { display: flex; flex-direction: column; }
  header { display: flex; align-items: center; gap: 0.75rem; padding: 0.5rem 0.75rem; }
  header strong { min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  header button { flex: none; }
  p { margin: 1rem; }
  video { flex: 1; min-height: 0; width: 100%; }
  video::cue { background: rgb(0 0 0 / 0.6); }
  dialog[data-cues='small'] video::cue { font-size: 75%; }
  dialog[data-cues='large'] video::cue { font-size: 135%; }
  dialog[data-cues='larger'] video::cue { font-size: 175%; }
</style>
