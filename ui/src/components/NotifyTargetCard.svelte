<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { api, post, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { same } from '../lib/settings';
  import { events, kinds, type NotifyTarget } from '../lib/notify';
  import Help from './Help.svelte';
  import Modal from './Modal.svelte';

  let { target, onsaved, onremoved, ontested = () => {} }: {
    target: NotifyTarget; onsaved: (saved: NotifyTarget) => void; onremoved: () => void; ontested?: () => void;
  } = $props();

  // Keyed by id and owns its draft, like the instance cards. url and token are write-only (NOTIFY-03).
  const cardId = untrack(() => `notify-${target.id ?? 'new'}`);
  let base = $state(untrack(() => structuredClone($state.snapshot(target))));
  let draft = $state(untrack(() => structuredClone($state.snapshot(target))));
  let url = $state('');
  let token = $state('');
  let clearToken = $state(false);
  let errors = $state<Record<string, string[]>>({});
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let test = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);

  const isNew = $derived(base.id === null);
  const kind = $derived(kinds[draft.kind]);
  const editable = (t: NotifyTarget) => ({ name: t.name, kind: t.kind, enabled: t.enabled, events: [...t.events].sort(),
    quiet_start: t.quiet_start?.slice(0, 5) || null, quiet_end: t.quiet_end?.slice(0, 5) || null });
  const dirty = $derived(isNew || url !== '' || token !== '' || clearToken || !same(editable(draft), editable(base)));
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
      const e = editable(draft);
      const body = { ...e, quiet_start: e.quiet_start && `${e.quiet_start}:00`, quiet_end: e.quiet_end && `${e.quiet_end}:00`,
        ...(url ? { url } : {}), ...(token ? { token } : clearToken ? { token: '' } : {}) };
      const saved = isNew
        ? await post<NotifyTarget>('/api/notifications/targets', body)
        : await api<NotifyTarget>('PUT', `/api/notifications/targets/${base.id}`, body);
      base = structuredClone(saved);
      draft = structuredClone(saved);
      url = ''; token = ''; clearToken = false;
      note = { ok: true, text: 'Saved.' };
      setDirty(cardId, false);
      onsaved(saved);
    });
  }

  function reset() {
    if (isNew) return onremoved();
    draft = structuredClone($state.snapshot(base));
    url = ''; token = ''; clearToken = false;
    errors = {};
    note = null;
  }

  function sendTest() {
    test = null;
    run(async () => {
      const r = await post<{ ok: boolean; error: string | null }>(`/api/notifications/targets/${base.id}/test`);
      test = { ok: r.ok, text: r.ok ? 'Sent.' : r.error ?? 'Failed.' };
      ontested();
    });
  }

  function toggle(ev: string, on: boolean) {
    draft.events = on ? [...draft.events, ev] : draft.events.filter((e) => e !== ev);
  }

  let removing = $state(false);
  function remove(e: SubmitEvent) {
    e.preventDefault();
    removing = false;
    run(async () => {
      await api('DELETE', `/api/notifications/targets/${base.id}`);
      setDirty(cardId, false);
      onremoved();
    });
  }

  const ago = (iso: string) => new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' });
</script>

