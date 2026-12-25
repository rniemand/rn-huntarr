<script lang="ts">
  import { onMount } from 'svelte';
  import { get, message } from '../lib/api';
  import { Busy, type Device } from '../lib/cast.svelte';
  import { session } from '../lib/session.svelte';

  // CAST-02: the TVs and speakers there are, to pick one. `onpick` starts it; `what`: "TV", or "TV or speaker".
  let { what, onpick }: { what: string; onpick: (device: string, over: boolean) => Promise<unknown> } = $props();
  let devices = $state.raw<Device[] | null>(null);
  let problem = $state('');
  let starting = $state<string | null>(null);
  let busy = $state<{ device: Device; why: string } | null>(null);

  async function look(again: boolean) {
    [devices, problem, busy] = [null, '', null];
    try {
      devices = await get<Device[]>(`/api/cast/devices${again ? '?again=true' : ''}`);
    } catch (e) {
      [devices, problem] = [[], message(e)];
    }
  }
  onMount(() => void look(false));

  async function pick(device: Device, over = false) {
    [starting, problem, busy] = [device.id, '', null];
    try {
      await onpick(device.id, over);
    } catch (e) {
      if (e instanceof Busy) busy = { device, why: e.message };
      else problem = message(e);
    } finally {
      starting = null;
    }
  }
</script>

{#if busy}
  {@const { device, why } = busy}
  <p role="alert">{why}</p>
  <button type="button" class="device" onclick={() => pick(device, true)}>Play this there instead</button>
  <button type="button" class="device" onclick={() => (busy = null)}>Leave it</button>
{:else if !devices}
  <p class="muted" role="status">Looking for a {what}…</p>
{:else}
  {#each devices as d (d.id)}
    <button type="button" class="device" disabled={starting !== null} onclick={() => pick(d)}>{d.name}<span class="muted">{starting === d.id ? 'Starting…' : d.model ?? ''}</span></button>
  {:else}
    {#if !problem}
      <p>No Chromecast was found. {session.role === 'admin' ? 'When RnHuntarr runs in Docker, enter the IP address of your TV under Settings, “Chromecast addresses”.' : 'The person who runs RnHuntarr can add its address in the settings.'}</p>
    {/if}
  {/each}
  <button type="button" class="device" disabled={starting !== null} onclick={() => look(true)}><span class="muted">Look again</span></button>
{/if}
{#if problem}<p role="alert">{problem}</p>{/if}

<style>
  p { margin: 0; padding: 0.4rem 0.75rem; overflow-wrap: anywhere; }
  .device { display: flex; justify-content: space-between; gap: 1rem; width: 100%; text-align: left; }
</style>
