<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { put, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { searchFields, pickSearch, checkFields, normalise, same, appTitles, type AppName, type SearchSettings } from '../lib/settings';
  import SearchFields from './SearchFields.svelte';

  let { app, defaults = $bindable() }: { app: AppName; defaults: SearchSettings } = $props();

  // The page is keyed by app and the form owns its draft, so the props are read once.
  const fields = untrack(() => searchFields(app));
  const formId = untrack(() => `defaults-${app}`);
  let draft = $state(untrack(() => structuredClone($state.snapshot(defaults))));
  let errors = $state<Record<string, string[]>>({});
  let status = $state('');
  let busy = $state(false);

  const local = $derived(checkFields(fields, draft));
  const dirty = $derived(!same(normalise(pickSearch(draft)), pickSearch(defaults)));
  $effect(() => setDirty(formId, dirty));
  onDestroy(() => setDirty(formId, false));

  async function save(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    errors = {};
    status = '';
    try {
      defaults = await put<SearchSettings>(`/api/apps/${app}/defaults`, normalise(pickSearch(draft)));
      draft = structuredClone($state.snapshot(defaults));
      status = 'Saved.';
    } catch (e) {
      status = message(e);
      if (e instanceof ApiError) errors = e.fields;
    } finally {
      busy = false;
    }
  }

  function reset() {
    draft = structuredClone($state.snapshot(defaults));
    errors = {};
    status = '';
  }
</script>

<section class="card defaults">
  <h2>App defaults</h2>
  <p class="muted small">Used as the starting settings for new {appTitles[app]} instances.</p>
  <form onsubmit={save}>
    <SearchFields {fields} bind:value={draft} errors={{ ...local, ...errors }} idPrefix={`defaults-${app}`} />
    <div class="actions">
      <button class="primary" disabled={!dirty || busy || Object.keys(local).length > 0}>Save defaults</button>
      <button type="button" disabled={!dirty || busy} onclick={reset}>Reset</button>
      {#if status}<span class="small" class:error={Object.keys(errors).length > 0 || status !== 'Saved.'}>{status}</span>{/if}
    </div>
  </form>
</section>

<style>
  h2 { font-size: 1.1rem; margin: 0; }
  p { margin: 0.25rem 0 1rem; }
</style>
