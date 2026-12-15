<script lang="ts">
  import { api, get, post, message } from '../../lib/api';
  import { navigate } from '../../lib/router.svelte';
  import { cover, gb, type ArrImage, type Tone } from '../../lib/library';
  import * as icons from '../../lib/icons';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import ReleasePicker, { type ReleaseSearch } from '../../components/ReleasePicker.svelte';

  // LIB-04: one movie: its poster and details. LIB-12: search for it, and delete its file. LIB-19: an interactive search, picking the release to grab.
  interface Movie {
    id: number; title: string; year: number; status: string | null; studio: string | null; monitored: boolean; has_file: boolean;
    is_available: boolean; size_on_disk: number; overview: string | null; runtime: number; quality: string | null; images: ArrImage[] | null; link: string | null;
  }

  let { id, movieId }: { id: string; movieId: string } = $props();
  let movie = $state<Movie | null>(null);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let picking = $state<ReleaseSearch | null>(null);

  const load = () => get<Movie>(`/api/instances/${id}/movies/${movieId}`).then((m) => (movie = m));
  $effect(() => {
    load().catch((e) => (error = message(e)));
  });

  function movieState(m: Movie): [string, Tone] {
    if (m.has_file) return ['Downloaded', 'good'];
    if (!m.monitored) return ['Unmonitored', 'muted'];
    return m.is_available ? ['Missing', 'bad'] : ['Unreleased', 'muted'];
  }

  let searching = $state(false);

  async function search() {
    searching = true;
    try {
      await post(`/api/instances/${id}/movies/${movieId}/search`);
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
      await api('DELETE', `/api/instances/${id}/movies/${movieId}/file`);
      note = { ok: true, text: 'Deleted the movie file.' };
      deleting = false;
      await load(); // Radarr may also unmonitor it, depending on its settings
    } catch (err) {
      deleteError = message(err);
    } finally {
      busy = false;
    }
  }

  // LIB-28: remove the movie from Radarr and delete its files from disk, after a confirmation; then back to the library.
  let removing = $state(false);

  async function confirmRemove(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    try {
      await api('DELETE', `/api/instances/${id}/movies/${movieId}`);
      navigate(`/radarr/${id}`);
    } catch (err) {
      deleteError = message(err);
      busy = false;
    }
  }
</script>

{#if error}
  <p class="error">{error}</p>
{:else if movie === null}
  <p class="muted">Loading…</p>
{:else}
  {@const [label, tone] = movieState(movie)}
  <LibraryHead crumbs={[['Radarr library', `/radarr/${id}`]]} title={movie.title} src={cover(id, movie.images, 'poster')} link={['Radarr', movie.link]}>
    <div class="facts">
      <span class="muted">{[movie.year || null, movie.studio, movie.runtime ? `${movie.runtime} min` : null].filter(Boolean).join(' · ')}</span>
      <span class="badge {tone}">{label}</span>
      <MonitorToggle bind:monitored={movie.monitored} url={`/api/instances/${id}/movies/${movie.id}/monitored`} />
      <IconButton icon={icons.trash} tone="danger" text="Delete" label={`Delete ${movie.title} from Radarr, with its files`}
        onclick={() => { deleteError = ''; removing = true; }} />
    </div>
    {#if movie.has_file}<p class="muted small">{movie.quality ?? 'Unknown quality'} · {gb(movie.size_on_disk)}</p>{/if}
    <div class="icon-row tight">
      <IconButton plain icon={icons.search} text="Search" label={`Search for ${movie.title}`} busy={searching} onclick={search} />
      <IconButton plain icon={icons.releases} text="Pick release" label={`Interactive search for ${movie.title}: pick the release`}
        onclick={() => movie && (picking = { url: `/api/instances/${id}/movies/${movie.id}/releases`, title: movie.title, what: movie.title })} />
      <IconButton plain icon={icons.trash} text="Delete file" label={`Delete the file for ${movie.title}`} tone="danger" disabled={!movie.has_file}
        onclick={() => { deleteError = ''; deleting = true; }} />
      {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
    </div>
    {#if movie.overview}<p class="overview">{movie.overview}</p>{/if}
  </LibraryHead>
{/if}

<ReleasePicker instanceId={id} app="Radarr" bind:search={picking} ongrabbed={(text) => (note = { ok: true, text })} />

<Modal bind:open={deleting} title="Delete movie file">
  <form onsubmit={confirmDelete}>
    <p>Delete the file for <strong>{movie?.title}{movie?.year ? ` (${movie.year})` : ''}</strong>?</p>
    <p class="muted small">Radarr deletes the file from disk (or moves it to its recycle bin, if one is set). The movie stays in Radarr. This cannot be undone here.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (deleting = false)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete</button>
    </div>
  </form>
</Modal>

<Modal bind:open={removing} title="Delete movie">
  <form onsubmit={confirmRemove}>
    <p>Delete <strong>{movie?.title}{movie?.year ? ` (${movie.year})` : ''}</strong> from Radarr, and its files from disk?</p>
    <p class="muted small">{movie?.has_file ? `The movie file (${gb(movie.size_on_disk)}) and the movie's folder` : "The movie's folder"} will be deleted. This can't be undone.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (removing = false)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete movie and files</button>
    </div>
  </form>
</Modal>
