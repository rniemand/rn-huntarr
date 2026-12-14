<script lang="ts">
  import { onDestroy } from 'svelte';
  import { api, get, post, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { same } from '../lib/settings';
  import Help from '../components/Help.svelte';

  // The Profilarr v2 connection: one per rn-huntarr (Profilarr manages several *arrs itself).
  interface ProfilarrSettings { api_url: string; has_api_key: boolean; enabled: boolean }

  let base = $state<ProfilarrSettings | null>(null);
  let draft = $state<ProfilarrSettings | null>(null);
  let apiKey = $state('');
  let error = $state('');
  let errors = $state<Record<string, string[]>>({});
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let test = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);

  // The *arrs Profilarr syncs to, from its status (Profilarr's /api/v1/status).
  interface Sync { configured: boolean; status: string; last_synced_at: string | null }
  interface SyncedArr {
    name: string; type: string; enabled: boolean;
    quality_profiles: number; sync_status: string; quality_profiles_synced_at: string | null;
    delay_profiles: Sync; media_management: Sync;
  }
  interface Status { configured: boolean; online: boolean; error: string | null; arrs: SyncedArr[] | null }
  let status = $state<Status | null>(null);
  const loadStatus = () => get<Status>('/api/profilarr/status').then((s) => (status = s)).catch(() => {});
  loadStatus();
  const statusTimer = setInterval(loadStatus, 30_000); // as Home's cards refresh
  onDestroy(() => clearInterval(statusTimer));

  const tones: Record<string, string> = { idle: 'good', pending: 'warn', in_progress: 'warn', failed: 'bad' };
  const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' }) : 'never');

  get<ProfilarrSettings>('/api/profilarr/settings')
    .then((s) => ([base, draft] = [structuredClone(s), structuredClone(s)]))
    .catch((e) => (error = message(e)));

  const connection = (s: ProfilarrSettings) => ({ api_url: s.api_url, enabled: s.enabled });
  const dirty = $derived(!!base && !!draft && (apiKey !== '' || !same(connection(draft), connection(base))));
  $effect(() => setDirty('profilarr', dirty));
  onDestroy(() => setDirty('profilarr', false));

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
      const saved = await api<ProfilarrSettings>('PUT', '/api/profilarr/settings', { ...connection(draft!), ...(apiKey ? { api_key: apiKey } : {}) });
      [base, draft, apiKey] = [structuredClone(saved), structuredClone(saved), ''];
      note = { ok: true, text: 'Saved.' };
      loadStatus();
    });
  }

  function reset() {
    draft = structuredClone($state.snapshot(base));
    apiKey = '';
    errors = {};
    note = null;
  }

  function testConnection() {
    test = null;
    run(async () => {
      const r = await post<{ success: boolean; message: string }>('/api/profilarr/test-connection', { api_url: draft!.api_url, api_key: apiKey || null });
      test = { ok: r.success, text: r.message };
    });
  }
</script>

<div class="page-head"><h1>Profilarr</h1></div>

{#if error}
  <p class="error">{error}</p>
{:else if !base || !draft}
  <p class="muted">Loading…</p>
{:else}
  <section class="card instance">
    <form onsubmit={save}>
      <div class="fields">
        <div class="field">
          <label for="profilarr-url">
            <span>URL <Help text="Base address of Profilarr v2, for example http://profilarr:6868." /></span>
            <input id="profilarr-url" bind:value={draft.api_url} placeholder="http://host:6868" inputmode="url" autocomplete="off" />
          </label>
          {#if errors.api_url}<p class="error small">{errors.api_url[0]}</p>{/if}
        </div>
        <div class="field">
          <label for="profilarr-key">
            <span>API key <Help text="Create one in Profilarr under Settings → Security, with at least read access to System. It is stored but never shown again; leave empty to keep the saved key." /></span>
            <input id="profilarr-key" type="password" bind:value={apiKey} autocomplete="off"
              placeholder={base.has_api_key ? 'Saved (leave empty to keep)' : 'Paste the API key'} />
          </label>
          {#if errors.api_key}<p class="error small">{errors.api_key[0]}</p>{/if}
        </div>
        <div class="field wide">
          <label class="check" for="profilarr-enabled">
            <input id="profilarr-enabled" type="checkbox" bind:checked={draft.enabled} />
            <span>Enabled</span>
            <Help text="Turn off to hide Profilarr from Home without removing its settings." />
          </label>
        </div>
      </div>
      <div class="actions">
        <button type="button" onclick={testConnection} disabled={busy || !draft.api_url}>Test connection</button>
        {#if test}<span class="small" class:error={!test.ok} class:ok={test.ok} role="status">{test.text}</span>{/if}
      </div>
      <div class="actions">
        <button class="primary" disabled={!dirty || busy}>Save</button>
        <button type="button" disabled={!dirty || busy} onclick={reset}>Reset</button>
        {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
      </div>
    </form>
  </section>

  {#if status?.configured}
    <section class="card instance">
      <header><h2>Synced apps</h2></header>
      {#if !status.online}
        <p class="error small">{status.error}</p>
      {:else if !status.arrs?.length}
        <p class="muted small">Profilarr isn't syncing to any app yet.</p>
      {:else}
        <div class="table-wrap">
          <table class="stack">
            <thead><tr><th>App</th><th>Quality profiles</th><th>Delay profiles</th><th>Media management</th></tr></thead>
            <tbody>
              {#each status.arrs as a (a.name)}
                <tr>
                  <td class="primary">{a.name} <span class="muted small">{a.type}</span>{#if !a.enabled} <span class="badge muted">Disabled</span>{/if}</td>
                  <td data-label="Quality profiles">
                    {@render state(a.quality_profiles > 0, a.sync_status, a.quality_profiles_synced_at, `${a.quality_profiles} synced`)}
                  </td>
                  <td data-label="Delay profiles">{@render state(a.delay_profiles.configured, a.delay_profiles.status, a.delay_profiles.last_synced_at)}</td>
                  <td data-label="Media management">{@render state(a.media_management.configured, a.media_management.status, a.media_management.last_synced_at)}</td>
                </tr>
              {/each}
            </tbody>
          </table>
        </div>
      {/if}
    </section>
  {/if}
{/if}

{#snippet state(managed: boolean, sync: string, at: string | null, detail = '')}
  {#if managed}
    <span class="badge {tones[sync] ?? 'muted'}">{sync.replace('_', ' ') || 'unknown'}</span>
    {#if detail}<span class="small">{detail}</span>{/if}
    <span class="muted small" title={at ? new Date(at).toLocaleString() : ''}>last {when(at)}</span>
  {:else}
    <span class="muted small">Not managed</span>
  {/if}
{/snippet}
