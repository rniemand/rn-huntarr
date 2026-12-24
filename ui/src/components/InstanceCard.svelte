<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { api, get, post, message, ApiError } from '../lib/api';
  import type { SabInstance } from '../lib/sabnzbd';
  import { setDirty } from '../lib/dirty.svelte';
  import {
    searchFields, checkFields, normalise, same, connectionAndSearch, appTitles,
    type AppName, type Instance, type InstanceDraft, type InstanceStatus,
  } from '../lib/settings';
  import SearchFields from './SearchFields.svelte';
  import Help from './Help.svelte';
  import IconButton from './IconButton.svelte';
  import * as icons from '../lib/icons';
  import Modal from './Modal.svelte';
  import HealthBadge from './HealthBadge.svelte';
  import { onlineOf } from '../lib/health.svelte';
  import { formatCount } from '../lib/count';
  import LoadError from './LoadError.svelte';

  let {
    app,
    instance,
    status = null,
    onsaved,
    onremoved,
    onprimary = () => {},
  }: {
    app: AppName;
    instance: InstanceDraft;
    status?: InstanceStatus | null;
    onsaved: (saved: Instance) => void;
    onremoved: () => void;
    onprimary?: () => void;
  } = $props();

  // Cards are keyed by instance id and own their draft, so the props are read once.
  const fields = untrack(() => searchFields(app));
  const importExample: Record<AppName, string> = { sonarr: '/data/tv/', radarr: '/data/movies/', lidarr: '/data/music/' };
  const cardId = untrack(() => `instance-${instance.id ?? 'new'}`);
  let base = $state(untrack(() => structuredClone($state.snapshot(instance))));
  let draft = $state(untrack(() => structuredClone($state.snapshot(instance))));
  let apiKey = $state('');
  let errors = $state<Record<string, string[]>>({});
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let test = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);

  // IMPORT-04: with a primary SABnzbd, the import folder can be picked from its categories' folders.
  let sabFolders = $state<{ name: string; path: string }[]>([]);
  let fromSab = $state(false);
  get<SabInstance[]>('/api/sabnzbd/instances')
    .then((list) => list.find((i) => i.primary && i.enabled))
    .then((sab) => sab && get<{ categories: { name: string; path: string }[] | null }>(`/api/sabnzbd/instances/${sab.id}/category-folders`))
    .then((r) => {
      sabFolders = r?.categories?.filter((c) => c.path) ?? [];
      fromSab = sabFolders.some((c) => c.path === draft.import_path);
    })
    .catch(() => {});

  // LPROF-01: what has a quality profile, and the qualities that make its downloads large
  const profileOf: Record<AppName, [string, string]> = {
    sonarr: ['show', '2160p or Remux qualities'], radarr: ['movie', '2160p or Remux qualities'], lidarr: ['artist', 'lossless (FLAC) qualities'],
  };
  // The app's quality profiles, once the instance is saved (reloaded after a save: the connection may have changed)
  let profiles = $state<{ id: number; name: string }[] | null>(null);
  let profilesError = $state('');
  function loadProfiles() {
    if (!base.id || !base.api_url || !base.has_api_key) return;
    return get<{ id: number; name: string }[]>(`/api/instances/${base.id}/quality-profiles`)
      .then((list) => { profiles = list; profilesError = ''; })
      .catch((e) => (profilesError = message(e)));
  }
  loadProfiles();

  // HUNT-29: the app's tags, loaded as the profiles are
  let tags = $state<{ id: number; label: string }[] | null>(null);
  let tagsError = $state('');
  function loadTags() {
    if (!base.id || !base.api_url || !base.has_api_key) return;
    return get<{ id: number; label: string }[]>(`/api/instances/${base.id}/tags`)
      .then((list) => { tags = list; tagsError = ''; })
      .catch((e) => (tagsError = message(e)));
  }
  loadTags();
  const tagFields = untrack(() => [
    ['only_tag_id', 'Only search tagged', 'Everything', `Hunts search only for ${profileOf[app][0]}s with this tag in ${appTitles[app]}. Searches you start yourself are not limited.`],
    ['skip_tag_id', "Don't search tagged", 'No limit', `Hunts leave ${profileOf[app][0]}s with this tag in ${appTitles[app]} alone, for missing items and upgrades. Searches you start yourself are not limited.`],
  ] as const);

  const isNew = $derived(base.id === null);
  const local = $derived(checkFields(fields, draft));
  const dirty = $derived(isNew || apiKey !== '' || !same(normalise(connectionAndSearch(draft)), connectionAndSearch(base)));
  $effect(() => setDirty(cardId, dirty));
  onDestroy(() => setDirty(cardId, false));

  async function run(action: () => Promise<void>) {
    busy = true;
    note = null;
    try {
      await action();
    } catch (e) {
      note = { ok: false, text: message(e) };
      if (e instanceof ApiError && Object.keys(e.fields).length) errors = e.fields;
    } finally {
      busy = false;
    }
  }

  function save(event: SubmitEvent) {
    event.preventDefault();
    run(async () => {
      errors = {};
      const body = { ...normalise(connectionAndSearch(draft)), ...(apiKey ? { api_key: apiKey } : {}) };
      const saved = isNew
        ? await post<Instance>(`/api/apps/${app}/instances`, body)
        : await api<Instance>('PUT', `/api/instances/${base.id}`, body);
      base = structuredClone(saved);
      draft = structuredClone(saved);
      apiKey = '';
      note = { ok: true, text: 'Saved.' };
      setDirty(cardId, false);
      onsaved(saved);
      loadProfiles();
      loadTags();
    });
  }

  function reset() {
    if (isNew) return onremoved();
    draft = structuredClone($state.snapshot(base));
    apiKey = '';
    errors = {};
    note = null;
  }

  function testConnection() {
    test = null;
    run(async () => {
      const r = await post<{ success: boolean; message: string; version: string | null }>('/api/instances/test-connection', {
        app,
        api_url: draft.api_url,
        api_key: apiKey || null,
        instance_id: base.id,
      });
      test = { ok: r.success, text: r.success ? `Connected: ${appTitles[app]} ${r.version ?? ''}`.trim() : r.message };
    });
  }

  function runNow() {
    run(async () => {
      const r = await post<{ result: string }>(`/api/run-now/instance/${base.id}`);
      note = { ok: true, text: r.result === 'already_running' ? 'A cycle is already running.' : 'Cycle started.' };
    });
  }

  let resetting = $state(false); // STATE-05 / UI-06, MOB-27: asked in the app's Modal

  function resetState(e: SubmitEvent) {
    e.preventDefault();
    resetting = false;
    run(async () => {
      const r = await post<{ deleted: number }>('/api/state/reset', { instance_id: base.id });
      note = { ok: true, text: `Search state reset (${formatCount(r.deleted)} ${r.deleted === 1 ? 'item' : 'items'} forgotten).` };
    });
  }

  // HOME-01: the page updates every card's flag, since this clears it on the old primary.
  function makePrimary() {
    run(async () => {
      await post(`/api/instances/${base.id}/primary`);
      onprimary();
    });
  }

  let removing = $state(false); // MOB-27: asked in the app's Modal (UI-06)

  function remove(e: SubmitEvent) {
    e.preventDefault();
    removing = false;
    run(async () => {
      await api('DELETE', `/api/instances/${base.id}`);
      setDirty(cardId, false);
      onremoved();
    });
  }

  function when(iso: string | null): string {
    return iso ? new Date(iso).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' }) : '';
  }

  const online = $derived(status && base.id ? onlineOf(base.id, status.online, status.last_cycle_at) : status?.online ?? null); // HEALTH-08
  const statusLine = $derived.by(() => {
    if (isNew) return 'Not saved yet.';
    if (!base.enabled) return 'Disabled.';
    if (!status) return 'Starting…';
    const parts = [online === false ? 'Offline' : online ? `Online${status.version ? ` (v${status.version})` : ''}` : 'Not checked yet'];
    if (status.paused) parts.push('paused');
    else if (status.state === 'running') parts.push('hunting now');
    else if (status.next_cycle_at) parts.push(`next cycle ${when(status.next_cycle_at)}`);
    if (status.last_result) parts.push(`last: ${status.last_result}`);
    return parts.join(' · ');
  });
