<script lang="ts">
  import Elsewhere from '../components/Elsewhere.svelte';
  import Whose from '../components/Whose.svelte';
  import { get, post, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import * as icons from '../lib/icons';
  import { navigate } from '../lib/router.svelte';
  import { player, playNow, enqueue } from '../lib/player.svelte';
  import { toItem, toSaved, fresh, type SavedTrack } from '../lib/savedTracks';
  import { playlists, loadPlaylists, addToPlaylist, songCount, sharing, findPlaylists, manyPlaylists, rememberMySongs, importPlaylist, type Imported, SONG_DRAG, type Playlist, type SongIn } from '../lib/playlists.svelte';
  import IconButton from '../components/IconButton.svelte';
  import PlaylistCover from '../components/PlaylistCover.svelte';
  import Modal from '../components/Modal.svelte';
  import LikedSongs from './LikedSongs.svelte';
  import DislikedSongs from './DislikedSongs.svelte';
  import Skipped from './Skipped.svelte';
  import RatedSongs from './RatedSongs.svelte';
  import RecentSongs from './RecentSongs.svelte';
  import SavedSongs from './SavedSongs.svelte';
  import AutoRulesFields from '../components/AutoRulesFields.svelte';
  import { newRules, type AutoRules } from '../lib/autoPlaylist';
  import PlaylistView from '../components/PlaylistView.svelte';
  import Count from '../components/Count.svelte';
  import LoadError from '../components/LoadError.svelte';

  // LIKE-04 / QUEUE-02: My Songs: a side panel of the fixed lists (Liked songs to Skipped albums, always first) and the playlists, and the
  // one picked in the main panel. The pick is the path (/liked, /skipped-artists, /queues/{id}…); /queues alone saves the current queue.
  let { path }: { path: string } = $props();
  const playlistId = $derived(Number(path.match(/^\/queues\/(\d+)$/)?.[1] ?? 0));

  loadPlaylists();
  $effect(() => rememberMySongs(path)); // QUEUE-07
  // QUEUE-07: a remembered playlist that's gone (deleted elsewhere) falls back to the list
  $effect(() => { if (playlistId && playlists.list && !playlists.list.some((p) => p.id === playlistId)) navigate('/queues'); });
  let find = $state('');
  const found = $derived(findPlaylists(find)); // QUEUE-21
  let busy = $state(false);
  async function run(action: () => Promise<string>) {
    busy = true;
    try {
      toast(await action());
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }

  // Replace the queue with a list, or add it to the end: its songs that can be played now.
  const playableOf = (tracks: SavedTrack[]) => tracks.filter((t) => t.track_file_id > 0).map(toItem);
  const ratedSongs = async () => playableOf((await get<{ tracks: SavedTrack[] }>(`/api/ratings/tracks?min=${Number(localStorage.getItem('rn-huntarr.rated.min')) || 4}`)).tracks);
  const likedSongs = async () => playableOf((await get<{ tracks: SavedTrack[] }>('/api/likes/tracks')).tracks);
  const playlistSongs = async (p: Playlist) => playableOf((await get<{ tracks: SavedTrack[] }>(`/api/saved-queues/${p.id}`)).tracks);
  const replace = (name: string, songs: () => ReturnType<typeof likedSongs>) => run(async () => {
    const items = await songs();
    if (!items.length) throw new Error(`None of “${name}” can be played now.`);
    playNow(items);
    return `Playing “${name}”.`;
  });
  const append = (name: string, songs: () => ReturnType<typeof likedSongs>) => run(async () => {
    const items = await songs();
    if (!items.length) throw new Error(`None of “${name}” can be played now.`);
    enqueue(fresh(items));
    return `Added ${songCount(items.length)} from “${name}” to the queue.`;
  });

  // New playlist: empty, or (on /queues) the current queue's songs.
  let creating = $state(false);
  let newName = $state('');
  let createError = $state('');
  let rules = $state<AutoRules | null>(null); // QUEUE-24
  const startNew = () => { [createError, newName, rules, creating] = ['', '', null, true]; };
  const current = $derived(player.queue.map(toSaved).filter((t) => t !== null));
  async function create(e: SubmitEvent, tracks: SongIn[]) {
    e.preventDefault();
    busy = true;
    createError = '';
    try {
      const p = await post<Playlist>('/api/saved-queues', { name: newName, tracks, ...(creating && rules && { rules }) });
      [creating, newName] = [false, ''];
      await loadPlaylists();
      navigate(`/queues/${p.id}`);
    } catch (err) {
      createError = message(err);
    } finally {
      busy = false;
    }
  }

  // QUEUE-27: a playlist from an M3U file; the songs that aren't here are listed
  let fileInput = $state<HTMLInputElement>();
  let imported = $state<Imported | null>(null);
  async function importFile(e: Event & { currentTarget: HTMLInputElement }) {
    const file = e.currentTarget.files?.[0];
    e.currentTarget.value = ''; // the same file can be picked again
    if (!file) return;
    busy = true;
    createError = '';
    try {
      const made = await importPlaylist(file);
      creating = false;
      await loadPlaylists();
      navigate(`/queues/${made.id}`);
      if (made.missing.length) imported = made;
      else toast(`Made “${made.name}” with ${songCount(made.track_count)}.`);
    } catch (err) {
      createError = message(err);
    } finally {
      busy = false;
    }
  }

  // QUEUE-04/15: song rows dropped on a playlist go to its end.
  let over = $state<number | null>(null);
  const takes = (e: DragEvent) => e.dataTransfer?.types.includes(SONG_DRAG) ?? false;
  function drop(e: DragEvent, p: Playlist) {
    over = null;
    const data = e.dataTransfer?.getData(SONG_DRAG);
    if (!data) return;
    e.preventDefault();
    run(() => addToPlaylist(p, JSON.parse(data) as SongIn[]));
  }
</script>

<div class="page-head">
  <h1>My Songs</h1>
</div>
<Elsewhere />

<div class="songs" class:choosing={path === '/queues'}>
  <aside class="card side" aria-label="Playlists">
    <button type="button" class="new" onclick={startNew}>
      <span class="icon" aria-hidden="true" style:mask-image={`url("${icons.add}")`}></span>New playlist
    </button>
    <ul>
      <li class:on={path === '/liked'}>
        <a href="/liked"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.liked}")`}></span>Liked songs</a>
        <span class="acts">
          <IconButton plain icon={icons.play} label="Replace the queue with the liked songs" disabled={busy} onclick={() => replace('Liked songs', likedSongs)} />
          <IconButton plain icon={icons.queue} label="Add the liked songs to the end of the queue" disabled={busy} onclick={() => append('Liked songs', likedSongs)} />
        </span>
      </li>
      <li class:on={path === '/rated'}><!-- RATE-03 -->
        <a href="/rated"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.starFill}")`}></span>Top rated</a>
        <span class="acts">
          <IconButton plain icon={icons.play} label="Replace the queue with the top rated songs" disabled={busy} onclick={() => replace('Top rated', ratedSongs)} />
          <IconButton plain icon={icons.queue} label="Add the top rated songs to the end of the queue" disabled={busy} onclick={() => append('Top rated', ratedSongs)} />
        </span>
      </li>
      <li class:on={path === '/recent'}><!-- UI-40 -->
        <a href="/recent"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.history}")`}></span>Recently played</a>
      </li>
      <li class:on={path === '/saved'}><!-- PLAY-42 -->
        <a href="/saved"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.toDevice}")`}></span>On this device</a>
      </li>
      <li class:on={path === '/disliked'}>
        <a href="/disliked"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.dislike}")`}></span>Disliked songs</a>
      </li>
      <li class:on={path === '/skipped-artists'}>
        <a href="/skipped-artists"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.skipArtist}")`}></span>Skipped artists</a>
      </li>
      <li class:on={path === '/skipped-albums'}>
        <a href="/skipped-albums"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.skipAlbum}")`}></span>Skipped albums</a>
      </li>
      <li><!-- CAST-17 -->
        <a href="/media/wake-up"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.wakeUp}")`}></span>Wake up to music</a>
      </li>
      {#if manyPlaylists()}
        <li class="find"><input type="search" class="small" bind:value={find} placeholder="Find a playlist" aria-label="Find a playlist" /></li>
        {#if !found.length}<li class="muted small none" role="status">No playlist matches.</li>{/if}
      {/if}
      {#each found as p (p.id)}
        <li class:on={p.id === playlistId} class:over={over === p.id}
          ondragover={(e) => { if (takes(e) && !p.auto) { e.preventDefault(); over = p.id; } }}
          ondragleave={() => { if (over === p.id) over = null; }}
          ondrop={(e) => drop(e, p)}>
          <a href={`/queues/${p.id}`} title={[songCount(p.track_count), sharing(p)].filter(Boolean).join(' · ')}>
            <PlaylistCover covers={p.covers} icon={p.auto ? icons.autoPlaylist : icons.queue} /><span class="name">{p.name}<Whose of={p} /></span>
            <span class="count muted"><Count n={p.track_count} /></span>
          </a>
          <span class="acts">
            <IconButton plain icon={icons.play} label={`Replace the queue with “${p.name}”`} disabled={busy || !p.track_count}
              onclick={() => replace(p.name, () => playlistSongs(p))} />
            <IconButton plain icon={icons.queue} label={`Add “${p.name}” to the end of the queue`} disabled={busy || !p.track_count}
              onclick={() => append(p.name, () => playlistSongs(p))} />
          </span>
        </li>
      {/each}
    </ul>
    {#if playlists.error}<LoadError small text={playlists.error} retry={loadPlaylists} />{/if}
    {#if playlists.list?.length === 0}
      <p class="muted small">No playlists yet. <button type="button" class="link" onclick={startNew}>Make one</button></p>
    {/if}
  </aside>

  <div class="card main">
    {#if path !== '/queues'}<a class="back" href="/queues">‹ All lists</a>{/if}
    {#if path === '/liked'}
      <h2>Liked songs</h2>
      <LikedSongs />
    {:else if path === '/rated'}
      <h2>Top rated</h2>
      <RatedSongs />
    {:else if path === '/saved'}
      <SavedSongs />
    {:else if path === '/recent'}
      <h2>Recently played</h2>
      <RecentSongs />
    {:else if path === '/disliked'}
      <h2>Disliked songs</h2>
      <DislikedSongs />
    {:else if path === '/skipped-artists'}
      <h2>Skipped artists</h2>
      <Skipped kind="artists" />
    {:else if path === '/skipped-albums'}
      <h2>Skipped albums</h2>
      <Skipped kind="albums" />
    {:else if playlistId}
      {#key playlistId}<PlaylistView id={playlistId} onchange={loadPlaylists} />{/key}
    {:else}
      <h2>Playlists</h2>
      <p class="muted">Pick a playlist, make a new one, or save the current queue as one.</p>
      <form class="save" onsubmit={(e) => create(e, current)}>
        <input bind:value={newName} maxlength="100" placeholder="Name" aria-label="Name for the current queue" disabled={!current.length} />
        <button type="submit" disabled={busy || !current.length || !newName.trim()}>Save current queue</button>
        <span class="muted small">{current.length ? songCount(current.length) : 'The queue is empty: play or queue some music first.'}</span>
      </form>
      {#if !creating && createError}<p class="error small" role="alert">{createError}</p>{/if}
    {/if}
  </div>
</div>

<Modal bind:open={creating} title="New playlist">
  <form onsubmit={(e) => create(e, [])}>
    <!-- svelte-ignore a11y_autofocus -->
    <input bind:value={newName} maxlength="100" placeholder="Name" aria-label="Playlist name" autofocus />
    <label class="check"><input type="checkbox" bind:checked={() => rules !== null, (on) => (rules = on ? newRules() : null)} /> Fill it by itself, by rules</label>
    {#if rules}
      <AutoRulesFields bind:rules />
      <p class="muted small">The songs are looked up again each time you open it. Songs you dislike, and artists and albums you skip, stay out.</p>
    {:else}
      <p class="muted small">It starts empty: add songs with Add song, from an album page, or by dragging them onto it.</p>
    {/if}
    {#if createError}<p class="error small" role="alert">{createError}</p>{/if}
    <div class="actions">
      <button type="button" class="from-file" disabled={busy} title="An M3U playlist (.m3u or .m3u8) from another music player" onclick={() => fileInput?.click()}>Import a file</button>
      <input type="file" accept=".m3u,.m3u8" hidden aria-label="Playlist file to import" bind:this={fileInput} onchange={importFile} />
      <button type="button" onclick={() => (creating = false)}>Cancel</button>
      <button type="submit" class="primary" disabled={busy || !newName.trim()}>Create</button>
    </div>
  </form>
</Modal>

<Modal bind:open={() => imported !== null, (open) => { if (!open) imported = null; }} title="Some songs aren't in your library">
  {#if imported}
    <p>“{imported.name}” has the {songCount(imported.track_count)} you have. {imported.missing.length === 1 ? 'This one wasn’t' : `These ${songCount(imported.missing.length)} weren’t`} found:</p>
    <ul class="missing">{#each imported.missing as name, n (n)}<li>{name}</li>{/each}</ul>
    <div class="actions"><button type="button" class="primary" onclick={() => (imported = null)}>Close</button></div>
  {/if}
</Modal>

<style>
  .songs { display: grid; grid-template-columns: minmax(13rem, 17rem) minmax(0, 1fr); gap: 1rem; align-items: start; }
  .back { display: none; }
  .side { padding: 0.5rem; position: sticky; top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + 0.5rem); }
  @media (max-width: 800px) {
    .songs { grid-template-columns: minmax(0, 1fr); }
    .side { position: static; }
    .songs:not(.choosing) .side { display: none; } /* the list picked, or all of them: below them it is out of sight */
    .main .back { display: inline-flex; align-items: center; min-height: 44px; }
  }
  .new { display: flex; align-items: center; justify-content: center; gap: 0.4rem; width: 100%; margin-bottom: 0.5rem; }
  ul { list-style: none; margin: 0; padding: 0; display: grid; gap: 0.15rem; }
  li { display: flex; align-items: center; gap: 0.25rem; border-radius: var(--radius-sm); }
  li:nth-child(8) { margin-bottom: 0.35rem; padding-bottom: 0.35rem; border-bottom: 1px solid var(--border); border-radius: 0; } /* the fixed lists, then the playlists */
  .find { padding: 0.25rem 0.5rem; }
  .find input { width: 100%; }
  .none { padding: 0.35rem 0.5rem; }
  li.on { background: color-mix(in srgb, var(--accent) 14%, var(--panel)); }
  li.over { box-shadow: inset 0 0 0 2px var(--accent); }
  li a { flex: 1; min-width: 0; display: flex; align-items: center; gap: 0.5rem; padding: 0.35rem 0.5rem; color: var(--text); text-decoration: none; }
  @media not ((hover: none) and (pointer: coarse)) { li:not(.on, .find, .none):hover { background: var(--hover); } }
  .name { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  .count { margin-left: auto; font-size: 0.8rem; font-variant-numeric: tabular-nums; }
  .acts { display: flex; flex: none; }
  .icon { flex: none; width: 1rem; height: 1rem; background: currentColor; mask: no-repeat center / contain; }
  li.on .icon { background: var(--accent); }
  /* One bordered panel, top-aligned with the side panel; the lists inside drop their own card border so it isn't doubled. */
  .main { padding: 1rem; min-width: 0; }
  .main :global(h2:first-of-type) { margin-top: 0; }
  .main :global(.card) { border: 0; padding: 0; background: none; }
  .from-file { margin-right: auto; }
  .missing { display: block; max-height: 50vh; overflow: auto; margin: 0.5rem 0; }
  .missing li { display: block; margin: 0; padding: 0.2rem 0; border: 0; overflow-wrap: anywhere; }
  .save { flex-direction: row; flex-wrap: wrap; align-items: center; gap: 0.4rem 0.6rem; }
  .save input { flex: 0 1 16rem; min-width: 8rem; }
</style>
