<script lang="ts">
  import { message, put } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { moved } from '../../lib/homeRows.svelte';
  import { keyOf, type MediaTitle } from '../../lib/media';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-68: the order a list shows and plays in. list: 0 is My List.
  let { open = $bindable(false), list, titles, onsaved }: { open: boolean; list: number; titles: MediaTitle[]; onsaved: () => Promise<unknown> } = $props();
  let order = $state.raw<MediaTitle[]>([]);
  let busy = $state(false);
  let rows = $state<HTMLElement>();
  let said = $state('');
  let was = false;
  $effect(() => {
    if (open && !was) [order, said] = [titles, ''];
    was = open;
  });
  function move(i: number, by: 1 | -1) {
    order = moved(order, i, by);
    said = `${order[i + by].title} is now number ${i + by + 1}`;
    // the keyboard stays with the title; at an end its other button is the one that still works
    queueMicrotask(() => {
      const row = rows?.children[i + by];
      (row?.querySelector<HTMLElement>(`[data-by="${by}"] button:not(:disabled)`) ?? row?.querySelector<HTMLElement>('button:not(:disabled)'))?.focus();
    });
  }
  function first(i: number) {
    order = [order[i], ...order.filter((_, n) => n !== i)];
    said = `${order[0].title} is now first`;
  }
  async function save(items: MediaTitle[]) {
    busy = true;
    try {
      await put(`/api/media/lists/${list}/order`, { items: items.map((t) => ({ instance_id: t.instance_id, item_id: t.id })) });
      await onsaved();
      open = false;
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

<Modal bind:open title="Order of the list">
  <p class="muted small">The list shows and plays from the top. What you add later goes to the end.</p>
  <ol bind:this={rows}>
    {#each order as t, i (keyOf(t))}
      <li>
        <span class="name">{t.title}{#if t.year}{' '}<span class="muted small">{t.year}</span>{/if}</span>
        {#if i > 1}<button type="button" class="link small" onclick={() => first(i)} aria-label={`Put ${t.title} first`}>First</button>{/if}
        <span data-by="-1"><IconButton icon={icons.up} label={`Move ${t.title} up`} disabled={i === 0} onclick={() => move(i, -1)} /></span>
        <span data-by="1"><IconButton icon={icons.down} label={`Move ${t.title} down`} disabled={i === order.length - 1} onclick={() => move(i, 1)} /></span>
      </li>
    {/each}
  </ol>
  <span class="unseen" role="status">{said}</span>
  <div class="actions">
    <button type="button" disabled={busy} onclick={() => save([])}>Newest first</button>
    <button type="button" onclick={() => (open = false)}>Cancel</button>
    <button type="button" class="primary" disabled={busy} onclick={() => save(order)}>Save</button>
  </div>
</Modal>

<style>
  ol { list-style: none; margin: 0 0 1rem; padding: 0; max-height: 55vh; overflow-y: auto; }
  li { display: flex; align-items: center; gap: 0.5rem; padding: 0.3rem 0.25rem; }
  li + li { border-top: 1px solid var(--border); }
  .name { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  .unseen { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); }
</style>
