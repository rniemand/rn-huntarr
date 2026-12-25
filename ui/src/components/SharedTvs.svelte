<script lang="ts">
  import { get, message, put } from '../lib/api';
  import type { Device } from '../lib/cast.svelte';
  import { toast } from '../lib/toast.svelte';

  // CAST-13: whose remote everyone has. CAST-14: when each is left alone. For admins; each change is saved at once.
  let devices = $state<Device[] | null>(null);
  let now = $state('');
  let looking = $state(false);
  let problem = $state('');
  async function look() {
    [looking, problem] = [true, ''];
    try {
      const [there, info] = await Promise.all([get<{ devices: Device[] }>('/api/cast/devices'), get<{ server_time: string }>('/api/system/info')]);
      [devices, now] = [there.devices, info.server_time.slice(11, 16)];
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
  let hours = $state<Record<string, { from: string; until: string }>>({}); // being filled in: saved once both are there
  async function rule(d: Device, to: Pick<Device, 'ask' | 'from' | 'until'>, said: string) {
    const was = { ask: d.ask, from: d.from, until: d.until };
    Object.assign(d, to);
    try {
      await put('/api/cast/rule', { id: d.id, ...to });
      toast(said);
    } catch (e) {
      Object.assign(d, was);
      toast(message(e), false);
    }
  }
  function limit(d: Device, on: boolean) {
    if (on) return void (hours[d.id] = { from: '', until: '' });
    delete hours[d.id];
    if (d.from) void rule(d, { ask: d.ask, from: null, until: null }, `${d.name} can be used at any time now.`);
  }
  function time(d: Device, which: 'from' | 'until', value: string) {
    const h = (hours[d.id] ??= { from: d.from!.slice(0, 5), until: d.until!.slice(0, 5) });
    h[which] = value;
    if (h.from && h.until && h.from !== h.until) void rule(d, { ask: d.ask, ...h }, `Nothing can be started on ${d.name} from ${h.from} until ${h.until}.`);
  }
</script>

<div class="shared">
  {#if !devices}
    <button type="button" disabled={looking} onclick={look}>{looking ? 'Looking for TVs…' : 'Who may use each TV…'}</button>
  {:else if devices.length}
    {#each devices as d (d.id)}
      {@const h = hours[d.id] ?? (d.from && d.until ? { from: d.from.slice(0, 5), until: d.until.slice(0, 5) } : null)}
      <div class="tv" role="group" aria-label={d.name}>
        <strong>{d.name}{#if d.model}{' '}<span class="muted small">{d.model}</span>{/if}</strong>
        <label class="check"><input type="checkbox" checked={d.shared} onchange={(e) => share(d, e.currentTarget.checked)} /><span>Share its remote<span class="muted small">Everyone sees what plays there and can pause, change or stop it, but for titles above their age limit</span></span></label>
        <label class="check"><input type="checkbox" checked={d.ask} onchange={(e) => rule(d, { ask: e.currentTarget.checked, from: d.from, until: d.until }, e.currentTarget.checked ? `RnHuntarr asks before anything starts on ${d.name}.` : `RnHuntarr only asks when it sees that ${d.name} plays something.`)} /><span>Always ask first<span class="muted small">Somebody may be watching something RnHuntarr can't see, such as live TV</span></span></label>
        <label class="check"><input type="checkbox" checked={!!h} onchange={(e) => limit(d, e.currentTarget.checked)} /><span>Leave it alone at set hours<span class="muted small">Nobody can start anything there then; what plays already goes on</span></span></label>
        {#if h}
          <div class="hours">
            <label>From <input type="time" value={h.from} onchange={(e) => time(d, 'from', e.currentTarget.value)} /></label>
            <label>Until <input type="time" value={h.until} onchange={(e) => time(d, 'until', e.currentTarget.value)} /></label>
            <span class="muted small">By the server's clock, where it is {now} now.</span>
          </div>
        {/if}
      </div>
    {/each}
  {:else}
    <p>No TV or speaker answers now. Is it on? <button type="button" class="link" disabled={looking} onclick={look}>Look again</button></p>
  {/if}
  {#if problem}<p role="alert">{problem}</p>{/if}
</div>

<style>
  .shared { display: grid; justify-items: start; gap: 0.5rem; margin-top: 0.75rem; }
  p { margin: 0; }
  .tv { display: grid; gap: 0.5rem; margin-top: 0.5rem; }
  .check .small { display: block; }
  .hours > span { flex-basis: 100%; }
  .hours { display: flex; flex-wrap: wrap; gap: 0.5rem 1rem; padding-left: 1.75rem; }
  .hours label { display: flex; align-items: center; gap: 0.5rem; }
</style>
