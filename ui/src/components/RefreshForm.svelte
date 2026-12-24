<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { get, put, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { refreshDefaults, setRefresh, type RefreshKey } from '../lib/refresh.svelte';
  import LoadError from './LoadError.svelte';
  import Help from './Help.svelte';
  import * as icons from '../lib/icons';

  // REFRESH-01: an app's Refresh section; how often the UI reloads that app's data. Saved in the general settings.
  let { id, fields }: { id: string; fields: [RefreshKey, string, string][] } = $props();

  type Values = Partial<Record<RefreshKey, number>>;
  let base = $state<Values | null>(null);
  let draft = $state<Values>({});
  let errors = $state<Record<string, string[]>>({});
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);

  const pick = (s: Record<string, unknown>): Values => Object.fromEntries(untrack(() => fields).map(([k]) => [k, s[k] as number]));
  const load = () => get<Record<string, unknown>>('/api/settings/general')
    .then((s) => { base = pick(s); draft = { ...base }; note = null; })
    .catch((e) => (note = { ok: false, text: message(e) }));
  load();

  const formId = untrack(() => `refresh-${id}`);
  const dirty = $derived(!!base && fields.some(([k]) => draft[k] !== base![k]));
  $effect(() => setDirty(formId, dirty));
  onDestroy(() => setDirty(formId, false));

  async function save(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    errors = {};
    note = null;
    try {
      const saved = await put<Record<string, unknown>>('/api/settings/general', draft);
      setRefresh(saved);
      base = pick(saved);
      draft = { ...base };
      note = { ok: true, text: 'Saved.' };
    } catch (e) {
      note = { ok: false, text: message(e) };
      if (e instanceof ApiError) errors = e.fields;
    } finally {
      busy = false;
    }
  }

  const useDefaults = () => (draft = Object.fromEntries(fields.map(([k]) => [k, refreshDefaults[k]])));
</script>

<section class="card instance">
  <header><h2><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.refresh}")`}></span> Refresh</h2></header>
  <p class="muted small">How often, in seconds, the pages reload this data while it is on screen.</p>
  {#if base}
    <form onsubmit={save}>
      <div class="fields">
        {#each fields as [key, label, help] (key)}
          <div class="field">
            <label for={`${formId}-${key}`}>
              <span>{label} <Help text={`${help} Default ${refreshDefaults[key]} s.`} /></span>
              <input id={`${formId}-${key}`} type="number" inputmode="numeric" min="1" max="3600" step="1" required bind:value={draft[key]} />
            </label>
            {#if errors[key]}<p class="error small">{errors[key][0]}</p>{/if}
          </div>
        {/each}
      </div>
      <div class="actions">
        <button class="primary" disabled={!dirty || busy}>Save</button>
        <button type="button" disabled={!dirty || busy} onclick={() => { draft = { ...base! }; errors = {}; note = null; }}>Reset</button>
        <button type="button" disabled={busy} onclick={useDefaults}>Use defaults</button>
        {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
      </div>
    </form>
  {:else if note}
    <LoadError small text={note.text} retry={load} />
  {/if}
</section>

<style>
  h2 .icon { color: var(--accent); vertical-align: -0.125em; }
</style>
