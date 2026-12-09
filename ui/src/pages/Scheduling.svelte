<script lang="ts">
  import { onDestroy } from 'svelte';
  import { api, get, post, put, message, ApiError } from '../lib/api';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';

  // SCHED-08: add/list/delete schedules, execution history; SCHED-09 server time and zone; SCHED-02 active overrides.
  interface Schedule { id: string; hour: number; minute: number; days: string[]; action: string; target: string; enabled: boolean; last_fired_on: string | null }
  interface Run { timestamp: string; id: string | null; action: string; target: string; status: 'success' | 'error' | 'skipped' | 'info'; message: string }
  interface Cap { instance_id: string; app: AppName; hourly_cap: number; cap_override: number | null }
  interface SystemInfo { server_time: string; timezone: string }

  const days = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'];
  const dayShort = (d: string) => d[0].toUpperCase() + d.slice(1, 3);
  const limits = [5, 10, 20, 30, 50, 100];
  const actions: [string, string][] = [
    ['pause', 'Disable hunting'],
    ['resume', 'Enable hunting'],
    ...limits.map((n): [string, string] => [`api-${n}`, `API limit ${n}`]),
    ['restore-cap', 'Restore configured API limit'],
  ];
  const appOrder: AppName[] = ['sonarr', 'radarr', 'lidarr'];
  const fieldNames: Record<string, string> = { hour: 'Time', minute: 'Time', days: 'Days', action: 'Action', target: 'Applies to' };
  const pad = (n: number) => String(n).padStart(2, '0');

  let schedules = $state<Schedule[] | null>(null);
  let runs = $state<Run[]>([]);
  let instances = $state<InstanceStatus[]>([]);
  let caps = $state<Cap[]>([]);
  let info = $state<SystemInfo | null>(null);
  let loadError = $state('');
  let note = $state('');

  let hour = $state(0);
  let minute = $state(0);
  let picked = $state<string[]>([]);
  let action = $state('pause');
  let target = $state('global');
  let errors = $state<Record<string, string[]>>({});
  let addNote = $state('');
  let busy = $state(false);

  // Server wall clock: the time from /api/system/info carries the server's UTC offset; keep it ticking locally.
  let skew = 0;
  let offsetMinutes = 0;
  let now = $state(Date.now());
  const clock = setInterval(() => (now = Date.now()), 1000);
  onDestroy(() => clearInterval(clock));
  const serverNow = $derived(new Date(now + skew + offsetMinutes * 60_000)); // read with the UTC getters
  const serverClock = $derived(`${pad(serverNow.getUTCHours())}:${pad(serverNow.getUTCMinutes())}:${pad(serverNow.getUTCSeconds())}`);
  const serverDay = $derived(days[(serverNow.getUTCDay() + 6) % 7]);

  function takeInfo(i: SystemInfo) {
    info = i;
    skew = Date.parse(i.server_time) - Date.now();
    const m = i.server_time.match(/([+-])(\d{2}):(\d{2})$/);
    offsetMinutes = m ? (m[1] === '-' ? -1 : 1) * (Number(m[2]) * 60 + Number(m[3])) : 0;
    now = Date.now();
    hour = (serverNow.getUTCHours() + 1) % 24; // default: the next full hour on the server
  }

  async function load() {
    try {
      const [s, r, st, c] = await Promise.all([
        get<Schedule[]>('/api/schedules'),
        get<Run[]>('/api/schedules/history'),
        get<InstanceStatus[]>('/api/status'),
        get<Cap[]>('/api/hourly-caps'),
      ]);
      [schedules, runs, instances, caps] = [s, r, st, c];
    } catch (e) {
      loadError = message(e);
    }
  }
  load();
  get<SystemInfo>('/api/system/info').then(takeInfo).catch(() => {});

  const byId = $derived(Object.fromEntries(instances.map((i) => [i.instance_id, i])));
  const configuredApps = $derived(appOrder.filter((a) => instances.some((i) => i.app === a)));

  function targetLabel(t: string): string {
    if (t === 'global') return 'All instances';
    if (t.startsWith('app:')) return `All ${appTitles[t.slice(4) as AppName] ?? t.slice(4)}`;
    const i = byId[t.slice(9)];
    return i ? `${appTitles[i.app]} · ${i.name}` : 'Deleted instance';
  }
  const actionLabel = (a: string) => actions.find(([v]) => v === a)?.[1] ?? (a.startsWith('api-') ? `API limit ${a.slice(4)}` : a);
  const dayLabel = (d: string[]) => (d.length === 0 || d.length === 7 ? 'Every day' : d.map(dayShort).join(', '));
  const when = (iso: string) => new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'medium' });

  async function add(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    errors = {};
    addNote = '';
    try {
      await post('/api/schedules', { hour, minute, days: picked, action, target });
      addNote = `Added: ${actionLabel(action)} at ${pad(hour)}:${pad(minute)}.`;
      await load();
    } catch (e) {
      addNote = message(e);
      if (e instanceof ApiError) errors = e.fields;
    } finally {
      busy = false;
    }
  }

  async function run(work: () => Promise<unknown>) {
    note = '';
    try {
      await work();
    } catch (e) {
      note = message(e);
    }
    await load();
  }

  const toggle = (s: Schedule) => run(() => put(`/api/schedules/${s.id}`, { enabled: !s.enabled }));
  function remove(s: Schedule) {
    if (!confirm(`Delete the schedule "${actionLabel(s.action)} at ${pad(s.hour)}:${pad(s.minute)}"?`)) return;
    run(() => api('DELETE', `/api/schedules/${s.id}`));
  }
  const clearOverride = (c: Cap) => run(() => api('DELETE', `/api/instances/${c.instance_id}/cap-override`));
