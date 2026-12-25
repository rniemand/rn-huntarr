<script lang="ts">
  import CastDevices from './CastDevices.svelte';
  import { canAirPlay, onlyHere, pickTv } from '../lib/tv';

  // WATCH-58: in the player's menu. A Chromecast is RnHuntarr's to steer; AirPlay is Safari's, in two steps: it only shows its list straight from a click, and only for a video a TV can fetch.
  let { video, tv, onTv, ready, together, ontv, oncast }: { video: HTMLVideoElement; tv: boolean; onTv: boolean; ready: boolean; together: boolean; ontv: (on: boolean) => void; oncast: (device: string, over: boolean) => Promise<void> } = $props();
</script>

{#if together}
  <p>This doesn't work while watching together.</p>
{:else}
  {#if !tv}
    <CastDevices what="TV" onpick={oncast} />
    <p class="muted">It plays on when you close RnHuntarr. The subtitles you chose are drawn into the picture.</p>
  {/if}
  {#if canAirPlay}
    {#if onlyHere(location.hostname)}
      <p>AirPlay fetches the video from RnHuntarr itself, and can't reach “{location.hostname}”. Open RnHuntarr by its address on your network first.</p>
    {:else if !tv}
      <button type="button" onclick={() => ontv(true)}>AirPlay: get the video ready</button>
    {:else}
      {#if onTv}<p role="status">Playing on the TV.</p>{/if}
      <button type="button" disabled={!ready} onclick={() => pickTv(video)} {@attach (b) => b.focus()}>{!ready ? 'Getting it ready…' : onTv ? 'Choose another TV, or stop' : 'Choose a TV'}</button>
      {#if !onTv}<button type="button" onclick={() => ontv(false)}>Play it here after all</button>{/if}
    {/if}
  {/if}
{/if}

<style>
  p { margin: 0; padding: 0.4rem 0.75rem; overflow-wrap: anywhere; }
</style>
