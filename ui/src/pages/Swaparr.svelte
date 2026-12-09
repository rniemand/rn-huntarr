<script lang="ts">
  import { onDestroy } from 'svelte';
  import { get, post, put, message, ApiError } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { appTitles, checkFields, normalise, same, type AppName, type Field } from '../lib/settings';
  import SearchFields from '../components/SearchFields.svelte';
  import Help from '../components/Help.svelte';

  // SWAP-08: settings (GET/PUT /api/settings/swaparr), per-instance opt-in, tracked items, strike resets (SWAP-07).
  interface Settings {
    enabled: boolean;
    max_strikes: number;
    max_download_time: string;
    ignore_above_size: string;
    remove_from_client: boolean;
    dry_run: boolean;
  }
  interface Item { queue_id: number; name: string; status: string; strikes: number; last_strike_at: string | null }
  interface InstanceRow { instance_id: string; app: AppName; name: string; swaparr_enabled: boolean; paused: boolean; items: Item[] }
  interface Stats { total_tracked: number; currently_striked: number; removed: number }
  interface Status { enabled: boolean; settings: Settings; statistics: Record<string, Stats>; instances: InstanceRow[] }

  type Key = keyof Settings;
  const switches: Field<Key>[] = [
    { key: 'enabled', label: 'Enable Swaparr', type: 'bool',
      help: 'Master switch. Each instance must also opt in below.' },
  ];
  const thresholds: Field<Key>[] = [
    { key: 'max_strikes', label: 'Strikes before removal', type: 'int', min: 1, max: 10,
      help: 'A stuck download gets one strike per cycle; at this many (1 to 10) it is removed and blocklisted.' },
  ];
  const actions: Field<Key>[] = [
    { key: 'remove_from_client', label: 'Remove from download client', type: 'bool',
      help: 'Also delete the download (and its files) from the download client, not just from the *arr queue.' },
    { key: 'dry_run', label: 'Dry run', type: 'bool',
      help: 'Only log what would be removed ("Would Remove" in the Swaparr log). Nothing is deleted.' },
  ];
  const allFields = [...switches, ...thresholds, ...actions];
  const textChecks: Record<'max_download_time' | 'ignore_above_size', [RegExp, string]> = {
    max_download_time: [/^[1-9]\d*[mhd]$/, 'Use <number><m|h|d>, e.g. 2h.'],
    ignore_above_size: [/^\d+(\.\d+)?(B|KB|MB|GB|TB)$/i, 'Use <number><B|KB|MB|GB|TB>, e.g. 25GB.'],
  };

  let saved = $state<Settings | null>(null);
  let draft = $state<Settings | null>(null);
  let status = $state<Status | null>(null);
  let loadError = $state('');
  let errors = $state<Record<string, string[]>>({});
  let saveNote = $state('');
  let notes = $state<Record<string, string>>({});
  let busy = $state(false);

  const local = $derived.by(() => {
    if (!draft) return {};
    const e = checkFields(allFields, draft);
    for (const [key, [re, msg]] of Object.entries(textChecks)) if (!re.test(String(draft[key as Key]).trim())) e[key] = [msg];
    return e;
  });
  const current = $derived(draft ? normalise({ ...draft, max_download_time: draft.max_download_time.trim(), ignore_above_size: draft.ignore_above_size.trim() }) : null);
  const dirty = $derived(!!current && !!saved && !same(current, saved));
  const fieldErrors = $derived({ ...local, ...errors });
  $effect(() => setDirty('swaparr', dirty));
  onDestroy(() => setDirty('swaparr', false));

  function take(s: Settings) {
    saved = s;
    draft = structuredClone(s);
  }

  async function load(withSettings = false) {
    try {
      const fresh = await get<Status>('/api/swaparr/status');
      if (withSettings) take(fresh.settings); // before it becomes a $state proxy, which structuredClone can't copy
      status = fresh;
    } catch (e) {
      loadError = message(e);
    }
  }
  load(true);

  async function save(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    errors = {};
    saveNote = '';
    try {
      take(await put<Settings>('/api/settings/swaparr', current));
      saveNote = 'Saved.';
      load();
    } catch (e) {
      saveNote = message(e);
      if (e instanceof ApiError) errors = e.fields;
    } finally {
      busy = false;
    }
  }

  async function optIn(row: InstanceRow, on: boolean) {
    try {
      await put(`/api/instances/${row.instance_id}`, { swaparr_enabled: on });
      row.swaparr_enabled = on;
      notes[row.instance_id] = '';
    } catch (e) {
      notes[row.instance_id] = message(e);
    }
  }

  async function reset(row?: InstanceRow) {
    const what = row ? `the Swaparr strikes of ${appTitles[row.app]} · ${row.name}` : 'the Swaparr strikes of every instance';
    if (!confirm(`Reset ${what}? Tracked downloads start again from zero strikes.`)) return;
    const key = row?.instance_id ?? 'all';
    try {
      const r = await post<{ deleted: number }>('/api/swaparr/reset', row ? { instance_id: row.instance_id } : undefined);
      notes[key] = `Reset (${r.deleted} ${r.deleted === 1 ? 'item' : 'items'} forgotten).`;
    } catch (e) {
      notes[key] = message(e);
    }
    load();
  }

  const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' }) : '—');
