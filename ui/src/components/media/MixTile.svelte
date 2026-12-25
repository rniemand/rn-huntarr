<script lang="ts">
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { playMix, type MixCard } from '../../lib/mixes';
  import { songCount } from '../../lib/playlists.svelte';
  import { toast } from '../../lib/toast.svelte';

  // MEDIA-70: a mix; a click plays it.
  let { mix }: { mix: MixCard } = $props();
  let busy = $state(false);
  async function play() {
    busy = true;
    await playMix(mix).catch((e) => toast(message(e), false));
    busy = false;
  }
</script>

<button type="button" class="mix" disabled={busy} onclick={play} aria-label={`Play ${mix.name}: ${mix.about}`}>
  <span class="art" class:four={mix.covers.length === 4}>
    {#each mix.covers.length === 4 ? mix.covers : mix.covers.slice(0, 1) as src (src)}<img {src} alt="" loading="lazy" />{/each}
    <span class="play" aria-hidden="true">{#if busy}<span class="spinner"></span>{:else}<span class="icon" style:mask-image={`url("${icons.play}")`}></span>{/if}</span>
  </span>
  <span class="name">{mix.name}</span>
  <span class="muted small">{mix.about}</span>
  <span class="muted small">{songCount(mix.songs)} to pick from</span>
</button>

<style>
  .mix { display: flex; flex-direction: column; align-items: stretch; justify-content: flex-start; gap: 0.2rem; width: 100%; height: auto; min-width: 0; padding: 0; border: 0; background: none; color: inherit; font: inherit; text-align: left; white-space: normal; }
  .art { position: relative; display: grid; aspect-ratio: 1; overflow: hidden; border: 1px solid var(--border); border-radius: var(--radius-sm); background: var(--panel-2); }
  .art.four { grid-template: 1fr 1fr / 1fr 1fr; }
  img { width: 100%; height: 100%; min-height: 0; object-fit: cover; display: block; }
  .play { position: absolute; right: 0.5rem; bottom: 0.5rem; display: grid; place-items: center; width: 2.5rem; height: 2.5rem; border-radius: 50%; background: var(--accent); color: var(--accent-text); }
  .play .icon { width: 1.3rem; height: 1.3rem; }
  .name { font-weight: 600; }
</style>
