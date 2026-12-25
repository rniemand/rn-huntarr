<script lang="ts">
  import { onMount } from 'svelte';
  import { get, message } from '../lib/api';
  import { Busy, lastDevice, look as lookAtTvs, running, type Cast, type Device } from '../lib/cast.svelte';
  import FindDevices from './FindDevices.svelte';
  import { session } from '../lib/session.svelte';

  // CAST-02: the TVs and speakers there are, to pick one. `onpick` starts it; `what`: "TV", or "TV or speaker". `onafter`: puts it after what plays (CAST-15).
  let { what, onpick, onafter }: { what: string; onpick: (device: string, over: boolean) => Promise<unknown>; onafter?: (c: Cast) => Promise<unknown> } = $props();
  let devices = $state.raw<Device[] | null>(null);
  let silent = $state.raw<string[]>([]); // CAST-09: saved addresses where nothing answers
  let problem = $state('');
  let starting = $state<string | null>(null);
  let busy = $state<{ device: Device; why: string } | null>(null);

  async function look(again: boolean) {
    [devices, silent, problem, busy] = [null, [], '', null];
    try {
      ({ devices, silent } = await get<{ devices: Device[]; silent: string[] }>(`/api/cast/devices${again ? '?again=true' : ''}`));
      const last = lastDevice(); // CAST-12
      devices = [...devices!].sort((a, b) => Number(b.id === last) - Number(a.id === last));
    } catch (e) {
      [devices, problem] = [[], message(e)];
    }
  }
  onMount(() => { void look(false); if (onafter) void lookAtTvs(); }); // someone else may have started something there

  /** What it can wait for on that device. */
  const before = (d: Device) => (onafter ? running().find((c) => c.device_id === d.id && c.video && (!d.closed || !c.by)) : undefined);

  async function pick(device: Device, over = false, after?: Cast) {
    [starting, problem, busy] = [device.id, '', null];
    try {
      await (after ? onafter!(after) : onpick(device.id, over));
    } catch (e) {
      if (e instanceof Busy) busy = { device, why: e.message };
      else problem = message(e);
    } finally {
      starting = null;
    }
  }
</script>

{#snippet wait(d: Device)}
  {@const c = before(d)}
  {#if c?.video}
    <button type="button" class="device" disabled={starting !== null} onclick={() => pick(d, false, c)}>{`After ${c.video.title}${c.later.length ? ` and ${c.later.length} more` : ''}`}<span class="muted">{d.name}</span></button>
  {/if}
{/snippet}

{#if busy}
  {@const { device, why } = busy}
  <p role="alert">{why}</p>
  {@render wait(device)}
  <button type="button" class="device" onclick={() => pick(device, true)}>Play this there instead</button>
  <button type="button" class="device" onclick={() => (busy = null)}>Leave it</button>
{:else if !devices}
  <p class="muted" role="status">Looking for a {what}…</p>
{:else}
  {#each devices as d (d.id)}
    <button type="button" class="device" disabled={starting !== null || (!!d.closed && !running().some((c) => c.device_id === d.id && !c.by))} onclick={() => pick(d)}>{d.name}<span class="muted">{starting === d.id ? 'Starting…' : d.closed ? `Not before ${d.closed}` : before(d) ? `Instead of ${before(d)!.video!.title}` : d.model ?? ''}</span></button>
    {@render wait(d)}
  {:else}
    {#if !problem && !silent.length}
      <p>No Chromecast was found. {session.role === 'admin' ? 'RnHuntarr can look for them on your home network.' : 'The person who runs RnHuntarr can add it.'}</p>
    {/if}
  {/each}
  {#if silent.length}<p class="muted">Nothing answered at {silent.join(', ')}. Is it on?</p>{/if}
  <button type="button" class="device" disabled={starting !== null} onclick={() => look(true)}><span class="muted">Look again</span></button>
  {#if session.role === 'admin'}<div class="find"><FindDevices onsaved={() => look(true)} /></div>{/if}
{/if}
{#if problem}<p role="alert">{problem}</p>{/if}

<style>
  p { margin: 0; padding: 0.4rem 0.75rem; overflow-wrap: anywhere; }
  .device { display: flex; justify-content: space-between; gap: 1rem; width: 100%; text-align: left; }
  .find { padding: 0.4rem 0.75rem; }
</style>
