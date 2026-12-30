<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { untrack, type Snippet } from 'svelte';
  import { api, get, post, message } from '../lib/api';
  import { connection as server } from '../lib/connection.svelte';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import { isBadLabel, type SabInstance } from '../lib/sabnzbd';
  import SabnzbdQueue from '../components/SabnzbdQueue.svelte';
  import IconButton from '../components/IconButton.svelte';
  import Tabs from '../components/Tabs.svelte';
  import HomeTabs, { type HomeTab } from '../components/HomeTabs.svelte';
  import Modal from '../components/Modal.svelte';
  import AppHistory from '../components/AppHistory.svelte';
  import History from '../components/History.svelte';
  import ArrLogs from '../components/ArrLogs.svelte';
  import ArrWanted from '../components/ArrWanted.svelte';
  import MediaDiscover from '../components/MediaDiscover.svelte';
  import LidarrDiscover from '../components/LidarrDiscover.svelte';
  import ArrLookup from '../components/ArrLookup.svelte';
  import ArrBlocked from '../components/ArrBlocked.svelte';
  import ArrQueue from '../components/ArrQueue.svelte';
  import ProwlarrSearch from '../components/ProwlarrSearch.svelte';
  import * as icons from '../lib/icons';
  import { tip } from '../lib/tooltip';
  import PlexPlaying from '../components/PlexPlaying.svelte';
  import HealthBadge from '../components/HealthBadge.svelte';
  import { bytes } from '../lib/sabnzbd';
  import { checkHealth, fullIn, health, healthOf, onlineOf, PROWLARR_ID } from '../lib/health.svelte';
  import { toast } from '../lib/toast.svelte';
  import { urlParam, setUrlParam } from '../lib/url';
  import { navigate } from '../lib/router.svelte';
  import type { EncodeJob } from '../lib/encoding.svelte';
  import { poller, scrollFade } from '../lib/poll';
  import { every } from '../lib/refresh.svelte';
  import Count from '../components/Count.svelte';
  import { formatCount } from '../lib/count';

  // STAT-03/04, CAP-04, RESET-02, SCHED-05: one tab per app (HOME-03), showing one instance (HOME-15); refreshed every 30 s.
  interface Counts { hunted: number; upgraded: number }
  // STAT-07: the last 30 days' searches with a known result, and how many ended in an import
  interface Results { missing: number; missing_imported: number; upgrades: number; upgrades_imported: number }
  interface Stats { apps: Record<AppName, Counts & { instances: Record<string, Counts> }>; results: Record<string, Results> }
  // STAT-05: live library counts per instance (null where one couldn't be read, or the *arr version has no endpoint for it).
  interface LibCounts { missing: number | null; cutoff_unmet: number | null; upcoming: number | null; upcoming_days: number; queue: number | null;
    queue_problem: 'error' | 'warning' | null } // HOME-05
  interface LibStats { instance_id: string; error: string | null; counts: LibCounts | null }
  const units: Record<AppName, string> = { sonarr: 'episodes', radarr: 'films', lidarr: 'albums' };
  const libraryItems: Record<AppName, string> = { sonarr: 'shows', radarr: 'movies', lidarr: 'artists' }; // LIB-02/04/06
  interface Cap {
    instance_id: string; commands_this_hour: number; items_this_hour: number; limit: number; hourly_cap: number; cap_override: number | null;
    upgrade_commands_this_hour: number; upgrade_items_this_hour: number;
  }

  const appOrder: AppName[] = ['sonarr', 'radarr', 'lidarr'];

  // HOME-03: one tab per app, in a fixed order; SABnzbd, Profilarr and Prowlarr only once configured, then every
  // app's History (HOME-17). The open tab is kept in this browser.
  // HOME-29: with several apps, all their downloads in one list.
  type Card = AppName | 'sabnzbd' | 'profilarr' | 'prowlarr' | 'downloads' | 'history';
  const cards: Card[] = ['sabnzbd', 'lidarr', 'sonarr', 'radarr', 'profilarr', 'prowlarr', 'downloads', 'history'];
  const cardIcons: Record<Card, string> = { sabnzbd: icons.download, lidarr: icons.music, sonarr: icons.tv, radarr: icons.film, profilarr: icons.sliders, prowlarr: icons.binoculars, downloads: icons.downloading, history: icons.history };
  const tabKey = 'rn-huntarr.home.tab';
  // HOME-08: the open app is in the address (`?app=`), which wins over the one last open in this browser
  let tab = $state<Card>(cards.find((c) => c === urlParam('app')) ?? cards.find((c) => c === localStorage.getItem(tabKey)) ?? 'sabnzbd');
  let statuses = $state<InstanceStatus[] | null>(null);
  let stats = $state<Stats | null>(null);
  let caps = $state<Record<string, Cap>>({});
  let error = $state('');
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
  let libraryErrors = $state<Record<string, string | null>>({});
  // STAT-06: each app card has an Overview tab (the instance rows) and a lazily loaded History tab.
  const cardTabs = [['overview', 'Queue'], ['history', 'History'], ['missing', 'Missing'], ['upgrades', 'Upgrades'], ['discover', 'Discover'], ['search', 'Search'],
    ['blocked', 'Blocked'], ['logs', 'Logs']] as const; // HOME-28, ALOG-02, MISS-01, UPG-01, DISC-01, FIND-01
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
    return get<LibStats[]>('/api/library-stats')
      .then((list) => {
        library = Object.fromEntries(list.map((x) => [x.instance_id, x.counts]));
        libraryErrors = Object.fromEntries(list.map((x) => [x.instance_id, x.error]));
      })
      .catch(() => {}); // the rows show connection problems already
  }

  let sabRead = $state(false);
  let sabLabels = $state<string[]>([]); // HOME-05: the labels that stop a download in SABnzbd's queue
  async function loadSab() {
    try {
      sabPrimary = (await get<SabInstance[]>('/api/sabnzbd/instances')).find((i) => i.primary) ?? null;
      sabRead = true;
      if (!sabPrimary) return;
      const { labels } = await get<{ labels: string[] | null }>(`/api/sabnzbd/instances/${sabPrimary.id}/queue-labels`);
      sabLabels = (labels ?? []).filter(isBadLabel);
    } catch { /* the queue card shows its own errors; a failed read just leaves it as it was */ }
    finally { sabRead = true; }
  }

  const loadProfilarr = () => get<ProfilarrStatus>('/api/profilarr/status').then((s) => (profilarr = s)).catch(() => {});
  // HOME-07: the quality profiles of the apps Profilarr syncs to (their primary instance), read once a page visit.
  const profileApps = $derived(appOrder.filter((a) => profilarr?.arrs?.some((x) => x.type === a) && primary(a)));
  let profiles = $state<Record<string, { id: number; name: string }[] | string>>({});
  const asked = new Set<string>(); // each instance is read once
  $effect(() => {
    if (shown !== 'profilarr') return;
    for (const a of profileApps) {
      const id = primary(a).instance_id;
      if (asked.has(id)) continue;
      asked.add(id);
      readProfiles(id);
    }
  });
  const readProfiles = (id: string) => get<{ id: number; name: string }[]>(`/api/instances/${id}/quality-profiles`)
    .then((list) => (profiles[id] = [...list].sort((x, y) => x.name.localeCompare(y.name))))
    .catch((e) => (profiles[id] = message(e)));
  // HOME-10: jobs that failed in the last day (an older failure is history, not news)
  let failedJobs = $state(0);
  async function loadFailedJobs() {
    const { items } = await get<{ items: EncodeJob[] }>('/api/encoding/history?status=failed&size=100');
    failedJobs = items.filter((j) => j.finished_at && Date.now() - Date.parse(j.finished_at) < 86_400_000).length;
  }
  // OPS-15: read once a page visit
  const backupKey = 'rn-huntarr.home.no-backup-reminder';
  let unsaved = $state(false);
  let askBackup = $state(false);
  let restoreProblem = $state(''); // OPS-14
  get<{ action: string; enabled: boolean }[]>('/api/schedules')
    .then((all) => (unsaved = !localStorage.getItem(backupKey) && !all.some((s) => s.action === 'backup' && s.enabled))).catch(() => {});
  get<{ restore_problem: string | null }>('/api/system/info').then((i) => (restoreProblem = i.restore_problem ?? '')).catch(() => {});
  function noBackups() {
    localStorage.setItem(backupKey, 'off');
    unsaved = askBackup = false;
  }
  async function backUpNightly(e: SubmitEvent) {
    e.preventDefault();
    try {
      await post('/api/schedules', { hour: 3, minute: 0, days: [], action: 'backup', target: 'global' });
      unsaved = askBackup = false;
      toast('RnHuntarr is backed up every night at 03:00.');
    } catch (err) {
      toast(message(err), false);
    }
  }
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

  // Polled while the browser tab is visible, whichever app's tile is open: Needs attention covers them all. The SABnzbd list only says which instance its tab shows; that panel polls its own data.
  const polls = {
    // REFRESH-01: one call covers every *arr, so the shortest of their intervals.
    arr: poller(load, every('sonarr_status_refresh', 'radarr_status_refresh', 'lidarr_status_refresh')),
    library: poller(loadLibrary, every('sonarr_stats_refresh', 'radarr_stats_refresh', 'lidarr_stats_refresh')),
    sab: poller(loadSab, 30_000),
    profilarr: poller(loadProfilarr, every('profilarr_status_refresh')),
    prowlarr: poller(loadProwlarr, every('prowlarr_status_refresh')),
    encodes: poller(loadFailedJobs, 60_000),
    // HOME-10: asks the apps themselves, so a fixed problem goes away. Just over the server's 30 s limit, which counts from a check's end.
    health: poller(checkHealth, 35_000),
  };
  for (const p of Object.values(polls)) p.run(); // the first load, which also tells which cards there are
  $effect(() => {
    const stops = untrack(() => Object.values(polls).map((p) => p.start()));
    return () => stops.forEach((stop) => stop());
  });

  async function act(action: () => Promise<unknown>, done: string) {
    try {
      await action();
      toast(done);
    } catch (e) {
      toast(message(e), false);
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
  // HOME-30
  const pauseOne = (i: InstanceStatus, hours: number) =>
    act(() => post(`/api/instances/${i.instance_id}/pause?hours=${hours}`), `${i.name} hunts again in ${hours} ${hours === 1 ? 'hour' : 'hours'}.`);
  const clearOverride = (i: InstanceStatus) =>
    act(() => api('DELETE', `/api/instances/${i.instance_id}/cap-override`), `${i.name} is back to its configured API limit.`);
  // IMPORT-02
  const importNow = (i: InstanceStatus) =>
    act(() => post(`/api/instances/${i.instance_id}/import`), `${i.name} is importing from ${i.import_path}.`);
  const resume = (i: InstanceStatus) => act(() => post(`/api/instances/${i.instance_id}/resume`), `Resumed ${i.name}.`);

  // HOME-16: pause while any enabled instance hunts, else resume them all
  const hunters = $derived((statuses ?? []).filter((i) => i.enabled));
  const allPaused = $derived(hunters.every((i) => i.paused));
  let pausing = $state(false);
  async function pauseAll() {
    const [path, done] = allPaused ? ['resume', 'Resumed all hunting.'] : ['pause', 'Paused all hunting. A cycle that is running finishes first.'];
    pausing = true;
    await act(() => post(`/api/hunting/${path}`), done);
    pausing = false;
  }
  // HOME-25
  const spans = [1, 3, 8, 24];
  async function pauseFor(e: Event & { currentTarget: HTMLSelectElement }) {
    const hours = Number(e.currentTarget.value);
    e.currentTarget.value = '';
    pausing = true;
    await act(() => post(`/api/hunting/pause?hours=${hours}`), `Paused all hunting for ${hours} ${hours === 1 ? 'hour' : 'hours'}. A cycle that is running finishes first.`);
    pausing = false;
  }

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
    if (i.enabled && i.paused && i.paused_until) return `until ${new Date(i.paused_until).toLocaleString([], { weekday: 'short', hour: '2-digit', minute: '2-digit' })}`; // HOME-25
    if (!i.enabled || i.paused) return '';
    if (i.state === 'running') return 'hunting now';
    if (i.state === 'sleeping' && i.next_cycle_at) return `next cycle ${time(i.next_cycle_at)}`;
    return i.state;
  }

  function time(iso: string): string {
    return new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  }

  const plural = (n: number, word: string) => `${formatCount(n)} ${word}${n === 1 ? '' : 's'}`;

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
    return `Searches: ${formatCount(cap.commands_this_hour - upgrades)} missing · ${formatCount(upgrades)} ${upgrades === 1 ? 'upgrade' : 'upgrades'}`; // what is left follows from the count beside it
  }

  const byApp = $derived(Object.fromEntries(appOrder.map((a) => [a, (statuses ?? []).filter((s) => s.app === a)])) as Record<AppName, InstanceStatus[]>);
  // HOME-01: the primary instance (the first one if none is marked yet).
  const primary = (app: AppName) => byApp[app].find((r) => r.primary) ?? byApp[app][0];
  // HOME-15: the instance each app shows: the one picked in this browser while it exists, else the primary.
  const instancesKey = 'rn-huntarr.home.instances';
  let chosen = $state<Partial<Record<AppName, string>>>((() => {
    try { return JSON.parse(localStorage.getItem(instancesKey) ?? '{}') ?? {}; } catch { return {}; }
  })());
  const current = (app: AppName) => byApp[app].find((r) => r.instance_id === chosen[app]) ?? primary(app);
  const choose = (app: AppName, id: string) => { chosen[app] = id; localStorage.setItem(instancesKey, JSON.stringify(chosen)); };

  const queues = $derived((statuses ?? []).filter((i) => i.enabled && i.api_url));
  const homeTabs = $derived(cards.flatMap((c): HomeTab<Card>[] => {
    const base = { id: c, label: c === 'sabnzbd' ? 'SABnzbd' : c === 'profilarr' ? 'Profilarr' : c === 'prowlarr' ? 'Prowlarr' : c === 'downloads' ? 'All downloads' : c === 'history' ? 'History' : appTitles[c], icon: cardIcons[c] };
    if (c === 'sabnzbd') return sabPrimary ? [{ ...base, href: sabPrimary.api_url,
      problem: sabLabels.length ? { tone: 'bad', text: `Download queue: ${sabLabels.join(', ').toLowerCase()}` } : null }] : [];
    if (c === 'profilarr' || c === 'prowlarr') {
      const s = c === 'profilarr' ? profilarr : prowlarr;
      return s?.configured ? [{ ...base, tone: s.online ? 'good' : 'bad', status: s.online ? 'Online' : 'Offline', href: s.api_url }] : [];
    }
    if (c === 'history') return [base];
    if (c === 'downloads') return queues.length > 1 ? [base] : [];
    const i = current(c);
    if (!i) return [{ ...base, dim: true, status: 'Not configured' }];
    const [status, tone] = connection(i);
    const worst = library[i.instance_id]?.queue_problem;
    const problem = worst ? { tone: worst === 'error' ? 'bad' as const : 'warn' as const, text: `Download queue has ${worst === 'error' ? 'errors' : 'warnings'}` } : null;
    return [{ ...base, problem, missing: library[i.instance_id]?.missing ?? 0, tone: tone as HomeTab<Card>['tone'], status, library: `/${c}/${i.instance_id}`, href: i.api_url }];
  }));
  // the saved tab, or the first connected app while it isn't there (yet)
  const shown = $derived(homeTabs.some((t) => t.id === tab) ? tab : (homeTabs.find((t) => !t.dim && t.id !== 'history') ?? homeTabs[0])?.id);
  const pick = (t: Card) => { tab = t; localStorage.setItem(tabKey, t); };
  // HOME-08: not while the wanted app may still load: the first tile standing in for it is not what a shared link means
  $effect(() => { if (shown && (shown === tab || (statuses && sabRead && profilarr && prowlarr))) setUrlParam('app', shown); });

  // HOME-09: a new install's steps, until an app is connected and has run a cycle. The last cycle is forgotten on a restart, so
  // counters count too.
  const nothing = $derived(!!statuses && !statuses.length && sabRead && !sabPrimary && !profilarr?.configured && !prowlarr?.configured);
  const hasRun = $derived(!!statuses?.some((i) => i.last_cycle_at) || Object.values(stats?.apps ?? {}).some((a) => a.hunted + a.upgraded > 0));
  const starter = $derived(statuses?.find((i) => i.enabled && !i.paused));

  // HOME-10: what needs a look, whichever app's tile is open
  interface Alert { key: string; tone: 'bad' | 'warn'; text: string; open: () => unknown }
  let alertsOpen = $state(false); // HOME-18
  const attention = $derived.by(() => {
    const out: Alert[] = [];
    const show = (c: Card, inner?: string) => () => {
      if (inner) setUrlParam(c === 'sabnzbd' ? 'sab' : c, inner); // the card's tab strip reads it as it opens
      if (inner && c in cardTab) cardTab[c as AppName] = inner as CardTab;
      pick(c);
    };
    for (const i of statuses ?? []) {
      const name = i.name === appTitles[i.app] ? i.name : `${appTitles[i.app]} · ${i.name}`;
      const open = () => { choose(i.app, i.instance_id); show(i.app, 'overview')(); };
      const queue = library[i.instance_id]?.queue_problem;
      if (connection(i)[0] === 'Offline') out.push({ key: i.instance_id, tone: 'bad', text: `${name} is offline`, open });
      else if (queue) out.push({ key: i.instance_id, tone: queue === 'error' ? 'bad' : 'warn', text: `${name}: downloads with ${queue}s`, open });
    }
    if (sabPrimary && healthOf(sabPrimary.id ?? '')?.online === false) out.push({ key: 'sab', tone: 'bad', text: 'SABnzbd is offline', open: show('sabnzbd', 'queue') });
    else if (sabPrimary && sabLabels.length) out.push({ key: 'sab', tone: 'bad', text: `SABnzbd downloads: ${sabLabels.join(', ').toLowerCase()}`, open: show('sabnzbd', 'queue') });
    for (const [c, s] of [['profilarr', profilarr], ['prowlarr', prowlarr]] as const)
      if (s?.configured && !s.online) out.push({ key: c, tone: 'bad', text: `${c === 'profilarr' ? 'Profilarr' : 'Prowlarr'} is offline`, open: show(c) });
    for (const h of health.list) {
      const issues = h.online ? h.issues.filter((x) => x.level !== 'notice') : [];
      if (issues.length) out.push({ key: `health-${h.instance_id}`, tone: issues.some((x) => x.level === 'error') ? 'bad' : 'warn',
        text: `${h.name}: ${issues.length === 1 ? issues[0].message : `${formatCount(issues.length)} health problems`}`, open: () => (health.open = h.instance_id) });
    }
    if (failedJobs)
      out.push({ key: 'encodes', tone: 'bad', text: `${plural(failedJobs, 'job')} failed in the last day`, open: () => navigate('/jobs?enc=history&status=failed') });
    if (restoreProblem) out.push({ key: 'restore', tone: 'bad', text: `The backup wasn't restored: ${restoreProblem}`, open: () => navigate('/settings') });
    if (unsaved && hasRun) out.push({ key: 'backup', tone: 'warn', text: 'RnHuntarr isn\'t backed up', open: () => (askBackup = true) });
    return out;
  });
