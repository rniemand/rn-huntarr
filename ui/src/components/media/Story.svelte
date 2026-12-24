<script lang="ts">
  import Overview from '../Overview.svelte';

  // MEDIA-55: an episode's story, behind a button while it would give something away.
  let { text, hidden, of, lines = 4, plain = false }: { text: string; hidden: boolean; of: string; lines?: number; plain?: boolean } = $props();
  let shown = $state('');
</script>

{#if hidden && shown !== text}
  <p class:plain><button type="button" class="link" aria-label={`Show the story of ${of}`} onclick={() => (shown = text)}>Show the story</button></p>
{:else}<Overview {text} {lines} {plain} />{/if}

<style>
  .plain { margin: 0; }
</style>
