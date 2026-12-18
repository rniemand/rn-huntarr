<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { onDestroy, tick } from 'svelte';
  import { api, get, post, put, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { refreshSession } from '../lib/session.svelte';
  import { appTitles, checkFields, normalise, same, type AppName, type Field } from '../lib/settings';
  import SearchFields from '../components/SearchFields.svelte';
  import Help from '../components/Help.svelte';
  import Tabs from '../components/Tabs.svelte';
  import Modal from '../components/Modal.svelte';
  import NotifyTargets from '../components/NotifyTargets.svelte';
  import { bytes, type DailyLimit } from '../lib/sabnzbd';
  import { loadEncoding } from '../lib/encoding.svelte';

  // UI-04: one form over GET/PUT /api/settings/general, plus the STATE-06 summary and STATE-05 reset all.
  interface General {
    research_after_hours: number;
    auth_mode: 'login' | 'local_bypass' | 'no_login';
    trusted_proxies: string[];
    ssl_verify: boolean;
    api_timeout: number;
    command_wait_delay: number;
    command_wait_attempts: number;
    max_download_queue_size: number;
    debug_mode: boolean;
    health_notices: boolean;
    public_url: string;
    notify_offline_minutes: number;
    history_retention_days: number;
    daily_download_limit_gb: number;
    has_tmdb_api_key: boolean;
    encoding_enabled: boolean;
    encoding_format: string;
    encoding_quality: string;
    encoding_backup: boolean;
    encoding_auto: boolean;
    encoding_parallel: number;
    video_encoding_sonarr: boolean;
    video_preset_sonarr: string;
    video_encoding_radarr: boolean;
    video_preset_radarr: string;
    video_all_audio: boolean;
    video_all_subtitles: boolean;
    video_keep_smaller: boolean;
    video_parallel: number;
    video_auto_sonarr: boolean;
    video_auto_radarr: boolean;
    video_arr_path_sonarr: string;
    video_local_path_sonarr: string;
    video_arr_path_radarr: string;
    video_local_path_radarr: string;
  }
  interface EncodingStatus {
    ffmpeg: string | null; backup_dir: string; backup_writable: boolean;
    formats: { key: string; label: string; extension: string; qualities: { key: string; label: string }[] }[];
    hand_brake: string | null; video_dir: string; video_writable: boolean;
    presets: { category: string; name: string; description: string; container: string; available: boolean }[];
  }
  interface StateRow { instance_id: string; app: AppName; name: string; tracked: number; in_cooldown: number; next_eligible_at: string | null }
  interface Summary { research_after_hours: number; instances: StateRow[] }
  interface SystemInfo { version: string; server_time: string; timezone: string; uptime_seconds: number; database: 'sqlite' | 'mariadb' }

  type Key = keyof General;
  const system: Field<Key>[] = [
    { key: 'debug_mode', label: 'Enable verbose logging', type: 'bool',
      help: 'Log at DEBUG level instead of INFO. Takes effect as soon as you save.' },
    { key: 'health_notices', label: 'Show notices in health', type: 'bool',
      help: 'Also list the apps\' notices (such as "a new version is available") with their errors and warnings on Home.' },
  ];
  const stateful: Field<Key>[] = [
    { key: 'research_after_hours', label: 'Search an item again after (hours)', type: 'int', min: 1, max: 8760,
      help: 'After an item is searched, it is skipped for this many hours (1 to 8760). Changes apply to every item at once.' },
  ];
  const security: Field<Key>[] = [
    { key: 'auth_mode', label: 'Sign-in', type: 'select',
      help: 'Login: everyone signs in. Local bypass: no sign-in from your home network. No login: only behind a proxy that does its own sign-in.',
      options: [['login', 'Login'], ['local_bypass', 'Local bypass'], ['no_login', 'No login']] },
    { key: 'ssl_verify', label: 'Verify SSL certificates', type: 'bool',
      help: 'Check the HTTPS certificates of your *arr apps. Turn off only for self-signed certificates.' },
  ];
  const advanced: Field<Key>[] = [
    { key: 'api_timeout', label: 'API timeout (seconds)', type: 'int', min: 10, max: 600,
      help: 'How long to wait for each *arr request (10 to 600 seconds).' },
    { key: 'command_wait_delay', label: 'Command check interval (seconds)', type: 'int', min: 1,
      help: 'How often to ask an *arr whether a search command has finished.' },
    { key: 'command_wait_attempts', label: 'Command check attempts', type: 'int', min: 1,
      help: 'How many times to check a search command before giving up on waiting for it.' },
    { key: 'max_download_queue_size', label: 'Max download queue', type: 'int', min: -1,
      help: 'Skip a cycle while the download queue has at least this many items. -1 turns the check off. Instances can override it.' },
  ];
  // NOTIFY-05/06
  const notify: Field<Key>[] = [
    { key: 'public_url', label: 'Public URL', type: 'text', placeholder: 'https://huntarr.example.com',
      help: 'RnHuntarr\'s address as you open it, so notifications can link to the right page. Leave empty for no links.' },
    { key: 'notify_offline_minutes', label: 'Offline delay (minutes)', type: 'int', min: 5, max: 120,
      help: 'How long an app must be unreachable before "App offline" is sent (5 to 120), so a restart doesn\'t notify.' },
  ];
  const retention: Field<Key>[] = [
    { key: 'history_retention_days', label: 'Keep history for (days)', type: 'int', min: 1, max: 3650,
      help: 'History older than this is deleted once a day (1 to 3650 days).' },
  ];
  const downloads: Field<Key>[] = [
    { key: 'daily_download_limit_gb', label: 'Daily download limit (GB)', type: 'int', min: 0, max: 100000,
      help: 'Stop searching for the rest of the day once your SABnzbd instances have downloaded this much today (SABnzbd\'s own "today" total). Searching resumes at midnight. 0 turns the limit off.' },
  ];
  // ENC-01: re-encoding Lidarr files; every option starts off.
  const encodingOn: Field<Key>[] = [
    { key: 'encoding_enabled', label: 'Enable encoding', type: 'bool',
      help: 'Lets you re-encode Lidarr track files with ffmpeg, from an album page or automatically, and shows the Encoder queue in the menu.' },
  ];
  const encodingBackup: Field<Key>[] = [
    { key: 'encoding_backup', label: 'Back up originals', type: 'bool',
      help: 'Move each original file to the backup folder (same path below it) instead of deleting it, so it can be restored from the Encoder page or the album page.' },
  ];
  const encodingAuto: Field<Key>[] = [
    { key: 'encoding_auto', label: 'Encode new tracks automatically', type: 'bool',
      help: 'Every minute, queue the tracks Lidarr imported since the last check (with a backup first, if backups are on). Your existing library is not queued.' },
    // ENC-15
    { key: 'encoding_parallel', label: 'Parallel audio encoders', type: 'int', min: 1, max: 8,
      help: 'How many music files are encoded at the same time (1–8). Each one uses about one CPU core. Video has its own setting.' },
  ];
  get<EncodingStatus>('/api/encoding/status').then((s) => (encodingStatus = s)).catch(() => {});

  const allFields = [...system, ...stateful, ...security, ...advanced, ...retention, ...downloads];

  // UI-07: one form split into tabs; Save covers every tab, and a tab with an error is marked.
  type Tab = 'general' | 'state' | 'discover' | 'encoding' | 'notifications' | 'security' | 'advanced';
  const tabs = [['general', 'General'], ['state', 'Search state'], ['discover', 'Discover'], ['encoding', 'Encoding'],
    ['notifications', 'Notifications'], ['security', 'Security'], ['advanced', 'Advanced']] as const;
  // ENC-22: /settings#encoding (or any tab's id) opens that tab
  let tab = $state<Tab>(tabs.find(([id]) => id === location.hash.slice(1))?.[0] ?? 'general');
  const tabOf: Record<string, Tab> = Object.fromEntries([
    ...[...system, ...retention, ...downloads].map((f) => [f.key, 'general']),
    ['tmdb_api_key', 'discover'],
    ...['encoding_enabled', 'encoding_format', 'encoding_quality', 'encoding_backup', 'encoding_auto', 'encoding_parallel', 'video_encoding_sonarr', 'video_preset_sonarr',
      'video_encoding_radarr', 'video_preset_radarr', 'video_all_audio', 'video_all_subtitles',
      'video_keep_smaller', 'video_parallel', 'video_auto_sonarr', 'video_auto_radarr', 'video_arr_path_sonarr', 'video_local_path_sonarr',
      'video_arr_path_radarr', 'video_local_path_radarr'].map((k) => [k, 'encoding']),
    ...stateful.map((f) => [f.key, 'state']),
    ...notify.map((f) => [f.key, 'notifications']),
    ...[...security.map((f) => f.key), 'trusted_proxies'].map((k) => [k, 'security']),
    ...advanced.map((f) => [f.key, 'advanced']),
  ]);

  let saved = $state<General | null>(null);
  let draft = $state<General | null>(null);
  let proxies = $state(''); // trusted_proxies, one per line
  let info = $state<SystemInfo | null>(null);
  let summary = $state<Summary | null>(null);
  let loadError = $state('');
  let errors = $state<Record<string, string[]>>({});
  let status = $state('');
  let stateNote = $state('');
  // CACHE-09: the library pages answer from RnHuntarr's cache; this makes every next visit ask the *arrs.
  let cacheNote = $state('');
  async function clearCache() {
    try {
      await api('DELETE', '/api/library-cache');
      cacheNote = 'Library cache cleared.';
    } catch (e) {
      cacheNote = message(e);
    }
  }
  let busy = $state(false);
  let limit = $state<DailyLimit | null>(null);
  let encodingStatus = $state<EncodingStatus | null>(null);
  const formatOf = (key: string | undefined) => encodingStatus?.formats.find((f) => f.key === key);
  const encodingFormat = $derived<Field<Key>[]>([
    { key: 'encoding_format', label: 'Format', type: 'select',
      help: 'The format files are encoded to. Only lossless files (FLAC, ALAC, WAV, AIFF, APE, WavPack) are encoded; lossy files and files already in this format are skipped.',
      options: encodingStatus ? encodingStatus.formats.map((f) => [f.key, f.label] as [string, string]) : [[draft?.encoding_format ?? '', draft?.encoding_format ?? '']] },
    { key: 'encoding_quality', label: 'Quality', type: 'select',
      help: 'The quality preset for the chosen format.',
      options: formatOf(draft?.encoding_format)?.qualities.map((q) => [q.key, q.label] as [string, string]) ?? [[draft?.encoding_quality ?? '', draft?.encoding_quality ?? '']] },
  ]);
  // VENC-01/03: per app, on or off and one of HandBrake's presets (the list comes from the HandBrakeCLI RnHuntarr runs).
  const presetOf = (name: string | undefined) => encodingStatus?.presets.find((p) => p.name === name);
  // VENC-13: hardware presets show only when HandBrake found that GPU encoder (the chosen one stays listed, marked).
  const presetOptions = (current: string | undefined): [string, string][] => {
    const list = (encodingStatus?.presets ?? []).filter((p) => p.available || p.name === current)
      .map((p) => [p.name, `${p.category}: ${p.name}${p.available ? '' : ' (no GPU found)'}`] as [string, string]);
    return current && !list.some(([v]) => v === current) ? [[current, current], ...list] : list;
  };
  const videoFields = (app: 'sonarr' | 'radarr', what: string): Field<Key>[] => [
    { key: `video_encoding_${app}`, label: `Encode ${what}`, type: 'bool',
      help: `Lets you encode ${what} with HandBrake to the video folder, from the library pages, and shows the Encoder queue in the menu. The originals are left as they are.` },
    { key: `video_preset_${app}`, label: 'Preset', type: 'select',
      help: presetOf(draft?.[`video_preset_${app}`])?.description || 'The HandBrake preset files are encoded with.',
      options: presetOptions(draft?.[`video_preset_${app}`]) },
    { key: `video_auto_${app}`, label: 'Encode new imports automatically', type: 'bool',
      help: `Every minute, queue the files ${app === 'sonarr' ? 'Sonarr' : 'Radarr'} imported since the last check. Your existing library is not queued.` },
    // VENC-16: Sonarr's /media/tv is RnHuntarr's /tv.
    { key: `video_arr_path_${app}`, label: `${app === 'sonarr' ? 'Sonarr' : 'Radarr'}'s folder`, type: 'text',
      placeholder: app === 'sonarr' ? '/media/tv' : '/media/movies',
      help: `Where ${app === 'sonarr' ? 'Sonarr' : 'Radarr'} keeps its files (its root folder), when that isn't the path RnHuntarr has it at. Leave empty when both use the same path.` },
    { key: `video_local_path_${app}`, label: 'Same folder in RnHuntarr', type: 'text', placeholder: app === 'sonarr' ? '/tv' : '/movies',
      help: `Where that folder is mounted in RnHuntarr's container. Every ${app === 'sonarr' ? 'Sonarr' : 'Radarr'} path under its folder is read from here.` },
  ];
  // VENC-09: HandBrake's presets keep one audio track and no subtitles; these keep them all.
  const videoTracks: Field<Key>[] = [
    { key: 'video_all_audio', label: 'Keep every audio track', type: 'bool',
      help: 'Encode all audio tracks (other languages, commentary), not only the first.' },
    { key: 'video_all_subtitles', label: 'Keep subtitles', type: 'bool',
      help: 'Keep every subtitle track, never burned into the picture. MP4 can\'t hold picture subtitles (Blu-ray PGS): use an MKV preset to keep those.' },
    { key: 'video_keep_smaller', label: 'Keep only if smaller', type: 'bool',
      help: 'Discard an encode that comes out no smaller than the original (the file is marked Skipped, and isn\'t queued again with the same preset).' },
    // VENC-17
    { key: 'video_parallel', label: 'Parallel video encoders', type: 'int', min: 1, max: 4,
      help: 'How many Sonarr and Radarr files are encoded at the same time (1–4). HandBrake already uses every CPU core for one file, so more mostly helps with a GPU preset.' },
  ];

  // VENC-14: encoded copies whose original is gone (upgraded, renamed or deleted in Sonarr or Radarr).
  let leftovers = $state<{ files: { path: string; size: number }[]; size: number } | null>(null);
  let leftoverNote = $state<{ ok: boolean; text: string } | null>(null);
  let leftoverBusy = $state(false);
  let leftoverConfirm = $state(false);
  async function findLeftovers() {
    leftoverBusy = true;
    try {
      leftovers = await get('/api/encoding/leftovers');
      leftoverNote = leftovers!.files.length ? null : { ok: true, text: 'No leftover copies: every encoded file still has its original.' };
    } catch (e) {
      leftoverNote = { ok: false, text: message(e) };
    } finally {
      leftoverBusy = false;
    }
  }
  async function deleteLeftovers(e: SubmitEvent) {
    e.preventDefault();
    leftoverBusy = true;
    try {
      const r = await api<{ deleted: number; freed: number }>('DELETE', '/api/encoding/leftovers');
      leftoverNote = { ok: true, text: `Deleted ${r.deleted} leftover ${r.deleted === 1 ? 'copy' : 'copies'}, freeing ${bytes(r.freed)}.` };
      leftoverConfirm = false;
      leftovers = null;
    } catch (err) {
      leftoverNote = { ok: false, text: message(err) };
    } finally {
      leftoverBusy = false;
    }
  }
  const sonarrVideo = $derived(videoFields('sonarr', 'Sonarr episodes'));
  const radarrVideo = $derived(videoFields('radarr', 'Radarr movies'));

  // A new format starts at its first (default) quality.
  $effect(() => {
    const format = formatOf(draft?.encoding_format);
    if (draft && format && !format.qualities.some((q) => q.key === draft!.encoding_quality)) draft.encoding_quality = format.qualities[0].key;
  });

  const proxyList = (text: string) => text.split(/[\s,]+/).map((p) => p.trim()).filter(Boolean);
  const current = $derived(draft ? normalise({ ...draft, trusted_proxies: proxyList(proxies) }) : null);
  const local = $derived(draft ? checkFields(allFields, draft) : {});
  // SDISC-01: write-only; empty keeps the saved key
  let tmdbKey = $state('');
  const keys = $derived(tmdbKey.trim() ? { tmdb_api_key: tmdbKey.trim() } : {});
  const dirty = $derived(!!current && !!saved && (!same(current, saved) || Object.keys(keys).length > 0));
  $effect(() => setDirty('settings', dirty));
  onDestroy(() => setDirty('settings', false));

  function take(general: General) {
    saved = general;
    draft = structuredClone(general);
    proxies = general.trusted_proxies.join('\n');
    tmdbKey = '';
  }

  function loadLimit() {
    get<DailyLimit>('/api/sabnzbd/daily-limit').then((l) => (limit = l)).catch(() => (limit = null));
  }
  loadLimit();

  async function loadSummary() {
    try {
      summary = await get<Summary>('/api/state/summary');
    } catch (e) {
      stateNote = message(e);
    }
  }

  Promise.all([get<General>('/api/settings/general'), get<SystemInfo>('/api/system/info')])
    .then(([g, i]) => {
      take(g);
      info = i;
    })
    .catch((e) => (loadError = message(e)));
  loadSummary();

  async function save(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    errors = {};
    status = '';
    try {
      take(await put<General>('/api/settings/general', { ...current, ...keys }));
      status = 'Saved.';
      await refreshSession(); // a new sign-in mode applies at once (user menu, sign-in page, setup wizard)
      loadSummary(); // the cool-down length may have changed
      loadLimit();
      loadEncoding().catch(() => {}); // the Encoder menu link follows the switch at once
    } catch (e) {
      status = message(e);
      if (e instanceof ApiError) errors = e.fields;
    } finally {
      busy = false;
    }
  }

  function reset() {
    if (saved) take(saved);
    errors = {};
    status = '';
  }

  let resettingState = $state(false); // MOB-27: asked in the app's Modal (UI-06)

  async function resetAllState(e: SubmitEvent) {
    e.preventDefault();
    resettingState = false;
    try {
      const r = await post<{ deleted: number }>('/api/state/reset');
      stateNote = `Search state reset (${r.deleted} ${r.deleted === 1 ? 'item' : 'items'} forgotten).`;
    } catch (e) {
      stateNote = message(e);
    }
    loadSummary();
  }

  const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : '—');
  const fieldErrors = $derived({ ...local, ...errors });
  // ENC-23: the Encoding tab's sub-tabs, one per app plus what Sonarr and Radarr share; a sub-tab with an error is marked.
  type EncTab = 'lidarr' | 'sonarr' | 'radarr' | 'video';
  const encTabs = [['lidarr', 'Lidarr · music'], ['sonarr', 'Sonarr · TV'], ['radarr', 'Radarr · movies'], ['video', 'Shared video']] as const;
  let encTab = $state<EncTab>('lidarr');
  const encTabOf = (k: string): EncTab | null => tabOf[k] !== 'encoding' ? null
    : k.startsWith('encoding_') ? 'lidarr' : k.endsWith('_sonarr') ? 'sonarr' : k.endsWith('_radarr') ? 'radarr' : 'video';
  const encFlagged = $derived([...new Set(Object.keys(fieldErrors).map(encTabOf).filter((t) => t !== null))]);
  const flagged = $derived([...new Set(Object.keys(fieldErrors).map((k) => tabOf[k]).filter(Boolean))]);

  // UI-41: find a setting by its name or help text: picking one opens its tab (and Encoding sub-tab), then scrolls to it.
  let find = $state('');
  const findable = $derived([system, downloads, retention, encodingOn, encodingFormat, encodingAuto, encodingBackup, sonarrVideo, radarrVideo,
    videoTracks, stateful, security, notify, advanced].flat().map((f) => ({ key: f.key as string, label: f.label, help: f.help }))
    .concat([{ key: 'tmdb_api_key', label: 'TMDB API key', help: 'Discover suggestions from TMDB' }]));
  const found = $derived.by(() => {
    const words = find.toLowerCase().split(/\s+/).filter(Boolean);
    if (!words.length) return [];
    return findable.filter((f) => tabOf[f.key] && words.every((w) => `${f.label} ${f.help}`.toLowerCase().includes(w))).slice(0, 8);
  });
  const tabName = (k: string) => tabs.find(([id]) => id === tabOf[k])?.[1] ?? '';
  async function goTo(key: string) {
    tab = tabOf[key];
    encTab = encTabOf(key) ?? encTab;
    find = '';
    await tick();
    const field = document.getElementById(`settings-${key}`);
    field?.scrollIntoView({ block: 'center' });
    field?.focus({ preventScroll: true });
  }
