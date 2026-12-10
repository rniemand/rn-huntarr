<script lang="ts">
  import { onDestroy } from 'svelte';
  import { api, get, post, message } from '../lib/api';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import type { SabInstance } from '../lib/sabnzbd';
  import SabnzbdQueue from '../components/SabnzbdQueue.svelte';
  import IconButton from '../components/IconButton.svelte';
  import Tabs from '../components/Tabs.svelte';
  import AppHistory from '../components/AppHistory.svelte';
  import ArrLogs from '../components/ArrLogs.svelte';
  import ArrUpgrades from '../components/ArrUpgrades.svelte';
  import * as icons from '../lib/icons';
  import { tip } from '../lib/tooltip';

  // STAT-03/04, CAP-04, RESET-02, SCHED-05: one card per app, one row per instance; refreshed every 30 s.
  interface Counts { hunted: number; upgraded: number }
  interface Stats { apps: Record<AppName, Counts & { instances: Record<string, Counts> }> }
  // STAT-05: live library counts per instance (null where the *arr version has no endpoint for one).
  interface LibCounts { missing: number | null; cutoff_unmet: number | null; upcoming: number | null; upcoming_days: number; queue: number }
  interface LibStats { instance_id: string; counts: LibCounts | null }
  const units: Record<AppName, string> = { sonarr: 'episodes', radarr: 'films', lidarr: 'albums' };
  interface Cap {
    instance_id: string; commands_this_hour: number; items_this_hour: number; limit: number; hourly_cap: number; cap_override: number | null;
    upgrade_commands_this_hour: number; upgrade_items_this_hour: number;
  }

  const appOrder: AppName[] = ['sonarr', 'radarr', 'lidarr'];
  let statuses = $state<InstanceStatus[] | null>(null);
  let stats = $state<Stats | null>(null);
  let caps = $state<Record<string, Cap>>({});
  let error = $state('');
  let note = $state('');
  let sabPrimary = $state<SabInstance | null>(null); // SAB-06
  let library = $state<Record<string, LibCounts | null>>({});
  // STAT-06: each app card has an Overview tab (the instance rows) and a lazily loaded History tab.
  const cardTabs = [['overview', 'Overview'], ['history', 'History'], ['upgrades', 'Upgrades'], ['logs', 'Logs']] as const; // ALOG-02, UPG-01
  let cardTab = $state<Record<AppName, (typeof cardTabs)[number][0]>>({ sonarr: 'overview', radarr: 'overview', lidarr: 'overview' });

  // Separate from load(): every instance is asked four questions, so this runs half as often.
  function loadLibrary() {
    get<LibStats[]>('/api/library-stats')
      .then((list) => (library = Object.fromEntries(list.map((x) => [x.instance_id, x.counts]))))
      .catch(() => {}); // the rows show connection problems already
  }

  function loadSab() {
    get<SabInstance[]>('/api/sabnzbd/instances')
      .then((list) => (sabPrimary = list.find((i) => i.primary) ?? null))
      .catch(() => {}); // the queue card shows its own errors; a failed list just leaves it as it was
  }

  async function load() {
    try {
      const [s, st, c] = await Promise.all([
        get<InstanceStatus[]>('/api/status'),
        get<Stats>('/api/stats'),
        get<Cap[]>('/api/hourly-caps'),
      ]);
      [statuses, stats, caps] = [s, st, Object.fromEntries(c.map((x) => [x.instance_id, x]))];
      error = '';
    } catch (e) {
      error = message(e);
    }
  }

  load();
  loadSab();
  loadLibrary();
  const libraryTimer = setInterval(loadLibrary, 60_000);
  const timer = setInterval(() => {
    load();
    loadSab();
  }, 30_000);
  onDestroy(() => {
    clearInterval(timer);
    clearInterval(libraryTimer);
  });

  const count = (n: number | null) => (n === null ? '—' : n.toLocaleString());

  async function act(action: () => Promise<unknown>, done: string) {
    note = '';
    try {
      await action();
      note = done;
    } catch (e) {
      note = message(e);
    }
    await load();
    setTimeout(load, 3000); // a started cycle usually finishes within seconds
  }

  const runInstance = (i: InstanceStatus) => act(() => post(`/api/run-now/instance/${i.instance_id}`), `Started a cycle for ${i.name}.`);
  const runApp = (app: AppName) => act(() => post(`/api/run-now/${app}`), `Started a cycle for every enabled ${appTitles[app]} instance.`);
  const pause = (i: InstanceStatus) => act(() => post(`/api/instances/${i.instance_id}/pause`), `Paused ${i.name}.`);
  const clearOverride = (i: InstanceStatus) =>
    act(() => api('DELETE', `/api/instances/${i.instance_id}/cap-override`), `${i.name} is back to its configured API limit.`);
  // IMPORT-02
  const importNow = (i: InstanceStatus) =>
    act(() => post(`/api/instances/${i.instance_id}/import`), `${i.name} is importing from ${i.import_path}.`);
  const resume = (i: InstanceStatus) => act(() => post(`/api/instances/${i.instance_id}/resume`), `Resumed ${i.name}.`);

  function resetStats(app?: AppName) {
    const what = app ? `${appTitles[app]} counters` : 'all counters';
    if (!confirm(`Reset ${what} to zero? This cannot be undone.`)) return;
    act(() => post('/api/stats/reset', app ? { app } : {}), `Reset ${what}.`);
  }

  function connection(i: InstanceStatus): [string, string] {
    if (!i.enabled) return ['Disabled', 'muted'];
    if (i.paused) return ['Paused', 'warn'];
    if (i.online === false) return ['Offline', 'bad'];
    if (i.online) return ['Online', 'good'];
    return ['Not checked yet', 'muted'];
  }

  function loop(i: InstanceStatus): string {
    if (!i.enabled || i.paused) return '';
    if (i.state === 'running') return 'hunting now';
    if (i.state === 'sleeping' && i.next_cycle_at) return `next cycle ${time(i.next_cycle_at)}`;
    return i.state;
  }

  function time(iso: string): string {
    return new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  }

  const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? '' : 's'}`;

  /** CAP-06: the hour's searches split by operation, each a share of the bar with its own tooltip. */
  function segments(cap: Cap) {
    const pct = (n: number) => (cap.limit > 0 ? Math.min(100, (100 * n) / cap.limit) : 0);
    const missing = cap.commands_this_hour - cap.upgrade_commands_this_hour;
    const missingItems = cap.items_this_hour - cap.upgrade_items_this_hour;
    const left = Math.max(0, cap.limit - cap.commands_this_hour);
    return [
      { kind: 'missing', count: missing, width: pct(missing),
        tip: `Missing: ${plural(missing, 'search')} for ${plural(missingItems, 'item')} this hour` },
      { kind: 'upgrade', count: cap.upgrade_commands_this_hour, width: Math.min(pct(cap.upgrade_commands_this_hour), 100 - pct(missing)),
        tip: `Upgrades: ${plural(cap.upgrade_commands_this_hour, 'search')} for ${plural(cap.upgrade_items_this_hour, 'item')} this hour` },
      { kind: 'left', count: left, width: 100 - pct(cap.commands_this_hour),
        tip: left > 0 ? `${plural(left, 'search')} left this hour` : '' },
    ].filter((s) => s.count > 0 && s.width > 0);
  }

  const byApp = $derived(Object.fromEntries(appOrder.map((a) => [a, (statuses ?? []).filter((s) => s.app === a)])) as Record<AppName, InstanceStatus[]>);
</script>

<div class="page-head">
  <h1>Home</h1>
  <button class="link small" onclick={() => resetStats()}>Reset all counters</button>
</div>
{#if note}<p class="small" role="status">{note}</p>{/if}

{#if sabPrimary}
  {#key sabPrimary.id}<SabnzbdQueue instance={sabPrimary} />{/key}
{/if}

{#if error}
  <p class="error">{error}</p>
{:else if statuses === null || stats === null}
  <p class="muted">Loading…</p>
{:else}
  <div class="apps">
    {#each appOrder as app (app)}
      {@const rows = byApp[app]}
      {@const totals = stats.apps[app]}
      <!-- With one instance its name, status and counts are the card's own, so they move into the header once. -->
      {@const solo = rows.length === 1 ? rows[0] : null}
      <section class="card app-card" class:unconfigured={rows.length === 0}>
        <header>
          {#if solo}
            {@const [label, tone] = connection(solo)}
            <h2><a href={`/apps/${app}`}>{appTitles[app]}</a></h2>
            {#if solo.name !== appTitles[app]}<span class="muted">{solo.name}</span>{/if}
            <span class="badge {tone}">{label}</span>
            {#if loop(solo)}<span class="muted small">{loop(solo)}</span>{/if}
            <span class="muted small" aria-hidden="true">·</span>
          {:else}
            <h2>{appTitles[app]}</h2>
          {/if}
          {#if rows.length}
            <span class="muted small">{totals.hunted} hunted · {totals.upgraded} upgraded</span>
            <span class="spacer"></span>
            <div class="icon-row">
              <IconButton icon={icons.runNow} label={`Run a cycle now for every enabled ${appTitles[app]} instance`}
                onclick={() => runApp(app)} disabled={!rows.some((r) => r.enabled && !r.paused)} />
              <IconButton icon={icons.reset} label={`Reset ${appTitles[app]} counters`} onclick={() => resetStats(app)} />
            </div>
          {/if}
        </header>

        {#if rows.length === 0}
          <p class="muted small">Not configured. <a href={`/apps/${app}`}>Add an instance</a></p>
        {:else}
          <Tabs tabs={cardTabs} bind:active={cardTab[app]} label={`${appTitles[app]} card`} prefix={`${app}-`} />
          <div role="tabpanel" id={`${app}-panel-overview`} aria-labelledby={`${app}-tab-overview`} hidden={cardTab[app] !== 'overview'}>
          {#each rows as i (i.instance_id)}
            {@const [label, tone] = connection(i)}
            {@const cap = caps[i.instance_id]}
            {@const counts = totals.instances[i.instance_id] ?? { hunted: 0, upgraded: 0 }}
            <div class="instance-row" class:solo>
              {#if !solo}
                <div class="who">
                  <a href={`/apps/${app}`}><strong>{i.name}</strong></a>
                  <span class="badge {tone}">{label}</span>
                  <span class="muted small">{loop(i)}</span>
                </div>
                <div class="numbers small">
                  <span title="Items searched for missing (STAT-01)">{counts.hunted} hunted</span>
                  <span title="Items searched for upgrades">{counts.upgraded} upgraded</span>
                </div>
              {/if}
              {#if cap}
                <div class="cap small">
                  <span class:error={cap.commands_this_hour >= cap.limit}>
                    {cap.commands_this_hour} / {cap.limit} searches this hour
                    {#if cap.cap_override !== null}
                      <span class="badge warn" title="Set by a schedule (SCHED-02)">{cap.cap_override} (scheduled) · configured {cap.hourly_cap}</span>
                      <IconButton icon={icons.clear} label="Clear the scheduled limit" onclick={() => clearOverride(i)} />
                    {/if}
                  </span>
                  <div class="bar split" role="meter" aria-label="Searches this hour" aria-valuemin="0"
                    aria-valuemax={cap.limit} aria-valuenow={cap.commands_this_hour}
                    aria-valuetext={`${cap.commands_this_hour - cap.upgrade_commands_this_hour} missing and ${cap.upgrade_commands_this_hour} upgrade searches of ${cap.limit}`}>
                    {#each segments(cap) as seg (seg.kind)}
                      <span class={seg.kind} style:width={`${seg.width}%`} use:tip={seg.tip}></span>
                    {/each}
                  </div>
                </div>
              {/if}
              <div class="row-actions">
                {#if i.api_url}<IconButton icon={icons.open} label={`Open ${i.name} in a new tab`} href={i.api_url} />{/if}
                <IconButton icon={icons.runNow} label={`Run a cycle for ${i.name} now`} onclick={() => runInstance(i)}
                  disabled={!i.enabled || i.paused || i.state === 'running'} />
                {#if i.import_path}
                  <IconButton icon={icons.importFolder} label={`Trigger automatic import of ${i.import_path}`} onclick={() => importNow(i)} />
                {/if}
                {#if i.paused}
                  <IconButton icon={icons.play} tone="primary" label={`Resume hunting for ${i.name}`} onclick={() => resume(i)} />
                {:else}
                  <IconButton icon={icons.pause} label={`Pause hunting for ${i.name}`} onclick={() => pause(i)} disabled={!i.enabled} />
                {/if}
              </div>
              {#if i.last_result}<p class="last muted small">Last: {i.last_result}</p>{/if}
              {#if library[i.instance_id]}
                {@const lib = library[i.instance_id]!}
                <dl class="card-stats" aria-label={`${i.name} library`}>
                  <div title={`Monitored ${units[app]} not downloaded yet`}><dt>Missing</dt><dd>{count(lib.missing)}</dd></div>
                  <div title={`Monitored ${units[app]} below the quality cutoff, queued for upgrade searches (see the Upgrades tab)`}><dt>Upgrades</dt><dd>{count(lib.cutoff_unmet)}</dd></div>
                  <div title={`Monitored ${units[app]} releasing in the next ${lib.upcoming_days} days`}><dt>Next {lib.upcoming_days} days</dt><dd>{count(lib.upcoming)}</dd></div>
                  <div title="Items in the download queue"><dt>Queued</dt><dd>{count(lib.queue)}</dd></div>
                </dl>
              {/if}
            </div>
          {/each}
          </div>
          {#if cardTab[app] === 'history'}
            <div role="tabpanel" id={`${app}-panel-history`} aria-labelledby={`${app}-tab-history`}><AppHistory {app} /></div>
          {:else if cardTab[app] === 'upgrades'}
            <div role="tabpanel" id={`${app}-panel-upgrades`} aria-labelledby={`${app}-tab-upgrades`}><ArrUpgrades {app} instances={rows} /></div>
          {:else if cardTab[app] === 'logs'}
            <div role="tabpanel" id={`${app}-panel-logs`} aria-labelledby={`${app}-tab-logs`}><ArrLogs {app} instances={rows} /></div>
          {/if}
        {/if}
      </section>
    {/each}
  </div>
{/if}