</script>

<h1>Swaparr</h1>
<p class="warning">Beta – only for torrent users. Swaparr removes and blocklists downloads that look stuck, so the *arr searches for another release.</p>

{#if loadError}
  <p class="error">{loadError}</p>
{:else if !draft || !status}
  <p class="muted">Loading…</p>
{:else}
  <form class="settings" onsubmit={save}>
    <fieldset>
      <legend>Settings</legend>
      <SearchFields fields={switches} bind:value={draft} errors={fieldErrors} idPrefix="swaparr" />
      <SearchFields fields={thresholds} bind:value={draft} errors={fieldErrors} idPrefix="swaparr" />
      <div class="fields">
        <div class="field">
          <label for="swaparr-max_download_time">
            <span>Max download time <Help text="A download whose remaining time is at least this long gets a strike. <number><m|h|d>, e.g. 2h." /></span>
            <input id="swaparr-max_download_time" bind:value={draft.max_download_time} placeholder="2h" />
          </label>
          {#if fieldErrors.max_download_time}<p class="error small">{fieldErrors.max_download_time[0]}</p>{/if}
        </div>
        <div class="field">
          <label for="swaparr-ignore_above_size">
            <span>Ignore downloads from <Help text="Downloads at least this big are never touched. <number><B|KB|MB|GB|TB>, e.g. 25GB." /></span>
            <input id="swaparr-ignore_above_size" bind:value={draft.ignore_above_size} placeholder="25GB" />
          </label>
          {#if fieldErrors.ignore_above_size}<p class="error small">{fieldErrors.ignore_above_size[0]}</p>{/if}
        </div>
      </div>
      <SearchFields fields={actions} bind:value={draft} errors={fieldErrors} idPrefix="swaparr" />
    </fieldset>
    <div class="actions">
      <button class="primary" disabled={!dirty || busy || Object.keys(local).length > 0}>Save</button>
      <button type="button" disabled={!dirty || busy} onclick={() => { if (saved) take(saved); errors = {}; saveNote = ''; }}>Reset</button>
      {#if saveNote}<span class="small" class:error={saveNote !== 'Saved.'} role="status">{saveNote}</span>{/if}
    </div>
  </form>

  <section class="status">
    <div class="heading">
      <h2>Instances</h2>
      {#if !status.enabled}<span class="badge muted">Swaparr is off</span>{:else if status.settings.dry_run}<span class="badge warn">Dry run</span>{/if}
      <button type="button" class="link small" onclick={() => load()}>Refresh</button>
      <button type="button" class="danger small" disabled={status.instances.length === 0} onclick={() => reset()}>Reset all strikes</button>
      {#if notes.all}<span class="small" role="status">{notes.all}</span>{/if}
    </div>
    {#if status.instances.length === 0}
      <p class="muted">No instances yet. Add one on an app page.</p>
    {/if}
    {#each status.instances as row (row.instance_id)}
      {@const stats = status.statistics[row.instance_id]}
      <div class="card">
        <div class="heading">
          <h3>{appTitles[row.app]} · {row.name}</h3>
          {#if row.paused}<span class="badge muted">Paused</span>{/if}
          <label class="check small">
            <input type="checkbox" checked={row.swaparr_enabled} onchange={(e) => optIn(row, e.currentTarget.checked)} />
            Use Swaparr on this instance
          </label>
        </div>
        <p class="small muted">
          {stats.total_tracked} tracked · {stats.currently_striked} with strikes · {stats.removed} removed in total
        </p>
        {#if row.items.length > 0}
          <div class="table-wrap">
            <table class="small">
              <thead><tr><th>Download</th><th>Status</th><th>Strikes</th><th>Last strike</th></tr></thead>
              <tbody>
                {#each row.items as item (item.queue_id)}
                  <tr>
                    <td class="name">{item.name}</td>
                    <td>{item.status || '—'}</td>
                    <td>{item.strikes} / {status.settings.max_strikes}</td>
                    <td>{when(item.last_strike_at)}</td>
                  </tr>
                {/each}
              </tbody>
            </table>
          </div>
        {:else}
          <p class="small muted">Nothing tracked.</p>
        {/if}
        <div class="actions">
          <button type="button" class="danger small" disabled={row.items.length === 0} onclick={() => reset(row)}>Reset strikes</button>
          {#if notes[row.instance_id]}<span class="small" role="status">{notes[row.instance_id]}</span>{/if}
        </div>
      </div>
    {/each}
  </section>
{/if}

<style>
  .settings { gap: 1rem; max-width: 60rem; }
  .status { display: grid; gap: 1rem; margin-top: 1.5rem; max-width: 60rem; }
  .heading { display: flex; flex-wrap: wrap; align-items: center; gap: 0.75rem; }
  .heading h2, .heading h3 { margin: 0; font-size: 1.1rem; }
  .heading .check { margin-left: auto; display: flex; gap: 0.4rem; align-items: center; }
  .table-wrap { overflow-x: auto; }
  .name { word-break: break-all; }
</style>
