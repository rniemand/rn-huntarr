<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { api, get, post, message } from '../lib/api';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import type { SabInstance } from '../lib/sabnzbd';
  import SabnzbdQueue from '../components/SabnzbdQueue.svelte';
  import IconButton from '../components/IconButton.svelte';
  import Tabs from '../components/Tabs.svelte';
  import Modal from '../components/Modal.svelte';
  import AppHistory from '../components/AppHistory.svelte';
  import ArrLogs from '../components/ArrLogs.svelte';
  import ArrWanted from '../components/ArrWanted.svelte';
  import MediaDiscover from '../components/MediaDiscover.svelte';
  import LidarrDiscover from '../components/LidarrDiscover.svelte';
  import ArrQueue from '../components/ArrQueue.svelte';
  import ProwlarrSearch from '../components/ProwlarrSearch.svelte';
  import * as icons from '../lib/icons';
  import { tip } from '../lib/tooltip';
  import HealthBadge from '../components/HealthBadge.svelte';
  import { onlineOf, PROWLARR_ID } from '../lib/health.svelte';
  import { poller, onscreen, scrollFade } from '../lib/poll';
  import { every } from '../lib/refresh.svelte';

  // STAT-03/04, CAP-04, RESET-02, SCHED-05: one card per app, one row per instance; refreshed every 30 s.
  interface Counts { hunted: number; upgraded: number }
  interface Stats { apps: Record<AppName, Counts & { instances: Record<string, Counts> }> }
  // STAT-05: live library counts per instance (null where the *arr version has no endpoint for one).
  interface LibCounts { missing: number | null; cutoff_unmet: number | null; upcoming: number | null; upcoming_days: number; queue: number }
  interface LibStats { instance_id: string; counts: LibCounts | null }
  const units: Record<AppName, string> = { sonarr: 'episodes', radarr: 'films', lidarr: 'albums' };
  const libraryItems: Record<AppName, string> = { sonarr: 'shows', radarr: 'movies', lidarr: 'artists' }; // LIB-02/04/06
  interface Cap {
    instance_id: string; commands_this_hour: number; items_this_hour: number; limit: number; hourly_cap: number; cap_override: number | null;
    upgrade_commands_this_hour: number; upgrade_items_this_hour: number;
  }

  const appOrder: AppName[] = ['sonarr', 'radarr', 'lidarr'];

  // The cards' order, kept in this browser; cards added later go at the end.
  type Card = AppName | 'profilarr' | 'prowlarr';
  const cards: Card[] = [...appOrder, 'profilarr', 'prowlarr'];
  const cardTitles: Record<Card, string> = { ...appTitles, profilarr: 'Profilarr', prowlarr: 'Prowlarr' };
  const orderKey = 'rn-huntarr.home.card-order';
  function savedOrder(): Card[] {
    let saved: unknown = [];
    try { saved = JSON.parse(localStorage.getItem(orderKey) ?? '[]'); } catch { /* corrupt: use the default */ }
    const known = (Array.isArray(saved) ? saved : []).filter((c): c is Card => cards.includes(c));
    return [...new Set([...known, ...cards])];
  }
  let order = $state(savedOrder());
  // Profilarr and Prowlarr show only once configured, so moves skip over their hidden cards.
  const visible = $derived(order.filter((c) => (c === 'profilarr' ? profilarr?.configured : c === 'prowlarr' ? prowlarr?.configured : true)));
  function move(card: Card, by: -1 | 1) {
    const other = visible[visible.indexOf(card) + by];
    if (!other) return;
    const [a, b] = [order.indexOf(card), order.indexOf(other)];
    [order[a], order[b]] = [order[b], order[a]];
    localStorage.setItem(orderKey, JSON.stringify(order));
  }
  // Collapsed cards keep only their header, open-in-new-tab, the release calendar and pause; kept in this browser.
  const collapsedKey = 'rn-huntarr.home.collapsed';
  let collapsed = $state<Partial<Record<Card, true>>>((() => {
    try { return JSON.parse(localStorage.getItem(collapsedKey) ?? '{}') ?? {}; } catch { return {}; }
  })());
  function toggleCollapsed(card: Card) {
    if (collapsed[card]) delete collapsed[card];
    else collapsed[card] = true;
    localStorage.setItem(collapsedKey, JSON.stringify(collapsed));
  }

  const sabCollapsedKey = 'rn-huntarr.home.sab-collapsed';
  let sabCollapsed = $state(localStorage.getItem(sabCollapsedKey) === 'true');
  $effect(() => localStorage.setItem(sabCollapsedKey, String(sabCollapsed)));

  const allCollapsed = $derived.by(() => visible.every((c) => collapsed[c]) && (!sabPrimary || sabCollapsed)); // .by: sabPrimary is declared further down
  function setAllCollapsed(on: boolean) {
    collapsed = on ? Object.fromEntries(cards.map((c) => [c, true])) : {};
    localStorage.setItem(collapsedKey, JSON.stringify(collapsed));
    sabCollapsed = on;
  }

  function resetOrder() {
    order = [...cards];
    localStorage.removeItem(orderKey);
  }
  let statuses = $state<InstanceStatus[] | null>(null);
  let stats = $state<Stats | null>(null);
  let caps = $state<Record<string, Cap>>({});
  let error = $state('');
  let note = $state('');
  let sabPrimary = $state<SabInstance | null>(null); // SAB-06
  interface ProfilarrStatus {
    configured: boolean; online: boolean; error: string | null; version: string | null; api_url: string | null;
    // Profilarr's API gives quality profile counts only, not names.
    databases: { name: string; enabled: boolean; quality_profiles: number }[] | null;
    arrs: {
      name: string; type: string; enabled: boolean; quality_profiles: number; sync_status: string; quality_profiles_synced_at: string | null;
      delay_profiles: { configured: boolean; status: string; last_synced_at: string | null };
      media_management: { configured: boolean; status: string; last_synced_at: string | null };
    }[] | null;
  }
  let profilarr = $state<ProfilarrStatus | null>(null);
  let prowlarr = $state<{
    configured: boolean; online: boolean; error: string | null; version: string | null; api_url: string | null;
    indexers: number | null; enabled_indexers: number | null;
  } | null>(null);
  type SyncedArr = NonNullable<ProfilarrStatus['arrs']>[number];
  const syncTones: Record<string, string> = { idle: 'good', pending: 'warn', in_progress: 'warn', failed: 'bad' };
  const syncRank = ['idle', 'pending', 'in_progress', 'failed'];
  /** The worst sync state among the sections Profilarr manages for this app (as on the Profilarr page); null if none. */
  function arrSync(a: SyncedArr): string | null {
    const states = [
      ...(a.quality_profiles > 0 ? [a.sync_status] : []),
      ...[a.delay_profiles, a.media_management].filter((x) => x.configured).map((x) => x.status),
    ];
    return states.length ? states.reduce((w, x) => (syncRank.indexOf(x) > syncRank.indexOf(w) ? x : w)) : null;
  }
  /** The latest sync among the sections Profilarr manages for this app; null if it never synced. */
  function lastSync(a: SyncedArr): string | null {
    const times = [
      ...(a.quality_profiles > 0 ? [a.quality_profiles_synced_at] : []),
      ...[a.delay_profiles, a.media_management].filter((x) => x.configured).map((x) => x.last_synced_at),
    ].filter((t): t is string => !!t);
    return times.length ? times.reduce((l, t) => (Date.parse(t) > Date.parse(l) ? t : l)) : null;
  }
  // Today's syncs show the time only, older ones the date too.
  const syncedAt = (iso: string) =>
    new Date(iso).toDateString() === new Date().toDateString() ? time(iso) : new Date(iso).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' });
  let library = $state<Record<string, LibCounts | null>>({});
  // STAT-06: each app card has an Overview tab (the instance rows) and a lazily loaded History tab.
  const cardTabs = [['overview', 'Overview'], ['history', 'History'], ['missing', 'Missing'], ['upgrades', 'Upgrades'], ['discover', 'Discover'],
    ['logs', 'Logs']] as const; // ALOG-02, MISS-01, UPG-01, DISC-01
  type CardTab = (typeof cardTabs)[number][0];
  // Discover: Radarr, Sonarr (SDISC-01) and Lidarr (LDISC-01)
  const tabsFor = (a: AppName) => (a === 'radarr' || a === 'sonarr' || a === 'lidarr' ? cardTabs : cardTabs.filter(([t]) => t !== 'discover'));
  // Each card's open tab, kept in this browser; an unknown saved tab falls back to Overview.
  const cardTabKey = 'rn-huntarr.home.card-tabs';
  let cardTab = $state<Record<AppName, CardTab>>((() => {
    let saved: Record<string, unknown> = {};
    try { saved = JSON.parse(localStorage.getItem(cardTabKey) ?? '{}') ?? {}; } catch { /* corrupt: use the defaults */ }
    const pick = (a: AppName): CardTab => tabsFor(a).find(([t]) => t === saved[a])?.[0] ?? 'overview';
    return { sonarr: pick('sonarr'), radarr: pick('radarr'), lidarr: pick('lidarr') };
  })());
  $effect(() => localStorage.setItem(cardTabKey, JSON.stringify(cardTab)));

  // Separate from load(): every instance is asked four questions, so it has its own (longer) interval.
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

  const loadProfilarr = () => get<ProfilarrStatus>('/api/profilarr/status').then((s) => (profilarr = s)).catch(() => {});
  const loadProwlarr = () => get<typeof prowlarr>('/api/prowlarr/status').then((s) => (prowlarr = s)).catch(() => {});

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

  // Polled only while the browser tab is visible and the cards that use the data are on screen (or always, for the
  // SABnzbd list, which only says which instance the SABnzbd card shows; that card polls its own data).
  const polls = {
    // REFRESH-01: one call covers every *arr, so the shortest of their intervals.
    arr: poller(load, every('sonarr_status_refresh', 'radarr_status_refresh', 'lidarr_status_refresh')),
    library: poller(loadLibrary, every('sonarr_stats_refresh', 'radarr_stats_refresh', 'lidarr_stats_refresh')),
    sab: poller(loadSab, 30_000),
    profilarr: poller(loadProfilarr, every('profilarr_status_refresh')),
    prowlarr: poller(loadProwlarr, every('prowlarr_status_refresh')),
  };
  for (const p of Object.values(polls)) p.run(); // the first load, which also tells which cards there are
  let pageVisible = $state(!document.hidden);
  const onVisibility = () => (pageVisible = !document.hidden);
  document.addEventListener('visibilitychange', onVisibility);
  onDestroy(() => document.removeEventListener('visibilitychange', onVisibility));
  let seen = $state<Partial<Record<Card, boolean>>>({}); // cards on screen
  const arrSeen = $derived(appOrder.some((a) => seen[a]));
  function pollWhile(on: () => boolean, ...which: (keyof typeof polls)[]) {
    $effect(() => {
      if (!pageVisible || !on()) return;
      const stops = untrack(() => which.map((w) => polls[w].start()));
      return () => stops.forEach((stop) => stop());
    });
  }
  pollWhile(() => arrSeen || statuses === null || error !== '', 'arr', 'library'); // and until the cards show, so a failed first load retries
  pollWhile(() => true, 'sab');
  pollWhile(() => !!seen.profilarr, 'profilarr');
  pollWhile(() => !!seen.prowlarr, 'prowlarr');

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

  let starting = $state<Record<string, boolean>>({});
  async function runInstance(i: InstanceStatus) {
    starting[i.instance_id] = true;
    await act(() => post(`/api/run-now/instance/${i.instance_id}`), `Started a cycle for ${i.name}.`);
    delete starting[i.instance_id];
  }
  const pause = (i: InstanceStatus) => act(() => post(`/api/instances/${i.instance_id}/pause`), `Paused ${i.name}.`);
  const clearOverride = (i: InstanceStatus) =>
    act(() => api('DELETE', `/api/instances/${i.instance_id}/cap-override`), `${i.name} is back to its configured API limit.`);
  // IMPORT-02
  const importNow = (i: InstanceStatus) =>
    act(() => post(`/api/instances/${i.instance_id}/import`), `${i.name} is importing from ${i.import_path}.`);
  const resume = (i: InstanceStatus) => act(() => post(`/api/instances/${i.instance_id}/resume`), `Resumed ${i.name}.`);

  // MOB-27: asked in the app's Modal (UI-06); { i } is one instance, {} is all.
  let resetting = $state<{ i?: InstanceStatus } | null>(null);
  const resetWhat = $derived(resetting?.i ? `${resetting.i.name} counters` : 'all counters');

  function resetStats(e: SubmitEvent) {
    e.preventDefault();
    const i = resetting?.i, what = resetWhat;
    resetting = null;
    act(() => post('/api/stats/reset', i ? { instance_id: i.instance_id } : {}), `Reset ${what}.`);
  }

  function connection(i: InstanceStatus): [string, string] {
    if (!i.enabled) return ['Disabled', 'muted'];
    if (i.paused) return ['Paused', 'warn'];
    const online = onlineOf(i.instance_id, i.online, i.last_cycle_at); // HEALTH-08
    if (online === false) return ['Offline', 'bad'];
    if (online) return ['Online', 'good'];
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

  function splitCaption(cap: Cap) {
    const upgrades = cap.upgrade_commands_this_hour;
    return `${cap.commands_this_hour - upgrades} missing · ${upgrades} ${upgrades === 1 ? 'upgrade' : 'upgrades'} · ${Math.max(0, cap.limit - cap.commands_this_hour)} left`;
  }

  const byApp = $derived(Object.fromEntries(appOrder.map((a) => [a, (statuses ?? []).filter((s) => s.app === a)])) as Record<AppName, InstanceStatus[]>);
</script>

<div class="page-head">
  <h1>Home</h1>
  <div class="tools">
    <button class="link small" onclick={() => setAllCollapsed(!allCollapsed)}>{allCollapsed ? 'Expand all' : 'Collapse all'}</button>
    {#if order.some((c, n) => c !== cards[n])}<button class="link small" onclick={resetOrder}>Reset card order</button>{/if}
    <button class="link small" onclick={() => (resetting = {})}>Reset all counters</button>
  </div>
</div>
{#if note}<p class="small" role="status">{note}</p>{/if}

{#if sabPrimary}
  {#key sabPrimary.id}<SabnzbdQueue instance={sabPrimary} bind:collapsed={sabCollapsed} />{/key}
{/if}

{#if error}
  <p class="error">{error}</p>
{:else if statuses === null || stats === null}
  <p class="muted">Loading…</p>
{:else}
  <div class="apps">
    {#each order as card (card)}
    {#if card === 'profilarr'}
    {#if profilarr?.configured}
      <section class="card app-card" use:onscreen={(on) => (seen.profilarr = on)}>
        <header>
          <h2><a href="/apps/profilarr">Profilarr</a></h2>
          {#if profilarr.online}
            <span class="badge good">Online</span>
            {#if profilarr.version}<span class="muted small">v{profilarr.version}</span>{/if}
          {:else}
            <span class="badge bad" title={profilarr.error ?? ''}>Offline</span>
          {/if}
          <span class="spacer"></span>
          <div class="icon-row" use:scrollFade>
            {#if profilarr.api_url}<IconButton icon={icons.open} label="Open Profilarr in a new tab" href={profilarr.api_url} />{/if}
            {@render mover('profilarr')}
          </div>
        </header>
        {#if !collapsed.profilarr}
        {#if profilarr.error}<p class="last muted small">{profilarr.error}</p>{/if}
        {#if profilarr.databases?.length || profilarr.arrs?.length}
          <dl class="card-stats card-foot" aria-label="Profilarr quality profiles">
            {#each profilarr.databases ?? [] as d (d.name)}
              <div title={`Quality profiles in the ${d.name} database${d.enabled ? '' : ' (disabled)'}`}><dt>{d.name}</dt><dd>{count(d.quality_profiles)}</dd></div>
            {/each}
            {#each profilarr.arrs ?? [] as a (a.name)}
              {@const sync = arrSync(a)}
              {@const synced = lastSync(a)}
              <div title={`Quality profiles synced to ${a.name}${sync ? ` (sync ${sync.replace('_', ' ')})` : ''}${a.enabled ? '' : ', disabled'}`}>
                <dt>{a.name}</dt>
                <dd>{count(a.quality_profiles)}{#if sync} <span class="badge {syncTones[sync] ?? 'muted'}">{sync.replace('_', ' ')}</span>{/if}</dd>
                {#if sync}
                  <dd class="sub muted" title={synced ? new Date(synced).toLocaleString() : ''}>{synced ? `synced ${syncedAt(synced)}` : 'never synced'}</dd>
                {/if}
              </div>
            {/each}
          </dl>
        {/if}
        {/if}
      </section>
    {/if}
    {:else if card === 'prowlarr'}
    {#if prowlarr?.configured}
      <section class="card app-card" use:onscreen={(on) => (seen.prowlarr = on)}>
        <header>
          <h2><a href="/apps/prowlarr">Prowlarr</a></h2>
          {#if prowlarr.online}
            <span class="badge good">Online</span>
            {#if prowlarr.version}<span class="muted small">v{prowlarr.version}</span>{/if}
            <HealthBadge id={PROWLARR_ID} />
          {:else}
            <span class="badge bad" title={prowlarr.error ?? ''}>Offline</span>
          {/if}
          <span class="spacer"></span>
          <div class="icon-row" use:scrollFade>
            {#if prowlarr.api_url}<IconButton icon={icons.open} label="Open Prowlarr in a new tab" href={prowlarr.api_url} />{/if}
            {@render mover('prowlarr')}
          </div>
        </header>
        {#if !collapsed.prowlarr}
        {#if prowlarr.error}<p class="last muted small">{prowlarr.error}</p>{/if}
        <!-- PSRCH-01: needs a SABnzbd to send to; not tied to online, so a brief outage on refresh keeps the results -->
        {#if sabPrimary}
          {#key sabPrimary.id}<ProwlarrSearch sab={sabPrimary} />{/key}
        {/if}
        {#if prowlarr.indexers !== null && prowlarr.enabled_indexers !== null}
          <dl class="card-stats card-foot" aria-label="Prowlarr indexers">
            <div title="Indexers set up in Prowlarr"><dt>Indexers</dt><dd>{count(prowlarr.indexers)}</dd></div>
            <div title="Indexers Prowlarr searches"><dt>Enabled</dt><dd>{count(prowlarr.enabled_indexers)}</dd></div>
            <div title="Indexers turned off in Prowlarr"><dt>Disabled</dt><dd>{count(prowlarr.indexers - prowlarr.enabled_indexers)}</dd></div>
          </dl>
        {/if}
        {/if}
      </section>
    {/if}
    {:else}
      {@const app = card}
      {@const rows = byApp[app]}
      <!-- HOME-01: each card shows only the app's primary instance (the first one if none is marked yet). -->
      {@const i = rows.find((r) => r.primary) ?? rows[0]}
      <section class="card app-card" class:unconfigured={!i} use:onscreen={(on) => (seen[app] = on)}>
        <header>
          {#if i}
            {@const [label, tone] = connection(i)}
            {@const counts = stats.apps[app].instances[i.instance_id] ?? { hunted: 0, upgraded: 0 }}
            <h2><a href={`/apps/${app}`}>{appTitles[app]}</a></h2>
            {#if i.name !== appTitles[app]}<span class="muted">{i.name}</span>{/if}
            <span class="badge {tone}">{label}</span>
            <HealthBadge id={i.instance_id} />
            {#if loop(i)}<span class="muted small">{loop(i)}</span>{/if}
            <span class="muted small sep" aria-hidden="true">·</span>
            <span class="muted small counts">{counts.hunted} hunted · {counts.upgraded} upgraded
            <!-- inside .counts, so on a phone it stays on the counts' line (MOB-24 puts that line on its own) -->
            {#if collapsed[app] && library[i.instance_id]}
              <!-- collapsed: the tabs' counts are hidden, so the header shows what's wanted (as the *arrs' Wanted: missing + cutoff unmet) -->
              {@const lib = library[i.instance_id]!}
              {@const wanted = lib.missing === null && lib.cutoff_unmet === null ? null : (lib.missing ?? 0) + (lib.cutoff_unmet ?? 0)}
              <span class="badge {wanted ? 'warn' : 'muted'}"
                title={`${count(lib.missing)} missing, ${count(lib.cutoff_unmet)} below the quality cutoff`}>{count(wanted)} wanted</span>
            {/if}
            </span>
            <span class="spacer"></span>
            <div class="icon-row" use:scrollFade>
              {#if i.api_url}<IconButton icon={icons.open} label={`Open ${i.name} in a new tab`} href={i.api_url} />{/if}
              <IconButton icon={icons.calendar} label={`${i.name} release calendar`} href={`/${app}/${i.instance_id}/calendar`} sameTab />
              <!-- the library is always one click away, collapsed or not -->
              <IconButton icon={icons.library} label={`Browse ${i.name} ${libraryItems[app]}`} href={`/${app}/${i.instance_id}`} sameTab />
              {#if !collapsed[app]}
              <IconButton icon={icons.runNow} label={`Run a cycle for ${i.name} now`} onclick={() => runInstance(i)}
                busy={starting[i.instance_id] || i.state === 'running'} disabled={!i.enabled || i.paused || i.state === 'running'} />
              {#if i.import_path}
                <IconButton icon={icons.importFolder} label={`Trigger automatic import of ${i.import_path}`} onclick={() => importNow(i)} />
              {/if}
              {/if}
              {#if i.paused}
                <IconButton icon={icons.play} tone="primary" label={`Resume hunting for ${i.name}`} onclick={() => resume(i)} />
              {:else}
                <IconButton icon={icons.pause} label={`Pause hunting for ${i.name}`} onclick={() => pause(i)} disabled={!i.enabled} />
              {/if}
              {#if !collapsed[app]}<IconButton icon={icons.reset} label={`Reset ${i.name} counters`} onclick={() => (resetting = { i })} />{/if}
              {@render mover(app)}
            </div>
          {:else}
            <h2>{appTitles[app]}</h2>
            <span class="spacer"></span>
            <div class="icon-row" use:scrollFade>{@render mover(app)}</div>
          {/if}
        </header>

        {#if collapsed[app]}
          <!-- collapsed: header only -->
        {:else if !i}
          <p class="muted small">Not configured. <a href={`/apps/${app}`}>Add an instance</a></p>
        {:else}
          {@const cap = caps[i.instance_id]}
          <Tabs tabs={tabsFor(app)} bind:active={cardTab[app]} label={`${appTitles[app]} card`} prefix={`${app}-`}
            counts={{ overview: library[i.instance_id]?.queue ?? 0, missing: library[i.instance_id]?.missing ?? 0, upgrades: library[i.instance_id]?.cutoff_unmet ?? 0 }} /> <!-- the footer's counts (STAT-05) -->
          {#if cardTab[app] === 'overview'}
            <div role="tabpanel" id={`${app}-panel-overview`} aria-labelledby={`${app}-tab-overview`}>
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
                  <!-- the segments' tooltips, readable without hover (MOB-11); the meter's valuetext reads them out -->
                  <span class="split-caption muted" aria-hidden="true">{splitCaption(cap)}</span>
                </div>
              {/if}
              {#if i.last_result}<p class="last muted small">Last: {i.last_result}</p>{/if}
              {#key i.instance_id}<ArrQueue instance={i} />{/key}
            </div>
          {:else if cardTab[app] === 'history'}
            <div role="tabpanel" id={`${app}-panel-history`} aria-labelledby={`${app}-tab-history`}><AppHistory {app} /></div>
          {:else if cardTab[app] === 'missing'}
            <div role="tabpanel" id={`${app}-panel-missing`} aria-labelledby={`${app}-tab-missing`}>
              {#key i.instance_id}<ArrWanted {app} instance={i} list="missing" />{/key}
            </div>
          {:else if cardTab[app] === 'upgrades'}
            <div role="tabpanel" id={`${app}-panel-upgrades`} aria-labelledby={`${app}-tab-upgrades`}>
              {#key i.instance_id}<ArrWanted {app} instance={i} list="upgrades" />{/key}
            </div>
          {:else if cardTab[app] === 'discover'}
            <div role="tabpanel" id={`${app}-panel-discover`} aria-labelledby={`${app}-tab-discover`}>
              {#key i.instance_id}{#if app === 'lidarr'}<LidarrDiscover instance={i} />{:else if app === 'radarr' || app === 'sonarr'}<MediaDiscover {app} instance={i} />{/if}{/key}
            </div>
          {:else if cardTab[app] === 'logs'}
            <div role="tabpanel" id={`${app}-panel-logs`} aria-labelledby={`${app}-tab-logs`}><ArrLogs {app} instances={[i]} /></div>
          {/if}
          {#if library[i.instance_id]}
            {@const lib = library[i.instance_id]!}
            <dl class="card-stats card-foot" aria-label={`${i.name} library`}>
              <div title={`Monitored ${units[app]} not downloaded yet`}><dt>Missing</dt><dd>{count(lib.missing)}</dd></div>
              <div title={`Monitored ${units[app]} below the quality cutoff, queued for upgrade searches (see the Upgrades tab)`}><dt>Upgrades</dt><dd>{count(lib.cutoff_unmet)}</dd></div>
              <div title={`Monitored ${units[app]} releasing in the next ${lib.upcoming_days} days`}><dt>Next {lib.upcoming_days} days</dt><dd>{count(lib.upcoming)}</dd></div>
              <div title="Items in the download queue"><dt>Queued</dt><dd>{count(lib.queue)}</dd></div>
            </dl>
          {/if}
        {/if}
      </section>
    {/if}
    {/each}
  </div>
{/if}

{#snippet mover(card: Card)}
  {#if !collapsed[card]}
    <IconButton icon={icons.moveUp} label={`Move the ${cardTitles[card]} card up`} onclick={() => move(card, -1)} disabled={visible[0] === card} />
    <IconButton icon={icons.moveDown} label={`Move the ${cardTitles[card]} card down`} onclick={() => move(card, 1)} disabled={visible.at(-1) === card} />
  {/if}
  <IconButton icon={collapsed[card] ? icons.expand : icons.collapse} label={`${collapsed[card] ? 'Expand' : 'Collapse'} the ${cardTitles[card]} card`}
    onclick={() => toggleCollapsed(card)} />
{/snippet}

<Modal bind:open={() => resetting !== null, (v) => { if (!v) resetting = null; }} title="Reset counters">
  <form onsubmit={resetStats}>
    <p>Reset {resetWhat} to zero? This cannot be undone.</p>
    <div class="actions">
      <button type="button" onclick={() => (resetting = null)}>Cancel</button>
      <button class="danger">Reset</button>
    </div>
  </form>
</Modal>
