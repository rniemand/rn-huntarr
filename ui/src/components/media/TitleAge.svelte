<script lang="ts">
  import { ages } from '../../lib/ages';
  import { get, message, put } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../IconButton.svelte';
  import Modal from '../Modal.svelte';

  // USERS-37: for admins, once an account has an age limit: from what age this title is, whatever its rating.
  let { id, itemId, title }: { id: string; itemId: string; title: string } = $props();
  const path = $derived(`/api/media/${id}/age/${itemId}`);
  let info = $state<{ age: number | null; rating: string | null; rated: number | null; limits: boolean } | null>(null);
  let open = $state(false);
  let age = $state<number | null>(null);
  let busy = $state(false);
  $effect(() => {
    get<NonNullable<typeof info>>(path).then((r) => (info = r)).catch((e) => toast(message(e), false));
  });
  const never = 18;
  const own = $derived(!info?.rating ? 'It has no rating, so accounts with a limit don\'t see it' : info.rated === null ? `Its rating (${info.rating}) says no age, so accounts with a limit don't see it` : `By its rating (${info.rating}: ${info.rated || 'all ages'})`);
  const said = $derived(info?.age == null ? 'Age' : info.age >= never ? 'Hidden by age' : info.age === 0 ? 'All ages' : `From ${info.age}`);
  async function save(e: SubmitEvent) {
    e.preventDefault();
    busy = true;
    try {
      await put(path, { age });
      info!.age = age;
      open = false;
      toast(age === null ? `${title} goes by its rating.` : age >= never ? `Accounts with an age limit don't see ${title}.` : age === 0 ? `${title} is for all ages.` : `${title} is for ages ${age} and up.`);
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
</script>

{#if info && (info.limits || info.age !== null)}
  <IconButton labelled icon={icons.users} on={info.age !== null} text={said} label={`Which accounts with an age limit may see ${title}`} onclick={() => { age = info!.age; open = true; }} />
  <Modal bind:open title={`Age for ${title}`}>
    <form onsubmit={save}>
      <label>Accounts with an age limit see it
        <select bind:value={age}>
          <option value={null}>{own}</option>
          {#each ages as [n, label] (n)}<option value={n}>{n ? `From ${label}` : label}</option>{/each}
          <option value={never}>Never</option>
        </select></label>
      <p class="muted small">This goes before the rating. Accounts without a limit see everything.</p>
      <div class="buttons"><button type="button" onclick={() => (open = false)}>Cancel</button> <button class="primary" disabled={busy || age === info.age}>Save</button></div>
    </form>
  </Modal>
{/if}

<style>
  label { display: flex; flex-direction: column; gap: 0.2rem; }
  .buttons { display: flex; justify-content: flex-end; gap: 0.5rem; margin-top: 0.5rem; }
</style>
