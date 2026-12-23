<script lang="ts">
  import { loadPlays, playsOf } from '../lib/plays.svelte';
  import type { QueueItem } from '../lib/player.svelte';
  import Count from './Count.svelte';

  // PLAY-29: how often the user has played a song.
  let { item }: { item: Pick<QueueItem, 'instanceId' | 'trackId'> } = $props();
  loadPlays();
</script>

<Count n={playsOf(item)} />
