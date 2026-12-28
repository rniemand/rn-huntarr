<script lang="ts">
  import { untrack } from 'svelte';
  import { message, post } from '../../lib/api';
  import { clock } from '../../lib/scrub.svelte';
  import { toast } from '../../lib/toast.svelte';
  import Modal from '../Modal.svelte';

  // WATCH-65: the player's dialog to keep the place it is at.
  let { open = $bindable(false), id, itemId, title, at }: { open: boolean; id: string; itemId: string; title: string; at: number } = $props();
  let note = $state('');
  let busy = $state(false);
  $effect(() => { if (open) untrack(() => (note = '')); });
  async function save(e: SubmitEvent) {
    e.preventDefault();
    busy = true;
    try {
      await post('/api/media/moments', { instance_id: id, item_id: Number(itemId), position: at, note });
      open = false;
      toast('Saved. Your moments are under History, and on the page of this title.');
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
</script>

<Modal bind:open title={`Save this moment · ${clock(at)}`}>
  <form onsubmit={save}>
    <p class="muted">{title}</p>
    <!-- svelte-ignore a11y_autofocus -->
    <label>A note (you can leave it out) <input bind:value={note} maxlength="200" placeholder="The chase over the roofs" autofocus /></label>
    <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class="primary" disabled={busy}>Save</button></div>
  </form>
</Modal>
