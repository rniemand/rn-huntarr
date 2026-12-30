<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { toast } from '../lib/toast.svelte';
  import { onDestroy, tick } from 'svelte';
  import { api, get, post, put, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { session, refreshSession } from '../lib/session.svelte';
  import { appTitles, checkFields, normalise, same, type AppName, type Field } from '../lib/settings';
  import { system, stateful, security, advanced, notify, retention, backups, downloads, playing, encodingOn, encodingBackup, encodingAuto, encodingWait, encodingLimits, encodingDepth, videoTracks, parallel, containers, removals, allFields,
    tabs, tabOf, findSettings, type General, type Key, type Tab } from '../lib/settingsFields';
  import IconButton from '../components/IconButton.svelte';
  import { saveFile } from '../lib/icons';
  import FindDevices from '../components/FindDevices.svelte';
  import SharedTvs from '../components/SharedTvs.svelte';
  import SearchFields from '../components/SearchFields.svelte';
  import Help from '../components/Help.svelte';
  import Tabs from '../components/Tabs.svelte';
  import RemoteToggle from '../components/RemoteToggle.svelte';
  import Modal from '../components/Modal.svelte';
  import NotifyTargets from '../components/NotifyTargets.svelte';
  import ApiKeys from '../components/ApiKeys.svelte';
  import SummaryKey from '../components/SummaryKey.svelte';
  import { bytes, type DailyLimit } from '../lib/sabnzbd';
  import { loadEncoding } from '../lib/encoding.svelte';
  import Count from '../components/Count.svelte';
  import { formatCount } from '../lib/count';

  // UI-04: one form over GET/PUT /api/settings/general, plus the STATE-06 summary and STATE-05 reset all.
  interface EncodingStatus {
    ffmpeg: string | null; backup_dir: string; backup_writable: boolean;
    formats: { key: string; label: string; extension: string; lossless: boolean; qualities: { key: string; label: string }[] }[];
    hand_brake: string | null; video_dir: string; video_writable: boolean;
    presets: { category: string; name: string; description: string; container: string; available: boolean }[];
  }
  interface StateRow { instance_id: string; app: AppName; name: string; tracked: number; in_cooldown: number; next_eligible_at: string | null }
  interface Summary { research_after_hours: number; instances: StateRow[] }
  interface SystemInfo { version: string; server_time: string; timezone: string; uptime_seconds: number; database: 'sqlite' | 'mariadb'; restore_problem: string | null }

  get<EncodingStatus>('/api/encoding/status').then((s) => (encodingStatus = s)).catch(() => {});


  // ENC-22: /settings#encoding (or any tab's id) opens that tab
  let tab = $state<Tab>(tabs.find(([id]) => id === location.hash.slice(1))?.[0] ?? 'general');
  let saved = $state<General | null>(null);
  let draft = $state<General | null>(null);
  let proxies = $state(''); // trusted_proxies, one per line
  let info = $state<SystemInfo | null>(null);
  let summary = $state<Summary | null>(null);
  let loadError = $state('');
  let errors = $state<Record<string, string[]>>({});
  let status = $state('');
  // USERS-06: with other accounts, everyone signs in
  const securityFields = $derived(session.otherAccounts ? security.map((f) => (f.type === 'select' && f.key === 'auth_mode'
    ? { ...f, options: f.options.slice(0, 1), help: 'Everyone signs in. To choose another way, remove the other accounts first (Users).' } : f)) : security);
  // CACHE-09: the library pages answer from RnHuntarr's cache; this makes every next visit ask the *arrs.
  async function clearCache() {
    try {
      await api('DELETE', '/api/library-cache');
      toast('Library cache cleared.');
    } catch (e) {
      toast(message(e), false);
    }
  }
  let busy = $state(false);
  let limit = $state<DailyLimit | null>(null);
  let encodingStatus = $state<EncodingStatus | null>(null);
  const formatOf = (key: string | undefined) => encodingStatus?.formats.find((f) => f.key === key);
  const encodingFormat = $derived<Field<Key>[]>([
    { key: 'encoding_format', label: 'Format', type: 'select',
      help: 'The format files are encoded to. After a change, files in another format or quality show up in Lidarr\'s Encode candidates. They are encoded from the original in the backup folder when there is one. Lossy files are never encoded to FLAC or ALAC, except from such an original.',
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
      help: `Lets you encode ${what} with HandBrake to the video folder, from the library pages, and shows them under Jobs in the menu. The originals are left as they are.` },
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
      leftoverNote = { ok: true, text: `Deleted ${formatCount(r.deleted)} leftover ${r.deleted === 1 ? 'copy' : 'copies'}, freeing ${bytes(r.freed)}.` };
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
  let subtitlesKey = $state(''); // SUBS-02, the same
  let subtitlesPassword = $state('');
  const keys = $derived({
    ...(tmdbKey.trim() && { tmdb_api_key: tmdbKey.trim() }),
    ...(subtitlesKey.trim() && { open_subtitles_api_key: subtitlesKey.trim() }),
    ...(subtitlesPassword && { open_subtitles_password: subtitlesPassword }),
  });
  const dirty = $derived(!!current && !!saved && (!same(current, saved) || Object.keys(keys).length > 0));
  $effect(() => setDirty('settings', dirty));
  onDestroy(() => setDirty('settings', false));

  function take(general: General) {
    saved = general;
    draft = structuredClone(general);
    proxies = general.trusted_proxies.join('\n');
    tmdbKey = subtitlesKey = subtitlesPassword = '';
  }

  function loadLimit() {
    get<DailyLimit>('/api/sabnzbd/daily-limit').then((l) => (limit = l)).catch(() => (limit = null));
  }
  loadLimit();

  async function loadSummary() {
    try {
      summary = await get<Summary>('/api/state/summary');
    } catch (e) {
      toast(message(e), false);
    }
  }

  Promise.all([get<General>('/api/settings/general'), get<SystemInfo>('/api/system/info')])
    .then(([g, i]) => {
      take(g);
      info = i;
      if (tabOf[location.hash.slice(1)]) tick().then(openHash);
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
      loadEncoding().catch(() => {}); // the library pages' Encode buttons follow the switch at once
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
      toast(`Search state reset (${formatCount(r.deleted)} ${r.deleted === 1 ? 'item' : 'items'} forgotten).`);
    } catch (e) {
      toast(message(e), false);
    }
    loadSummary();
  }

  // OPS-11: the zips in the backups folder
  interface SavedBackup { name: string; size: number; saved_at: string }
  let savedBackups = $state<SavedBackup[]>([]);
  let savedError = $state('');
  const loadSaved = () => get<SavedBackup[]>('/api/system/backups').then((b) => { savedBackups = b; savedError = ''; }).catch((e) => (savedError = message(e)));
  loadSaved();

  // OPS-12
  let deletingBackup = $state<SavedBackup | null>(null);
  let deletingNow = $state(false);
  let deleteBackupError = $state('');
  async function deleteBackup(e: SubmitEvent) {
    e.preventDefault();
    const name = deletingBackup!.name;
    deletingNow = true;
    deleteBackupError = '';
    try {
      await api('DELETE', `/api/system/backups/${encodeURIComponent(name)}`);
      savedBackups = savedBackups.filter((b) => b.name !== name);
      deletingBackup = null;
      toast(`Deleted ${name}.`);
    } catch (err) {
      deleteBackupError = message(err);
    } finally {
      deletingNow = false;
    }
  }

  // OPS-10: the server checks the file, stops, and swaps the data as it starts again; then this page reloads.
  let backupInput = $state<HTMLInputElement>();
  let backupFile = $state<File | SavedBackup | null>(null);
  let restoring = $state<'' | 'uploading' | 'restarting'>('');
  let restoreError = $state('');
  function pickBackup(e: Event & { currentTarget: HTMLInputElement }) {
    restoreError = '';
    backupFile = e.currentTarget.files?.[0] ?? null;
    e.currentTarget.value = ''; // so the same file can be picked again
  }
  async function restoreBackup(e: SubmitEvent) {
    e.preventDefault();
    if (!backupFile) return;
    restoring = 'uploading';
    restoreError = '';
    try {
      if (backupFile instanceof File) await post('/api/system/restore', backupFile);
      else await post(`/api/system/backups/${encodeURIComponent(backupFile.name)}/restore`);
    } catch (e) {
      restoreError = message(e);
      restoring = '';
      return;
    }
    restoring = 'restarting';
    setDirty('settings', false); // no "unsaved changes" question on the reload
    for (let down = false; ; ) {
      await new Promise((r) => setTimeout(r, 500));
      const up = await fetch('/ping', { cache: 'no-store' }).then((r) => r.ok, () => false);
      if (up && down) return location.assign('/');
      if (!up) down = true;
    }
  }

  const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : '—');
  const fieldErrors = $derived({ ...local, ...errors });
  // ENC-23: the Encoding tab's sub-tabs, one per app plus what Sonarr and Radarr share; a sub-tab with an error is marked.
  type EncTab = 'lidarr' | 'sonarr' | 'radarr' | 'video';
  const encTabs = [['lidarr', 'Lidarr · music'], ['sonarr', 'Sonarr · TV'], ['radarr', 'Radarr · movies'], ['video', 'Shared']] as const;
  let encTab = $state<EncTab>('lidarr');
  const encTabOf = (k: string): EncTab | null => tabOf[k] !== 'encoding' ? null
    : k !== 'encoding_parallel' && k.startsWith('encoding_') ? 'lidarr' : k.endsWith('_sonarr') ? 'sonarr' : k.endsWith('_radarr') ? 'radarr' : 'video';
  const encFlagged = $derived([...new Set(Object.keys(fieldErrors).map(encTabOf).filter((t) => t !== null))]);
  const flagged = $derived([...new Set(Object.keys(fieldErrors).map((k) => tabOf[k]).filter(Boolean))]);

  // UI-41: find a setting by its name or help text: picking one opens its tab (and Encoding sub-tab), then scrolls to it.
  let find = $state('');
  const found = $derived(findSettings(find));
  // UI-52: /settings#<field> opens its tab and goes to it, also while the page is open
  async function openHash() {
    const key = location.hash.slice(1);
    const id = tabs.find(([t]) => t === key)?.[0];
    if (id) tab = id;
    else if (tabOf[key]) await goTo(key);
  }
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

<svelte:window onhashchange={openHash} />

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
          <li><button type="button" class="link" onclick={() => goTo(f.key)}>{f.label} <span class="muted small">· {f.tab}</span></button></li>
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
    {#if session.mode !== 'login'}<section class="card"><RemoteToggle /></section>{/if}<!-- else on the Account page -->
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

    {#if info}
      <!-- OPS-08 -->
      <fieldset class="card" id="backup">
        <legend>Backup</legend>
          <p class="muted small">A zip of the database (settings, accounts, history, playlists) and the keys that keep you signed in. Media, covers and logs aren't in it.</p>
          <p class="warning small">Keep it private: it holds the API keys and passwords of your apps.</p>
          <div class="actions"><IconButton labelled icon={saveFile} text="Download backup" label="Download a backup of RnHuntarr's database and keys" href="/api/system/backup" />
            <button type="button" onclick={() => backupInput?.click()}>Restore backup</button>
            <input type="file" accept=".zip,application/zip" hidden aria-label="Backup to restore" bind:this={backupInput} onchange={pickBackup} /></div>
          {#if info.restore_problem}<p class="error small" role="alert">The backup wasn't restored: {info.restore_problem}</p>{/if}<!-- OPS-14 -->
          <p class="muted small">For automatic backups, add a schedule in <a href="/scheduling">Scheduling</a>.</p>
          <SearchFields fields={backups} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
          {#if savedError}<LoadError small text={`Can't list the saved backups: ${savedError}`} retry={loadSaved} />{/if}
          {#if savedBackups.length}
            <h3 class="sub">Saved backups</h3>
            <p class="muted small">The zips in RnHuntarr's <code>backups</code> folder: scheduled ones, and your data from before each restore.</p>
            <div class="table-wrap">
              <table class="small stack">
                <thead><tr><th>File</th><th>Saved</th><th>Size</th><th></th></tr></thead>
                <tbody>
                  {#each savedBackups as b (b.name)}
                    <tr>
                      <td class="primary">{b.name}</td>
                      <td data-label="Saved">{when(b.saved_at)}</td>
                      <td data-label="Size">{bytes(b.size)}</td>
                      <td><div class="actions">
                        <IconButton plain icon={saveFile} text="Download" label={`Download ${b.name}`} href={`/api/system/backups/${encodeURIComponent(b.name)}`} />
                        <button type="button" aria-label={`Restore ${b.name}`} onclick={() => { restoreError = ''; backupFile = b; }}>Restore</button>
                        <button type="button" class="danger" aria-label={`Delete ${b.name}`} onclick={() => { deleteBackupError = ''; deletingBackup = b; }}>Delete</button>
                      </div></td>
                    </tr>
                  {/each}
                </tbody>
              </table>
            </div>
          {/if}
      </fieldset>
    {/if}

    <fieldset class="card">
      <legend>Video player</legend>
      <SearchFields fields={playing} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      <!-- CAST-08: it saves them itself -->
      <FindDevices onsaved={(to) => { draft!.cast_devices = to; if (saved) saved = { ...saved, cast_devices: to }; toast('Saved.'); }} />
      <SharedTvs />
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

    <div class="panel" role="tabpanel" id="panel-subtitles" aria-labelledby="tab-subtitles" hidden={tab !== 'subtitles'}>
    <fieldset class="card">
      <legend>Subtitles</legend>
      <p class="muted small">The Missing Subs tab of the Sonarr and Radarr libraries fetches subtitles. TV subtitles come from
        <a href="https://www.gestdown.info" target="_blank" rel="noopener noreferrer">Gestdown</a>, which needs no account. Movies, and TV that Gestdown doesn't have, come from
        <a href="https://www.opensubtitles.com" target="_blank" rel="noopener noreferrer">OpenSubtitles.com</a>, with a free account.</p>
      <label class="field" for="settings-open_subtitles_api_key">
        <span>OpenSubtitles API key <Help text="Sign in at opensubtitles.com, open API consumers in your profile menu, and create a consumer: its key goes here." /></span>
        <input id="settings-open_subtitles_api_key" type="password" autocomplete="off" bind:value={subtitlesKey}
          placeholder={draft.has_open_subtitles_api_key ? 'Saved (leave empty to keep)' : 'Paste the API key'} />
      </label>
      {#if fieldErrors.open_subtitles_api_key}<p class="error small">{fieldErrors.open_subtitles_api_key[0]}</p>{/if}
      <label class="field" for="settings-open_subtitles_username">
        <span>Username <Help text="Your OpenSubtitles.com username, not your email address. Downloads then count towards your account, which allows more of them a day." /></span>
        <input id="settings-open_subtitles_username" autocomplete="off" bind:value={draft.open_subtitles_username} />
      </label>
      {#if fieldErrors.open_subtitles_username}<p class="error small">{fieldErrors.open_subtitles_username[0]}</p>{/if}
      <label class="field" for="settings-open_subtitles_password">
        <span>Password</span>
        <input id="settings-open_subtitles_password" type="password" autocomplete="new-password" bind:value={subtitlesPassword}
          placeholder={draft.has_open_subtitles_password ? 'Saved (leave empty to keep)' : ''} />
      </label>
      {#if fieldErrors.open_subtitles_password}<p class="error small">{fieldErrors.open_subtitles_password[0]}</p>{/if}
      <p class="muted small">Subtitles are saved beside the video as <code>Name.en.srt</code>, which Plex and VLC pick up. RnHuntarr needs your
        <code>/tv</code> and <code>/movies</code> folders mounted read-write for that.</p>
    </fieldset>
    </div>

    <div class="panel" role="tabpanel" id="panel-encoding" aria-labelledby="tab-encoding" hidden={tab !== 'encoding'}>
    <!-- Settings → Encoding: one sub-tab per app, then what Sonarr and Radarr share (ENC-23); hidden, not removed, so Save keeps every field. -->
    <fieldset class="card">
      <legend>Music and video</legend>
      <SearchFields fields={encodingWait} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
    </fieldset>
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
      <SearchFields fields={formatOf(draft.encoding_format)?.lossless ? [...encodingLimits, ...encodingDepth] : encodingLimits} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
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
    <div class="panel" role="tabpanel" id="enc-settings-panel-video" aria-labelledby="enc-settings-tab-video" hidden={encTab !== 'video'}><fieldset class="card">
      <legend>Jobs at the same time</legend>
      <p class="muted small">Each kind of job has its own number, and the kinds run side by side. More of them start as soon as you save; with fewer, the ones that run are finished first.</p>
      <SearchFields fields={parallel} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
    </fieldset>
    <fieldset class="card">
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
      <h3 class="sub">Converting files</h3>
      <p class="muted small">Unlike an encode, which makes a copy, a conversion replaces the file in your library. It runs whether or not encoding is on.</p>
      <SearchFields fields={containers} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      <h3 class="sub">Removing subtitles and audio</h3>
      <p class="muted small">For the jobs started from the Non-EN Subs and Non-EN Audio tabs, and for new imports if you turn that on. They run whether or not encoding is on.</p>
      <SearchFields fields={removals} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
      <h3 class="sub">Leftover copies</h3>
      <p class="muted small">When Sonarr or Radarr upgrades, renames or deletes a file, its encoded copy stays in the video folder. Find the copies
        whose original is gone, and delete them (with any folders that leaves empty).</p>
      <div class="actions">
        <button type="button" disabled={leftoverBusy} onclick={findLeftovers}>Find leftover copies</button>
        {#if leftovers?.files.length}
          <button type="button" class="danger" disabled={leftoverBusy} onclick={() => (leftoverConfirm = true)}>Delete <Count n={leftovers.files.length} /></button>
        {/if}
      </div>
      {#if leftovers?.files.length}
        <p class="small"><Count n={leftovers.files.length} /> {leftovers.files.length === 1 ? 'copy' : 'copies'} ({bytes(leftovers.size)}) without an original:</p>
        <ul class="small muted leftovers">
          {#each leftovers.files.slice(0, 50) as f (f.path)}<li>{f.path} · {bytes(f.size)}</li>{/each}
          {#if leftovers.files.length > 50}<li>… and <Count n={leftovers.files.length - 50} /> more</li>{/if}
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
                    <td data-label="Tracked"><Count n={row.tracked} /></td>
                    <td data-label="In cool-down"><Count n={row.in_cooldown} /></td>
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
      </div>
    </fieldset>
    </div>

    <div class="panel" role="tabpanel" id="panel-security" aria-labelledby="tab-security" hidden={tab !== 'security'}>
    <fieldset class="card">
      <legend>Security</legend>
      <SearchFields fields={securityFields} bind:value={draft} errors={fieldErrors} idPrefix="settings" />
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
    {#if tab === 'security'}<SummaryKey /><ApiKeys />{/if}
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

<Modal bind:open={() => backupFile !== null, (open) => { if (!open && !restoring) backupFile = null; }} title="Restore backup">
  <form onsubmit={restoreBackup}>
    {#if restoring === 'restarting'}
      <p role="status">Restoring. RnHuntarr is restarting, and this page reloads when it's back.</p>
      <p class="muted small">{info?.database === 'mariadb' ? 'A lot of data can take some minutes to go into MariaDB. If RnHuntarr stays away' : "If it doesn't come back within a minute"}, start RnHuntarr yourself.</p>
    {:else}
      <p>Replace everything in RnHuntarr with <strong>{backupFile?.name}</strong> ({bytes(backupFile?.size ?? 0)})?</p>
      <p class="muted small">Settings, accounts, history and playlists go back to that backup, and you may have to sign in with its password.
        Your current data is saved in the <code>backups</code> folder first.</p>
      <p class="muted small">RnHuntarr stops to do this. Docker starts it again if the container has a restart policy; otherwise start it yourself.</p>
      {#if restoreError}<p class="error" role="alert">{restoreError}</p>{/if}
      <div class="actions">
        <button type="button" disabled={!!restoring} onclick={() => (backupFile = null)}>Cancel</button>
        <button class="danger" disabled={!!restoring}>{restoring ? 'Checking…' : 'Restore'}</button>
      </div>
    {/if}
  </form>
</Modal>

<Modal bind:open={() => deletingBackup !== null, (open) => { if (!open && !deletingNow) deletingBackup = null; }} title="Delete backup">
  <form onsubmit={deleteBackup}>
    <p>Delete <strong>{deletingBackup?.name}</strong> ({bytes(deletingBackup?.size ?? 0)})? This can't be undone.</p>
    {#if deleteBackupError}<p class="error" role="alert">{deleteBackupError}</p>{/if}
    <div class="actions">
      <button type="button" disabled={deletingNow} onclick={() => (deletingBackup = null)}>Cancel</button>
      <button class="danger" disabled={deletingNow}>{deletingNow ? 'Deleting…' : 'Delete'}</button>
    </div>
  </form>
</Modal>

<Modal bind:open={leftoverConfirm} title="Delete leftover copies">
  <form onsubmit={deleteLeftovers}>
    <p>Delete <Count n={leftovers?.files.length ?? 0} /> encoded {leftovers?.files.length === 1 ? 'copy' : 'copies'} ({bytes(leftovers?.size ?? 0)}) whose original is gone?</p>
    <p class="muted small">Only copies in the video folder are deleted, never a Sonarr or Radarr file. This can't be undone.</p>
    <div class="actions">
      <button type="button" onclick={() => (leftoverConfirm = false)}>Cancel</button>
      <button class="danger" disabled={leftoverBusy}>Delete copies</button>
    </div>
  </form>
</Modal>

<style>
  p { overflow-wrap: anywhere; } /* a long folder path on a phone */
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
