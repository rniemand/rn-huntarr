<script lang="ts">
  import { message, post } from '../../lib/api';
  import { lists, loadLists, type NamedList } from '../../lib/lists.svelte';
  import { shareBody, shareOf, shareReady } from '../../lib/sharing';
  import { toast } from '../../lib/toast.svelte';
  import ShareWith from '../ShareWith.svelte';

  // MEDIA-47, MEDIA-113: a new list where something is put on one. add: puts it on the list just made.
  let { busy, close, closing, add }: { busy: boolean; close: () => void; closing: string; add: (list: NamedList) => unknown } = $props();
  let name = $state('');
  let share = $state(shareOf());
  let making = $state(false);
  async function make() {
    making = true;
    try {
      const { id } = await post<{ id: number }>('/api/media/lists', { name, ...shareBody(share) });
      [name, share] = ['', shareOf()];
      await loadLists();
      await add(lists.list!.find((l) => l.id === id)!);
    } catch (e) {
      toast(message(e), false);
    } finally {
      making = false;
    }
  }
</script>

<form onsubmit={(e) => { e.preventDefault(); void make(); }}>
  <label>New list <input bind:value={name} maxlength="60" required placeholder="Film night" /></label>
  {#if name.trim()}<ShareWith bind:share can="add to it" />{/if}
  <div class="actions"><button type="button" onclick={close}>{closing}</button> <button class="primary" disabled={busy || making || !name.trim() || !shareReady(share)}>Make and add</button></div>
</form>
