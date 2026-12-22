<script lang="ts">
  import { ago } from '../../lib/cache.svelte';
  import type { Unreachable } from '../../lib/media';

  // MEDIA-04: which Sonarr or Radarr doesn't answer, and how old its titles are.
  let { list }: { list: Unreachable[] | undefined } = $props();
</script>

{#each list ?? [] as u (u.name)}
  <p class="warning small" role="status">{u.name} is unreachable, so {u.age === null ? "its titles aren't here" : `its titles are from ${ago(u.age)} ago`}. {u.error}</p>
{/each}
