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
{/if}