</script>

<div class="page-head">
  <h1>Home</h1>
  <div class="tools">
    <button class="link small" onclick={() => (resetting = {})}>Reset all counters</button>
    {#if hunters.length}
      <IconButton labelled icon={allPaused ? icons.play : icons.pause} tone={allPaused ? 'primary' : ''} text={allPaused ? 'Resume all' : 'Pause all'}
        label={allPaused ? 'Resume hunting for every app' : 'Pause hunting for every app'} busy={pausing} onclick={pauseAll} />
      {#if !allPaused}
        <select class="small" aria-label="Pause hunting for every app for a while" disabled={pausing} onchange={pauseFor}>
          <option value="" selected>Pause for…</option>
          {#each spans as n (n)}<option value={n}>{n} {n === 1 ? 'hour' : 'hours'}</option>{/each}
        </select>
      {/if}
    {/if}
  </div>
</div>

<PlexPlaying home /><!-- PLEX-18 -->

{#if error && statuses && stats && !server.lost}
  <LoadError small text={`Couldn't refresh: ${error} Showing the last known state.`} retry={load} /><!-- UI-48 -->
{/if}
{#if error && (statuses === null || stats === null)}
  <LoadError text={error} />
{:else if statuses === null || stats === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {#if !statuses.length || !hasRun}
    <section class="card" aria-labelledby="start-title">
      <h2 id="start-title">Get started</h2>
      <ol class="steps">
        <li class:done={statuses.length > 0}>
          <strong>Connect an app</strong>{#if statuses.length}<span class="badge good">Done</span>{/if}
          <p class="muted small">RnHuntarr searches for what is missing from, or could be better in, your library.
            {#if !statuses.length}{#each appOrder as a, n (a)}{n ? ' · ' : ''}<a href={`/apps/${a}`}>Add {appTitles[a]}</a>{/each}{/if}</p>
        </li>
        <li class:done={!!sabPrimary}>
          <strong>Connect SABnzbd</strong> {#if sabPrimary}<span class="badge good">Done</span>{:else}<span class="badge muted">Optional</span>{/if}
          <p class="muted small">Shows your downloads here, and can stop the searches at a daily download limit. {#if !sabPrimary}<a href="/apps/sabnzbd">Add SABnzbd</a>{/if}</p>
        </li>
        <li>
          <strong>Run the first cycle</strong>
          <p class="muted small">Cycles run by themselves from then on; what they searched for is in History.
            {#if starter}<button type="button" class="link" disabled={starting[starter.instance_id] || starter.state === 'running'} onclick={() => runInstance(starter)}>
              {starter.state === 'running' ? 'Running now…' : `Run one for ${starter.name}`}</button>{/if}</p>
        </li>
      </ol>
    </section>
  {/if}
  {#if attention.length}
    <section class="attention" aria-label="Needs attention">
      <h2 class="small">Needs attention</h2>
      {#if attention.length > 1}<!-- HOME-18: only on a phone; elsewhere they always show -->
        <button type="button" class="small fold" class:bad={attention.some((a) => a.tone === 'bad')} aria-expanded={alertsOpen} aria-controls="home-alerts" onclick={() => (alertsOpen = !alertsOpen)}>
          <span class="icon" aria-hidden="true" style:mask-image={`url("${icons.warning}")`}></span><span><Count n={attention.length} /> things need attention</span><span class="chev" aria-hidden="true"></span></button>
      {/if}
      <div id="home-alerts" class="alerts" class:folded={attention.length > 1 && !alertsOpen}>
      {#each attention as a (a.key)}
        <button type="button" class="small {a.tone}" title={a.text} onclick={a.open}><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.warning}")`}></span><span>{a.text}</span></button>
      {/each}
      </div>
    </section>
  {/if}
  {#if shown && (!nothing || shown === 'history')}
  <HomeTabs tabs={homeTabs} bind:active={() => shown, pick} />
  <div role="tabpanel" id={`home-panel-${shown}`} aria-labelledby={`home-tab-${shown}`}>
  {#if shown === 'history'}
    <History />
  {:else if shown === 'downloads'}
    <section class="card">{#key queues.map((i) => i.instance_id).join()}<ArrQueue instances={queues} />{/key}</section>
  {:else if shown === 'sabnzbd'}
    {#if sabPrimary}{#key sabPrimary.id}<SabnzbdQueue instance={sabPrimary} onchange={loadSab} />{/key}{/if}
  {:else if shown === 'profilarr'}
    {#if profilarr?.configured}
      {#if profilarr.databases?.length || profilarr.arrs?.length}
        <!-- HOME-07: databases and synced apps in one row of tiles, as the other apps -->
        <div class="numbers">
          <dl class="summary" aria-label="Profilarr databases and synced apps">
              {#each profilarr.databases ?? [] as d (d.name)}
                <div title={`Quality profiles in the ${d.name} database${d.enabled ? '' : ' (disabled)'}`} class:off={!d.enabled}><dt>{d.name}</dt><dd><Count n={d.quality_profiles} /></dd><dd class="sub muted">database profiles</dd></div>
              {/each}
              {#each profilarr.arrs ?? [] as a (a.name)}
                {@const sync = arrSync(a)}
                {@const synced = lastSync(a)}
                <div class={sync ? syncTones[sync] : ''} title={`Quality profiles synced to ${a.name}${sync ? ` (sync ${sync.replace('_', ' ')})` : ''}${a.enabled ? '' : ', disabled'}`} class:off={!a.enabled}>
                  <dt>{a.name}</dt>
                  <dd><Count n={a.quality_profiles} />{#if sync}{' '}<span class="badge {syncTones[sync] ?? 'muted'}">{sync.replace('_', ' ')}</span>{/if}</dd>
                  <dd class="sub muted" title={synced ? new Date(synced).toLocaleString() : ''}>{sync ? (synced ? `synced ${syncedAt(synced)}` : 'never synced') : 'quality profiles'}</dd>
                </div>
              {/each}
          </dl>
        </div>
      {/if}
      <section class="card app-card">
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
          </div>
        </header>
        {#if profilarr.error}<p class="last muted small">{profilarr.error}</p>{/if}
        <!-- HOME-07: Profilarr's API gives profile counts only, so the names come from the apps it syncs to -->
        {#each profileApps as a (a)}
          {@const i = primary(a)}
          {@const list = profiles[i.instance_id]}
          <h3 class="group">{i.name} quality profiles</h3>
          {#if typeof list === 'string'}<LoadError small text={list} retry={() => readProfiles(i.instance_id)} />
          {:else if !list}<div class="skeleton small" role="status" aria-label="Loading"></div>
          {:else if !list.length}<p class="muted small">None.</p>
          {:else}<ul class="profiles">{#each list as p (p.id)}<li class="badge">{p.name}</li>{/each}</ul>{/if}
        {/each}
      </section>
    {/if}
  {:else if shown === 'prowlarr'}
    {#if prowlarr?.configured}
      {@const p = prowlarr}
      {#snippet head()}
        <header>
          <h2><a href="/apps/prowlarr">Prowlarr</a></h2>
          {#if p.online}
            <span class="badge good">Online</span>
            {#if p.version}<span class="muted small">v{p.version}</span>{/if}
            <HealthBadge id={PROWLARR_ID} />
          {:else}
            <span class="badge bad" title={p.error ?? ''}>Offline</span>
          {/if}
          <span class="spacer"></span>
          <div class="icon-row" use:scrollFade>
            {#if p.api_url}<IconButton icon={icons.open} label="Open Prowlarr in a new tab" href={p.api_url} />{/if}
          </div>
        </header>
        {#if p.error}<p class="last muted small">{p.error}</p>{/if}
      {/snippet}
      <!-- extra: the search's Sent and History tiles (HOME-07), when there is a search -->
      {#snippet numbers(extra: Snippet | undefined)}
        {@const known = p.indexers !== null && p.enabled_indexers !== null}
        {#if known || extra}
          <div class="numbers">
            <dl class="summary" aria-label="Prowlarr in numbers">
              {#if known}
                <div title="Indexers set up in Prowlarr"><dt>Indexers</dt><dd><Count n={p.indexers} /></dd></div>
                <div class="good" title="Indexers Prowlarr searches"><dt>Enabled</dt><dd><Count n={p.enabled_indexers} /></dd></div>
                <div class="quiet" title="Indexers turned off in Prowlarr"><dt>Disabled</dt><dd><Count n={p.indexers! - p.enabled_indexers!} /></dd></div>
              {/if}
              {@render extra?.()}
            </dl>
          </div>
        {/if}
      {/snippet}
      <!-- PSRCH-01: needs a SABnzbd to send to; not tied to online, so a brief outage on refresh keeps the results -->
      {#if sabPrimary}
        {#key sabPrimary.id}<ProwlarrSearch sab={sabPrimary} {numbers}>{@render head()}</ProwlarrSearch>{/key}
      {:else}
        {@render numbers(undefined)}
        <section class="card app-card">{@render head()}</section>
      {/if}
    {/if}
  {:else}
    {@const app = shown}
    {@const i = current(app)}
    {#if i}
      {@const lib = library[i.instance_id]}
      {@const counts = stats.apps[app].instances[i.instance_id] ?? { hunted: 0, upgraded: 0 }}
      {@const results = stats.results[i.instance_id]}
      {#snippet rate(imported: number, searches: number)}
        {#if searches}<dd class="sub muted" title={`${formatCount(imported)} of ${formatCount(searches)} searches in the last 30 days ended in an import`}>{Math.round((100 * imported) / searches)}% imported</dd>{/if}
      {/snippet}
      <!-- the instance in numbers: RnHuntarr's counters (STAT-03), then the *arr's library (STAT-05) -->
      <div class="numbers brief">
        <dl class="summary" aria-label={`${i.name} in numbers`}>
          <!-- HOME-07: each tile opens the tab (or page) with its items -->
          <div title={`Missing searches RnHuntarr has run for ${i.name}`}><dt><button type="button" onclick={() => (cardTab[app] = 'history')}>Hunted</button></dt><dd><Count n={counts.hunted} /></dd>{#if results}{@render rate(results.missing_imported, results.missing)}{/if}</div>
          <div class="good" title={`Upgrade searches RnHuntarr has run for ${i.name}`}><dt><button type="button" onclick={() => (cardTab[app] = 'upgrades')}>Upgrade searches</button></dt><dd><Count n={counts.upgraded} /></dd>{#if results}{@render rate(results.upgrades_imported, results.upgrades)}{/if}</div>
          {#if lib}
            <div class="warn" title={`Monitored ${units[app]} not downloaded yet`}><dt><button type="button" onclick={() => (cardTab[app] = 'missing')}>Wanted</button></dt><dd><Count n={lib.missing} /></dd><dd class="sub muted">missing</dd></div>
            <div class="upgrades" title={`Monitored ${units[app]} below the quality cutoff, queued for upgrade searches`}><dt><button type="button" onclick={() => (cardTab[app] = 'upgrades')}>Upgrades</button></dt><dd><Count n={lib.cutoff_unmet} /></dd><dd class="sub muted">below cutoff</dd></div>
            <div class="upcoming" title={`Monitored ${units[app]} releasing in the next ${lib.upcoming_days} days`}><dt><a href={`/${app}/${i.instance_id}/calendar`}>Upcoming</a></dt><dd><Count n={lib.upcoming} /></dd><dd class="sub muted">next {lib.upcoming_days} days</dd></div>
            <div class="quiet" title="Items in the download queue"><dt><button type="button" onclick={() => (cardTab[app] = 'overview')}>Queued</button></dt><dd><Count n={lib.queue} /></dd></div>
          {/if}
        </dl>
      </div>
      {#if i.enabled && libraryErrors[i.instance_id]}
        <LoadError small text={`Couldn't read ${lib ? 'some of ' : ''}${i.name}'s library counts: ${libraryErrors[i.instance_id]}`} retry={loadLibrary} />
      {/if}
      <div class="card app-card tab-card">
        <Tabs tabs={tabsFor(app)} bind:active={cardTab[app]} label={`${appTitles[app]} views`} prefix={`${app}-`}
          counts={{ overview: lib?.queue ?? 0, missing: lib?.missing ?? 0, upgrades: lib?.cutoff_unmet ?? 0 }} />
      </div>
    {/if}
    <section class="card app-card">
      <header>
        {#if i}
          {@const [label, tone] = connection(i)}
          <h2><a href={`/apps/${app}`}>{appTitles[app]}</a></h2>
          {#if byApp[app].length > 1}
            <select class="instance small" aria-label={`${appTitles[app]} instance`} bind:value={() => i.instance_id, (id) => choose(app, id)}>
              {#each byApp[app] as x (x.instance_id)}<option value={x.instance_id}>{x.name}</option>{/each}
            </select>
          {:else if i.name !== appTitles[app]}<span class="muted">{i.name}</span>{/if}
          <span class="badge {tone}">{label}</span>
          <HealthBadge id={i.instance_id} />
          <span class="spacer"></span>
          <div class="icon-row" use:scrollFade>
            {#if i.api_url}<IconButton icon={icons.open} label={`Open ${i.name} in a new tab`} href={i.api_url} />{/if}
            <IconButton icon={icons.calendar} label={`${i.name} release calendar`} href={`/${app}/${i.instance_id}/calendar`} sameTab />
            <IconButton icon={icons.library} label={`Browse ${i.name} ${libraryItems[app]}`} href={`/${app}/${i.instance_id}`} sameTab />
            <IconButton icon={icons.runNow} label={`Run a cycle for ${i.name} now`} onclick={() => runInstance(i)}
              busy={starting[i.instance_id] || i.state === 'running'} disabled={!i.enabled || i.paused || i.state === 'running'} />
            {#if i.import_path}
              <IconButton icon={icons.importFolder} label={`Trigger automatic import of ${i.import_path}`} onclick={() => importNow(i)} />
            {/if}
            {#if i.paused}
              <IconButton icon={icons.play} tone="primary" label={`Resume hunting for ${i.name}`} onclick={() => resume(i)} />
            {:else}
              <IconButton icon={icons.pause} label={`Pause hunting for ${i.name}`} onclick={() => pause(i)} disabled={!i.enabled} />
            {/if}
            <IconButton icon={icons.reset} label={`Reset ${i.name} counters`} onclick={() => (resetting = { i })} />
          </div>
        {:else}
          <h2><a href={`/apps/${app}`}>{appTitles[app]}</a></h2>
        {/if}
      </header>

      {#if !i}
        <p class="muted small">Not configured. <a href={`/apps/${app}`}>Add an instance</a></p>
      {:else}
        {@const cap = caps[i.instance_id]}
        {#if cap}
          <div class="cap hour small">
            <span class="used" class:error={cap.commands_this_hour >= cap.limit}>
              <Count n={cap.commands_this_hour} /> / <Count n={cap.limit} /> searches this hour
              {#if cap.cap_override !== null}
                <span class="badge warn" title="Set by a schedule (SCHED-02)"><Count n={cap.cap_override} /> (scheduled) · configured <Count n={cap.hourly_cap} /></span>
                <IconButton icon={icons.clear} label="Clear the scheduled limit" onclick={() => clearOverride(i)} />
              {/if}
            </span>
            <div class="bar split" role="meter" aria-label="Searches this hour" aria-valuemin="0"
              aria-valuemax={cap.limit} aria-valuenow={cap.commands_this_hour}
              aria-valuetext={`${formatCount(cap.commands_this_hour - cap.upgrade_commands_this_hour)} missing and ${formatCount(cap.upgrade_commands_this_hour)} upgrade searches of ${formatCount(cap.limit)}`}>
              {#each segments(cap) as seg (seg.kind)}
                <span class={seg.kind} style:width={`${seg.width}%`} use:tip={seg.tip}></span>
              {/each}
            </div>
            <!-- the segments' tooltips, readable without hover (MOB-11); the meter's valuetext reads them out -->
            <span class="split-caption muted" aria-hidden="true">{splitCaption(cap)}</span>
          </div>
        {/if}
        {@const disks = healthOf(i.instance_id)?.disks ?? []}
        <!-- HOME-14: on one line where there is room -->
        <div class="now small">
        {#if loop(i)}<p class="muted first">{loop(i)}</p>
        {:else if i.enabled && i.paused}
          <select class="small" aria-label={`When ${i.name} hunts again`} onchange={(e) => pauseOne(i, Number(e.currentTarget.value))}>
            <option value="" selected>Until I resume it</option>
            {#each spans as n (n)}<option value={n}>For {n} {n === 1 ? 'hour' : 'hours'}</option>{/each}
          </select>
        {/if}
        {#if i.last_result}<p class="muted">Last: {i.last_result}</p>{/if}
        {#if disks.length}
          <!-- DISK-01 -->
          <ul class="disks" aria-label="Free disk space">
            {#each disks as d (d.path)}
              <li class:low={d.low}><span class="muted">{d.path}</span> {bytes(d.free)} free{d.low ? ' (low)' : ''}{#if d.total}<span class="muted">{` of ${bytes(d.total)}`}</span>{/if}{#if d.full_in_days !== null}<span class:muted={d.full_in_days >= 30} title="At the pace of the last weeks">, {fullIn(d.full_in_days)}</span>{/if}</li>
            {/each}
            {#if app !== 'lidarr' && disks.some((d) => d.low || (d.full_in_days ?? 365) < 30)}<li><a href="/cleanup">Clean up</a></li>{/if}<!-- CLEAN-06 -->
          </ul>
        {/if}
        </div>
        {#if cardTab[app] === 'overview'}
          <div role="tabpanel" id={`${app}-panel-overview`} aria-labelledby={`${app}-tab-overview`}>
            {#key i.instance_id}<ArrQueue instances={[i]} />{/key}
          </div>
        {:else if cardTab[app] === 'history'}
          <div role="tabpanel" id={`${app}-panel-history`} aria-labelledby={`${app}-tab-history`}>
            {#key i.instance_id}<AppHistory {app} instance={byApp[app].length > 1 ? i : undefined} onall={() => pick('history')} />{/key}
          </div>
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
            {#key i.instance_id}{#if app === 'lidarr'}<LidarrDiscover instance={i} />{:else}<MediaDiscover {app} instance={i} />{/if}{/key}
          </div>
        {:else if cardTab[app] === 'search'}
          <div role="tabpanel" id={`${app}-panel-search`} aria-labelledby={`${app}-tab-search`}>
            {#key i.instance_id}<ArrLookup {app} instance={i} />{/key}
          </div>
        {:else if cardTab[app] === 'blocked'}
          <div role="tabpanel" id={`${app}-panel-blocked`} aria-labelledby={`${app}-tab-blocked`}>{#key i.instance_id}<ArrBlocked instance={i} />{/key}</div>
        {:else if cardTab[app] === 'logs'}
          <div role="tabpanel" id={`${app}-panel-logs`} aria-labelledby={`${app}-tab-logs`}>{#key i.instance_id}<ArrLogs {app} instances={[i]} />{/key}</div>
        {/if}
      {/if}
    </section>
  {/if}
  </div>
  {/if}
{/if}

<Modal bind:open={() => resetting !== null, (v) => { if (!v) resetting = null; }} title="Reset counters">
  <form onsubmit={resetStats}>
    <p>Reset {resetWhat} to zero? This cannot be undone.</p>
    <div class="actions">
      <button type="button" onclick={() => (resetting = null)}>Cancel</button>
      <button class="danger">Reset</button>
    </div>
  </form>
</Modal>

<Modal bind:open={askBackup} title="Back up RnHuntarr">
  <form onsubmit={backUpNightly}>
    <p>No automatic backup is on. If RnHuntarr's data is lost, so are your settings, accounts, playlists and history.</p>
    <p class="muted small">A backup is made every night at 03:00 in the <code>backups</code> folder of RnHuntarr's config folder, and the last 7 are kept. For another time, use <a href="/scheduling">Scheduling</a>.</p>
    <div class="actions">
      <button type="button" onclick={noBackups}>Don't remind me</button>
      <button class="primary">Back up every night</button>
    </div>
  </form>
</Modal>

<style>
  .instance { width: auto; max-width: 100%; min-height: 0; padding-block: 0.15rem; }
  /* HOME-14: the hour's searches on one line, then the last cycle and the disks, so the list starts high on the page */
  .hour { display: grid; grid-template-columns: auto minmax(4rem, 1fr) auto; align-items: center; gap: 0 0.75rem; }
  .hour .split-caption { margin: 0; }
  .now { display: flex; flex-wrap: wrap; gap: 0.15rem 1.25rem; }
  .now p { margin: 0; overflow-wrap: anywhere; }
  .now .first::first-letter { text-transform: uppercase; }
  @media (max-width: 600px) {
    .hour { grid-template-columns: 1fr auto; }
    .hour .bar { grid-column: 1 / -1; grid-row: 2; }
    .brief dd.sub { display: none; } /* the tile's name says enough */
    .brief .summary > div { padding-block: 0.3rem; }
  }
  .disks { list-style: none; margin: 0; padding: 0; display: flex; flex-wrap: wrap; gap: 0.15rem 1.25rem; overflow-wrap: anywhere; }
  .disks .low { color: var(--warning); }
  .steps { margin: 0; padding-left: 1.4rem; display: grid; gap: 0.75rem; }
  .steps p { margin: 0.15rem 0 0; }
  .steps .badge { margin-left: 0.4rem; }
  .steps .done strong { color: var(--muted); font-weight: 500; }
  .attention { display: flex; flex-wrap: wrap; align-items: center; gap: 0.4rem 0.5rem; margin: 0 0 0.75rem; }
  .alerts { display: contents; }
  @media (max-width: 600px) { .attention h2 { position: absolute; width: 1px; height: 1px; overflow: hidden; clip-path: inset(50%); } } /* its warnings speak for themselves */
  .attention h2 { margin: 0 0.25rem 0 0; font-size: 0.875rem; }
  .attention button { display: inline-flex; align-items: center; gap: 0.4rem; max-width: 100%; min-width: 0; border-color: color-mix(in srgb, var(--warning) 55%, var(--border)); }
  .attention button.bad { border-color: color-mix(in srgb, var(--error) 60%, var(--border)); }
  .attention button > .icon + span { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .attention .fold { display: none; }
  @media (max-width: 600px) {
    .attention .fold { display: inline-flex; }
    .fold .chev { flex: none; width: 0.4rem; height: 0.4rem; margin-left: 0.25rem; border: solid currentColor; border-width: 0 1.5px 1.5px 0; transform: rotate(-45deg); }
    .fold[aria-expanded='true'] .chev { transform: translateY(-0.1rem) rotate(45deg); }
    .alerts.folded { display: none; }
  }
  .attention .icon { flex: none; width: 0.95rem; height: 0.95rem; background: var(--warning); mask: no-repeat center / contain; }
  .attention .bad .icon { background: var(--error); }
  .group { margin: 0.75rem 0 0.4rem; font-size: 0.8rem; color: var(--muted); text-transform: uppercase; letter-spacing: 0.04em; }
  .profiles { display: flex; flex-wrap: wrap; gap: 0.35rem; margin: 0; padding: 0; list-style: none; }
</style>
