<script lang="ts">
  import { message, post, put } from '../lib/api';

  // CAST-08: looks through the home network for Chromecasts, and saves the ticked ones. For admins.
  let { onsaved }: { onsaved: (addresses: string) => void } = $props();
  interface Found { id: string; name: string; model: string | null; address: string; saved: boolean }
  let looking = $state(false);
  let saving = $state(false);
  let result = $state.raw<{ networks: string[]; devices: Found[] } | null>(null);
  let use = $state<Record<string, boolean>>({});
  let near = $state('');
  let problem = $state('');

  async function find(at: string | null) {
    [looking, problem] = [true, ''];
    try {
      result = await post<{ networks: string[]; devices: Found[] }>('/api/cast/find', { near: at });
      const some = result.devices.some((d) => d.saved); // the first time, all of them
      use = Object.fromEntries(result.devices.map((d) => [d.address, d.saved || !some]));
    } catch (e) {
      problem = message(e);
    } finally {
      looking = false;
    }
  }

  async function save() {
    [saving, problem] = [true, ''];
    try {
      const { devices } = result!;
      const r = await put<{ cast_devices: string }>('/api/cast/saved', {
        add: devices.filter((d) => use[d.address]).map(({ address, id }) => ({ address, id })), remove: devices.filter((d) => !use[d.address]).map((d) => d.address) });
      result = null;
      onsaved(r.cast_devices);
    } catch (e) {
      problem = message(e);
    } finally {
      saving = false;
    }
  }

  // the player's keys, and the Enter that would save the settings
  function onkeydown(e: KeyboardEvent) {
    if (e.key !== 'Escape') e.stopPropagation();
    if (e.key !== 'Enter') return;
    e.preventDefault();
    if (near.trim() && !looking) void find(near);
  }
</script>

<div class="find">
  {#if looking}
    <p class="muted" role="status">Looking through your home network. This takes a few seconds…</p>
  {:else if !result}
    <button type="button" onclick={() => find(null)}>Find devices</button>
  {:else}
    {#if result.devices.length}
      <p>Which ones do you want to use?</p>
      {#each result.devices as d (d.address)}
        <label class="check"><input type="checkbox" bind:checked={use[d.address]} /><span>{d.name} <span class="muted small">{[d.model, d.address].filter(Boolean).join(' · ')}</span></span></label>
      {/each}
      <button type="button" class="primary" disabled={saving} onclick={save}>Use these</button>
    {:else if result.networks.length}
      <p role="status">Nothing answered from {result.networks.join(', or ')}. Is the TV on?</p>
    {:else}
      <p role="status">RnHuntarr doesn't know your home network yet.</p>
    {/if}
    <label>
      <span class="small">{result.devices.length ? 'Not all there? ' : ''}Enter the address of any device on the right network</span>
      <input type="text" bind:value={near} {onkeydown} placeholder="192.168.1.20" spellcheck="false" autocomplete="off" />
    </label>
    <button type="button" onclick={() => find(near.trim() || null)}>{near.trim() ? 'Look there' : 'Look again'}</button>
  {/if}
  {#if problem}<p role="alert">{problem}</p>{/if}
</div>

<style>
  .find { display: grid; gap: 0.5rem; justify-items: start; }
  p { margin: 0; overflow-wrap: anywhere; }
  label, input[type='text'] { max-width: 100%; }
</style>
