<script lang="ts">
  import { api, get, message, post, put } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { toast } from '../../lib/toast.svelte';
  import { clock } from '../../lib/scrub.svelte';
  import { matches } from '../../lib/library';
  import IconButton from '../IconButton.svelte';
  import LoadError from '../LoadError.svelte';
  import Modal from '../Modal.svelte';

  // WATCH-65: the moments this account keeps; of: only those of one movie or show, with nothing there when it has none.
  interface Moment { id: number; app: 'sonarr' | 'radarr'; instance_id: string; item_id: number; series_id: number; position: number; title: string; note: string; created_at: string }
  let { of }: { of?: { instance: string; movie?: string; series?: string } } = $props();
  let list = $state.raw<Moment[] | null>(null);
  let error = $state('');
  const load = () => get<Moment[]>('/api/media/moments').then((r) => ([list, error] = [r, ''])).catch((e) => (list ? toast(message(e), false) : (error = message(e))));
  load();
  let query = $state('');
  const shown = $derived((list ?? []).filter((m) => !of || (m.instance_id === of.instance && (of.series ? m.series_id === Number(of.series) : !m.series_id && m.item_id === Number(of.movie)))).filter((m) => matches(`${m.title} ${m.note}`, query)));
  let editing = $state.raw<Moment | null>(null);
  let note = $state('');
  let busy = $state(false);
  async function save(e: SubmitEvent) {
    e.preventDefault();
    busy = true;
    try {
      await put(`/api/media/moments/${editing!.id}`, { note });
      editing = null;
      await load();
    } catch (err) {
      toast(message(err), false);
    } finally {
      busy = false;
    }
  }
  async function remove(m: Moment) {
    const path = `/api/media/moments/${m.id}`;
    try {
      await api('DELETE', path);
      toast('Removed the moment.', true, { label: 'Undo', run: () => post(`${path}/restore`).then(load).catch((e) => toast(message(e), false)) });
    } catch (e) {
      toast(message(e), false);
    }
    await load();
  }
</script>

{#if !of && list?.length}<input type="search" class="find" aria-label="Search your moments" placeholder="Search by note or title" maxlength="200" bind:value={query} />{/if}
{#if error}
  {#if !of}<LoadError text={error} retry={load} />{/if}
{:else if !list}
  {#if !of}<div class="skeleton" role="status" aria-label="Loading"></div>{/if}
{:else if shown.length}
  {#if of}<h2>Your moments</h2>{/if}
  <ul>
    {#each shown as m (m.id)}
      <li>
        <a href={`/watch/${m.app}/${m.instance_id}/${m.item_id}?at=${Math.floor(m.position)}`}><span class="time">{clock(m.position)}</span>
          <span class="what"><strong>{m.note || m.title}</strong>{#if m.note && !(of && of.movie)}<span class="muted small">{m.title}</span>{/if}</span></a>
        <IconButton plain icon={icons.edit} label={`Change the note of the moment ${m.note || m.title} at ${clock(m.position)}`} onclick={() => ([editing, note] = [m, m.note])} />
        <IconButton plain icon={icons.clear} label={`Remove the moment ${m.note || m.title} at ${clock(m.position)}`} onclick={() => remove(m)} />
      </li>
    {/each}
  </ul>
{:else if !of && query.trim()}
  <p class="muted">No moment has that in its note or title.</p>
{:else if !of}
  <p class="muted">None yet. While a video plays, press R, or More on a phone, to keep that place with a note.</p>
{/if}

<Modal bind:open={() => editing !== null, (v) => { if (!v) editing = null; }} title={editing ? `${editing.title} · ${clock(editing.position)}` : 'Moment'}>
  <form onsubmit={save}>
    <!-- svelte-ignore a11y_autofocus -->
    <label>Note <input bind:value={note} maxlength="200" autofocus /></label>
    <div class="actions"><button type="button" onclick={() => (editing = null)}>Cancel</button> <button class="primary" disabled={busy}>Save</button></div>
  </form>
</Modal>

<style>
  .find { max-width: 20rem; margin-bottom: 0.75rem; }
  .actions { display: flex; justify-content: flex-end; gap: 0.5rem; }
  ul { list-style: none; margin: 0 0 1.5rem; padding: 0; max-width: 50rem; }
  li { display: flex; align-items: center; gap: 0.25rem; border-bottom: 1px solid var(--border); }
  a { flex: 1; min-width: 0; min-height: 44px; display: flex; align-items: center; gap: 0.75rem; padding: 0.5rem 0; color: inherit; text-decoration: none; }
  .time { flex: none; min-width: 4rem; color: var(--accent); font-variant-numeric: tabular-nums; }
  .what { min-width: 0; display: grid; overflow-wrap: anywhere; }
  @media not ((hover: none) and (pointer: coarse)) { a:hover strong { color: var(--accent); } }
</style>