</script>

<h1>Settings</h1>

{#if loadError}
  <LoadError text={loadError} />
{:else if !draft}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <div class="find">
    <input type="search" bind:value={find} placeholder="Find a setting" aria-label="Find a setting"
      onkeydown={(e) => { if (e.key === 'Enter' && found.length) { e.preventDefault(); goTo(found[0].key); } }} />
    {#if find.trim()}
      <ul class="found card" aria-label="Matching settings">
        {#each found as f (f.key)}
          <li><button type="button" class="link" onclick={() => goTo(f.key)}>{f.label} <span class="muted small">· {tabName(f.key)}</span></button></li>
        {:else}
          <li class="muted small">No setting matches.</li>
        {/each}
      </ul>
    {/if}
  </div>
  <Tabs {tabs} bind:active={tab} label="Settings" {flagged} />
  <!-- NOTIFY-01: targets have their own forms, so they sit outside the settings form -->
  {#if tab === 'notifications'}<NotifyTargets />{/if}
  <!-- Panels are hidden, not removed, so every tab's fields stay in the form. -->
  <form class="settings" onsubmit={save}>
    <div class="panel" role="tabpanel" id="panel-general" aria-labelledby="tab-general" hidden={tab !== 'general'}>
    <fieldset class="card">
      <legend>System</legend>
      <SearchFields fields={system} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      {#if info}
        <p class="muted small">
          Server time {new Date(info.server_time).toLocaleString()} · time zone {info.timezone} · version {info.version}
          · database {info.database === 'mariadb' ? 'MariaDB' : 'SQLite'}
        </p>
      {/if}
    </fieldset>

    <fieldset class="card">
      <legend>Downloads</legend>
      <SearchFields fields={downloads} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      {#if limit && limit.limit_gb > 0}
        <p class="small" class:muted={!limit.reached} class:warning={limit.reached}>
          {#if limit.error}
            Can't check today's downloads ({limit.error}), so searching carries on.
          {:else if limit.reached}
            Limit reached: {bytes(limit.downloaded ?? 0)} of {limit.limit_gb} GB downloaded today. Searching resumes
            {limit.resumes_at ? new Date(limit.resumes_at).toLocaleString([], { weekday: 'short', hour: '2-digit', minute: '2-digit' }) : 'tomorrow'}.
          {:else}
            Downloaded today: {bytes(limit.downloaded ?? 0)} of {limit.limit_gb} GB.
          {/if}
        </p>
      {/if}
    </fieldset>

    <fieldset class="card">
      <legend>History</legend>
      <SearchFields fields={retention} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
    </fieldset>

    <fieldset class="card">
      <legend>Library cache</legend>
      <p class="muted small">
        Library pages show what Sonarr, Radarr and Lidarr last said, then check for changes. Changes made in RnHuntarr and
        imports show up at once; others (a monitored flag or a title changed in the *arr) after a minute, or at once with
        a page's reload button.
      </p>
      <div class="actions">
        <button type="button" onclick={clearCache}>Clear library cache</button>
        {#if cacheNote}<span class="small" role="status">{cacheNote}</span>{/if}
      </div>
    </fieldset>
    </div>

    <div class="panel" role="tabpanel" id="panel-discover" aria-labelledby="tab-discover" hidden={tab !== 'discover'}>
    <fieldset class="card">
      <legend>Discover</legend>
      <p class="muted small">The Sonarr Discover tab on Home suggests shows like the ones you added last, from TMDB. It needs a free TMDB API key.</p>
      <label class="field" for="settings-tmdb_api_key">
        <span>TMDB API key <Help text="Sonarr's Discover tab suggests shows like the ones you added last, from TMDB. Get a free key (or read access token) at themoviedb.org/settings/api." /></span>
        <input id="settings-tmdb_api_key" type="password" autocomplete="off" bind:value={tmdbKey}
          placeholder={draft.has_tmdb_api_key ? 'Saved (leave empty to keep)' : 'Paste the API key'} />
      </label>
      {#if fieldErrors.tmdb_api_key}<p class="error small">{fieldErrors.tmdb_api_key[0]}</p>{/if}
      <p class="muted small">Lidarr's Discover tab needs no key: its suggestions come from ListenBrainz.</p>
    </fieldset>
    </div>

    <div class="panel" role="tabpanel" id="panel-encoding" aria-labelledby="tab-encoding" hidden={tab !== 'encoding'}>
    <!-- Settings → Encoding: one sub-tab per app, then what Sonarr and Radarr share (ENC-23); hidden, not removed, so Save keeps every field. -->
    <div class="card app-card tab-card"><Tabs tabs={encTabs} bind:active={encTab} label="Encoding" prefix="enc-settings-" flagged={encFlagged} /></div>
    <div role="tabpanel" id="enc-settings-panel-lidarr" aria-labelledby="enc-settings-tab-lidarr" hidden={encTab !== 'lidarr'}><fieldset class="card">
      <legend>Lidarr · music</legend>
      <p class="muted small">Re-encode Lidarr track files to another format with ffmpeg. RnHuntarr must see your music folder
        <strong>read-write</strong>, at the same path Lidarr uses. Once a file is encoded, Lidarr rescans its folder to pick it up.</p>
      {#if encodingStatus && !encodingStatus.ffmpeg}
        <p class="warning">ffmpeg isn't installed, so files can't be encoded. The Docker image includes it; elsewhere, install ffmpeg or set FFMPEG_PATH and FFPROBE_PATH.</p>
      {:else if encodingStatus}
        <p class="muted small">{encodingStatus.ffmpeg}</p>
      {/if}
      <SearchFields fields={encodingOn} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      <SearchFields fields={encodingFormat} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      <p class="warning small">If an album's quality profile in Lidarr doesn't accept {formatOf(draft.encoding_format)?.label ?? 'the new format'},
        Lidarr (and RnHuntarr's upgrade search) will see the encoded files as below the cutoff and download the album again.
        Use a profile that accepts the format you encode to.</p>
      <SearchFields fields={encodingAuto} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      <h3 class="sub">Backups</h3>
      <SearchFields fields={encodingBackup} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      {#if encodingStatus}
        <p class="small" class:muted={encodingStatus.backup_writable} class:warning={!encodingStatus.backup_writable}>
          Backup folder: {encodingStatus.backup_dir}{encodingStatus.backup_writable ? '' : ' (not writable: mount a folder there, read-write)'}
        </p>
      {/if}
      <p class="muted small">Without backups the original is deleted once its encoded file is in place. Backups are kept until you restore
        or delete them yourself.</p>
    </fieldset></div>
    <div role="tabpanel" id="enc-settings-panel-sonarr" aria-labelledby="enc-settings-tab-sonarr" hidden={encTab !== 'sonarr'}><fieldset class="card">
      <legend>Sonarr · TV</legend>
      <p class="muted small">Encode Sonarr episodes with HandBrake to the video folder's <code>tv</code> folder. The originals are only read.</p>
      <SearchFields fields={sonarrVideo} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
    </fieldset></div>
    <div role="tabpanel" id="enc-settings-panel-radarr" aria-labelledby="enc-settings-tab-radarr" hidden={encTab !== 'radarr'}><fieldset class="card">
      <legend>Radarr · movies</legend>
      <p class="muted small">Encode Radarr movies with HandBrake to the video folder's <code>movies</code> folder. The originals are only read.</p>
      <SearchFields fields={radarrVideo} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
    </fieldset></div>
    <div role="tabpanel" id="enc-settings-panel-video" aria-labelledby="enc-settings-tab-video" hidden={encTab !== 'video'}><fieldset class="card">
      <legend>Sonarr and Radarr · shared</legend>
      <p class="muted small">How HandBrake encodes for both, and where the copies go. Each copy keeps its file's place below its show or movie folder.</p>
      {#if encodingStatus && !encodingStatus.hand_brake}
        <p class="warning">HandBrakeCLI isn't installed, so episodes and movies can't be encoded. The Docker image includes it; elsewhere, install it or set HANDBRAKE_PATH.</p>
      {:else if encodingStatus}
        <p class="muted small">{encodingStatus.hand_brake}</p>
      {/if}
      {#if encodingStatus}
        <p class="small" class:muted={encodingStatus.video_writable} class:warning={!encodingStatus.video_writable}>
          Video folder: {encodingStatus.video_dir}{encodingStatus.video_writable ? '' : ' (not writable: mount a folder there, read-write)'}
        </p>
      {/if}
      <SearchFields fields={videoTracks} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      <p class="muted small">For a GPU (NVIDIA NVENC or Intel Quick Sync), pass it to the container: HandBrake's hardware presets show up once it finds one.</p>
      <h3 class="sub">Leftover copies</h3>
      <p class="muted small">When Sonarr or Radarr upgrades, renames or deletes a file, its encoded copy stays in the video folder. Find the copies
        whose original is gone, and delete them (with any folders that leaves empty).</p>
      <div class="actions">
        <button type="button" disabled={leftoverBusy} onclick={findLeftovers}>Find leftover copies</button>
        {#if leftovers?.files.length}
          <button type="button" class="danger" disabled={leftoverBusy} onclick={() => (leftoverConfirm = true)}>Delete {leftovers.files.length}</button>
        {/if}
      </div>
      {#if leftovers?.files.length}
        <p class="small">{leftovers.files.length} {leftovers.files.length === 1 ? 'copy' : 'copies'} ({bytes(leftovers.size)}) without an original:</p>
        <ul class="small muted leftovers">
          {#each leftovers.files.slice(0, 50) as f (f.path)}<li>{f.path} · {bytes(f.size)}</li>{/each}
          {#if leftovers.files.length > 50}<li>… and {leftovers.files.length - 50} more</li>{/if}
        </ul>
      {/if}
      {#if leftoverNote}<p class="small" class:error={!leftoverNote.ok} class:ok={leftoverNote.ok} role="status">{leftoverNote.text}</p>{/if}
    </fieldset></div>
    </div>

    <div class="panel" role="tabpanel" id="panel-state" aria-labelledby="tab-state" hidden={tab !== 'state'}>
    <fieldset class="card">
      <legend>Stateful management</legend>
      <SearchFields fields={stateful} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      {#if summary}
        {#if summary.instances.length === 0}
          <p class="muted small">No instances yet.</p>
        {:else}
          <div class="table-wrap">
            <table class="small stack">
              <thead><tr><th>Instance</th><th>Tracked items</th><th>In cool-down</th><th>Next item eligible</th></tr></thead>
              <tbody>
                {#each summary.instances as row (row.instance_id)}
                  <tr>
                    <td class="primary">{appTitles[row.app] ?? row.app} · {row.name}</td>
                    <td data-label="Tracked">{row.tracked}</td>
                    <td data-label="In cool-down">{row.in_cooldown}</td>
                    <td data-label="Next eligible">{when(row.next_eligible_at)}</td>
                  </tr>
                {/each}
              </tbody>
            </table>
          </div>
        {/if}
      {/if}
      <div class="actions">
        <button type="button" class="danger" onclick={() => (resettingState = true)}>Reset all state</button>
        {#if stateNote}<span class="small" role="status">{stateNote}</span>{/if}
      </div>
    </fieldset>
    </div>

    <div class="panel" role="tabpanel" id="panel-security" aria-labelledby="tab-security" hidden={tab !== 'security'}>
    <fieldset class="card">
      <legend>Security</legend>
      <SearchFields fields={security} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      {#if draft.auth_mode === 'no_login'}
        <p class="warning">Anyone who can reach this address gets full control, including your *arr API keys. Only choose this behind an authenticating proxy.</p>
      {/if}
      {#if draft.auth_mode === 'local_bypass'}
        <p class="muted small">No sign-in from 127.x, 10.x, 172.16–31.x, 192.168.x and local IPv6 addresses. Behind a reverse proxy, add it under trusted proxies, or every visitor counts as remote.</p>
      {/if}
      <label class="field" for="settings-trusted_proxies">
        <span>Trusted proxy IPs/CIDRs <Help text="Reverse proxies allowed to tell RnHuntarr the real client address (X-Forwarded-For). One per line, e.g. 172.18.0.0/16. Leave empty if you use no proxy." /></span>
        <textarea id="settings-trusted_proxies" rows="3" bind:value={proxies} placeholder="One per line"></textarea>
      </label>
      {#if fieldErrors.trusted_proxies}<p class="error small">{fieldErrors.trusted_proxies[0]}</p>{/if}
    </fieldset>
    </div>

    <div class="panel" role="tabpanel" id="panel-notifications" aria-labelledby="tab-notifications" hidden={tab !== 'notifications'}>
    <fieldset class="card">
      <legend>All targets</legend>
      <SearchFields fields={notify} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
    </fieldset>
    </div>

    <div class="panel" role="tabpanel" id="panel-advanced" aria-labelledby="tab-advanced" hidden={tab !== 'advanced'}>
    <fieldset class="card">
      <legend>Advanced</legend>
      <SearchFields fields={advanced} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
    </fieldset>
    </div>

    <div class="actions save-bar">
      <button class="primary" disabled={!dirty || busy || Object.keys(local).length > 0}>Save</button>
      <button type="button" disabled={!dirty || busy} onclick={reset}>Reset</button>
      {#if status}<span class="small" class:error={status !== 'Saved.'} role="status">{status}</span>{/if}
    </div>
  </form>
{/if}

<Modal bind:open={resettingState} title="Reset all state">
  <form onsubmit={resetAllState}>
    <p>Reset the search state of every instance? Every item becomes eligible to be searched again.</p>
    <div class="actions">
      <button type="button" onclick={() => (resettingState = false)}>Cancel</button>
      <button class="danger">Reset</button>
    </div>
  </form>
</Modal>

<Modal bind:open={leftoverConfirm} title="Delete leftover copies">
  <form onsubmit={deleteLeftovers}>
    <p>Delete {leftovers?.files.length ?? 0} encoded {leftovers?.files.length === 1 ? 'copy' : 'copies'} ({bytes(leftovers?.size ?? 0)}) whose original is gone?</p>
    <p class="muted small">Only copies in the video folder are deleted, never a Sonarr or Radarr file. This can't be undone.</p>
    <div class="actions">
      <button type="button" onclick={() => (leftoverConfirm = false)}>Cancel</button>
      <button class="danger" disabled={leftoverBusy}>Delete copies</button>
    </div>
  </form>
</Modal>

<style>
  h3.sub { font-size: 0.95rem; margin: 1.25rem 0 0.25rem; padding-top: 1rem; border-top: 1px solid var(--border); }
  .leftovers { max-height: 14rem; overflow: auto; padding-left: 1.2rem; word-break: break-all; }
  .settings { gap: 1rem; max-width: 60rem; }
  .panel:not([hidden]) { display: grid; gap: 1rem; }
  .tab-card { margin-bottom: 0; }
  .save-bar { position: sticky; bottom: 0; background: var(--bg); padding: 0.75rem 0 calc(0.75rem + env(safe-area-inset-bottom)); /* MOB-20 */ border-top: 1px solid var(--border); }
  .find { position: relative; max-width: 28rem; margin-bottom: 0.75rem; }
  .find input { width: 100%; }
  .found { position: absolute; z-index: 5; left: 0; right: 0; margin: 0.25rem 0 0; padding: 0.4rem 0.75rem; list-style: none; }
  .found li { padding: 0.15rem 0; }
  .found button { text-align: left; }
</style>
