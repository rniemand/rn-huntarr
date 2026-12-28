<script lang="ts">
  import { get, message, post } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { evening, loadNights, localInput, whenOf } from '../../lib/nights.svelte';
  import { navigate } from '../../lib/router.svelte';
  import { session } from '../../lib/session.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';
  import Who from '../Who.svelte';

  // MEDIA-99: invites others to watch this together at a day and time. Those whose age limit keeps it from them aren't listed.
  let { id, itemId, title, who = [], text = 'Plan a night' }: { id: string; itemId: string; title: string; who?: string[]; text?: string } = $props(); // who: ticked to begin with
  let open = $state(false);
  let others = $state<{ id: number; username: string }[]>([]);
  let users = $state<number[]>([]);
  let at = $state('');
  let least = $state('');
  let note = $state('');
  let busy = $state(false);
  async function show() {
    busy = true;
    try {
      others = await get<typeof others>(`/api/media/${id}/recommend/${itemId}`);
      const now = new Date();
      [users, note, at, least] = [others.length === 1 ? [others[0].id] : others.filter((o) => who.includes(o.username)).map((o) => o.id), '', localInput(evening(now)), localInput(now)];
      open = true;
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
  async function plan(e: SubmitEvent) {
    e.preventDefault();
    busy = true;
    try {
      const when = new Date(at).toISOString();
      await post('/api/media/nights', { instance_id: id, item_id: Number(itemId), at: when, users, note });
      open = false;
      void loadNights().catch(() => {});
      toast(`Planned ${title}: ${whenOf(when)}. They get a message.`, true, { label: 'See it', run: () => navigate('/media/nights') });
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if session.mode === 'login'}
  <IconButton labelled icon={icons.movieNight} {busy} onclick={show} {text} label={`Plan a night to watch ${title} together`} />
{/if}

<Modal bind:open title={`Watch ${title} together`}>
  {#if others.length}
    <form onsubmit={plan}>
      <label>When <input type="datetime-local" bind:value={at} min={least} required /></label>
      <fieldset>
        <legend>With</legend>
        {#each others as o (o.id)}<label class="check"><input type="checkbox" bind:group={users} value={o.id} /> <Who name={o.username} /></label>{/each}
      </fieldset>
      <label>Note <input bind:value={note} maxlength="200" placeholder="I bring popcorn (optional)" /></label>
      <p class="muted small">They get a message to say whether they come. Ten minutes before, everyone gets a reminder that opens the player for all of you.</p>
      <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class="primary" disabled={busy || !users.length || !at}>Invite</button></div>
    </form>
  {:else}
    <p>There is nobody to invite: no other account can see this title.</p>
  {/if}
</Modal>

<style>
  form { gap: 0.75rem; text-align: left; }
  fieldset { border: 0; margin: 0; padding: 0; display: grid; gap: 0.4rem; max-height: 35vh; overflow-y: auto; overflow-wrap: anywhere; }
  legend { margin-bottom: 0.4rem; font-weight: 600; }
</style>
