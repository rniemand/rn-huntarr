<script lang="ts">
  import type { Snippet } from 'svelte';
  import IconButton from './IconButton.svelte';
  import AddToPlaylist from './AddToPlaylist.svelte';
  import * as icons from '../lib/icons';
  import { playNext, enqueue, type QueueItem } from '../lib/player.svelte';
  import { fresh, toSaved } from '../lib/savedTracks';
  import { rate } from '../lib/ratings.svelte';
  import { songCount } from '../lib/playlists.svelte';
  import { toast } from '../lib/toast.svelte';

  // QUEUE-09/12: the bar over a song table while songs are ticked: Play next, Add to queue, Add to playlist and Rate them
  // all, then whatever the table adds (children), and Clear selection.
  let { items, onclear, children }: { items: QueueItem[]; onclear: () => void; children?: Snippet } = $props();
  const playable = $derived(items.filter((i) => i.trackFileId > 0));

  function next() {
    playNext(fresh(playable));
    toast(`${songCount(playable.length)} play next.`);
  }
  function queue() {
    enqueue(fresh(playable));
    toast(`Added ${songCount(playable.length)} to the queue.`);
  }
  async function rateAll(n: number) {
    const list = items;
    const results = await Promise.allSettled(list.map((i) => rate(i, n)));
    const failed = results.filter((r) => r.status === 'rejected').length;
    toast(failed ? `${failed} of ${songCount(list.length)} couldn't be rated.` : `Rated ${songCount(list.length)} ${n} ${n === 1 ? 'star' : 'stars'}.`, !failed);
  }
</script>

{#if items.length}
  <div class="bulk" role="toolbar" aria-label="Selected songs">
    <strong class="small">{items.length} selected</strong>
    <IconButton plain icon={icons.playNext} text="Play next" label="Play the selected songs next" disabled={!playable.length} onclick={next} />
    <IconButton plain icon={icons.queue} text="Queue" label="Add the selected songs to the queue" disabled={!playable.length} onclick={queue} />
    <AddToPlaylist text="Add to playlist" label="Add the selected songs to a playlist" songs={() => items.map(toSaved).filter((s) => s !== null)} />
    <label class="small">Rate <select aria-label="Rate the selected songs" value="" onchange={(e) => { const n = Number(e.currentTarget.value); e.currentTarget.value = ''; if (n) rateAll(n); }}>
      <option value="">…</option>{#each [5, 4, 3, 2, 1] as n (n)}<option value={n}>{'★'.repeat(n)}</option>{/each}
    </select></label>
    {@render children?.()}
    <button type="button" class="link small" onclick={onclear}>Clear selection</button>
  </div>
{/if}

<style>
  .bulk { display: flex; flex-wrap: wrap; align-items: center; gap: 0.4rem 0.75rem; margin: 0.5rem 0; padding: 0.4rem 0.75rem;
    border-radius: var(--radius-sm); background: color-mix(in srgb, var(--accent) 12%, var(--panel)); }
  .bulk select { width: auto; margin-left: 0.3rem; }
</style>
