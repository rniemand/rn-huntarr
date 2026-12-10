<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { api, get, post, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { same } from '../lib/settings';
  import { speed, type SabInstance, type SabQueueResult } from '../lib/sabnzbd';
  import Help from './Help.svelte';

  let {
    instance,
    onsaved,
    onremoved,
  }: { instance: SabInstance; onsaved: (saved: SabInstance) => void; onremoved: () => void } = $props();

  // Keyed by id and owns its draft, so the prop is read once (like InstanceCard).
  const cardId = untrack(() => `sab-${instance.id ?? 'new'}`);
  let base = $state(untrack(() => structuredClone($state.snapshot(instance))));
  let draft = $state(untrack(() => structuredClone($state.snapshot(instance))));
  let apiKey = $state('');
  let errors = $state<Record<string, string[]>>({});
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let test = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);
  let result = $state<SabQueueResult | null>(null);
  let actionError = $state('');

  const isNew = $derived(base.id === null);
  const connection = (i: SabInstance) => ({ name: i.name, api_url: i.api_url, enabled: i.enabled });
  const dirty = $derived(isNew || apiKey !== '' || !same(connection(draft), connection(base)));
  $effect(() => setDirty(cardId, dirty));

  async function refresh() {
    if (base.id === null || !base.enabled) {
      result = null;
      return;
    }
    try {
      result = await get<SabQueueResult>(`/api/sabnzbd/instances/${base.id}/queue`);
    } catch (e) {
      result = { online: false, error: message(e), queue: null };
    }
  }

  refresh();
  const timer = setInterval(refresh, 3000);
  onDestroy(() => {
    clearInterval(timer);
    setDirty(cardId, false);
  });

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
      refresh();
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

  function remove() {
    if (!confirm(`Remove ${base.name}? Only its connection settings here are deleted; SABnzbd itself is not changed.`)) return; // UI-06
    run(async () => {
      await api('DELETE', `/api/sabnzbd/instances/${base.id}`);
      setDirty(cardId, false);
      onremoved();
    });
  }

  /** Pause or resume the whole queue, or one item. */
  async function setPaused(paused: boolean, itemId?: string) {
    actionError = '';
    busy = true;
    try {
      const target = itemId ? `queue/${encodeURIComponent(itemId)}/` : '';
      await post(`/api/sabnzbd/instances/${base.id}/${target}${paused ? 'pause' : 'resume'}`);
      await refresh();
    } catch (e) {
      actionError = message(e);
    } finally {
      busy = false;
    }
  }

  const queue = $derived(result?.queue ?? null);
  const statusLine = $derived.by(() => {
    if (isNew) return 'Not saved yet.';
    if (!base.enabled) return 'Disabled.';
    if (!result) return 'Connecting…';
    if (!result.online || !queue) return `Offline: ${result.error ?? 'unknown error'}`;
    const parts = [`Online${queue.version ? ` (v${queue.version})` : ''}`, queue.paused ? 'Paused' : queue.status];
    const active = !queue.paused && queue.kb_per_sec > 0;
    if (active) parts.push(speed(queue.kb_per_sec));
    if (queue.total_items > 0) parts.push(`${queue.total_items} in queue`);
    if (queue.size_left && queue.size_left !== '0 B') parts.push(`${queue.size_left} left`);
    if (active) parts.push(`ETA ${queue.time_left}`);
    return parts.join(' · ');
  });
</script>

<section class="card instance sab">
  <header>
    <h2>{base.name || 'New SABnzbd'}</h2>
    <span class="status small" class:error={result?.online === false && base.enabled}>{statusLine}</span>
    {#if queue}
      <span class="spacer"></span>
      {#if queue.paused}
        <button class="primary" disabled={busy} onclick={() => setPaused(false)}>Resume all</button>
      {:else}
        <button disabled={busy} onclick={() => setPaused(true)}>Pause all</button>
      {/if}
    {/if}
  </header>
  {#if actionError}<p class="error small" role="alert">{actionError}</p>{/if}

  {#if queue}
    {#if queue.items.length === 0}
      <p class="muted small">The queue is empty.</p>
    {:else}
      <div class="table-wrap">
        <table class="small">
          <thead>
            <tr><th>Name</th><th>Status</th><th>Progress</th><th>Left</th><th>ETA</th><th>Category</th><th></th></tr>
          </thead>
          <tbody>
            {#each queue.items as item (item.id)}
              <tr>
                <td class="name">{item.name}</td>
                <td>{item.status}</td>
                <td class="progress">
                  <div class="bar good" role="progressbar" aria-label="Downloaded" aria-valuemin="0" aria-valuemax="100"
                    aria-valuenow={item.percentage}>
                    <span style:width={`${Math.min(100, Math.max(0, item.percentage))}%`}></span>
                  </div>
                  <span class="muted">{item.percentage}% of {item.size}</span>
                </td>
                <td>{item.size_left}</td>
                <td>{item.time_left}</td>
                <td>{item.category ?? '—'}</td>
                <td>
                  {#if item.status === 'Paused'}
                    <button disabled={busy} onclick={() => setPaused(false, item.id)}>Resume</button>
                  {:else}
                    <button disabled={busy} onclick={() => setPaused(true, item.id)}>Pause</button>
                  {/if}
                </td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
      {#if queue.total_items > queue.items.length}
        <p class="muted small">Showing the first {queue.items.length} of {queue.total_items} items.</p>
      {/if}
    {/if}
  {/if}

  <details open={isNew}>
    <summary class="small">Connection</summary>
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
        {#if !isNew}<button type="button" class="danger" disabled={busy} onclick={remove}>Remove</button>{/if}
        {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
      </div>
    </form>
  </details>
</section>
