<script lang="ts">
  import { get, message, post } from '../../lib/api';
  import { near, onDay } from '../../lib/media';
  import { home } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';

  // CLEAN-10: says that a title is deleted soon, and lets anyone keep it. An extra: when it can't be read the page goes without.
  let { id, itemId, title }: { id: string; itemId: string; title: string } = $props();
  const path = $derived(`/api/media/${id}/leaving/${itemId}`);
  let on = $state<string | null>(null);
  let busy = $state(false);
  $effect(() => {
    get<{ leaves_on: string | null }>(path).then((r) => (on = r.leaves_on)).catch(() => {});
  });
  async function keep() {
    busy = true;
    try {
      await post(`${path}/keep`);
      on = null;
      if (home.data) home.data = { ...home.data, leaving: home.data.leaving.filter((c) => c.instance_id !== id || (c.series_id || c.id) !== Number(itemId)) };
      toast(`${title} stays.`);
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if on}
  <p class="leaving" role="status"><span>Leaves {#if near(on)}<strong>{near(on)}</strong>{:else}on <strong>{onDay(on)}</strong>{/if}, unless somebody keeps or watches it.</span> <button type="button" disabled={busy} onclick={keep}>Keep it</button></p>
{/if}

<style>
  .leaving { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; }
</style>
