<script lang="ts">
  import type { MediaMore } from '../../lib/media';

  // MEDIA-65: who directed a movie, or created a show, each with what else is here of them.
  let { by, makers }: { by: string; makers: MediaMore['makers'] } = $props();
</script>

{#if makers.length}
  <p class="muted">{by} {#each makers as m, i (m.name)}{i ? ', ' : ''}{#if m.id}<a href={`/media/person/${m.id}`} title={`What is here with ${m.name}`}>{m.name}</a>{:else}{m.name}{/if}{/each}</p>
{/if}

<style>
  p { margin: 0.4rem 0 0; }
  a { color: inherit; }
</style>
