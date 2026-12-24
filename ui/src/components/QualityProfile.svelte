<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message, put } from '../lib/api';
  import type { InstanceStatus } from '../lib/settings';
  import { toast } from '../lib/toast.svelte';
  import Modal from './Modal.svelte';
  import LoadError from './LoadError.svelte';

  // With `save` it's for several (LIB-68): `noun` and `name` say how many, and `current` is 0 when they differ.
  // LIB-55 (an artist), LIB-61 (a show), LIB-66 (a movie): the modal that changes an item's quality profile. `label` gives the page the current one's name.
  let { id, app, noun, name, url = '', reload, open = $bindable(false), current = $bindable(), label = $bindable(''), save: saveAll }: {
    id: string; app: 'Sonarr' | 'Radarr' | 'Lidarr'; noun: string; name: string;
    /** The item's API path; its `/quality-profile` takes the change. */
    url?: string;
    /** Reads the item from the *arr, as a search may have moved it to another profile (LPROF-01). */
    reload: () => Promise<unknown>;
    open?: boolean; current: number; label?: string; save?: (profile: number) => Promise<unknown>;
  } = $props();

  type Profile = { id: number; name: string };
  let names = $state<Profile[]>([]);
  $effect(() => {
    get<Profile[]>(`/api/instances/${id}/quality-profiles`).then((p) => (names = p)).catch(() => {}); // only the label depends on it
  });
  $effect(() => { label = names.find((p) => p.id === current)?.name ?? ''; });

  let profiles = $state<Profile[] | null>(null);
  let profile = $state(0);
  let searchProfile = $state<number | null>(null);
  let error = $state('');
  let saving = $state(false);
  $effect(() => { if (open) untrack(load); });

  async function load() {
    [profiles, error] = [null, ''];
    try {
      const [list, instances] = await Promise.all([get<Profile[]>(`/api/instances/${id}/quality-profiles`), get<InstanceStatus[]>('/api/status'), reload()]);
      searchProfile = instances.find((i) => i.instance_id === id)?.quality_profile_id ?? null;
      profile = current;
      profiles = names = list;
    } catch (e) {
      error = message(e);
    }
  }
  async function save(event: SubmitEvent) {
    event.preventDefault();
    saving = true;
    error = '';
    try {
      if (saveAll) await saveAll(profile);
      else {
        await put(`${url}/quality-profile`, { quality_profile_id: profile });
        current = profile;
      }
      open = false;
      toast(`${name} now ${saveAll ? 'use' : 'uses'} the ${profiles?.find((p) => p.id === profile)?.name} profile.`);
    } catch (e) {
      error = message(e);
    } finally {
      saving = false;
    }
  }
</script>

<Modal bind:open title="Quality profile">
  <form onsubmit={save}>
    {#if profiles}
      <label>Quality profile for {name}
        <select bind:value={profile} disabled={saving}>
          {#if !current}<option value={0} disabled>Choose a profile</option>{/if}
          {#each profiles as p (p.id)}<option value={p.id}>{p.name}</option>{/each}
        </select>
      </label>
      <p class="muted small">{app} uses it for {saveAll ? 'their' : `this ${noun}'s`} next downloads. Files you already have are not changed.</p>
      {#if searchProfile !== null && profile !== searchProfile}
        <p class="warn small">This {app} has a quality profile for searches ({profiles.find((p) => p.id === searchProfile)?.name ?? `profile ${searchProfile}`}), so RnHuntarr's next search for {saveAll ? 'one of them' : `this ${noun}`} moves it back to that one.
          Change that on the <a href={`/apps/${app.toLowerCase()}`}>{app} settings page</a>.</p>
      {/if}
    {:else if !error}<p class="muted small" role="status">Loading…</p>{/if}
    {#if error && !profiles}<LoadError small text={error} retry={load} />{:else if error}<p class="error small" role="alert">{error}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (open = false)}>Cancel</button>
      <button class="primary" disabled={!profiles || saving || !profile || profile === current}>Save</button>
    </div>
  </form>
</Modal>

<style>
  .warn { color: var(--warning); }
</style>