<section class="card instance">
  <header>
    <h2>{base.name || 'New target'}</h2>
    {#if !isNew}<span class="badge muted">{kinds[base.kind].title}</span>{/if}
    {#if !isNew && !base.enabled}<span class="badge muted">Off</span>{/if}
  </header>
  {#if base.last_error && base.last_error_at}
    <p class="error small" role="status">Last send failed {ago(base.last_error_at)}: {base.last_error}</p>
  {/if}
  <form onsubmit={save}>
    <div class="fields">
      <div class="field">
        <label for={`${cardId}-name`}>
          <span>Name <Help text="A name for this target, unique among your notification targets." /></span>
          <input id={`${cardId}-name`} bind:value={draft.name} maxlength="100" required />
        </label>
        {#if errors.name}<p class="error small">{errors.name[0]}</p>{/if}
      </div>
      <div class="field">
        <label for={`${cardId}-kind`}>
          <span>Kind <Help text="Discord and ntfy directly; Apprise for Telegram, Pushover, Slack, email and 100+ more; Webhook for anything that takes JSON." /></span>
          <select id={`${cardId}-kind`} bind:value={draft.kind}>
            {#each Object.entries(kinds) as [k, v] (k)}<option value={k}>{v.title}</option>{/each}
          </select>
        </label>
      </div>
      <div class="field wide">
        <label for={`${cardId}-url`}>
          <span>{kind.url} <Help text={`${kind.urlHelp} Stored but never shown again; leave empty to keep the saved one.`} /></span>
          <input id={`${cardId}-url`} type="password" bind:value={url} autocomplete="off" inputmode="url"
            placeholder={base.has_url ? 'Saved (leave empty to keep)' : kind.placeholder} required={isNew} />
        </label>
        {#if errors.url}<p class="error small">{errors.url[0]}</p>{/if}
      </div>
      {#if kind.token}
        <div class="field wide">
          <label for={`${cardId}-token`}>
            <span>{kind.token} <Help text={`${kind.tokenHelp} Stored but never shown again.`} /></span>
            <input id={`${cardId}-token`} type="password" bind:value={token} autocomplete="off" disabled={clearToken}
              placeholder={base.has_token ? 'Saved (leave empty to keep)' : 'Optional'} />
          </label>
          {#if base.has_token}
            <label class="check small"><input type="checkbox" bind:checked={clearToken} /> <span>Remove the saved {kind.token.toLowerCase()}</span></label>
          {/if}
          {#if errors.token}<p class="error small">{errors.token[0]}</p>{/if}
        </div>
      {/if}
      <fieldset class="field wide events">
        <legend>Events</legend>
        {#each events as [ev, label, help] (ev)}
          <label class="check">
            <input type="checkbox" checked={draft.events.includes(ev)} onchange={(e) => toggle(ev, e.currentTarget.checked)} />
            <span>{label}</span> <Help text={help} />
          </label>
        {/each}
        {#if errors.events}<p class="error small">{errors.events[0]}</p>{/if}
      </fieldset>
      <div class="field">
        <label for={`${cardId}-quiet-start`}>
          <span>Quiet from <Help text="Optional, local time. During quiet hours only errors are sent; the rest are sent as one summary when they end." /></span>
          <input id={`${cardId}-quiet-start`} type="time" value={draft.quiet_start?.slice(0, 5) ?? ''}
            onchange={(e) => (draft.quiet_start = e.currentTarget.value || null)} />
        </label>
      </div>
      <div class="field">
        <label for={`${cardId}-quiet-end`}>
          <span>Quiet until <Help text="When quiet hours end; may be the next morning." /></span>
          <input id={`${cardId}-quiet-end`} type="time" value={draft.quiet_end?.slice(0, 5) ?? ''}
            onchange={(e) => (draft.quiet_end = e.currentTarget.value || null)} />
        </label>
        {#if errors.quiet_end}<p class="error small">{errors.quiet_end[0]}</p>{/if}
      </div>
      <div class="field wide">
        <label class="check" for={`${cardId}-enabled`}>
          <input id={`${cardId}-enabled`} type="checkbox" bind:checked={draft.enabled} />
          <span>Enabled</span>
          <Help text="Turn off to stop sending to this target without removing it." />
        </label>
      </div>
    </div>
    {#if !isNew}
      <div class="actions">
        <button type="button" onclick={sendTest} disabled={busy || dirty}>Send test</button>
        {#if dirty}<span class="muted small">Save first.</span>{/if}
        {#if test}<span class="small" class:error={!test.ok} class:ok={test.ok} role="status">{test.text}</span>{/if}
      </div>
    {/if}
    <div class="actions">
      <button class="primary" disabled={!dirty || busy}>{isNew ? 'Add target' : 'Save'}</button>
      <button type="button" disabled={!dirty || busy} onclick={reset}>{isNew ? 'Discard' : 'Reset'}</button>
      {#if !isNew}<button type="button" class="danger" disabled={busy} onclick={() => (removing = true)}>Remove</button>{/if}
      {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
    </div>
  </form>
</section>

<Modal bind:open={removing} title="Remove target">
  <form onsubmit={remove}>
    <p>Remove {base.name}? Nothing more is sent to it.</p>
    <div class="actions">
      <button type="button" onclick={() => (removing = false)}>Cancel</button>
      <button class="danger">Remove</button>
    </div>
  </form>
</Modal>

<style>
  .events { display: flex; flex-wrap: wrap; gap: 0.4rem 1.25rem; border: 0; padding: 0; margin: 0; }
  .events legend { font-weight: 600; margin-bottom: 0.3rem; }
</style>
