<script lang="ts">
  import { api, get, post, message } from '../../lib/api';
  import { cover, date, albumState, type Album } from '../../lib/library';
  import * as icons from '../../lib/icons';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import ReleasePicker, { type ReleaseSearch } from '../../components/ReleasePicker.svelte';

  // LIB-06: one album: its cover, then the tracks. LIB-13: search for it, and delete its track files. LIB-21: an interactive search, picking the release to grab.
  // PLAY-01: a downloaded track plays in the bar below the list, then the next downloaded one.
  interface Track { id: number; track_number: string | null; medium_number: number; title: string | null; duration: number; has_file: boolean;
    track_file_id: number }

  let { id, artistId, albumId }: { id: string; artistId: string; albumId: string } = $props();
  let artistName = $state('');
  let album = $state<Album | null>(null);
  let tracks = $state<Track[] | null>(null);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let picking = $state<ReleaseSearch | null>(null);

  const load = () =>
    Promise.all([
      get<{ artist_name: string }>(`/api/instances/${id}/artists/${artistId}`),
      get<Album[]>(`/api/instances/${id}/artists/${artistId}/albums`),
      get<Track[]>(`/api/instances/${id}/albums/${albumId}/tracks`),
    ])
      .then(([a, list, t]) => {
        artistName = a.artist_name;
        album = list.find((x) => x.id === Number(albumId)) ?? null;
        tracks = t;
        if (!album) error = 'This album is not in Lidarr.';
      });
  $effect(() => {
    load().catch((e) => (error = message(e)));
  });

  let searching = $state(false);

  async function search() {
    searching = true;
    try {
      await post(`/api/instances/${id}/albums/${albumId}/search`);
      note = { ok: true, text: 'Search finished.' };
    } catch (err) {
      note = { ok: false, text: message(err) };
    } finally {
      searching = false;
    }
  }

  let deleting = $state(false);
  let deleteError = $state('');
  let busy = $state(false);

  async function confirmDelete(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    try {
      await api('DELETE', `/api/instances/${id}/albums/${albumId}/files`);
      note = { ok: true, text: 'Deleted the album\'s files.' };
      deleting = false;
      await load(); // Lidarr may also unmonitor it, depending on its settings
    } catch (err) {
      deleteError = message(err);
    } finally {
      busy = false;
    }
  }

  let playing = $state<Track | null>(null);
  let paused = $state(true);
  let playError = $state('');
  const playable = $derived(tracks?.filter((t) => t.has_file && t.track_file_id > 0) ?? []);

  function play(t: Track) {
    playError = '';
    if (playing?.id === t.id) paused = !paused;
    else [playing, paused] = [t, false];
  }
  function next() {
    const i = playable.findIndex((t) => t.id === playing?.id);
    if (i >= 0 && i + 1 < playable.length) play(playable[i + 1]);
  }
  // The <audio> element can't read the JSON error, so ask the endpoint once to say why the file wouldn't play.
  async function failed() {
    if (!playing) return;
    try {
      const r = await fetch(`/api/instances/${id}/trackfiles/${playing.track_file_id}/stream`, { headers: { Range: 'bytes=0-0' } });
      playError = r.ok ? 'Your browser can\'t play this file.' : ((await r.json().catch(() => null))?.error ?? `Can't play this file (${r.status}).`);
    } catch (e) {
      playError = message(e);
    }
    paused = true;
  }

  const length = (ms: number) => (ms > 0 ? `${Math.floor(ms / 60000)}:${String(Math.round((ms % 60000) / 1000)).padStart(2, '0')}` : '—');
  const discs = $derived(new Set(tracks?.map((t) => t.medium_number)).size);
</script>

