<script lang="ts">
  import LoadError from './LoadError.svelte';
  import { urlParam, setUrlParam } from '../lib/url';
  import { toast } from '../lib/toast.svelte';
  import { api, get, put, message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { openSongMenu } from '../lib/songMenu.svelte';
  import { cover } from '../lib/library';
  import { navigate } from '../lib/router.svelte';
  import { player, current, playNow, enqueue, playNext } from '../lib/player.svelte';
  import { toItem, toSaved, savedOf, fresh, shuffled, type SavedTrack } from '../lib/savedTracks';
  import { isDisliked, loadLikes } from '../lib/likes.svelte';
  import { songCount, SONG_DRAG } from '../lib/playlists.svelte';
  import IconButton from './IconButton.svelte';
  import LikeButton from './LikeButton.svelte';
  import RatingStars from './RatingStars.svelte';
  import { ratingOf, rate } from '../lib/ratings.svelte';
  import AddToPlaylist from './AddToPlaylist.svelte';
  import Modal from './Modal.svelte';
  import Pager from './Pager.svelte';
  import SongSearch from './SongSearch.svelte';

  loadLikes(); // LIKE-03: Shuffle leaves disliked songs out

  // QUEUE-04: one playlist in My Songs' main panel: its songs in a searchable, sortable, paged table. Every change (drag to
  // reorder, remove, rename, add) is saved at once; `onchange` refreshes the side panel's counts.
  let { id, onchange }: { id: number; onchange: () => void } = $props();
  interface Row { key: number; song: SavedTrack }

  let savedName = $state('');
  let name = $state('');
  let rows = $state<Row[] | null>(null);
  let errors = $state<string[]>([]);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);
  let n = 0;

  function load() {
    return get<{ name: string; tracks: SavedTrack[]; errors: string[] }>(`/api/saved-queues/${id}`)
      .then((q) => {
        [savedName, name, errors, error] = [q.name, q.name, q.errors, ''];
        rows = q.tracks.map((song) => ({ key: n++, song }));
      })
      .catch((e) => (error = message(e)));
  }
  load();

  /** Saves the playlist as `next` (shown at once; reloaded if the save fails). */
  async function save(next: Row[], newName = savedName) {
    const before = rows;
    rows = next;
    busy = true;
    try {
      await put(`/api/saved-queues/${id}`, { name: newName, tracks: next.map((r) => savedOf(r.song)) });
      [savedName, name] = [newName.trim(), newName.trim()];
      onchange();
      return true;
    } catch (e) {
      [rows, note] = [before, { ok: false, text: message(e) }];
      return false;
    } finally {
      busy = false;
    }
  }
  const rename = (e: SubmitEvent) => { e.preventDefault(); if (rows) save(rows, name).then((ok) => ok && (note = { ok: true, text: 'Renamed.' })); };
  // UI-23: a removal can be undone from its toast (the playlist saved as it was).
  function remove(row: Row) {
    if (!rows) return;
    const before = rows;
    save(rows.filter((r) => r !== row)).then((ok) => ok && toast(`Removed ${row.song.title || 'the song'} from “${savedName}”.`, true,
      { label: 'Undo', run: () => save(before) }));
  }
  function addCurrent() {
    if (!rows) return;
    const have = new Set(rows.map((r) => `${r.song.instance_id}:${r.song.track_id}`));
    const added = player.queue.flatMap((q) => {
      const s = toSaved(q);
      if (!s || !have.add(`${s.instance_id}:${s.track_id}`)) return [];
      return [{ key: n++, song: { ...s, track_file_id: q.trackFileId, album_images: null } }];
    });
    save([...rows, ...added]).then((ok) => ok && (note = { ok: true, text: `Added ${songCount(added.length)} from the current queue.` }));
  }

  let deleting = $state(false);
  async function deletePlaylist() {
    busy = true;
    try {
      await api('DELETE', `/api/saved-queues/${id}`);
      deleting = false;
      onchange();
      navigate('/queues');
    } catch (e) {
      [note, deleting] = [{ ok: false, text: message(e) }, false];
    } finally {
      busy = false;
    }
  }

  const playable = $derived((rows ?? []).filter((r) => r.song.track_file_id > 0).map((r) => r.song));
  const playingHere = (s: SavedTrack) => current()?.instanceId === s.instance_id && current()?.trackFileId === s.track_file_id && s.track_file_id > 0;
  function play(s: SavedTrack) {
    if (playingHere(s)) player.paused = !player.paused;
    else playNow(playable.map(toItem), playable.indexOf(s));
  }

  // Search (every word in the title, artist or album), sort by a heading (a third click goes back to the playlist's order), pages.
  let query = $state(urlParam('q') ?? ''); // UI-27
  $effect(() => setUrlParam('q', query.trim()));
  type Column = 'title' | 'artist' | 'album' | 'rating';
  // UI-32: the sort is remembered (for every playlist), as `column` or `column:desc`.
  const sortKey = 'rn-huntarr.playlist.sort';
  const [savedSort, savedDir] = (localStorage.getItem(sortKey) ?? '').split(':');
  let sort = $state<Column | null>((['title', 'artist', 'album', 'rating'] as const).find((c) => c === savedSort) ?? null);
  let desc = $state(savedDir === 'desc');
  $effect(() => localStorage.setItem(sortKey, sort ? `${sort}${desc ? ':desc' : ''}` : ''));
  function sortBy(c: Column) {
    const first = c === 'rating'; // RATE-01: the best rated first, then lowest first, then the playlist's order
    if (sort !== c) [sort, desc] = [c, first];
    else if (desc !== first) sort = null;
    else desc = !first;
  }
  const ariaSort = (c: Column) => (sort !== c ? 'none' : desc ? 'descending' : 'ascending');
  const shown = $derived.by(() => {
    const words = query.toLowerCase().split(/\s+/).filter(Boolean);
    const list = (rows ?? []).filter((r) => words.every((w) => `${r.song.title} ${r.song.artist} ${r.song.album}`.toLowerCase().includes(w)));
    if (!sort) return list;
    const s = sort;
    const by = (r: (typeof list)[number]) => ratingOf({ instanceId: r.song.instance_id, trackId: r.song.track_id }); // unrated: 0
    return [...list].sort((a, b) => (s === 'rating' ? by(a) - by(b) : a.song[s].localeCompare(b.song[s], undefined, { sensitivity: 'base' }))
      * (desc ? -1 : 1));
  });
  const sizes = [25, 50, 100];
  const sizeKey = 'rn-huntarr.playlist.page-size';
  let pageSize = $state(sizes.find((s) => s === Number(localStorage.getItem(sizeKey))) ?? 25);
  let page = $state(1);
  const pages = $derived(Math.max(1, Math.ceil(shown.length / pageSize)));
  const paged = $derived(shown.slice((Math.min(page, pages) - 1) * pageSize, Math.min(page, pages) * pageSize));
  const artKey = 'rn-huntarr.playlist.art';
  let art = $state(localStorage.getItem(artKey) === '1');
  $effect(() => localStorage.setItem(artKey, art ? '1' : '0'));

  // Drag a row onto another to move it there (in the playlist's own order only), or onto a playlist in the side panel to add it there.
  let dragging = $state<Row | null>(null);
  let over = $state<number | null>(null);
  const canReorder = $derived(sort === null && !busy);
  function start(e: DragEvent, row: Row) {
    dragging = row;
    e.dataTransfer?.setData(SONG_DRAG, JSON.stringify(savedOf(row.song)));
    e.dataTransfer?.setData('text/plain', `${row.song.artist} – ${row.song.title}`);
  }
  function drop(target: Row) {
    const from = dragging;
    [dragging, over] = [null, null];
    if (!rows || !from || from === target) return;
    const next = rows.filter((r) => r !== from);
    next.splice(rows.indexOf(target), 0, from); // to the target's place: after it when moving down, before it when moving up
    save(next);
  }

  // QUEUE-09: tick rows (shift-click ticks a range) for Play next, Add to playlist, Rate or Remove on them all.
  let picked = $state(new Set<number>());
  let lastPick: number | null = null;
  const pickedRows = $derived((rows ?? []).filter((r) => picked.has(r.key)));
  function pick(row: Row, e: MouseEvent) {
    const next = new Set(picked);
    const on = !next.has(row.key);
    const from = lastPick === null ? -1 : shown.findIndex((r) => r.key === lastPick);
    const to = shown.indexOf(row);
    const range = e.shiftKey && from >= 0 ? shown.slice(Math.min(from, to), Math.max(from, to) + 1) : [row];
    for (const r of range) if (on) next.add(r.key); else next.delete(r.key);
    [picked, lastPick] = [next, row.key];
  }
  const allPicked = $derived(paged.length > 0 && paged.every((r) => picked.has(r.key)));
  const pickPage = () => (picked = allPicked ? new Set([...picked].filter((k) => !paged.some((r) => r.key === k))) : new Set([...picked, ...paged.map((r) => r.key)]));
  function playPickedNext() {
    const songs = pickedRows.filter((r) => r.song.track_file_id > 0).map((r) => toItem(r.song));
    playNext(songs);
    toast(`${songCount(songs.length)} play next.`);
  }
  async function ratePicked(n: number) {
    const list = pickedRows;
    const results = await Promise.allSettled(list.map((r) => rate(toItem(r.song), n)));
    const failed = results.filter((r) => r.status === 'rejected').length;
    toast(failed ? `${failed} of ${songCount(list.length)} couldn't be rated.` : `Rated ${songCount(list.length)} ${n} ${n === 1 ? 'star' : 'stars'}.`, !failed);
  }
  function removePicked() {
    if (!rows) return;
    const [before, count] = [rows, pickedRows.length];
    save(rows.filter((r) => !picked.has(r.key))).then((ok) => {
      if (!ok) return;
      picked = new Set();
      toast(`Removed ${songCount(count)} from “${savedName}”.`, true, { label: 'Undo', run: () => save(before) });
    });
  }

  let adding = $state(false);
  const have = $derived(new Set((rows ?? []).map((r) => `${r.song.instance_id}:${r.song.track_id}`)));
