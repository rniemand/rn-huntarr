<script lang="ts">
  import HealthBadge from './HealthBadge.svelte';
  import { onDestroy, untrack } from 'svelte';
  import { api, post, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { same } from '../lib/settings';
  import type { SabInstance } from '../lib/sabnzbd';
  import Help from './Help.svelte';
  import Modal from './Modal.svelte';

  let {
    instance,
    onsaved,
    onremoved,
    onprimary,
  }: { instance: SabInstance; onsaved: (saved: SabInstance) => void; onremoved: () => void; onprimary: () => void } = $props();

  // Keyed by id and owns its draft, so the prop is read once (like InstanceCard).
  const cardId = untrack(() => `sab-${instance.id ?? 'new'}`);
  let base = $state(untrack(() => structuredClone($state.snapshot(instance))));
  let draft = $state(untrack(() => structuredClone($state.snapshot(instance))));
  let apiKey = $state('');
  let errors = $state<Record<string, string[]>>({});
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let test = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);

  const isNew = $derived(base.id === null);
  const connection = (i: SabInstance) => ({ name: i.name, api_url: i.api_url, enabled: i.enabled });
  const dirty = $derived(isNew || apiKey !== '' || !same(connection(draft), connection(base)));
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
      const body = { ...connection(draft), ...(apiKey ? { api_key: apiKey } : {}) };
      const saved = isNew
        ? await post<SabInstance>('/api/sabnzbd/instances', body)
        : await api<SabInstance>('PUT', `/api/sabnzbd/instances/${base.id}`, body);
      base = structuredClone(saved);
      draft = structuredClone(saved);
      apiKey = '';
      note = { ok: true, text: 'Saved.' };
      setDirty(cardId, false);
      onsaved(saved);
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
      const r = await post<{ success: boolean; message: string }>('/api/sabnzbd/test-connection', {
        api_url: draft.api_url,
        api_key: apiKey || null,
        instance_id: base.id,
      });
      test = { ok: r.success, text: r.message };
    });
  }

  let removing = $state(false); // MOB-27: asked in the app's Modal (UI-06)

  function remove(e: SubmitEvent) {
    e.preventDefault();
    removing = false;
    run(async () => {
      await api('DELETE', `/api/sabnzbd/instances/${base.id}`);
      setDirty(cardId, false);
      onremoved();
    });
  }

  // SAB-06: the page reloads the list, since this clears the flag on the old primary.
  function makePrimary() {
    run(async () => {
      await post(`/api/sabnzbd/instances/${base.id}/primary`);
      onprimary();
    });
  }
</script>

<section class="card instance sab">
  <header>
    <h2>{base.name || 'New SABnzbd'}</h2>
    {#if base.id}<HealthBadge id={base.id} />{/if}
    {#if instance.primary}
      <span class="badge good" title="Its queue is shown on Home">Primary</span>
    {:else if !isNew}
      <button type="button" class="link small" disabled={busy} onclick={makePrimary}>Make primary</button>
    {/if}
  </header>
  <form onsubmit={save}>
    <div class="fields">
      <div class="field">
        <label for={`${cardId}-name`}>
          <span>Name <Help text="A name for this SABnzbd, unique among your SABnzbd instances." /></span>
          <input id={`${cardId}-name`} bind:value={draft.name} maxlength="100" required />
        </label>
        {#if errors.name}<p class="error small">{errors.name[0]}</p>{/if}
      </div>
      <div class="field">
        <label for={`${cardId}-url`}>
          <span>URL <Help text="Base address of SABnzbd, for example http://sabnzbd:8080. Include the URL base if you set one." /></span>
          <input id={`${cardId}-url`} bind:value={draft.api_url} placeholder="http://host:port" inputmode="url" autocomplete="off" />
        </label>
        {#if errors.api_url}<p class="error small">{errors.api_url[0]}</p>{/if}
      </div>
      <div class="field">
        <label for={`${cardId}-key`}>
          <span>API key <Help text="Found in SABnzbd under Config → General → Security (the API key, not the NZB key). It is stored but never shown again; leave empty to keep the saved key." /></span>
          <input id={`${cardId}-key`} type="password" bind:value={apiKey} autocomplete="off"
            placeholder={base.has_api_key ? 'Saved (leave empty to keep)' : 'Paste the API key'} />
        </label>
        {#if errors.api_key}<p class="error small">{errors.api_key[0]}</p>{/if}
      </div>
      <div class="field wide">
        <label class="check" for={`${cardId}-enabled`}>
          <input id={`${cardId}-enabled`} type="checkbox" bind:checked={draft.enabled} />
          <span>Enabled</span>
          <Help text="Turn off to stop showing this SABnzbd's queue without removing it." />
        </label>
      </div>
    </div>
    <div class="actions">
      <button type="button" onclick={testConnection} disabled={busy || !draft.api_url}>Test connection</button>
      {#if test}<span class="small" class:error={!test.ok} class:ok={test.ok} role="status">{test.text}</span>{/if}
    </div>
    <div class="actions">
      <button class="primary" disabled={!dirty || busy}>{isNew ? 'Add SABnzbd' : 'Save'}</button>
      <button type="button" disabled={!dirty || busy} onclick={reset}>{isNew ? 'Discard' : 'Reset'}</button>
      {#if !isNew}<button type="button" class="danger" disabled={busy} onclick={() => (removing = true)}>Remove</button>{/if}
      {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
    </div>
  </form>
</section>

<Modal bind:open={removing} title="Remove instance">
  <form onsubmit={remove}>
    <p>Remove {base.name}? Only its connection settings here are deleted; SABnzbd itself is not changed.</p>
    <div class="actions">
      <button type="button" onclick={() => (removing = false)}>Cancel</button>
      <button class="danger">Remove</button>
    </div>
  </form>
</Modal>