</script>

<h1>Scheduling</h1>

{#if loadError}
  <p class="error">{loadError}</p>
{:else if !schedules}
  <p class="muted">Loading…</p>
{:else}
  <div class="sched">
    <form class="card" onsubmit={add}>
      <h2>Add a schedule</h2>
      <p class="small muted" aria-live="off">
        {#if info}Server time <strong>{serverClock}</strong> ({dayShort(serverDay)}) · time zone {info.timezone}. Schedules use this time.{:else}Loading server time…{/if}
      </p>
      <div class="row">
        <label>Time
          <span class="time">
            <select bind:value={hour} aria-label="Hour">
              {#each Array.from({ length: 24 }, (_, i) => i) as h (h)}<option value={h}>{pad(h)}</option>{/each}
            </select>
            :
            <select bind:value={minute} aria-label="Minute">
              {#each Array.from({ length: 60 }, (_, i) => i) as m (m)}<option value={m}>{pad(m)}</option>{/each}
            </select>
          </span>
        </label>
        <label>Action
          <select bind:value={action}>
            {#each actions as [value, label] (value)}<option {value}>{label}</option>{/each}
          </select>
        </label>
        <label>Applies to
          <select bind:value={target}>
            <option value="global">All instances</option>
            {#if configuredApps.length > 0}
              <optgroup label="Apps">
                {#each configuredApps as a (a)}<option value={`app:${a}`}>All {appTitles[a]}</option>{/each}
              </optgroup>
              <optgroup label="Instances">
                {#each instances as i (i.instance_id)}<option value={`instance:${i.instance_id}`}>{appTitles[i.app]} · {i.name}</option>{/each}
              </optgroup>
            {/if}
          </select>
        </label>
      </div>
      <fieldset class="days">
        <legend class="small">Days <span class="muted">(none = every day)</span></legend>
        {#each days as d (d)}
          <label class="check small"><input type="checkbox" value={d} bind:group={picked} /> {dayShort(d)}</label>
        {/each}
      </fieldset>
      {#each Object.entries(errors) as [field, list] (field)}<p class="error small">{fieldNames[field] ?? field}: {list[0]}</p>{/each}
      <div class="actions">
        <button class="primary" disabled={busy}>Add</button>
        {#if addNote && Object.keys(errors).length === 0}<span class="small" class:error={!addNote.startsWith('Added')} role="status">{addNote}</span>{/if}
      </div>
    </form>

    <section class="card">
      <h2>Schedules</h2>
      {#if note}<p class="error small" role="alert">{note}</p>{/if}
      {#if schedules.length === 0}
        <p class="muted">No schedules yet. Add one above, e.g. "Disable hunting" at night and "Enable hunting" in the morning.</p>
      {:else}
        <div class="table-wrap">
          <table class="small">
            <thead><tr><th>Time</th><th>Days</th><th>Action</th><th>Applies to</th><th>Last run</th><th>On</th><th></th></tr></thead>
            <tbody>
              {#each schedules as s (s.id)}
                <tr class:off={!s.enabled}>
                  <td>{pad(s.hour)}:{pad(s.minute)}</td>
                  <td>{dayLabel(s.days)}</td>
                  <td>{actionLabel(s.action)}</td>
                  <td>{targetLabel(s.target)}</td>
                  <td>{s.last_fired_on ?? '—'}</td>
                  <td><input type="checkbox" checked={s.enabled} onchange={() => toggle(s)} aria-label="Schedule enabled" /></td>
                  <td><button type="button" class="link danger" onclick={() => remove(s)}>Delete</button></td>
                </tr>
              {/each}
            </tbody>
          </table>
        </div>
      {/if}
    </section>

    {#if caps.some((c) => c.cap_override !== null)}
      <section class="card">
        <h2>Scheduled API limits in effect</h2>
        <ul class="overrides small">
          {#each caps.filter((c) => c.cap_override !== null) as c (c.instance_id)}
            <li>
              {targetLabel(`instance:${c.instance_id}`)}: <strong>{c.cap_override} (scheduled)</strong> · configured {c.hourly_cap}
              <button type="button" class="link" onclick={() => clearOverride(c)}>Clear</button>
            </li>
          {/each}
        </ul>
      </section>
    {/if}

    <section class="card">
      <div class="heading">
        <h2>Execution history</h2>
        <button type="button" class="link small" onclick={load}>Refresh</button>
      </div>
      {#if runs.length === 0}
        <p class="muted">Nothing has run yet.</p>
      {:else}
        <div class="table-wrap">
          <table class="small">
            <thead><tr><th>When</th><th>Action</th><th>Applies to</th><th>Result</th><th>Details</th></tr></thead>
            <tbody>
              {#each runs as r, n (n)}
                <tr>
                  <td>{when(r.timestamp)}</td>
                  <td>{actionLabel(r.action)}</td>
                  <td>{targetLabel(r.target)}</td>
                  <td><span class="badge" class:good={r.status === 'success'} class:bad={r.status === 'error'} class:muted={r.status === 'skipped' || r.status === 'info'}>{r.status}</span></td>
                  <td>{r.message}</td>
                </tr>
              {/each}
            </tbody>
          </table>
        </div>
      {/if}
    </section>
  </div>
{/if}

<style>
  .sched { display: grid; gap: 1rem; max-width: 60rem; }
  .sched h2 { font-size: 1.1rem; margin: 0; }
  .sched form { display: flex; flex-direction: column; gap: 0.75rem; }
  .row { display: flex; flex-wrap: wrap; gap: 1rem; }
  .row label { display: flex; flex-direction: column; gap: 0.3rem; }
  .time { display: flex; align-items: center; gap: 0.3rem; }
  .days { display: flex; flex-wrap: wrap; gap: 0.75rem; border: none; padding: 0; margin: 0; }
  .days legend { margin-bottom: 0.3rem; }
  .check { display: flex; align-items: center; gap: 0.3rem; }
  .heading { display: flex; align-items: center; gap: 0.75rem; }
  .table-wrap { overflow-x: auto; }
  tr.off td { opacity: 0.55; }
  .overrides { margin: 0; padding-left: 1.1rem; display: grid; gap: 0.3rem; }
  button.link.danger { color: var(--error); }
</style>
