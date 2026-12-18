<script lang="ts">
  import { get, message } from '../lib/api';
  import { addToPlaylist, songCount, type SongIn } from '../lib/playlists.svelte';
  import Modal from './Modal.svelte';

  // QUEUE-05: the Add song modal of a playlist: search Lidarr's songs on title, artist and album, tick any number (ticks are kept
  // across searches), then Add (stays open) or Add and close. Songs already in the playlist can't be ticked; the server skips them too.
  let { open = $bindable(false), playlist, have, onadded }:
    { open: boolean; playlist: { id: number; name: string }; have: Set<string>; onadded: (text: string) => void } = $props();

  interface Song { instance_id: string; track_id: number; artist_id: number; album_id: number; title: string; artist: string; album: string;
    image: string | null; has_file: boolean }
  const keyOf = (s: { instance_id: string; track_id: number }) => `${s.instance_id}:${s.track_id}`;

  let query = $state('');
  let results = $state<Song[] | null>(null);
  let complete = $state(true);
  let searching = $state(false);
  let error = $state('');
  let picked = $state<Record<string, Song>>({});
  let busy = $state(false);

  // A search 300 ms after the last keystroke; a slow answer for an older query is dropped.
  let latest = 0;
  let timer: ReturnType<typeof setTimeout>;
  function changed() {
    clearTimeout(timer);
    timer = setTimeout(search, 300);
  }
  async function search() {
    const mine = ++latest;
    const q = query.trim();
    if (!q) { [results, error] = [null, '']; return; }
    searching = true;
    try {
      const r = await get<{ songs: Song[]; complete: boolean }>(`/api/songs?q=${encodeURIComponent(q)}`);
      if (mine === latest) [results, complete, error] = [r.songs, r.complete, ''];
    } catch (e) {
      if (mine === latest) error = message(e);
    } finally {
      if (mine === latest) searching = false;
    }
  }

  const free = $derived((results ?? []).filter((s) => !have.has(keyOf(s))));
  const allPicked = $derived(free.length > 0 && free.every((s) => picked[keyOf(s)]));
  function toggleAll() {
    const on = !allPicked;
    for (const s of free) {
      if (on) picked[keyOf(s)] = s;
      else delete picked[keyOf(s)];
    }
  }
  const count = $derived(Object.keys(picked).length);

  async function add(close: boolean) {
    busy = true;
    error = '';
    try {
      const songs: SongIn[] = Object.values(picked).map(({ instance_id, track_id, artist_id, album_id, title, artist, album }) =>
        ({ instance_id, track_id, artist_id, album_id, title, artist, album }));
      onadded(await addToPlaylist(playlist, songs));
      picked = {};
      if (close) open = false;
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }
</script>

<Modal wide bind:open title={`Add songs to “${playlist.name}”`}>
  <!-- svelte-ignore a11y_autofocus -->
  <input type="search" autofocus bind:value={query} oninput={changed} placeholder="Song, artist or album" aria-label="Search for songs" />
  {#if error}<p class="error small" role="alert">{error}</p>{/if}
  {#if searching && !results}<p class="muted small">Searching…</p>{/if}
  {#if results}
    {#if !results.length}
      <p class="muted small">{complete ? 'No songs found.' : 'Still reading Lidarr\'s songs: try again in a moment.'}</p>
    {:else}
      <div class="table-wrap results">
        <table class="small">
          <thead>
            <tr>
              <th class="pick"><input type="checkbox" checked={allPicked} disabled={!free.length} onchange={toggleAll} aria-label="Tick every song found" /></th>
              <th>Title</th><th>Artist</th><th>Album</th>
            </tr>
          </thead>
          <tbody>
            {#each results as s (keyOf(s))}
              {@const inIt = have.has(keyOf(s))}
              <tr class:muted={inIt}>
                <td class="pick">
                  <input type="checkbox" checked={inIt || !!picked[keyOf(s)]} disabled={inIt} aria-label={`Add ${s.title}`}
                    onchange={(e) => { if (e.currentTarget.checked) picked[keyOf(s)] = s; else delete picked[keyOf(s)]; }} />
                </td>
                <td>{s.title}{#if inIt} <span class="badge">In playlist</span>{:else if !s.has_file} <span class="badge bad">No file</span>{/if}</td>
                <td>{s.artist}</td>
                <td>{s.album}</td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
      {#if !complete}<p class="muted small">Some of Lidarr's songs are still being read: search again for more.</p>{/if}
    {/if}
  {/if}
  <div class="actions">
    <span class="muted small picked">{count ? `${songCount(count)} ticked` : 'Tick the songs to add.'}</span>
    <button type="button" onclick={() => (open = false)}>Close</button>
    <button type="button" disabled={busy || !count} onclick={() => add(false)}>Add</button>
    <button type="button" class="primary" disabled={busy || !count} onclick={() => add(true)}>Add and close</button>
  </div>
</Modal>

<style>
  input[type='search'] { width: 100%; margin-bottom: 0.5rem; }
  .results { max-height: 50vh; overflow: auto; }
  .results thead th { position: sticky; top: 0; background: var(--panel); }
  .pick { width: 1%; }
  .picked { margin-right: auto; align-self: center; }
</style>
