<script lang="ts">
  import { get, message, post } from '../lib/api';
  import { formatCount } from '../lib/count';
  import * as icons from '../lib/icons';
  import { bytes } from '../lib/sabnzbd';
  import { toast } from '../lib/toast.svelte';
  import Count from './Count.svelte';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Modal from './Modal.svelte';

  // SUBS-22: the files kept as they were before a removal or conversion: the space they use, until when, and a way to have it back sooner.
  interface Original { id: number; name: string; kind: string; size: number; until: string | null }
  const shown = 50;
  let list = $state.raw<Original[] | null>(null);
  let error = $state('');
  let asking = $state.raw<Original[] | null>(null);
  let busy = $state(false);
  let all = $state(false);
  const load = () => get<Original[]>('/api/encoding/originals').then((r) => ([list, error] = [r, ''])).catch((e) => (error = message(e)));
  load();
  const size = (of: Original[]) => of.reduce((n, o) => n + o.size, 0);
  const when = (until: string | null) => (until && Date.parse(until) > Date.now() ? new Date(until).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' }) : 'Today');

  async function remove() {
    const those = asking!;
    busy = true;
    try {
      await post('/api/encoding/originals/delete', { job_ids: those.map((o) => o.id) });
      toast(`Deleted ${those.length === 1 ? `the original of ${those[0].name}` : `${formatCount(those.length)} originals`}.`);
    } catch (e) {
      toast(message(e), false);
    }
    await load();
    [asking, busy] = [null, false];
  }
</script>

{#if error}<LoadError small text={error} retry={load} />{/if}
{#if list?.length}
  <section class="card">
    <div class="section-head"><h2>Originals kept</h2><button type="button" class="danger" onclick={() => (asking = list)}>Delete all</button></div>
    <p><Count n={list.length} /> {list.length === 1 ? 'file uses' : 'files use'} <strong>{bytes(size(list))}</strong>. Each is deleted by itself on its day. Until then it can be restored in History.</p>
    <div class="table-wrap"><table class="small stack">
      <thead><tr><th>File</th><th>Changed</th><th class="num">Size</th><th>Kept until</th><th aria-label="Delete"></th></tr></thead>
      <tbody>
        {#each all ? list : list.slice(0, shown) as o (o.id)}
          <tr><td class="primary name">{o.name}</td><td class="muted">{o.kind === 'container' ? 'Converted' : o.kind === 'audio' ? 'Audio removed' : 'Subtitles removed'}</td><td class="num" data-label="Size">{bytes(o.size)}</td><td data-label="Kept until">{when(o.until)}</td>
            <td><IconButton plain tone="danger" icon={icons.trash} label={`Delete the original of ${o.name} now`} onclick={() => (asking = [o])} /></td></tr>
        {/each}
      </tbody>
    </table></div>
    {#if !all && list.length > shown}<div class="actions"><button type="button" onclick={() => (all = true)}>Show all {formatCount(list.length)}</button></div>{/if}
  </section>
{/if}

<Modal bind:open={() => asking !== null, (v) => { if (!v) asking = null; }} title={asking?.length === 1 ? 'Delete the original' : 'Delete the originals'}>
  {#if asking}
    <p>Delete {#if asking.length === 1}the original of <strong>{asking[0].name}</strong>{:else}all <Count n={asking.length} /> originals{/if} now? This frees {bytes(size(asking))}. {asking.length === 1 ? 'It' : 'They'} can't be restored after this.</p>
    <div class="actions"><button type="button" onclick={() => (asking = null)}>Cancel</button> <button type="button" class="danger" disabled={busy} onclick={remove}>Delete</button></div>
  {/if}
</Modal>

<style>
  section { margin-bottom: 1rem; }
  h2 { margin: 0; }
  .name { overflow-wrap: anywhere; }
</style>
