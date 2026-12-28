<script lang="ts">
  import { get, message, put } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';
  import Modal from '../Modal.svelte';

  // NOTIFY-21, 22: which messages this account gets on its devices, and when they wait.
  interface Choices { kinds: string[]; muted: string[]; quiet_start: string | null; quiet_end: string | null; now: string }
  const names: Record<string, string> = { requests: 'What you asked for is ready, or was declined', problems: 'Answers to problems you reported', follows: 'Something you follow has something new, or a movie you wait for is here',
    downloads: 'A video made for your phone is ready to save',
    recommended: 'Somebody recommends something to you or answers yours, watched something with you, or invites you',
    lists: 'Others added to a list or playlist of yours, once a day', sign_ins: 'Your account was used on a new device', wake_ups: 'The music to wake up to didn’t start',
    leaving: 'Movies and shows that are about to leave', new_requests: 'Somebody asks for something', new_problems: 'Somebody reports a problem, or writes about one' };
  let open = $state(false);
  let choices = $state<Choices | null>(null);
  let quiet = $state(false);
  let [from, until] = $state(['22:00', '07:00']);
  let busy = $state(false);
  async function show() {
    busy = true;
    try {
      choices = await get<Choices>('/api/push/choices');
      quiet = !!choices.quiet_start;
      if (choices.quiet_start && choices.quiet_end) [from, until] = [choices.quiet_start.slice(0, 5), choices.quiet_end.slice(0, 5)];
      open = true;
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
  async function save(e: SubmitEvent) {
    e.preventDefault();
    busy = true;
    try {
      await put('/api/push/choices', { muted: choices!.muted, quiet_start: quiet ? `${from}:00` : null, quiet_end: quiet ? `${until}:00` : null });
      open = false;
      toast('Saved.');
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
</script>

<button type="button" disabled={busy} onclick={show}>Choose messages…</button>

<Modal bind:open title="Messages on your devices">
  {#if choices}
    <form onsubmit={save}>
      <p class="muted small">For every device of yours where messages are on.</p>
      <fieldset>
        <legend>Tell me about</legend>
        {#each choices.kinds as k (k)}
          <label class="check"><input type="checkbox" checked={!choices.muted.includes(k)}
            onchange={(e) => (choices!.muted = e.currentTarget.checked ? choices!.muted.filter((m) => m !== k) : [...choices!.muted, k])} /> {names[k] ?? k}</label>
        {/each}
      </fieldset>
      <label class="check"><input type="checkbox" bind:checked={quiet} /> Quiet hours: messages wait until they are over</label>
      {#if quiet}
        <div class="hours">
          <label>From <input type="time" required bind:value={from} /></label>
          <label>Until <input type="time" required bind:value={until} /></label>
          <span class="muted small">By the server's clock, where it is {choices.now.slice(0, 5)} now.</span>
        </div>
      {/if}
      <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class="primary" disabled={busy}>Save</button></div>
    </form>
  {/if}
</Modal>

<style>
  form { gap: 0.75rem; }
  fieldset { border: 0; margin: 0; padding: 0; display: grid; gap: 0.5rem; }
  legend { margin-bottom: 0.4rem; font-weight: 600; }
  .hours { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; }
  .hours label { display: flex; align-items: center; gap: 0.4rem; }
  .hours input { width: auto; }
</style>
