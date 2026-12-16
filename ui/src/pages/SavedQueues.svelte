<script lang="ts">
  import { api, get, post, put, message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { player, playNow, enqueue } from '../lib/player.svelte';
  import { toItem, toSaved, fresh, type SavedTrack } from '../lib/savedTracks';
  import IconButton from '../components/IconButton.svelte';
  import Modal from '../components/Modal.svelte';

  // QUEUE-01: the saved play queues: save the current queue under a name, play or queue a saved one, overwrite one with the
  // current queue, open one to edit it, delete one.
  interface Summary { id: number; name: string; track_count: number; updated_at: string }

  let queues = $state<Summary[] | null>(null);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let name = $state('');
  let busy = $state(false);
  let confirming = $state<{ kind: 'update' | 'delete'; queue: Summary } | null>(null);
  let confirmOpen = $state(false);

  const load = () => get<Summary[]>('/api/saved-queues').then((q) => (queues = q)).catch((e) => (error = message(e)));
  load();

  // Old queue entries (saved in the browser before likes) have no track id and can't be saved.
  const current = $derived(player.queue.map(toSaved).filter((t) => t !== null));
  const skipped = $derived(player.queue.length - current.length);
  const songs = (n: number) => `${n} ${n === 1 ? 'song' : 'songs'}`;
  const when = (iso: string) => new Date(iso).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' });

  async function run(action: () => Promise<string>) {
    busy = true;
    note = null;
    try {
      note = { ok: true, text: await action() };
      await load();
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      busy = false;
    }
  }

  const saveCurrent = (e: SubmitEvent) => {
    e.preventDefault();
    return run(async () => {
      await post('/api/saved-queues', { name, tracks: current });
      const text = `Saved ${songs(current.length)} as “${name.trim()}”.${skipped ? ` ${songs(skipped)} from an older queue couldn't be saved.` : ''}`;
      name = '';
      return text;
    });
  };

  // Play / Queue a saved queue: its songs that can be played now.
  const playable = async (q: Summary) =>
    (await get<{ tracks: SavedTrack[] }>(`/api/saved-queues/${q.id}`)).tracks.filter((t) => t.track_file_id > 0).map(toItem);
  const play = (q: Summary) => run(async () => {
    const items = await playable(q);
    if (!items.length) throw new Error(`None of “${q.name}” can be played now.`);
    playNow(items);
    return `Playing “${q.name}”.`;
  });
  const queue = (q: Summary) => run(async () => {
    const items = await playable(q);
    if (!items.length) throw new Error(`None of “${q.name}” can be played now.`);
    enqueue(fresh(items));
    return `Added ${songs(items.length)} from “${q.name}” to the queue.`;
  });

  function ask(kind: 'update' | 'delete', queue: Summary) {
    confirming = { kind, queue };
    confirmOpen = true;
  }
  function confirm() {
    if (!confirming) return;
    const { kind, queue: q } = confirming;
    confirmOpen = false;
    return kind === 'delete'
      ? run(async () => (await api('DELETE', `/api/saved-queues/${q.id}`), `Deleted “${q.name}”.`))
      : run(async () => (await put(`/api/saved-queues/${q.id}`, { name: q.name, tracks: current }), `“${q.name}” now has the current queue's ${songs(current.length)}.`));
  }
</script>

<div class="page-head">
  <h1>Saved queues{#if queues} <span class="muted">· {queues.length}</span>{/if}</h1>
</div>

<form class="save" onsubmit={saveCurrent}>
  <input bind:value={name} maxlength="100" placeholder="Name" aria-label="Name for the current queue" disabled={!current.length} />
  <button type="submit" disabled={busy || !current.length || !name.trim()}>Save current queue</button>
  <span class="muted small">{current.length ? songs(current.length) : 'The queue is empty: play or queue some music first.'}</span>
</form>
{#if note}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}

{#if error}
  <p class="error">{error}</p>
{:else if queues === null}
  <p class="muted">Loading…</p>
{:else if queues.length === 0}
  <p class="muted">No saved queues yet. Build a queue in the player, then save it here.</p>
{:else}
  <div class="card table-wrap">
    <table>
      <thead><tr><th>Name</th><th>Songs</th><th>Updated</th><th aria-label="Actions"></th></tr></thead>
      <tbody>
        {#each queues as q (q.id)}
          <tr>
            <td><a href={`/queues/${q.id}`}>{q.name}</a></td>
            <td class="muted">{q.track_count}</td>
            <td class="muted">{when(q.updated_at)}</td>
            <td class="row-actions">
              <IconButton plain icon={icons.play} label={`Play “${q.name}”`} disabled={busy || !q.track_count} onclick={() => play(q)} />
              <IconButton plain icon={icons.queue} label={`Add “${q.name}” to the queue`} disabled={busy || !q.track_count} onclick={() => queue(q)} />
              <IconButton plain icon={icons.edit} label={`Edit “${q.name}”`} href={`/queues/${q.id}`} sameTab />
              <IconButton plain icon={icons.save} label={`Replace “${q.name}” with the current queue`} disabled={busy || !current.length}
                onclick={() => ask('update', q)} />
              <IconButton plain icon={icons.trash} tone="danger" label={`Delete “${q.name}”`} disabled={busy} onclick={() => ask('delete', q)} />
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}

<Modal bind:open={confirmOpen} title={confirming?.kind === 'delete' ? 'Delete saved queue' : 'Replace saved queue'}>
  {#if confirming}
    {#if confirming.kind === 'delete'}
      <p>Delete <strong>{confirming.queue.name}</strong> ({songs(confirming.queue.track_count)})? This can't be undone.</p>
    {:else}
      <p>Replace the {songs(confirming.queue.track_count)} in <strong>{confirming.queue.name}</strong> with the current queue's {songs(current.length)}?</p>
    {/if}
    <div class="actions">
      <button type="button" onclick={() => (confirmOpen = false)}>Cancel</button>
      <button type="button" class={confirming.kind === 'delete' ? 'danger' : 'primary'} onclick={confirm}>{confirming.kind === 'delete' ? 'Delete' : 'Replace'}</button>
    </div>
  {/if}
</Modal>

<style>
  .save { flex-direction: row; flex-wrap: wrap; align-items: center; gap: 0.4rem 0.6rem; margin-bottom: 0.75rem; }
  .save input { flex: 0 1 16rem; min-width: 8rem; }
  .row-actions { white-space: nowrap; text-align: right; width: 1%; }
</style>
