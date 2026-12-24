<script lang="ts">
  import { tick, untrack } from 'svelte';
  import SongBulk from './SongBulk.svelte';
  import { pickRows, pickPage } from '../lib/pick';
  import LoadError from './LoadError.svelte';
  import { toast } from '../lib/toast.svelte';
  import { api, ApiError, get, post, put, message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { openSongMenu, type SongAction } from '../lib/songMenu.svelte';
  import { cover } from '../lib/library';
  import { navigate } from '../lib/router.svelte';
  import { copyName } from '../lib/copyName';
  import { player, current, playNow, enqueue, playNext } from '../lib/player.svelte';
  import { toItem, toSaved, savedOf, fresh, shufflePlay, type SavedTrack } from '../lib/savedTracks';
  import { isDisliked, loadLikes } from '../lib/likes.svelte';
  import { loadPlaylists, playlists, songCount, dragSongs, type Playlist } from '../lib/playlists.svelte';
  import IconButton from './IconButton.svelte';
  import LikeButton from './LikeButton.svelte';
  import RatingStars from './RatingStars.svelte';
  import PlayCount from './PlayCount.svelte';
  import { ratingOf } from '../lib/ratings.svelte';
  import { playsOf } from '../lib/plays.svelte';
  import Modal from './Modal.svelte';
  import SongPager from './SongPager.svelte';
  import { Paged, songView } from '../lib/paged.svelte';
  import SongSearch from './SongSearch.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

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
  let busy = $state(false);
  let saving: Promise<unknown> = Promise.resolve();
  let n = 0;

  // QUEUE-16: which version of the playlist this shows. A save names it, so it can't undo a change made elsewhere meanwhile.
  let version = $state('');
  let latest = 0; // a load that a newer load or a save has overtaken is dropped
  function load() {
    const mine = ++latest;
    return get<{ name: string; tracks: SavedTrack[]; errors: string[]; updated_at: string }>(`/api/saved-queues/${id}`)
      .then((q) => {
        if (mine !== latest) return;
        if (name === savedName) name = q.name; // else a new name is being typed
        [savedName, errors, error, version] = [q.name, q.errors, '', q.updated_at];
        rows = q.tracks.map((song) => ({ key: n++, song }));
      })
      .catch((e) => {
        if (mine !== latest) return;
        if (rows) toast(message(e), false);
        else error = message(e);
      });
  }
  load();
  // Songs added from anywhere (a song menu, the player, a drop on the side panel) show up as a newer version in the side panel's list.
  $effect(() => {
    const listed = playlists.list?.find((p) => p.id === id)?.updated_at;
    if (listed && version && !busy && Date.parse(listed) > Date.parse(version)) untrack(load);
  });

  /** Saves the playlist as `next` (shown at once; reloaded if the save fails). */
  async function save(next: Row[], newName = savedName) {
    if (busy) return false;
    const before = rows;
    latest++;
    rows = next;
    busy = true;
    try {
      const request = put<Playlist>(`/api/saved-queues/${id}`, { name: newName, tracks: next.map((r) => savedOf(r.song)), updated_at: version });
      saving = request.catch(() => {});
      const saved = await request;
      version = saved.updated_at;
      [savedName, name] = [newName.trim(), newName.trim()];
      onchange();
      return true;
    } catch (e) {
      rows = before;
      toast(message(e), false);
      if (e instanceof ApiError && e.status === 409) await load();
      return false;
    } finally {
      busy = false;
    }
  }
  const rename = (e: SubmitEvent) => { e.preventDefault(); if (rows) save(rows, name).then((ok) => ok && toast('Renamed.')); };
  // UI-23: a removal can be undone from its toast: the songs go back to their places, and later changes stay.
  async function takeOut(gone: Row[], text: string) {
    if (!rows) return false;
    const places = rows.map((row, at) => ({ row, at })).filter((p) => gone.includes(p.row));
    const ok = await save(rows.filter((r) => !gone.includes(r)));
    if (ok) toast(text, true, { label: 'Undo', run: async () => {
      await saving; // another change on its way
      await tick();
      if (!rows) return;
      const next = [...rows];
      for (const { row, at } of places) next.splice(at, 0, row);
      return save(next);
    } });
    return ok;
  }
  const remove = (row: Row) => takeOut([row], `Removed ${row.song.title || 'the song'} from “${savedName}”.`);
  function addCurrent() {
    if (!rows) return;
    const have = new Set(rows.map((r) => `${r.song.instance_id}:${r.song.track_id}`));
    const added = player.queue.flatMap((q) => {
      const s = toSaved(q);
      if (!s || !have.add(`${s.instance_id}:${s.track_id}`)) return [];
      return [{ key: n++, song: { ...s, track_file_id: q.trackFileId, album_images: null } }];
    });
    save([...rows, ...added]).then((ok) => ok && toast(`Added ${songCount(added.length)} from the current queue.`));
  }

  // QUEUE-19: the songs as they are here, under a name of its own; the copy opens
  async function duplicate() {
    busy = true;
    try {
      const made = await post<Playlist>('/api/saved-queues', { name: copyName(savedName, playlists.list?.map((p) => p.name) ?? []), tracks: (rows ?? []).map((r) => savedOf(r.song)) });
      toast(`Copied “${savedName}” to “${made.name}”.`);
      await loadPlaylists(); // My Songs leaves a playlist that isn't in its list
      navigate(`/queues/${made.id}`);
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }

  let deleting = $state(false);
  async function deletePlaylist() {
    busy = true;
    const gone = { name: savedName, tracks: (rows ?? []).map((r) => savedOf(r.song)) };
    try {
      await api('DELETE', `/api/saved-queues/${id}`);
      deleting = false;
      // QUEUE-18: Undo makes it again; the page may have been left by then
      toast(`Deleted “${gone.name}”.`, true, { label: 'Undo', run: async () => {
        try {
          await post('/api/saved-queues', gone);
          toast(`“${gone.name}” is back.`);
        } catch (e) {
          toast(message(e), false);
        }
        loadPlaylists();
      } });
      onchange();
      navigate('/queues');
    } catch (e) {
      deleting = false;
      toast(message(e), false);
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
  const view = untrack(() => songView(`playlist ${id}`)); // QUEUE-19
  let query = $state(view.query);
  $effect(() => void (view.query = query));
  type Column = 'title' | 'artist' | 'album' | 'rating' | 'plays';
  // UI-32: the sort is remembered (for every playlist), as `column` or `column:desc`.
  const sortKey = 'rn-huntarr.playlist.sort';
  const [savedSort, savedDir] = (localStorage.getItem(sortKey) ?? '').split(':');
  let sort = $state<Column | null>((['title', 'artist', 'album', 'rating', 'plays'] as const).find((c) => c === savedSort) ?? null);
  let desc = $state(savedDir === 'desc');
  $effect(() => localStorage.setItem(sortKey, sort ? `${sort}${desc ? ':desc' : ''}` : ''));
  function sortBy(c: Column) {
    const first = c === 'rating' || c === 'plays'; // RATE-01, PLAY-29: the best rated or most played first, then lowest first, then the playlist's order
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
    const by = (r: (typeof list)[number]) => (s === 'plays' ? playsOf : ratingOf)({ instanceId: r.song.instance_id, trackId: r.song.track_id }); // unrated: 0
    return [...list].sort((a, b) => (s === 'rating' || s === 'plays' ? by(a) - by(b) : a.song[s].localeCompare(b.song[s], undefined, { sensitivity: 'base' }))
      * (desc ? -1 : 1));
  });
  const paged = new Paged(() => shown, () => query, view);
  const artKey = 'rn-huntarr.playlist.art';
  let art = $state(localStorage.getItem(artKey) === '1');
  $effect(() => localStorage.setItem(artKey, art ? '1' : '0'));

  // Drag a row onto another to move it there (in the playlist's own order only), or onto a playlist in the side panel to add it there.
  let dragging = $state<Row | null>(null);
  let over = $state<number | null>(null);
  const canReorder = $derived(sort === null && !busy);
  function start(e: DragEvent, row: Row) {
    dragging = row;
    dragSongs(e, [savedOf(row.song)]);
  }
  function drop(target: Row) {
    const from = dragging;
    [dragging, over] = [null, null];
    if (from) place(from, target);
  }
  /** Moves a row to another's place, and saves. */
  async function place(from: Row, target: Row) {
    if (!rows || from === target) return false;
    const next = rows.filter((r) => r !== from);
    next.splice(rows.indexOf(target), 0, from); // to the target's place: after it when moving down, before it when moving up
    return save(next);
  }
  // QUEUE-14: the same from the song menu, for a phone or the keyboard. Up and down step over rows the search hides.
  const moves = (row: Row): SongAction[] => {
    const at = shown.indexOf(row);
    const to = (label: string, target: Row | undefined): SongAction =>
      ({ label, disabled: !canReorder || !target || target === row, run: async () => {
        if (!target || !(await place(row, target))) return;
        toast(`Moved ${row.song.title || 'the song'} to place ${formatCount(rows!.indexOf(row) + 1)}.`);
        await tick();
        [...document.querySelectorAll<HTMLElement>(`#song-${row.key} .icon-btn`)].at(-1)?.focus(); // moving the row dropped the focus
      } });
    return [to('Move up', shown[at - 1]), to('Move down', shown[at + 1]), to('Move to top', rows?.[0])];
  };

  // QUEUE-09: tick rows (shift-click ticks a range) for Play next, Add to playlist, Rate or Remove on them all.
  let picked = $state(new Set<number>());
  let lastPick: number | null = null;
  const pickedRows = $derived((rows ?? []).filter((r) => picked.has(r.key)));
  function pick(row: Row, e: MouseEvent) {
    [picked, lastPick] = [pickRows(picked, shown.map((r) => r.key), row.key, lastPick, e.shiftKey), row.key];
  }
  const allPicked = $derived(paged.rows.length > 0 && paged.rows.every((r) => picked.has(r.key)));
  const pickAll = () => (picked = pickPage(picked, paged.rows.map((r) => r.key)));
  function removePicked() {
    takeOut(pickedRows, `Removed ${songCount(pickedRows.length)} from “${savedName}”.`).then((ok) => { if (ok) picked = new Set(); });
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
    <button type="button" disabled={busy} onclick={duplicate}>Duplicate</button>
    <button type="button" class="danger" disabled={busy} onclick={() => (deleting = true)}>Delete playlist</button>
  </form>
  {#each errors as e (e)}<LoadError small text={e} retry={load} />{/each}

  <div class="icon-row tight">
    <IconButton plain icon={icons.play} text="Play" label={`Play “${savedName}”`} disabled={!playable.length} onclick={() => playNow(playable.map(toItem))} />
    <IconButton plain icon={icons.shuffle} text="Shuffle" label={`Play “${savedName}” in random order`} disabled={!playable.length}
      onclick={() => shufflePlay(playable.map(toItem).filter((i) => !isDisliked(i)))} />
    <IconButton plain icon={icons.queue} text="Queue" label={`Add “${savedName}” to the queue`} disabled={!playable.length}
      onclick={() => { enqueue(fresh(playable.map(toItem))); toast(`Added ${songCount(playable.length)} to the queue.`); }} />
    <IconButton plain icon={icons.savedQueues} text="Add current queue" label="Add the current queue's songs to this playlist" disabled={busy || !player.queue.length}
      onclick={addCurrent} />
  </div>

  <div class="tools">
    <button type="button" class="primary small add" onclick={() => (adding = true)}>
      <span class="icon" aria-hidden="true" style:mask-image={`url("${icons.add}")`}></span>Add song
    </button>
    <input type="search" class="small" bind:value={query} placeholder="Search title, artist or album" aria-label="Search this playlist" />
    <label class="inline small"><input type="checkbox" bind:checked={art} /> Album art</label>
    <span class="muted small">{query ? `${formatCount(shown.length)} of ${songCount(rows.length)}` : songCount(rows.length)}</span>
  </div>

  <SongBulk items={pickedRows.map((r) => toItem(r.song))} onclear={() => (picked = new Set())}>
    <IconButton plain icon={icons.clear} text="Remove" label="Remove the selected songs from this playlist" disabled={busy} onclick={removePicked} />
  </SongBulk>

  <div class="card table-wrap">
    <table class="songs stack">
      <thead>
        <tr>
          <th class="act" aria-label="Drag to reorder"></th>
          <th class="act"><input type="checkbox" checked={allPicked} onclick={pickAll} aria-label="Select the songs on this page" /></th>
          <th class="num">#</th>{#if art}<th class="art" aria-label="Album art"></th>{/if}
          {#each [['title', 'Title'], ['artist', 'Artist'], ['album', 'Album']] as const as [c, label] (c)}
            <th aria-sort={ariaSort(c)}><button type="button" class="link" onclick={() => sortBy(c)}>{label}</button></th>
          {/each}
          <th aria-sort={ariaSort('rating')}><button type="button" class="link" onclick={() => sortBy('rating')}>Rating</button></th>
          <th aria-sort={ariaSort('plays')}><button type="button" class="link" onclick={() => sortBy('plays')}>Plays</button></th>
          <th aria-label="Actions"></th>
        </tr>
      </thead>
      <tbody>
        {#each paged.rows as row (row.key)}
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
            ondragend={() => { [dragging, over] = [null, null]; }} oncontextmenu={(e) => openSongMenu(e, toItem(s), moves(row))}>
            <td class="act grip" title={sort ? 'Drag onto a playlist on the left to add it there' : 'Drag to move, or onto a playlist on the left'}>
              <span class="icon" aria-hidden="true" style:mask-image={`url("${icons.grip}")`}></span>
            </td>
            <td class="act"><input type="checkbox" checked={picked.has(row.key)} onclick={(e) => pick(row, e)} aria-label={`Select ${s.title}`} /></td>
            <td class="num muted"><Count n={rows.indexOf(row) + 1} /></td>
            {#if art}
              <td class="art">{#if cover(s.instance_id, s.album_images, 'cover')}<img src={cover(s.instance_id, s.album_images, 'cover')} alt="" loading="lazy" />{/if}</td>
            {/if}
            <td class="primary"><a href={albumUrl}>{s.title || 'Track'}</a>{#if s.track_file_id === 0} <span class="badge bad">Can't play</span>{/if}</td>
            <td><a href={`/lidarr/${s.instance_id}/${s.artist_id}`}>{s.artist}</a></td>
            <td><a href={albumUrl}>{s.album}</a></td>
            <td class="rate"><RatingStars item={toItem(s)} onerror={(text) => toast(text, false)} /></td><!-- RATE-01 -->
            <td class="muted" data-label="Plays"><PlayCount item={toItem(s)} /></td><!-- PLAY-29 -->
            <td class="row-actions full" id={`song-${row.key}`}>
              <IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${s.title}`} disabled={s.track_file_id === 0} onclick={() => play(s)} />
              <IconButton plain icon={icons.playNext} label={`Play ${s.title} next`} disabled={s.track_file_id === 0}
                onclick={() => { playNext([toItem(s)]); toast(`${s.title || 'The song'} plays next.`); }} />
              <IconButton plain icon={icons.clear} label={`Remove ${s.title} from this playlist`} disabled={busy} onclick={() => remove(row)} />
              <LikeButton item={toItem(s)} onerror={(text) => toast(text, false)} />
              <IconButton plain icon={icons.more} label={`More for ${s.title}`} onclick={(e) => openSongMenu(e, toItem(s), moves(row))} />
            </td>
          </tr>
        {:else}
          <tr><td colspan={art ? 10 : 9} class="muted">{#if rows.length}No songs match the search. <button type="button" class="link" onclick={() => (query = '')}>Clear the search</button>{:else}No songs yet: <button type="button" class="link" onclick={() => (adding = true)}>add some</button>, add them from an album page, or drag them here from another playlist.{/if}</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
  <SongPager {paged} />
  {#if sort}<p class="muted small">Sorted by {sort}: reordering works in the playlist's own order (click the heading again to go back to it).</p>{/if}
{/if}

<SongSearch bind:open={adding} playlist={{ id, name: savedName }} {have} onadded={(text) => toast(text)} />

<Modal bind:open={deleting} title="Delete playlist">
  <p>Delete <strong>{savedName}</strong> ({songCount(rows?.length ?? 0)})?</p>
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
  /* QUEUE-14: one block per song on a phone, so its menu is in reach; the headings stay, as they sort and select */
  @media (max-width: 600px) {
    table.stack .grip, th[aria-label='Drag to reorder'], th.num, table.stack td.num, th[aria-label='Actions'] { display: none; }
    table.stack thead { display: block; }
    table.stack th { padding: 0; border: none; width: auto; }
    table.stack td.primary { flex: 1 1 calc(100% - 3rem); }
    table.stack td.art + td.primary { flex-basis: calc(100% - 6.5rem); }
    table.stack td.row-actions { text-align: left; }
  }
</style>
