<script lang="ts">
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { toast } from '../../lib/toast.svelte';
  import { markOn, today, unmarkOn, type Progress } from '../../lib/watch';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';

  // MEDIA-101: a movie, or an episode (plain: a small button), that was watched on another day than today.
  let { id, of, title, was, plain = false, onmarked }: { id: string; of: { movie_id: number } | { series_id: number; episode_id: number }; title: string; was: Progress | undefined; plain?: boolean; onmarked: () => Promise<void> } = $props();
  let open = $state(false);
  let busy = $state(false);
  let day = $state('');
  async function save(e: SubmitEvent) {
    e.preventDefault();
    busy = true;
    try {
      const [which, before, reread] = [of, was, onmarked]; // the page may be left by the time of an Undo
      const instance = id;
      const on = await markOn(instance, which, day);
      open = false;
      toast(`${title} is in your history on ${new Date(on).toLocaleDateString(undefined, { day: 'numeric', month: 'long', year: 'numeric' })}.`, true, { label: 'Undo', run: () =>
        unmarkOn(instance, which, on, before).then(reread).catch((e) => toast(message(e), false)) });
      await onmarked();
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
</script>

<IconButton {plain} labelled={!plain} icon={icons.calendar} text={plain ? '' : 'Watched on another day'} label={`Say on which day you watched ${title}`} onclick={() => ([day, open] = ['', true])} />

<Modal bind:open title={`When did you watch ${title}?`}>
  <form onsubmit={save}>
    <label>Day <input type="date" bind:value={day} max={today()} min="1900-01-01" required /></label>
    <p class="muted small">It is marked as watched, and that day is in your history.</p>
    <div class="actions"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class="primary" disabled={busy || !day}>Save</button></div>
  </form>
</Modal>

<style>
  .actions { display: flex; justify-content: flex-end; gap: 0.5rem; }
</style>
