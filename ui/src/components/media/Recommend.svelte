<script lang="ts">
  import { get, message, post } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { session } from '../../lib/session.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-67: tells others with an account about a movie or show. Those whose age limit keeps it from them aren't listed.
  let { id, itemId, title }: { id: string; itemId: string; title: string } = $props();
  const path = $derived(`/api/media/${id}/recommend/${itemId}`);
  let open = $state(false);
  let others = $state<{ id: number; username: string }[]>([]);
  let users = $state<number[]>([]);
  let note = $state('');
  let busy = $state(false);
  async function show() {
    busy = true;
    try {
      others = await get<typeof others>(path);
      [users, note] = [others.length === 1 ? [others[0].id] : [], ''];
      open = true;
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
  async function send(e: SubmitEvent) {
    e.preventDefault();
    busy = true;
    try {
      const { told } = await post<{ told: number }>(path, { users, note });
      open = false;
      toast(told < users.length ? `Recommended to ${told}; the others haven't read your last one yet.` : `Recommended ${title}.`);
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if session.mode === 'login'}
  <IconButton labelled icon={icons.recommend} {busy} onclick={show} text="Recommend" label={`Recommend ${title} to someone`} />
{/if}

<Modal bind:open title={`Recommend ${title}`}>
  {#if others.length}
    <form onsubmit={send}>
      <fieldset>
        <legend>To</legend>
        {#each others as o (o.id)}<label class="check"><input type="checkbox" bind:group={users} value={o.id} /> {o.username}</label>{/each}
      </fieldset>
      <label>Note <input bind:value={note} maxlength="300" placeholder="Why they should watch it (optional)" /></label>
      <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class="primary" disabled={busy || !users.length}>Recommend</button></div>
    </form>
  {:else}
    <p>There is nobody to recommend it to: no other account can see this title.</p>
  {/if}
</Modal>

<style>
  form { gap: 0.75rem; }
  fieldset { border: 0; margin: 0; padding: 0; display: grid; gap: 0.4rem; max-height: 40vh; overflow-y: auto; overflow-wrap: anywhere; }
  legend { margin-bottom: 0.4rem; font-weight: 600; }
</style>
