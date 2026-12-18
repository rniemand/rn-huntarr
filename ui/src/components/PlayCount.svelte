<script lang="ts">
  import { loadPlays, playsOf } from '../lib/plays.svelte';
  import type { QueueItem } from '../lib/player.svelte';

  // PLAY-29: how often the user has played a song.
  let { item }: { item: Pick<QueueItem, 'instanceId' | 'trackId'> } = $props();
  loadPlays();
</script>

{playsOf(item).toLocaleString()}
