<script lang="ts">
  import { onDestroy } from 'svelte';
  import { api, get, put, message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { navigate } from '../lib/router.svelte';
  import { setDirty } from '../lib/dirty.svelte';
  import { player, playNow, enqueue } from '../lib/player.svelte';
  import { toItem, toSaved, savedOf, fresh, shuffled, type SavedTrack } from '../lib/savedTracks';
  import IconButton from '../components/IconButton.svelte';
  import { isDisliked, loadLikes } from '../lib/likes.svelte';
  import Modal from '../components/Modal.svelte';

  loadLikes(); // LIKE-03: Shuffle leaves disliked songs out

  // QUEUE-01: one saved queue, to edit: rename it, reorder or remove its songs, add the current queue's songs; then save.
  // Play / Shuffle / Queue use the saved songs that can be played now.
  let { id }: { id: string } = $props();
  interface Row { key: number; song: SavedTrack }

  let savedName = $state('');
  let name = $state('');
  let rows = $state<Row[] | null>(null);
  let savedKeys = $state('');
  let errors = $state<string[]>([]);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);
  let deleting = $state(false);
  let n = 0;

  const keysOf = (r: Row[]) => r.map((x) => `${x.song.instance_id}:${x.song.track_id}`).join(',');
  function load() {
    get<{ name: string; tracks: SavedTrack[]; errors: string[] }>(`/api/saved-queues/${id}`)
      .then((q) => {
        [savedName, name, errors] = [q.name, q.name, q.errors];
        rows = q.tracks.map((song) => ({ key: n++, song }));
        savedKeys = keysOf(rows);
      })
      .catch((e) => (error = message(e)));
  }
  load();

  const dirty = $derived(rows !== null && (name.trim() !== savedName || keysOf(rows) !== savedKeys));
  $effect(() => setDirty('saved-queue', dirty));
  onDestroy(() => setDirty('saved-queue', false));

  const playable = $derived((rows ?? []).filter((r) => r.song.track_file_id > 0).map((r) => r.song));
  const songs = (count: number) => `${count} ${count === 1 ? 'song' : 'songs'}`;

  function move(i: number, by: -1 | 1) {
    if (!rows) return;
    const [row] = rows.splice(i, 1);
    rows.splice(i + by, 0, row);
  }
  // Appends the player's queue (as saved songs; they show as playable until the next load says otherwise).
  function addCurrent() {
    if (!rows) return;
    const added = player.queue.flatMap((q) => {
      const s = toSaved(q);
      return s ? [{ key: n++, song: { ...s, track_file_id: q.trackFileId, album_images: null } }] : [];
    });
    rows.push(...added);
    note = { ok: true, text: `Added ${songs(added.length)} from the current queue. Save to keep them.` };
  }

  async function save(e?: SubmitEvent) {
    e?.preventDefault();
    if (!rows) return;
    busy = true;
    note = null;
    try {
      await put(`/api/saved-queues/${id}`, { name, tracks: rows.map((r) => savedOf(r.song)) });
      [savedName, name, savedKeys] = [name.trim(), name.trim(), keysOf(rows)];
      note = { ok: true, text: 'Saved.' };
    } catch (err) {
      note = { ok: false, text: message(err) };
    } finally {
      busy = false;
    }
  }
  async function remove() {
    busy = true;
    try {
      await api('DELETE', `/api/saved-queues/${id}`);
      setDirty('saved-queue', false);
      navigate('/queues');
    } catch (err) {
      [note, deleting] = [{ ok: false, text: message(err) }, false];
    } finally {
      busy = false;
    }
  }
</script>

<p class="small"><a href="/queues">Playlists</a></p>
{#if error}
  <p class="error">{error}</p>
{:else if rows === null}
  <p class="muted">Loading…</p>
{:else}
  <form class="head" onsubmit={save}>
    <input class="name" bind:value={name} maxlength="100" aria-label="Queue name" />
    <button type="submit" class="primary" disabled={busy || !dirty || !name.trim()}>Save changes</button>
    <button type="button" disabled={busy || !dirty} onclick={() => { note = null; load(); }}>Discard</button>
    <span class="spacer"></span>
    <button type="button" class="danger" disabled={busy} onclick={() => (deleting = true)}>Delete queue</button>
  </form>
  {#each errors as e (e)}<p class="error small">{e}</p>{/each}

  <div class="icon-row tight">
    <IconButton plain icon={icons.play} text="Play" label={`Play “${savedName}”`} disabled={!playable.length} onclick={() => playNow(playable.map(toItem))} />
    <IconButton plain icon={icons.shuffle} text="Shuffle" label={`Play “${savedName}” in random order`} disabled={!playable.length}
      onclick={() => playNow(shuffled(playable).map(toItem).filter((i) => !isDisliked(i)))} />
    <IconButton plain icon={icons.queue} text="Queue" label={`Add “${savedName}” to the queue`} disabled={!playable.length}
      onclick={() => { enqueue(fresh(playable.map(toItem))); note = { ok: true, text: `Added ${songs(playable.length)} to the queue.` }; }} />
    <IconButton plain icon={icons.add} text="Add current queue" label="Add the current queue's songs to this one" disabled={!player.queue.length}
      onclick={addCurrent} />
    {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
  </div>

  <div class="card table-wrap">
    <table>
      <thead><tr><th class="num">#</th><th>Title</th><th>Artist</th><th>Album</th><th aria-label="Actions"></th></tr></thead>
      <tbody>
        {#each rows as { key, song }, i (key)}
          <tr class:gone={song.track_file_id === 0}>
            <td class="num muted">{i + 1}</td>
            <td>{song.title}{#if song.track_file_id === 0} <span class="badge bad">Can't play</span>{/if}</td>
            <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}`}>{song.artist}</a></td>
            <td><a href={`/lidarr/${song.instance_id}/${song.artist_id}/${song.album_id}`}>{song.album}</a></td>
            <td class="row-actions">
              <IconButton plain icon={icons.play} label={`Play from ${song.title}`} disabled={song.track_file_id === 0}
                onclick={() => playNow(playable.map(toItem), playable.indexOf(song))} />
              <IconButton plain icon={icons.moveUp} label={`Move ${song.title} up`} disabled={i === 0} onclick={() => move(i, -1)} />
              <IconButton plain icon={icons.moveDown} label={`Move ${song.title} down`} disabled={i === rows.length - 1} onclick={() => move(i, 1)} />
              <IconButton plain icon={icons.clear} label={`Remove ${song.title}`} onclick={() => rows?.splice(i, 1)} />
            </td>
          </tr>
        {:else}
          <tr><td colspan="5" class="muted">No songs. Add the current queue's songs, or replace this queue from the Playlists tab of My Songs.</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
  {#if dirty}<p class="muted small">Unsaved changes.</p>{/if}
{/if}

<Modal bind:open={deleting} title="Delete saved queue">
  <p>Delete <strong>{savedName}</strong> ({songs(rows?.length ?? 0)})? This can't be undone.</p>
  <div class="actions">
    <button type="button" onclick={() => (deleting = false)}>Cancel</button>
    <button type="button" class="danger" disabled={busy} onclick={remove}>Delete</button>
  </div>
</Modal>

<style>
  .head { flex-direction: row; flex-wrap: wrap; align-items: center; gap: 0.5rem; margin-bottom: 0.75rem; }
  .head .name { flex: 0 1 22rem; min-width: 10rem; font-size: 1.15rem; font-weight: 600; }
  .head .spacer { flex: 1; }
  .num { width: 1%; }
  .row-actions { white-space: nowrap; text-align: right; width: 1%; }
  tr.gone td { color: var(--muted); }
</style>
