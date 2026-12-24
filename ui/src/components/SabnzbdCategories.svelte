<script lang="ts">
  import { untrack } from 'svelte';
  import { api, get, message } from '../lib/api';
  import type { SabInstance } from '../lib/sabnzbd';
  import IconButton from './IconButton.svelte';
  import Modal from './Modal.svelte';
  import * as icons from '../lib/icons';
  import LoadError from './LoadError.svelte';

  // SAB-11: the Categories tab of the Home SABnzbd card: SABnzbd's own categories, added, edited and removed there.
  // Mounted only while the tab is open, like the History tab.
  let { instance }: { instance: SabInstance } = $props();

  interface Category { name: string; dir: string; pp: string; priority: number; order: number }
  const base = untrack(() => `/api/sabnzbd/instances/${instance.id}/category-settings`);

  // "" / -100: use the default category's ("*" has its own values, so it doesn't offer these).
  const processing: [string, string][] = [['', 'Default'], ['0', 'Download only'], ['1', '+Repair'], ['2', '+Unpack'], ['3', '+Delete']];
  const priorities: [number, string][] = [[-100, 'Default'], [2, 'Force'], [1, 'High'], [0, 'Normal'], [-1, 'Low'], [-2, 'Paused']];
  const label = <T,>(options: [T, string][], value: T) => options.find(([v]) => v === value)?.[1] ?? String(value);
  const title = (name: string) => (name === '*' ? 'Default' : name);

  let categories = $state<Category[] | null>(null);
  let error = $state('');

  async function load() {
    try {
      const r = await get<{ online: boolean; error: string | null; categories: Category[] | null }>(base);
      categories = r.categories;
      error = r.online ? '' : (r.error ?? 'SABnzbd could not be read.');
    } catch (e) {
      error = message(e);
    }
  }
  load();

  // Add (editing.isNew) or edit one category in a modal; SABnzbd keys categories by name, so a name can't change.
  let editing = $state<{ isNew: boolean; name: string; dir: string; pp: string; priority: number } | null>(null);
  let removing = $state<Category | null>(null);
  let busy = $state(false);
  let formError = $state('');

  function open(c: Category | null) {
    formError = '';
    editing = c ? { isNew: false, name: c.name, dir: c.dir, pp: c.pp, priority: c.priority } : { isNew: true, name: '', dir: '', pp: '', priority: -100 };
  }

  async function run(action: () => Promise<unknown>, done: () => void) {
    busy = true;
    formError = '';
    try {
      await action();
      done();
      await load();
    } catch (e) {
      formError = message(e);
    } finally {
      busy = false;
    }
  }

  function save(e: SubmitEvent) {
    e.preventDefault();
    const c = editing!;
    const name = c.name.trim().toLowerCase();
    if (c.isNew && categories?.some((x) => x.name === name)) {
      formError = `There is already a category named ${name}.`;
      return;
    }
    run(() => api('PUT', `${base}/${encodeURIComponent(name)}`, { dir: c.dir, pp: c.pp, priority: c.priority }), () => (editing = null));
  }

  function remove(e: SubmitEvent) {
    e.preventDefault();
    const name = removing!.name;
    run(() => api('DELETE', `${base}/${encodeURIComponent(name)}`), () => (removing = null));
  }
</script>

{#if error}<LoadError small text={error} retry={load} />{/if}
{#if categories === null}
  {#if !error}<div class="skeleton small" role="status" aria-label="Loading"></div>{/if}
{:else}
  <div class="table-wrap">
    <table class="small cats stack">
      <thead><tr><th>Name</th><th>Folder</th><th>Priority</th><th>Processing</th><th></th></tr></thead>
      <tbody>
        {#each categories as c (c.name)}
          <tr>
            <td class="primary">{title(c.name)}</td>
            <td data-label="Folder" class:muted={!c.dir}>{c.dir || '—'}</td>
            <td data-label="Priority">{label(priorities, c.priority)}</td>
            <td data-label="Processing">{label(processing, c.pp)}</td>
            <td class="row-action">
              <IconButton icon={icons.edit} plain label={`Edit ${title(c.name)}`} disabled={busy} onclick={() => open(c)} />
              {#if c.name !== '*'}
                <IconButton icon={icons.trash} plain tone="danger" label={`Remove ${c.name}`} disabled={busy}
                  onclick={() => { formError = ''; removing = c; }} />
              {/if}
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  <div class="pager small">
    <button type="button" class="add" disabled={busy} onclick={() => open(null)}>
      <span class="icon" aria-hidden="true" style:mask-image={`url("${icons.add}")`}></span>Add category
    </button>
    <span class="spacer"></span>
    <span class="muted">Saved in {instance.name}'s own settings.</span>
  </div>
{/if}

<Modal bind:open={() => editing !== null, (v) => { if (!v) editing = null; }} title={editing?.isNew ? 'Add category' : `Edit ${title(editing?.name ?? '')}`}>
  {#if editing}
    {@const isDefault = editing.name === '*'}
    <form onsubmit={save}>
      <div class="fields">
        {#if editing.isNew}
          <label>Name <input bind:value={editing.name} maxlength="100" required pattern="[^,]+" title="No commas" autocomplete="off" /></label>
        {/if}
        {#if !isDefault}
          <label>Folder <input bind:value={editing.dir} maxlength="255" placeholder="Completed download folder" autocomplete="off" /></label>
        {/if}
        <label>Priority
          <select bind:value={editing.priority}>
            {#each priorities.filter(([v]) => !isDefault || v !== -100) as [value, text] (value)}<option {value}>{text}</option>{/each}
          </select>
        </label>
        <label>Processing
          <select bind:value={editing.pp}>
            {#each processing.filter(([v]) => !isDefault || v !== '') as [value, text] (value)}<option {value}>{text}</option>{/each}
          </select>
        </label>
      </div>
      <p class="muted small">{isDefault ? 'Used by jobs with no category, and by categories set to Default.'
        : 'Default uses the Default category\'s setting. A relative folder is inside SABnzbd\'s completed download folder; empty uses that folder.'}</p>
      {#if formError}<p class="error small" role="alert">{formError}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (editing = null)}>Cancel</button>
        <button class="primary" disabled={busy}>{editing.isNew ? 'Add' : 'Save'}</button>
      </div>
    </form>
  {/if}
</Modal>

<Modal bind:open={() => removing !== null, (v) => { if (!v) removing = null; }} title="Remove category">
  <form onsubmit={remove}>
    <p>Remove the category <strong>{removing?.name}</strong> from {instance.name}?</p>
    <p class="muted small">Downloads already in it keep their settings. Apps that send downloads to this category will need another one.</p>
    {#if formError}<p class="error small" role="alert">{formError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (removing = null)}>Cancel</button>
      <button class="danger" disabled={busy}>Remove</button>
    </div>
  </form>
</Modal>

<style>
  .row-action { width: 1%; text-align: right; white-space: nowrap; }
  .pager { display: flex; align-items: center; gap: 0.75rem; margin-top: 0.75rem; }
  .spacer { flex: 1; }
  .add { display: inline-flex; align-items: center; gap: 0.4rem; white-space: nowrap; }
  .add .icon { width: 0.9rem; height: 0.9rem; background: currentColor; mask: no-repeat center / contain; }
  .fields label { display: flex; flex-direction: column; gap: 0.25rem; }
</style>