</script>

{#if error}
  <LoadError text={error} />
{:else if rows === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <form class="head" onsubmit={rename}>
    <input class="name" bind:value={name} maxlength="100" aria-label="Playlist name" />
    {#if name.trim() !== savedName}
      <button type="submit" class="primary" disabled={busy || !name.trim()}>Rename</button>
      <button type="button" onclick={() => (name = savedName)}>Cancel</button>
    {/if}
    <span class="spacer"></span>
    <button type="button" class="danger" disabled={busy} onclick={() => (deleting = true)}>Delete playlist</button>
  </form>
  {#each errors as e (e)}<p class="error small">{e}</p>{/each}

  <div class="icon-row tight">
    <IconButton plain icon={icons.play} text="Play" label={`Play “${savedName}”`} disabled={!playable.length} onclick={() => playNow(playable.map(toItem))} />
    <IconButton plain icon={icons.shuffle} text="Shuffle" label={`Play “${savedName}” in random order`} disabled={!playable.length}
      onclick={() => playNow(shuffled(playable).map(toItem).filter((i) => !isDisliked(i)))} />
    <IconButton plain icon={icons.queue} text="Queue" label={`Add “${savedName}” to the queue`} disabled={!playable.length}
      onclick={() => { enqueue(fresh(playable.map(toItem))); note = { ok: true, text: `Added ${songCount(playable.length)} to the queue.` }; }} />
    <IconButton plain icon={icons.savedQueues} text="Add current queue" label="Add the current queue's songs to this playlist" disabled={busy || !player.queue.length}
      onclick={addCurrent} />
    {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
  </div>

  <div class="tools">
    <button type="button" class="primary small add" onclick={() => (adding = true)}>
      <span class="icon" aria-hidden="true" style:mask-image={`url("${icons.add}")`}></span>Add song
    </button>
    <input type="search" class="small" bind:value={query} oninput={() => (page = 1)} placeholder="Search title, artist or album" aria-label="Search this playlist" />
    <label class="inline small"><input type="checkbox" bind:checked={art} /> Album art</label>
    <span class="muted small">{query ? `${shown.length} of ${songCount(rows.length)}` : songCount(rows.length)}</span>
  </div>

  {#if picked.size}
    <div class="bulk" role="toolbar" aria-label="Selected songs">
      <strong class="small">{picked.size} selected</strong>
      <IconButton plain icon={icons.playNext} text="Play next" label="Play the selected songs next" onclick={playPickedNext} />
      <AddToPlaylist text="Add to playlist" label="Add the selected songs to a playlist" songs={() => pickedRows.map((r) => savedOf(r.song))} />
      <label class="small">Rate <select aria-label="Rate the selected songs" value="" onchange={(e) => { const n = Number(e.currentTarget.value); e.currentTarget.value = ''; if (n) ratePicked(n); }}>
        <option value="">…</option>{#each [5, 4, 3, 2, 1] as n (n)}<option value={n}>{'★'.repeat(n)}</option>{/each}
      </select></label>
      <IconButton plain icon={icons.clear} text="Remove" label="Remove the selected songs from this playlist" disabled={busy} onclick={removePicked} />
      <button type="button" class="link small" onclick={() => (picked = new Set())}>Clear selection</button>
    </div>
  {/if}

  <div class="card table-wrap">
    <table class="songs">
      <thead>
        <tr>
          <th class="act" aria-label="Drag to reorder"></th>
          <th class="act"><input type="checkbox" checked={allPicked} onclick={pickPage} aria-label="Select the songs on this page" /></th>
          <th class="num">#</th>{#if art}<th class="art" aria-label="Album art"></th>{/if}
          {#each [['title', 'Title'], ['artist', 'Artist'], ['album', 'Album']] as const as [c, label] (c)}
            <th aria-sort={ariaSort(c)}><button type="button" class="link" onclick={() => sortBy(c)}>{label}</button></th>
          {/each}
          <th aria-sort={ariaSort('rating')}><button type="button" class="link" onclick={() => sortBy('rating')}>Rating</button></th>
          <th aria-label="Actions"></th>
        </tr>
      </thead>
      <tbody>
        {#each paged as row (row.key)}
          {@const s = row.song}
          {@const here = playingHere(s)}
          {@const on = here && !player.paused}
          {@const albumUrl = `/lidarr/${s.instance_id}/${s.artist_id}/${s.album_id}`}
          <tr draggable={!busy} class:current={here} class:gone={s.track_file_id === 0} class:dragged={dragging === row}
            class:drop-target={over === row.key && dragging !== row}
            ondragstart={(e) => start(e, row)}
            ondragover={(e) => { if (dragging && canReorder) { e.preventDefault(); over = row.key; } }}
            ondragleave={() => { if (over === row.key) over = null; }}
            ondrop={(e) => { e.preventDefault(); drop(row); }}
            ondragend={() => { [dragging, over] = [null, null]; }} oncontextmenu={(e) => openSongMenu(e, toItem(s))}>
            <td class="act grip" title={sort ? 'Drag onto a playlist on the left to add it there' : 'Drag to move, or onto a playlist on the left'}>
              <span class="icon" aria-hidden="true" style:mask-image={`url("${icons.grip}")`}></span>
            </td>
            <td class="act"><input type="checkbox" checked={picked.has(row.key)} onclick={(e) => pick(row, e)} aria-label={`Select ${s.title}`} /></td>
            <td class="num muted">{rows.indexOf(row) + 1}</td>
            {#if art}
              <td class="art">{#if cover(s.instance_id, s.album_images, 'cover')}<img src={cover(s.instance_id, s.album_images, 'cover')} alt="" loading="lazy" />{/if}</td>
            {/if}
            <td><a href={albumUrl}>{s.title || 'Track'}</a>{#if s.track_file_id === 0} <span class="badge bad">Can't play</span>{/if}</td>
            <td><a href={`/lidarr/${s.instance_id}/${s.artist_id}`}>{s.artist}</a></td>
            <td><a href={albumUrl}>{s.album}</a></td>
            <td class="rate"><RatingStars item={toItem(s)} onerror={(text) => toast(text, false)} /></td><!-- RATE-01 -->
            <td class="row-actions">
              <IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${s.title}`} disabled={s.track_file_id === 0} onclick={() => play(s)} />
              <IconButton plain icon={icons.playNext} label={`Play ${s.title} next`} disabled={s.track_file_id === 0}
                onclick={() => { playNext([toItem(s)]); toast(`${s.title || 'The song'} plays next.`); }} />
              <IconButton plain icon={icons.clear} label={`Remove ${s.title} from this playlist`} disabled={busy} onclick={() => remove(row)} />
              <LikeButton item={toItem(s)} onerror={(text) => toast(text, false)} />
              <IconButton plain icon={icons.more} label={`More for ${s.title}`} onclick={(e) => openSongMenu(e, toItem(s))} />
            </td>
          </tr>
        {:else}
          <tr><td colspan={art ? 9 : 8} class="muted">{#if rows.length}No songs match the search.{:else}No songs yet: <button type="button" class="link" onclick={() => (adding = true)}>add some</button>, add them from an album page, or drag them here from another playlist.{/if}</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
  {#if shown.length > sizes[0]}
    <Pager bind:page {pages}>
      <span class="spacer"></span>
      <label class="inline small">Per page
        <select bind:value={pageSize} onchange={() => { page = 1; localStorage.setItem(sizeKey, String(pageSize)); }}>
          {#each sizes as size (size)}<option value={size}>{size}</option>{/each}
        </select>
      </label>
    </Pager>
  {/if}
  {#if sort}<p class="muted small">Sorted by {sort}: drag to reorder works in the playlist's own order (click the heading again to go back to it).</p>{/if}
{/if}

<SongSearch bind:open={adding} playlist={{ id, name: savedName }} {have} onadded={(text) => { note = { ok: true, text }; load(); onchange(); }} />

<Modal bind:open={deleting} title="Delete playlist">
  <p>Delete <strong>{savedName}</strong> ({songCount(rows?.length ?? 0)})? This can't be undone.</p>
  <div class="actions">
    <button type="button" onclick={() => (deleting = false)}>Cancel</button>
    <button type="button" class="danger" disabled={busy} onclick={deletePlaylist}>Delete</button>
  </div>
</Modal>

<style>
  .head { flex-direction: row; flex-wrap: wrap; align-items: center; gap: 0.5rem; margin-bottom: 0.75rem; }
  .head .name { flex: 0 1 22rem; min-width: 10rem; font-size: 1.15rem; font-weight: 600; }
  .head .spacer { flex: 1; }
  .tools { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 0.75rem; margin: 0.5rem 0; }
  .tools input[type='search'] { flex: 0 1 20rem; min-width: 10rem; }
  .add { display: inline-flex; align-items: center; gap: 0.4rem; }
  .add .icon { width: 0.9rem; height: 0.9rem; background: currentColor; mask: no-repeat center / contain; }
  .num, .act { width: 1%; white-space: nowrap; }
  .act input[type='checkbox'] { margin: 0; vertical-align: middle; }
  .bulk { display: flex; flex-wrap: wrap; align-items: center; gap: 0.4rem 0.75rem; margin: 0.5rem 0; padding: 0.4rem 0.75rem;
    border-radius: var(--radius-sm); background: color-mix(in srgb, var(--accent) 12%, var(--panel)); }
  .bulk select { width: auto; margin-left: 0.3rem; }
  .grip { cursor: grab; color: var(--muted); }
  .grip .icon { display: inline-block; width: 1rem; height: 1rem; background: currentColor; mask: no-repeat center / contain; vertical-align: middle; }
  .art { width: 1%; padding-block: 0.2rem; }
  .art img { display: block; width: 2.5rem; height: 2.5rem; object-fit: cover; border-radius: var(--radius-sm); }
  .row-actions { white-space: nowrap; text-align: right; width: 1%; }
  .rate { white-space: nowrap; width: 1%; }
  th button.link { font: inherit; font-weight: 600; color: inherit; padding: 0; min-height: 0; white-space: nowrap; }
  th[aria-sort='ascending'] button::after { content: ' ▲'; }
  th[aria-sort='descending'] button::after { content: ' ▼'; }
  tr[draggable='true'] { cursor: grab; }
  tr.dragged { opacity: 0.5; }
  tr.drop-target td { box-shadow: inset 0 2px 0 var(--accent); }
  tr.gone td { color: var(--muted); }
  @media (max-width: 600px) { .grip { display: none; } }
</style>
