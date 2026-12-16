<script lang="ts">
  import { health, healthOf, toneOf } from '../lib/health.svelte';

  // HEALTH-04: an instance's issue count, coloured by the worst; opens the issue list. Nothing while it is offline
  // (the card says so) or has no issues.
  let { id }: { id: string } = $props();
  const h = $derived(healthOf(id));
</script>

{#if h?.online && h.issues.length > 0}
  {@const worst = h.issues[0]}
  <button type="button" class="badge health {toneOf[worst.level]}" title={worst.message}
    aria-label={`${h.issues.length} health ${h.issues.length === 1 ? 'issue' : 'issues'} in ${h.name}: show`}
    onclick={() => (health.open = id)}>{h.issues.length} {h.issues.length === 1 ? 'issue' : 'issues'}</button>
{/if}

<style>
  .health { cursor: pointer; background: none; font: inherit; font-size: 0.75rem; }
</style>
