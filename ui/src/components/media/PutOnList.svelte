<script lang="ts">
  import { api, message } from '../../lib/api';
  import { formatCount } from '../../lib/count';
  import { isOn, lists, loadLists } from '../../lib/lists.svelte';
  import { keyOf, type MediaCollection, type MediaTitle } from '../../lib/media';
  import { titles } from '../../lib/titles.svelte';
  import { toast } from '../../lib/toast.svelte';
  import Modal from '../Modal.svelte';
  import Whose from '../Whose.svelte';
  import NewList from './NewList.svelte';

  // MEDIA-106: a whole film series on a list, to be played in its order. of: the one asked about.
  let { of = $bindable() }: { of: MediaCollection | null } = $props();
  let busy = $state(false);
  $effect(() => { if (of) Promise.all([loadLists(), titles.read.load()]).catch((e) => toast(message(e), false)); });
  const listed = $derived(new Set((titles.data?.titles ?? []).filter((t) => t.listed).map(keyOf)));
  const mine = $derived(!!titles.data?.titles.some((t) => t.place > 0)); // My List has an order of its own

  /** list: null: My List. */
  async function put(list: { id: number; name: string; ordered: boolean } | null) {
    const [name, all] = [list?.name ?? 'My List', of!.films];
    const path = (t: MediaTitle) => `/api/media/${t.instance_id}/${list ? `lists/${list.id}` : 'list'}/${t.id}`;
    const named = lists.list?.find((l) => l.id === list?.id);
    const rows = all.filter((t) => (named ? !isOn(named, t.instance_id, t.id) : !listed.has(keyOf(t))));
    if (!rows.length) return void ([of] = [null, toast(`They are all on ${name} already.`)]);
    busy = true;
    const done: MediaTitle[] = [];
    const reread = () => Promise.all([loadLists(), titles.read.load()]).catch((e) => toast(message(e), false));
    try {
      // without an order of its own, a list shows what was added last first
      for (const t of (list ? list.ordered : mine) ? rows : [...rows].reverse()) {
        await api('PUT', path(t));
        done.push(t);
      }
      of = null;
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
    if (done.length) toast(`Put ${formatCount(done.length)} ${done.length === 1 ? 'film' : 'films'} on ${name}.`, true, { label: 'Undo', run: async () => {
      try {
        for (const t of done) await api('DELETE', path(t));
      } catch (e) {
        toast(message(e), false);
      }
      await reread();
    } });
    await reread();
  }
</script>

<Modal bind:open={() => of !== null, (v) => { if (!v) of = null; }} title={`Put ${of?.title ?? ''} on a list`}>
  {#if !lists.list || !titles.data}<p role="status"><span class="spinner"></span> Loading…</p>
  {:else}
    <p class="muted small">Play on the list starts with the first film you haven't watched, and goes on with the next.</p>
    <div class="lists">
      <button type="button" disabled={busy} onclick={() => put(null)}>My List</button>
      {#each lists.list.filter((l) => !l.rules) as l (l.id)}<button type="button" disabled={busy} onclick={() => put(l)}>{l.name}<Whose of={l} /></button>{/each}
    </div>
    <NewList {busy} closing="Cancel" close={() => (of = null)} add={put} />
  {/if}
</Modal>
