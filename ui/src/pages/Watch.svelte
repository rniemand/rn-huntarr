<script lang="ts">
  import { onMount } from 'svelte';
  import type Hls from 'hls.js/light';
  import { message } from '../lib/api';
  import { navigate } from '../lib/router.svelte';
  import { player } from '../lib/player.svelte';
  import { startStream, endStream, whyNot, type Stream } from '../lib/watch';

  // WATCH-01: the video player, filling the window. WATCH-02: plays the file as it is, or converted (HLS, through hls.js where the browser needs it).
  let { app, id, item }: { app: 'sonarr' | 'radarr'; id: string; item: string } = $props();

  let video = $state<HTMLVideoElement>();
  let stream = $state<Stream | null>(null);
  let error = $state('');
  let hls: Hls | null = null;
  let convert = false; // direct play failed: converted from now on
  let place = 0; // seconds; where a new stream carries on
  let renewals = 0; // new streams since something last played, so a stream that never plays doesn't go round for ever
  let closed = false;
  let attempt = 0; // the latest open(): an earlier one still on its way is dropped

  function drop() {
    hls?.destroy();
    hls = null;
    if (stream) endStream(stream.session);
    stream = null;
  }

  async function open() {
    const mine = ++attempt;
    drop();
    error = '';
    try {
      const [started, lib] = await Promise.all([startStream(id, item, convert), import('hls.js/light')]);
      if (closed || mine !== attempt || !video) return endStream(started.session);
      stream = started;
      if (started.mode === 'converted' && lib.default.isSupported()) {
        const Lib = lib.default;
        hls = new Lib({
          enableWorker: false, // the CSP has no blob: scripts
          startPosition: place, maxBufferLength: 30, backBufferLength: 60,
          fragLoadPolicy: { default: { maxTimeToFirstByteMs: 40_000, maxLoadTimeMs: 60_000, // the server waits up to 30 s for ffmpeg
            timeoutRetry: { maxNumRetry: 1, retryDelayMs: 0, maxRetryDelayMs: 0 }, errorRetry: { maxNumRetry: 1, retryDelayMs: 1000, maxRetryDelayMs: 1000 } } },
        });
        const current = hls;
        current.on(Lib.Events.ERROR, (_, data) => {
          if (!data.fatal || current !== hls) return;
          if (data.type === Lib.ErrorTypes.NETWORK_ERROR) void failed(data.frag?.url ?? started.url, () => current.trigger(Lib.Events.BUFFER_EOS, { type: null }));
          else fail(data.error?.message ?? data.details);
        });
        current.loadSource(started.url);
        current.attachMedia(video);
      } else {
        video.src = started.url;
        video.currentTime = place;
      }
      video.play().catch(() => {}); // a browser may want a click first: the controls are there
    } catch (e) {
      if (mine === attempt && !closed) fail(message(e));
    }
  }

  function fail(text: string) {
    drop();
    error = text;
  }

  /** The browser couldn't go on with `url`: a stream that ended starts again, a file it can't play is converted, the rest is said. */
  async function failed(url: string, ended: () => void) {
    const mine = attempt;
    const direct = stream?.mode === 'direct';
    const { status, error: why } = await whyNot(url);
    if (closed || mine !== attempt) return;
    if (status === 410) ended(); // the file says it is longer than it is
    else if (status === 200 && direct) { convert = true; void open(); }
    else if ((status === 404 || status === 200) && renewals++ < 2) void open(); // WATCH-13; or it was only late
    else fail(status === 200 ? "This browser couldn't play the video." : why);
  }

  function retry() {
    renewals = 0;
    void open();
  }

  function close() {
    if (history.state?.from) history.back(); // WATCH-01: opened from a page of ours: back to it, where it was scrolled
    else navigate(`/${app}/${id}`);
  }

  onMount(() => {
    player.paused = true; // WATCH-01: the music stops
    const leave = () => { if (stream) endStream(stream.session); };
    addEventListener('pagehide', leave);
    void open();
    return () => {
      closed = true;
      removeEventListener('pagehide', leave);
      drop();
    };
  });
</script>

<main class="watch">
  <header>
    <button type="button" onclick={close}>Close</button>
    <h1>{stream?.title ?? 'Player'}{#if stream?.detail}<span class="muted">{' '}{stream.detail}</span>{/if}</h1>
  </header>
  {#if error}
    <div class="problem" role="alert"><p>{error}</p><button type="button" class="primary" onclick={retry}>Try again</button></div>
  {/if}
  <!-- svelte-ignore a11y_media_has_caption : subtitles come in W5 (WATCH-15) -->
  <video bind:this={video} controls playsinline hidden={!!error}
    ontimeupdate={(e) => { if (stream && e.currentTarget.currentTime > 0 && !e.currentTarget.seeking) { place = e.currentTarget.currentTime; if (!e.currentTarget.paused) renewals = 0; } }}
    onseeking={(e) => { if (stream && e.currentTarget.currentTime > 0) place = e.currentTarget.currentTime; }}
    onerror={() => { if (stream && !hls) void failed(stream.url, () => {}); }}></video>
</main>

<style>
  .watch { position: fixed; inset: 0; display: flex; flex-direction: column; background: #000; color: #fff;
    padding: env(safe-area-inset-top) env(safe-area-inset-right) env(safe-area-inset-bottom) env(safe-area-inset-left); }
  header { display: flex; align-items: center; gap: 0.75rem; padding: 0.5rem 0.75rem; }
  h1 { margin: 0; font-size: 1rem; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  h1 .muted { color: #aab2bc; font-weight: 400; }
  video { flex: 1; min-height: 0; width: 100%; }
  video[hidden] { display: none; }
  .problem { margin: auto; padding: 1rem; max-width: 40rem; text-align: center; overflow-wrap: anywhere; }
</style>
