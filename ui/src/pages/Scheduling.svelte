<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { toast } from '../lib/toast.svelte';
  import { poller } from '../lib/poll';
  import { nextRun, weekDays as days } from '../lib/schedule';
  import { onDestroy } from 'svelte';
  import { api, get, post, put, message, ApiError } from '../lib/api';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import Tabs from '../components/Tabs.svelte';
  import Modal from '../components/Modal.svelte';
  import Count from '../components/Count.svelte';
  import { formatCount } from '../lib/count';
  import { limitChoices, speed } from '../lib/sabnzbd';

  // SCHED-08: add/list/delete schedules, execution history; SCHED-09 server time and zone; SCHED-02 active overrides.
  interface Schedule { id: string; hour: number; minute: number; days: string[]; action: string; target: string; enabled: boolean; last_fired_on: string | null }
  interface Run { timestamp: string; id: string | null; action: string; target: string; status: 'success' | 'error' | 'skipped' | 'info'; message: string }
  interface Cap { instance_id: string; app: AppName; hourly_cap: number; cap_override: number | null }
  interface SystemInfo { server_time: string; timezone: string; database: 'sqlite' | 'mariadb' }

  const dayShort = (d: string) => d[0].toUpperCase() + d.slice(1, 3);
  const limits = [5, 10, 20, 30, 50, 100];
  const groups: [string, [string, string][]][] = [
    ['Hunting', [
      ['pause', 'Disable hunting'],
      ['resume', 'Enable hunting'],
      ...limits.map((n): [string, string] => [`api-${n}`, `API limit ${formatCount(n)}`]),
      ['restore-cap', 'Restore configured API limit'],
    ]],
    // SCHED-18
    ['SABnzbd', [...limitChoices.map((kb): [string, string] => [`sab-limit-${kb}`, `Limit SABnzbd to ${speed(kb)}`]), ['sab-limit-0', 'Lift SABnzbd\'s limit']]],
    ['Encoding', [['encode-pause', 'Pause encoding'], ['encode-resume', 'Resume encoding']]], // SCHED-19
    ['RnHuntarr', [['backup', 'Back up RnHuntarr']]], // OPS-09
  ];
  const actions = groups.flatMap(([, list]) => list);
  const isLimit = (a: string) => a.startsWith('sab-limit-');
  const actionLabel = (a: string) => actions.find(([v]) => v === a)?.[1]
    ?? (a.startsWith('api-') ? `API limit ${a.slice(4)}` : isLimit(a) ? `Limit SABnzbd to ${speed(Number(a.slice(10)))}` : a);
  /** Those that aren't about hunting have nothing to pick. */
  const hasTarget = (a: string) => a !== 'backup' && !isLimit(a) && !a.startsWith('encode-');
  const appOrder: AppName[] = ['sonarr', 'radarr', 'lidarr'];
  const fieldNames: Record<string, string> = { hour: 'Time', minute: 'Time', days: 'Days', action: 'Action', target: 'Applies to' };
  const pad = (n: number) => String(n).padStart(2, '0');

  let schedules = $state<Schedule[] | null>(null);
  let runs = $state<Run[]>([]);
  let instances = $state<InstanceStatus[]>([]);
  let caps = $state<Cap[]>([]);
  let info = $state<SystemInfo | null>(null);
  let loadError = $state('');

  let hour = $state(0);
  let minute = $state(0);
  let picked = $state<string[]>([]);
  let action = $state('pause');
  let target = $state('global');
  let errors = $state<Record<string, string[]>>({});
  let formError = $state('');
  let busy = $state(false);
  let adding = $state(false);

  // SCHED-10: two tabs; adding happens in a static modal.
  const tabs = [['schedules', 'Schedules'], ['history', 'History']] as const;
  let tab = $state<'schedules' | 'history'>('schedules');

  // SCHED-11: the same form edits a schedule.
  let editing = $state<Schedule | null>(null);
  let from = $state<Schedule | null>(null); // the one the form was filled from: edited, or copied (SCHED-16)
  const formTitle = $derived(editing ? 'Edit schedule' : 'Add a schedule');
  // a limit set outside this page (D-25: any from 1 to 500) is offered as it is
  const other = $derived(from && !actions.some(([v]) => v === from!.action) ? from.action : null);
  function openAdd() {
    if (from) [hour, minute, picked, action, target] = [(serverNow.getUTCHours() + 1) % 24, 0, [], 'pause', 'global'];
    open(null, null);
  }
  function openEdit(s: Schedule, copy = false) {
    [hour, minute, picked, action, target] = [s.hour, s.minute, [...s.days], s.action, s.target];
    open(copy ? null : s, s);
  }
  function open(s: Schedule | null, source: Schedule | null) {
    [editing, from] = [s, source];
    [errors, formError] = [{}, ''];
    adding = true;
  }
  const closeAdd = () => (adding = false);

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

  async function load(quiet = false) {
    try {
      const [s, r, st, c] = await Promise.all([
        get<Schedule[]>('/api/schedules'),
        get<Run[]>('/api/schedules/history'),
        get<InstanceStatus[]>('/api/status'),
        get<Cap[]>('/api/hourly-caps'),
      ]);
      [schedules, runs, instances, caps] = [s, r, st, c];
    } catch (e) {
      if (!schedules) loadError = message(e);
      else if (!quiet) toast(message(e), false); // what's shown stays
    }
  }
  load();
  // SCHED-14: both tabs keep up with what runs; not while a change is being saved, which reads them itself
  let changing = $state(0);
  $effect(() => poller(() => { if (!changing && !busy && !loadError) return load(true); }, 30_000).start());
  get<SystemInfo>('/api/system/info').then(takeInfo).catch(() => {});

  // SCHED-13: a schedule's latest run still in the history (its last 50 are kept, newest first)
  const lastRun = (s: Schedule) => runs.find((r) => r.id === s.id && r.action === s.action);

  const byId = $derived(Object.fromEntries(instances.map((i) => [i.instance_id, i])));
  const configuredApps = $derived(appOrder.filter((a) => instances.some((i) => i.app === a)));

  function targetLabel(t: string): string {
    if (t === 'global') return 'All instances';
    if (t.startsWith('app:')) return `All ${appTitles[t.slice(4) as AppName] ?? t.slice(4)}`;
    const i = byId[t.slice(9)];
    return i ? `${appTitles[i.app]} · ${i.name}` : 'Deleted instance';
  }
  const dayLabel = (d: string[]) => (d.length === 0 || d.length === 7 ? 'Every day' : d.map(dayShort).join(', '));
  // SCHED-15: on the server's clock, so written from its UTC parts
  function nextLabel(s: Schedule): string {
    const at = info && nextRun(s, serverNow);
    if (!at) return '—';
    const ahead = Math.round((Date.UTC(at.getUTCFullYear(), at.getUTCMonth(), at.getUTCDate()) - Date.UTC(serverNow.getUTCFullYear(), serverNow.getUTCMonth(), serverNow.getUTCDate())) / 86_400_000);
    return `${ahead === 0 ? 'Today' : ahead === 1 ? 'Tomorrow' : at.toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short', timeZone: 'UTC' })} ${pad(s.hour)}:${pad(s.minute)}`;
  }
  const when = (iso: string) => new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'medium' });

  async function add(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    [errors, formError] = [{}, ''];
    try {
      const body = { hour, minute, days: picked, action, target: hasTarget(action) ? target : 'global' };
      await (editing ? put(`/api/schedules/${editing.id}`, body) : post('/api/schedules', body));
      toast(`${editing ? 'Saved' : 'Added'}: ${actionLabel(action)} at ${pad(hour)}:${pad(minute)}.`);
      closeAdd();
      await load();
    } catch (e) {
      if (e instanceof ApiError && Object.keys(e.fields).length > 0) errors = e.fields;
      else formError = message(e);
    } finally {
      busy = false;
    }
  }

  async function run(work: () => Promise<unknown>, done = '', undo?: () => unknown) {
    changing++;
    try {
      await work();
      if (done) toast(done, true, undo && { label: 'Undo', run: undo });
    } catch (e) {
      toast(message(e), false);
    }
    await load();
    changing--;
  }

  // SCHED-17
  let starting = $state('');
  async function runNow(s: Schedule) {
    starting = s.id;
    await run(async () => {
      const r = await post<Run>(`/api/schedules/${s.id}/run`);
      toast(r.message, r.status !== 'error');
    });
    starting = '';
  }
  const toggle = (s: Schedule) => run(() => put(`/api/schedules/${s.id}`, { enabled: !s.enabled }));
  let deleting = $state<Schedule | null>(null); // MOB-27: asked in the app's Modal (UI-06)
  function remove(e: SubmitEvent) {
    e.preventDefault();
    const s = deleting!;
    deleting = null;
    run(() => api('DELETE', `/api/schedules/${s.id}`), `Deleted: ${actionLabel(s.action)} at ${pad(s.hour)}:${pad(s.minute)}.`,
      () => run(() => post('/api/schedules', { hour: s.hour, minute: s.minute, days: s.days, action: s.action, target: s.target, enabled: s.enabled }))); // SCHED-15
  }
  const clearOverride = (c: Cap) => run(() => api('DELETE', `/api/instances/${c.instance_id}/cap-override`));
