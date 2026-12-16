<script lang="ts">
  import { onMount } from 'svelte';
  import { message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { isLiked, loadLikes, toggleLike } from '../lib/likes.svelte';
  import type { QueueItem } from '../lib/player.svelte';
  import IconButton from './IconButton.svelte';

  // LIKE-01: a heart that likes / unlikes a Lidarr track. Hidden for a queue entry saved before likes (no track id).
  let { item, onerror }: { item: QueueItem; onerror?: (text: string) => void } = $props();
  onMount(() => void loadLikes());
  const on = $derived(isLiked(item));
</script>

{#if item.trackId != null}
  <span class:on>
    <IconButton plain icon={on ? icons.liked : icons.like} label={`${on ? 'Unlike' : 'Like'} ${item.title}`}
      onclick={() => toggleLike(item).catch((e) => onerror?.(message(e)))} />
  </span>
{/if}

<style>
  .on :global(.icon-btn) { color: var(--error); }
</style>