{#if error}
  <p class="error">{error}</p>
{:else if album === null || tracks === null}
  <p class="muted">Loading…</p>
{:else}
  {@const [label, tone] = albumState(album)}
  <LibraryHead crumbs={[['Lidarr library', `/lidarr/${id}`], [artistName, `/lidarr/${id}/${artistId}`]]} title={album.title}
    src={cover(id, album.images, 'cover')} square link={['Lidarr', album.link]}>
    <div class="facts">
      <span class="muted">{[album.album_type, date(album.release_date)].filter(Boolean).join(' · ')}</span>
      <span class="badge {tone}">{label}</span>
      <MonitorToggle bind:monitored={album.monitored} url={`/api/instances/${id}/albums/${album.id}/monitored`} />
    </div>
    <p class="muted small">{tracks.filter((t) => t.has_file).length} / {tracks.length} tracks downloaded</p>
    <div class="icon-row tight">
      <IconButton plain icon={icons.search} text="Search" label={`Search for ${album.title}`} busy={searching} onclick={search} />
      <IconButton plain icon={icons.releases} text="Pick release" label={`Interactive search for ${album.title}: pick the release`}
        onclick={() => album && (picking = { url: `/api/instances/${id}/albums/${album.id}/releases`, title: `${artistName} – ${album.title}`, what: album.title })} />
      <IconButton plain icon={icons.trash} text="Delete" label={`Delete the files for ${album.title}`} tone="danger" disabled={!tracks.some((t) => t.has_file)}
        onclick={() => { deleteError = ''; deleting = true; }} />
      {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
    </div>
  </LibraryHead>
  <div class="card table-wrap">
    <table>
      <thead><tr><th class="play" aria-label="Play"></th><th>#</th><th>Title</th><th>Length</th><th>Status</th></tr></thead>
      <tbody>
        {#each tracks as t (t.id)}
          {@const current = playing?.id === t.id}
          <tr class:current>
            <td class="play">
              {#if t.has_file && t.track_file_id > 0}
                <IconButton icon={current && !paused ? icons.pause : icons.play} label={`${current && !paused ? 'Pause' : 'Play'} ${t.title ?? 'this track'}`}
                  onclick={() => play(t)} />
              {/if}
            </td>
            <td>{discs > 1 ? `${t.medium_number}-` : ''}{t.track_number ?? ''}</td>
            <td>{t.title ?? ''}</td>
            <td class="muted">{length(t.duration)}</td>
            <td><span class="badge {t.has_file ? 'good' : 'bad'}">{t.has_file ? 'Downloaded' : 'Missing'}</span></td>
          </tr>
        {:else}
          <tr><td colspan="5" class="muted">No tracks.</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
  {#if playing}
    <div class="card player" role="region" aria-label="Player">
      <span class="small"><strong>{playing.title ?? 'Track'}</strong> <span class="muted">· {artistName} – {album.title}</span></span>
      {#key playing.id}
        <audio controls autoplay preload="metadata" bind:paused src={`/api/instances/${id}/trackfiles/${playing.track_file_id}/stream`}
          onended={next} onerror={failed}></audio>
      {/key}
      {#if playError}<p class="error small" role="alert">{playError}</p>{/if}
    </div>
  {/if}
{/if}

<ReleasePicker instanceId={id} app="Lidarr" bind:search={picking} ongrabbed={(text) => (note = { ok: true, text })} />

<Modal bind:open={deleting} title="Delete album files">
  <form onsubmit={confirmDelete}>
    <p>Delete the files for <strong>{artistName} – {album?.title}</strong> ({tracks?.filter((t) => t.has_file).length ?? 0} tracks)?</p>
    <p class="muted small">Lidarr deletes the files from disk (or moves them to its recycle bin, if one is set). The album stays in Lidarr. This cannot be undone here.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (deleting = false)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete</button>
    </div>
  </form>
</Modal>

<style>
  .play { width: 1%; }
  tr.current td { font-weight: 600; }
  .player { position: sticky; bottom: 0; display: grid; gap: 0.35rem; margin-top: 0.75rem; padding-bottom: calc(0.75rem + env(safe-area-inset-bottom)); }
  .player audio { width: 100%; }
</style>
