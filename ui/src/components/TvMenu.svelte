<script lang="ts">
  import { onlyHere, pickTv } from '../lib/tv';

  // WATCH-58: in the player's menu. Two steps: the browser only shows its list straight from a click, and only for a video a TV can fetch.
  let { video, tv, onTv, ready, together, ontv }: { video: HTMLVideoElement; tv: boolean; onTv: boolean; ready: boolean; together: boolean; ontv: (on: boolean) => void } = $props();
  let problem = $state('');
  async function pick() {
    problem = '';
    problem = await pickTv(video);
  }
</script>

{#if onlyHere(location.hostname)}
  <p>A TV fetches the video from RnHuntarr itself, and can't reach “{location.hostname}”. Open RnHuntarr by its address on your network first.</p>
{:else if together}
  <p>This doesn't work while watching together.</p>
{:else if !tv}
  <p class="muted">With AirPlay or a Chromecast on the same network. This device becomes the remote; keep this page open. Subtitles are drawn into the picture.</p>
  <button type="button" onclick={() => ontv(true)} {@attach (b) => b.focus()}>Get the video ready for a TV</button>
{:else}
  {#if onTv}<p role="status">Playing on the TV.</p>{/if}
  <button type="button" disabled={!ready} onclick={pick} {@attach (b) => b.focus()}>{!ready ? 'Getting it ready…' : onTv ? 'Choose another TV, or stop' : 'Choose a TV'}</button>
  {#if !onTv}<button type="button" onclick={() => ontv(false)}>Play it here after all</button>{/if}
  {#if problem}<p role="alert">{problem}</p>{/if}
{/if}

<style>
  p { margin: 0; padding: 0.4rem 0.75rem; overflow-wrap: anywhere; }
</style>