</script>

<div class="page-head">
  <h1>Scheduling</h1>
  {#if tab === 'schedules' && schedules}<button class="primary" onclick={openAdd}>Add a schedule</button>{/if}
</div>

{#snippet serverTime()}
  <p class="small muted" aria-live="off">
    {#if info}Server time <strong>{serverClock}</strong> ({dayShort(serverDay)}) · time zone {info.timezone}. Schedules use this time.{:else}Loading server time…{/if}
  </p>
{/snippet}

<Tabs {tabs} bind:active={tab} label="Scheduling" />

{#if loadError}
  <LoadError text={loadError} />
{:else if !schedules}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else if tab === 'schedules'}
  <div class="sched" role="tabpanel" id="panel-schedules" aria-labelledby="tab-schedules">
    <section class="card">
      {@render serverTime()}
      {#if schedules.length === 0}
        <p class="muted">No schedules yet. Use <strong>Add a schedule</strong>, e.g. "Disable hunting" at night and "Enable hunting" in the morning.</p>
      {:else}
        <div class="table-wrap">
          <table class="small stack">
            <thead><tr><th>Time</th><th>Days</th><th>Action</th><th>Applies to</th><th>Next run</th><th>Last run</th><th>On</th><th></th></tr></thead>
            <tbody>
              {#each schedules as s (s.id)}
                <tr class:off={!s.enabled}>
                  <td class="lead">{pad(s.hour)}:{pad(s.minute)}</td>
                  <td class="primary">{dayLabel(s.days)}</td>
                  <td>{actionLabel(s.action)}</td>
                  <td>{hasTarget(s.action) ? targetLabel(s.target) : isLimit(s.action) ? 'SABnzbd' : '—'}</td>
                  <td data-label="Next run">{nextLabel(s)}</td>
                  <td data-label="Last run">{#if lastRun(s)}{@const r = lastRun(s)!}{when(r.timestamp)} {@render result(r)}{:else}{s.last_fired_on ?? '—'}{/if}</td>
                  <td data-label="On"><label class="check"><input type="checkbox" checked={s.enabled} onchange={() => toggle(s)} aria-label="Schedule enabled" /></label></td>
                  <td class="row-acts"><button type="button" class="link" disabled={!!starting} onclick={() => runNow(s)} aria-label={`Run now: ${actionLabel(s.action)} at ${pad(s.hour)}:${pad(s.minute)}`}>{starting === s.id ? 'Running…' : 'Run now'}</button>
                    <button type="button" class="link" onclick={() => openEdit(s)} aria-label={`Edit ${actionLabel(s.action)} at ${pad(s.hour)}:${pad(s.minute)}`}>Edit</button>
                    <button type="button" class="link" onclick={() => openEdit(s, true)} aria-label={`Duplicate ${actionLabel(s.action)} at ${pad(s.hour)}:${pad(s.minute)}`}>Duplicate</button>
                    <button type="button" class="link danger" onclick={() => (deleting = s)}>Delete</button></td>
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
              {targetLabel(`instance:${c.instance_id}`)}: <strong><Count n={c.cap_override} /> (scheduled)</strong> · configured <Count n={c.hourly_cap} />
              <button type="button" class="link" onclick={() => clearOverride(c)}>Clear</button>
            </li>
          {/each}
        </ul>
      </section>
    {/if}
  </div>
{:else}
  <div class="sched" role="tabpanel" id="panel-history" aria-labelledby="tab-history">
    <section class="card">
      <div class="heading">
        <h2>Execution history</h2>
        <button type="button" class="link small" onclick={() => load()}>Refresh</button>
      </div>
      {#if runs.length === 0}
        <p class="muted">Nothing has run yet.</p>
      {:else}
        <div class="table-wrap">
          <table class="small stack">
            <thead><tr><th>When</th><th>Action</th><th>Applies to</th><th>Result</th><th>Details</th></tr></thead>
            <tbody>
              {#each runs as r, n (n)}
                <tr>
                  <td>{when(r.timestamp)}</td>
                  <td>{actionLabel(r.action)}</td>
                  <td>{hasTarget(r.action) ? targetLabel(r.target) : isLimit(r.action) ? 'SABnzbd' : '—'}</td>
                  <td>{@render result(r)}</td>
                  <td class="full">{r.message}</td>
                </tr>
              {/each}
            </tbody>
          </table>
        </div>
      {/if}
    </section>
  </div>
{/if}

{#snippet result(r: Run)}
  <span class="badge" class:good={r.status === 'success'} class:bad={r.status === 'error'} class:muted={r.status === 'skipped' || r.status === 'info'} title={r.message}>{r.status === 'error' ? 'failed' : r.status}</span>
{/snippet}

<Modal bind:open={adding} title={formTitle}>
  <form onsubmit={add}>
    {@render serverTime()}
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
          {#each groups as [name, list] (name)}
            <optgroup label={name}>{#each list as [value, label] (value)}<option {value}>{label}</option>{/each}</optgroup>
          {/each}
          {#if other}<option value={other}>{actionLabel(other)}</option>{/if}
        </select>
      </label>
      {#if hasTarget(action)}<label>Applies to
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
          {#if from && targetLabel(from.target) === 'Deleted instance'}<option value={from.target}>Deleted instance</option>{/if}
        </select>
      </label>{/if}
    </div>
    {#if action === 'backup'}
      <p class="muted small">Saved in the <code>backups</code> folder of RnHuntarr's config folder; the last 7 are kept. Keep them private: they hold the API keys and passwords of your apps.</p>
    {:else if isLimit(action)}
      <p class="muted small">For every SABnzbd that is on. It stays until another schedule, or you on Home, change it, or SABnzbd restarts.</p>
    {:else if action.startsWith('encode-')}
      <p class="muted small">{action === 'encode-pause' ? 'What is being encoded then is finished, and the rest of the queue waits.' : 'The queue goes on.'} It is the same as the button on <a href="/jobs">Jobs</a>, so removing subtitles and audio waits too.</p>
    {/if}
    <fieldset class="days">
      <legend>Days <span class="muted">(none = every day)</span></legend>
      {#each days as d (d)}
        <label class="check"><input type="checkbox" value={d} bind:group={picked} /> {dayShort(d)}</label>
      {/each}
    </fieldset>
    {#each Object.entries(errors) as [field, list] (field)}<p class="error small">{fieldNames[field] ?? field}: {list[0]}</p>{/each}
    {#if formError}<p class="error small" role="alert">{formError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={closeAdd}>Cancel</button>
      <button class="primary" disabled={busy}>{editing ? 'Save' : 'Add'}</button>
    </div>
  </form>
</Modal>

<Modal bind:open={() => deleting !== null, (v) => { if (!v) deleting = null; }} title="Delete schedule">
  <form onsubmit={remove}>
    <p>Delete the schedule "{deleting && `${actionLabel(deleting.action)} at ${pad(deleting.hour)}:${pad(deleting.minute)}`}"?</p>
    <div class="actions">
      <button type="button" onclick={() => (deleting = null)}>Cancel</button>
      <button class="danger">Delete</button>
    </div>
  </form>
</Modal>

<style>
  .sched { display: grid; gap: 1rem; max-width: 60rem; }
  .row { display: flex; flex-wrap: wrap; gap: 1rem; }
  .time { display: flex; align-items: center; gap: 0.3rem; }
  .days { display: flex; flex-wrap: wrap; gap: 0.75rem; border: none; padding: 0; margin: 0; }
  /* A field caption, not a section: styled like a label. */
  .days legend { margin-bottom: 0.1rem; font-size: 0.85rem; font-weight: 500; letter-spacing: normal; text-transform: none; }
  .row-acts { white-space: nowrap; }
  .heading { display: flex; align-items: center; gap: 0.75rem; }
  td.full { overflow-wrap: anywhere; } /* a backup's path */
  tr.off td { opacity: 0.55; }
  .overrides { margin: 0; padding-left: 1.1rem; display: grid; gap: 0.3rem; }
</style>
