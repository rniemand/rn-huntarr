<script lang="ts">
  import { clock } from '../lib/scrub.svelte';
  import type { Progress } from '../lib/watch';

  // WATCH-08: how far an episode or movie is: a Watched mark, a line, both (being watched again) or nothing.
  let { progress }: { progress: Progress | undefined } = $props();
</script>

{#if progress?.watched}<span class="badge good">Watched</span>{/if}
{#if progress && progress.position > 0}
  {@const text = `Watched ${clock(progress.position)} of ${clock(progress.duration)}`}
  <progress max={progress.duration} value={progress.position} aria-label={text} title={text}></progress>
{/if}

<style>
  progress { display: block; width: 100%; max-width: 12rem; height: 4px; margin: 0.3rem 0; border: none; border-radius: 2px; overflow: hidden; appearance: none; background: var(--border); }
  progress::-webkit-progress-bar { background: var(--border); }
  progress::-webkit-progress-value { background: var(--accent); }
  progress::-moz-progress-bar { background: var(--accent); }
</style>
