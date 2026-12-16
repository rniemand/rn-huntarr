<script lang="ts">
  import type { CacheMeta } from '../lib/api';
  import { ago } from '../lib/cache.svelte';

  // CACHE-06: the *arr couldn't be reached, so the page shows the last data RnHuntarr kept.
  let { meta, app }: { meta: CacheMeta | null; app: string } = $props();
</script>

{#if meta?.state === 'offline'}
  <p class="warning small" role="status">{app} is unreachable, so this is the data from {ago(meta.age)} ago.{meta.error ? ` ${meta.error}` : ''}</p>
{/if}
