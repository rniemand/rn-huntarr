<script lang="ts">
  import * as icons from '../lib/icons';
  import { message } from '../lib/api';
  import { loadRatings, ratingOf, rate } from '../lib/ratings.svelte';
  import type { QueueItem } from '../lib/player.svelte';

  // RATE-01: 1–5 stars for a song; clicking the current rating clears it. overlay: drawn on a cover (the mini player), unrated
  // ones hidden until the cover is hovered (the parent shows them).
  let { item, onerror, overlay = false }: { item: Pick<QueueItem, 'instanceId' | 'trackId'>; onerror: (text: string) => void; overlay?: boolean } = $props();

  loadRatings();
  const rating = $derived(ratingOf(item));
  const set = (n: number) => rate(item, n === rating ? 0 : n).catch((e) => onerror(message(e)));
</script>

<div class="rating" class:overlay class:rated={rating > 0} role="group" aria-label={rating ? `Rated ${rating} of 5` : 'Not rated'}>
  {#each [1, 2, 3, 4, 5] as n (n)}
    <button type="button" class:on={n <= rating} title={n === rating ? 'Clear the rating' : `Rate ${n} of 5`}
      aria-label={n === rating ? 'Clear the rating' : `Rate ${n} of 5`} aria-pressed={n === rating} onclick={() => set(n)}>
      <span class="icon" aria-hidden="true" style:mask-image={`url("${n <= rating ? icons.starFill : icons.star}")`}></span>
    </button>
  {/each}
</div>

<style>
  .rating { --gold: #ffc83d; --off: var(--muted); display: inline-flex; align-items: center; }
  .rating button { display: grid; place-items: center; width: 1.15rem; height: 1.15rem; min-height: 0; padding: 0; border: none; background: none;
    color: var(--gold); }
  .rating button:not(.on) { color: var(--off); }
  .rating:hover button { color: var(--gold); }
  .rating button:hover ~ button { color: var(--off); } /* the stars up to the pointer light up */
  .icon { width: 0.85rem; height: 0.85rem; background: currentColor; mask: no-repeat center / contain; }
  .overlay { --off: rgb(255 255 255 / 0.8); padding: 0.15rem 0.3rem; border-radius: 999px; background: rgb(0 0 0 / 0.55); opacity: 0;
    transition: opacity 0.15s; }
  .overlay.rated, .overlay:focus-within { opacity: 1; }
</style>
