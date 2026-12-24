<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { api, get, post, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { same } from '../lib/settings';
  import Help from './Help.svelte';
  import LoadError from './LoadError.svelte';

  // A single-connection service's settings (Profilarr, Prowlarr, Plex): /api/{slug}/settings and /api/{slug}/test-connection.
  interface Connection { api_url: string; has_api_key: boolean; enabled: boolean }

  let { slug, name, placeholder, keyHelp, onsaved, keyName = 'API key', enabledHelp = `Turn off to hide ${name} from Home without removing its settings.` }:
    { slug: string; name: string; placeholder: string; keyHelp: string; onsaved?: () => void; keyName?: string; enabledHelp?: string } = $props();

  let base = $state<Connection | null>(null);
  let draft = $state<Connection | null>(null);
  let apiKey = $state('');
  let error = $state('');
  let errors = $state<Record<string, string[]>>({});
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let test = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);

  const load = () => get<Connection>(untrack(() => `/api/${slug}/settings`)) // the page keeps one form per service, so slug never changes
    .then((s) => { [base, draft, error] = [structuredClone(s), structuredClone(s), '']; })
    .catch((e) => (error = message(e)));
  load();

  const connection = (s: Connection) => ({ api_url: s.api_url, enabled: s.enabled });
  const dirty = $derived(!!base && !!draft && (apiKey !== '' || !same(connection(draft), connection(base))));
  $effect(() => setDirty(slug, dirty));
  onDestroy(() => setDirty(slug, false));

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
      const saved = await api<Connection>('PUT', `/api/${slug}/settings`, { ...connection(draft!), ...(apiKey ? { api_key: apiKey } : {}) });
      [base, draft, apiKey] = [structuredClone(saved), structuredClone(saved), ''];
      note = { ok: true, text: 'Saved.' };
      onsaved?.();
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
      const r = await post<{ success: boolean; message: string }>(`/api/${slug}/test-connection`, { api_url: draft!.api_url, api_key: apiKey || null });
      test = { ok: r.success, text: r.message };
    });
  }
</script>

{#if error}
  <LoadError text={error} retry={load} />
{:else if !base || !draft}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <section class="card instance">
    <form onsubmit={save}>
      <div class="fields">
        <div class="field">
          <label for={`${slug}-url`}>
            <span>URL <Help text={`Base address of ${name}, for example ${placeholder.replace('host', slug)}. Include the URL base if you set one.`} /></span>
            <input id={`${slug}-url`} bind:value={draft.api_url} {placeholder} inputmode="url" autocomplete="off" />
          </label>
          {#if errors.api_url}<p class="error small">{errors.api_url[0]}</p>{/if}
        </div>
        <div class="field">
          <label for={`${slug}-key`}>
            <span>{keyName} <Help text={`${keyHelp} It is stored but never shown again; leave empty to keep the saved one.`} /></span>
            <input id={`${slug}-key`} type="password" bind:value={apiKey} autocomplete="off"
              placeholder={base.has_api_key ? 'Saved (leave empty to keep)' : `Paste the ${keyName}`} />
          </label>
          {#if errors.api_key}<p class="error small">{errors.api_key[0]}</p>{/if}
        </div>
        <div class="field wide">
          <label class="check" for={`${slug}-enabled`}>
            <input id={`${slug}-enabled`} type="checkbox" bind:checked={draft.enabled} />
            <span>Enabled</span>
            <Help text={enabledHelp} />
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
