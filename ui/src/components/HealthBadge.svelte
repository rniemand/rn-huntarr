<script lang="ts">
  import { health, healthOf, toneOf } from '../lib/health.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // HEALTH-04: an instance's issue count, coloured by the worst; opens the issue list. Nothing while it is offline
  // (the card says so) or has no issues.
  let { id }: { id: string } = $props();
  const h = $derived(healthOf(id));
</script>

{#if h?.online && h.issues.length > 0}
  {@const worst = h.issues[0]}
  <button type="button" class="badge health {toneOf[worst.level]}" title={worst.message}
    aria-label={`${formatCount(h.issues.length)} health ${h.issues.length === 1 ? 'issue' : 'issues'} in ${h.name}: show`}
    onclick={() => (health.open = id)}><Count n={h.issues.length} /> {h.issues.length === 1 ? 'issue' : 'issues'}</button>
{/if}

<style>
  /* As tall as the other badges, not a button's height; a finger still gets 44 px (MOB-07). */
  .health { position: relative; min-height: 0; cursor: pointer; background: none; font: inherit; font-size: 0.75rem; white-space: nowrap; }
  @media (pointer: coarse) { .health::before { content: ''; position: absolute; inset: calc(50% - 22px) -0.25rem; } }
</style>