</script>

<form class="card instance" onsubmit={save}>
  <header>
    <h2>{base.name || 'New instance'}</h2>
    {#if instance.primary}
      <span class="badge good" title="Shown on the Home page">Primary</span>
    {:else if !isNew}
      <button type="button" class="link small" disabled={busy} onclick={makePrimary}>Make primary</button>
    {/if}
    <span class="status small" class:error={online === false}>{statusLine}</span>
    {#if base.id}<HealthBadge id={base.id} />{/if}
    {#if !isNew && base.api_url && base.has_api_key}
      <!-- LIB-08, and the release calendar (LIB-22) -->
      <div class="icon-row browse">
        <IconButton icon={icons.library} label={`Browse the ${base.name} library`} text="Library" href={`/${app}/${base.id}`} sameTab />
        <IconButton icon={icons.calendar} label={`${base.name} release calendar`} text="Calendar" href={`/${app}/${base.id}/calendar`} sameTab />
      </div>
    {/if}
  </header>

  <fieldset>
    <legend>Connection</legend>
    <div class="fields">
      <div class="field">
        <label for={`${cardId}-name`}>
          <span>Name <Help text={`A name for this ${appTitles[app]}, unique among your ${appTitles[app]} instances.`} /></span>
          <input id={`${cardId}-name`} bind:value={draft.name} maxlength="100" required />
        </label>
        {#if errors.name}<p class="error small">{errors.name[0]}</p>{/if}
      </div>
      <div class="field">
        <label for={`${cardId}-url`}>
          <span>URL <Help text="Base address of the instance, for example http://sonarr:8989. Include the URL base if you set one." /></span>
          <input id={`${cardId}-url`} bind:value={draft.api_url} placeholder="http://host:port" inputmode="url" autocomplete="off" />
        </label>
        {#if errors.api_url}<p class="error small">{errors.api_url[0]}</p>{/if}
      </div>
      <div class="field">
        <label for={`${cardId}-key`}>
          <span>API key <Help text={`Found in ${appTitles[app]} under Settings → General. It is stored but never shown again; leave empty to keep the saved key.`} /></span>
          <input id={`${cardId}-key`} type="password" bind:value={apiKey} autocomplete="off"
            placeholder={base.has_api_key ? 'Saved (leave empty to keep)' : 'Paste the API key'} />
        </label>
        {#if errors.api_key}<p class="error small">{errors.api_key[0]}</p>{/if}
      </div>
      <div class="field">
        <label for={`${cardId}-import`}>
          <span>Import folder <Help text={`Optional. A folder for ${appTitles[app]}'s automatic import, as ${appTitles[app]} sees it (for example ${importExample[app]}). When set, the Home card gets a button that asks ${appTitles[app]} to scan it and import what it finds.`} /></span>
          {#if fromSab}
            <select id={`${cardId}-import`} bind:value={draft.import_path}>
              <option value={null}>None</option>
              {#each sabFolders as c (c.name)}
                <option value={c.path}>{c.name === '*' ? 'Default' : c.name} ({c.path})</option>
              {/each}
            </select>
          {:else}
            <input id={`${cardId}-import`} bind:value={draft.import_path} maxlength="500" placeholder={importExample[app]} autocomplete="off" />
          {/if}
        </label>
        {#if sabFolders.length}
          <label class="check small" for={`${cardId}-import-sab`}>
            <input id={`${cardId}-import-sab`} type="checkbox" bind:checked={fromSab} />
            <span>Pick from SABnzbd categories</span>
          </label>
        {/if}
        {#if errors.import_path}<p class="error small">{errors.import_path[0]}</p>{/if}
      </div>
      <div class="field wide">
        <label class="check" for={`${cardId}-enabled`}>
          <input id={`${cardId}-enabled`} type="checkbox" bind:checked={draft.enabled} />
          <span>Enabled</span>
          <Help text="Turn hunting on or off for this instance without removing it." />
        </label>
      </div>
    </div>
    <div class="actions">
      <button type="button" onclick={testConnection} disabled={busy || !draft.api_url}>Test connection</button>
      {#if test}<span class="small" class:error={!test.ok} class:ok={test.ok} role="status">{test.text}</span>{/if}
    </div>
  </fieldset>

  <fieldset>
    <legend>Search settings</legend>
    <div class="fields">
      <div class="field">
        <label for={`${cardId}-profile`}>
          <span>Quality profile for searches <Help text={`${appTitles[app]} picks releases by each ${profileOf[app][0]}'s quality profile. Choose one here and every ${profileOf[app][0]} RnHuntarr searches is moved to it first, and stays on it in ${appTitles[app]}. To avoid very large downloads, choose a profile without ${profileOf[app][1]}. What you already have is not changed.`} /></span>
          <select id={`${cardId}-profile`} bind:value={() => draft.quality_profile_id ?? '', (v) => (draft.quality_profile_id = v || null)} disabled={!profiles && draft.quality_profile_id === null}>
            <option value="">Each {profileOf[app][0]}'s own profile</option>
            {#each profiles ?? [] as p (p.id)}<option value={p.id}>{p.name}</option>{/each}
            {#if draft.quality_profile_id !== null && !profiles?.some((p) => p.id === draft.quality_profile_id)}
              <option value={draft.quality_profile_id}>Profile {draft.quality_profile_id}{profiles ? ` (no longer in ${appTitles[app]})` : ''}</option>
            {/if}
          </select>
        </label>
        {#if errors.quality_profile_id}<p class="error small">{errors.quality_profile_id[0]}</p>
        {:else if profilesError}<LoadError small text={`Could not read ${appTitles[app]}'s profiles: ${profilesError}`} retry={loadProfiles} />
        {:else if !profiles}<p class="muted small">{isNew || !base.has_api_key ? 'Save the connection first to load the profiles.' : 'Loading…'}</p>{/if}
      </div>
      {#each tagFields as [key, label, none, help] (key)}
        <div class="field">
          <label for={`${cardId}-${key}`}>
            <span>{label} <Help text={help} /></span>
            <select id={`${cardId}-${key}`} bind:value={() => draft[key] ?? '', (v) => (draft[key] = v || null)} disabled={!tags && draft[key] === null}>
              <option value="">{none}</option>
              {#each tags ?? [] as t (t.id)}<option value={t.id}>{t.label}</option>{/each}
              {#if draft[key] !== null && !tags?.some((t) => t.id === draft[key])}
                <option value={draft[key]}>Tag {draft[key]}{tags ? ` (no longer in ${appTitles[app]})` : ''}</option>
              {/if}
            </select>
          </label>
          {#if errors[key]}<p class="error small">{errors[key][0]}</p>
          {:else if tagsError}<LoadError small text={`Could not read ${appTitles[app]}'s tags: ${tagsError}`} retry={loadTags} />
          {:else if !tags}<p class="muted small">{isNew || !base.has_api_key ? 'Save the connection first to load the tags.' : 'Loading…'}</p>
          {:else if !tags.length}<p class="muted small">{appTitles[app]} has no tags yet.</p>{/if}
        </div>
      {/each}
    </div>
    <SearchFields {fields} bind:value={draft} errors={{ ...local, ...errors }} idPrefix={cardId} />
  </fieldset>

  <div class="actions">
    <button class="primary" disabled={!dirty || busy || Object.keys(local).length > 0}>{isNew ? 'Add instance' : 'Save'}</button>
    <button type="button" disabled={!dirty || busy} onclick={reset}>{isNew ? 'Discard' : 'Reset'}</button>
    {#if !isNew}
      <button type="button" disabled={busy || dirty || !base.enabled} onclick={runNow}
        title={dirty ? 'Save first' : 'Start a cycle now'}>Run now</button>
      <button type="button" disabled={busy} onclick={() => (resetting = true)}
        title="Forget which items were searched recently, so all become eligible again">Reset state</button>
      <button type="button" class="danger" disabled={busy} onclick={() => (removing = true)}>Remove</button>
    {/if}
    {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
  </div>
</form>

<Modal bind:open={resetting} title="Reset search state">
  <form onsubmit={resetState}>
    <p>Reset the search state of {base.name}? Every item becomes eligible to be searched again.</p>
    <div class="actions">
      <button type="button" onclick={() => (resetting = false)}>Cancel</button>
      <button class="danger">Reset</button>
    </div>
  </form>
</Modal>

<Modal bind:open={removing} title="Remove instance">
  <form onsubmit={remove}>
    <p>Remove {base.name}? Its search state and stats are deleted; its history stays.</p>
    <div class="actions">
      <button type="button" onclick={() => (removing = false)}>Cancel</button>
      <button class="danger">Remove</button>
    </div>
  </form>
</Modal>
