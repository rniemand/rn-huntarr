<script lang="ts">
  import { get, message, post } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { session } from '../../lib/session.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';
  import Who from '../Who.svelte';

  // MEDIA-67, 88: tells others with an account about a movie, show, artist or album. MEDIA-87: together: tells who watched it too. Those whose age limit keeps it from them aren't listed.
  let { id, itemId, title, album = false, music = false, together = false, plain = false, onopen }: { id: string; itemId: string; title: string; album?: boolean; music?: boolean; together?: boolean; plain?: boolean; onopen?: () => void } = $props();
  const path = $derived(`/api/media/${id}/${together ? 'watched-with' : 'recommend'}/${itemId}${album ? '?album=true' : ''}`);
  let open = $state(false);
  let others = $state<{ id: number; username: string }[]>([]);
  let users = $state<number[]>([]);
  let note = $state('');
  let busy = $state(false);
  async function show() {
    onopen?.();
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
      toast(together ? 'They get a message, and mark it as watched with one tap.' : told < users.length ? `Recommended to ${told}; the others haven't read your last one yet.` : `Recommended ${title}.`);
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if session.mode === 'login'}
  {#if together}<IconButton labelled={!plain} {plain} icon={icons.users} {busy} onclick={show} text="Watched together" label={`Say who watched ${title} with you`} />
  {:else}<IconButton labelled icon={icons.recommend} {busy} onclick={show} text="Recommend" label={`Recommend ${title} to someone`} />{/if}
{/if}

<Modal bind:open title={together ? `Who watched ${title} with you?` : `Recommend ${title}`}>
  {#if others.length}
    <form onsubmit={send}>
      <fieldset>
        <legend>{together ? 'With you' : 'To'}</legend>
        {#each others as o (o.id)}<label class="check"><input type="checkbox" bind:group={users} value={o.id} /> <Who name={o.username} /></label>{/each}
      </fieldset>
      {#if together}<p class="muted small">They get a message, with which they mark it as watched on their own account.</p>
      {:else}<label>Note <input bind:value={note} maxlength="300" placeholder={`Why they should ${music ? 'listen to' : 'watch'} it (optional)`} /></label>{/if}
      <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class="primary" disabled={busy || !users.length}>{together ? 'Tell them' : 'Recommend'}</button></div>
    </form>
  {:else}
    <p>{together ? 'There is nobody to tell' : 'There is nobody to recommend it to'}: no other account can see this title.</p>
  {/if}
</Modal>

<style>
  form { gap: 0.75rem; text-align: left; }
  fieldset { border: 0; margin: 0; padding: 0; display: grid; gap: 0.4rem; max-height: 40vh; overflow-y: auto; overflow-wrap: anywhere; }
  legend { margin-bottom: 0.4rem; font-weight: 600; }
</style>
