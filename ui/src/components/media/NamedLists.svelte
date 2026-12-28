<script lang="ts">
  import { api, message, post } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { isOn, lists, loadLists } from '../../lib/lists.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { shareBody, shareOf, shareReady } from '../../lib/sharing';
  import IconButton from '../IconButton.svelte';
  import ShareWith from '../ShareWith.svelte';
  import Whose from '../Whose.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-47: the lists with a name: which of them a movie or show is on
  let { id, itemId, title }: { id: string; itemId: string; title: string } = $props();
  let busy = $state(false);
  let choosing = $state(false);
  let name = $state('');
  let share = $state(shareOf());
  const failed = (e: unknown) => toast(message(e), false);
  loadLists().catch(() => {}); // for the count; opening them says what is wrong
  const mine = $derived((lists.list ?? []).filter((l) => !l.rules)); // MEDIA-94: the others fill themselves
  const on = $derived(mine.filter((l) => isOn(l, id, Number(itemId))).length);
  async function change(what: () => Promise<unknown>) {
    busy = true;
    try {
      await what();
    } catch (e) {
      failed(e);
    }
    await loadLists().catch(failed); // also after a failure, so a tick shows what is so
    busy = false;
  }
  const put = (list: number, there: boolean) => api(there ? 'PUT' : 'DELETE', `/api/media/${id}/lists/${list}/${itemId}`);
  const make = () => change(async () => {
    const made = await post<{ id: number }>('/api/media/lists', { name, ...shareBody(share) });
    [name, share] = ['', shareOf()];
    await put(made.id, true);
  });
</script>

<IconButton labelled icon={icons.playlist} text={on ? `On ${on} ${on === 1 ? 'list' : 'lists'}` : 'Lists'} label={`Put ${title} on a list`} onclick={() => { choosing = true; loadLists().catch(failed); }} />

<Modal bind:open={choosing} title={`Lists with ${title}`}>
  {#if !lists.list}
    <p role="status"><span class="spinner"></span> Loading…</p>
  {:else}
    {#if mine.length}
      <ul>
        {#each mine as l (l.id)}
          <li><label class="check"><input type="checkbox" disabled={busy} checked={isOn(l, id, Number(itemId))} onchange={(e) => change(() => put(l.id, e.currentTarget.checked))} /> {l.name}<Whose of={l} /></label></li>
        {/each}
      </ul>
    {:else}
      <p class="muted">No lists yet. Make one here: for the holidays, for the kids, or to choose from together.</p>
    {/if}
    <form onsubmit={(e) => { e.preventDefault(); void make(); }}>
      <label>New list <input bind:value={name} maxlength="60" required placeholder="Film night" /></label>
      {#if name.trim()}<ShareWith bind:share can="add to it" />{/if}
      <div class="actions"><button type="button" onclick={() => (choosing = false)}>Done</button> <button class="primary" disabled={busy || !name.trim() || !shareReady(share)}>Make and add</button></div>
    </form>
  {/if}
</Modal>

<style>
  ul { list-style: none; margin: 0 0 1rem; padding: 0; max-height: 40vh; overflow-y: auto; overflow-wrap: anywhere; }
</style>
