<script lang="ts">
  import { get, message, put } from '../lib/api';
  import type { Device } from '../lib/cast.svelte';
  import { toast } from '../lib/toast.svelte';

  // CAST-13: whose remote everyone has. For admins; each tick is saved at once.
  let devices = $state<Device[] | null>(null);
  let looking = $state(false);
  let problem = $state('');
  async function look() {
    [looking, problem] = [true, ''];
    try {
      devices = (await get<{ devices: Device[] }>('/api/cast/devices')).devices;
    } catch (e) {
      problem = message(e);
    } finally {
      looking = false;
    }
  }
  async function share(d: Device, shared: boolean) {
    d.shared = shared;
    try {
      await put('/api/cast/shared', { id: d.id, shared });
      toast(shared ? `Everyone can steer ${d.name} now.` : `Only who starts something on ${d.name} can steer it now.`);
    } catch (e) {
      d.shared = !shared;
      toast(message(e), false);
    }
  }
</script>

<div class="shared">
  {#if !devices}
    <button type="button" disabled={looking} onclick={look}>{looking ? 'Looking for TVs…' : "Share a TV's remote…"}</button>
  {:else if devices.length}
    <p>Every account sees what plays on these, and can pause, change or stop it, whoever started it. Titles above an account's age limit aren't shown to it.</p>
    {#each devices as d (d.id)}
      <label class="check"><input type="checkbox" checked={d.shared} onchange={(e) => share(d, e.currentTarget.checked)} /><span>{d.name}{#if d.model}{' '}<span class="muted small">{d.model}</span>{/if}</span></label>
    {/each}
  {:else}
    <p>No TV or speaker answers now. Is it on? <button type="button" class="link" disabled={looking} onclick={look}>Look again</button></p>
  {/if}
  {#if problem}<p role="alert">{problem}</p>{/if}
</div>

<style>
  .shared { display: grid; justify-items: start; gap: 0.5rem; margin-top: 0.75rem; }
  p { margin: 0; }
</style>
