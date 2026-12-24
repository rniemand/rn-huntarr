<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { api, post, message } from '../../lib/api';
  import { poller } from '../../lib/poll';
  import { toast } from '../../lib/toast.svelte';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { navigate } from '../../lib/router.svelte';
  import { cover, gb, neighbours, savedGallerySort, setFavorite, sortGallery, versionQuery, type ArrImage, type MovieFile, type Tone } from '../../lib/library';
  import * as icons from '../../lib/icons';
  import TitleSwitcher, { type Choice } from '../../components/TitleSwitcher.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import Overview from '../../components/Overview.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import QualityProfile from '../../components/QualityProfile.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import MediaInfo from '../../components/MediaInfo.svelte';
  import EncodeAs from '../../components/EncodeAs.svelte';
  import ReleasePicker, { type ReleaseSearch } from '../../components/ReleasePicker.svelte';
  import WatchMark from '../../components/WatchMark.svelte';
  import { loadProgress, type Progress } from '../../lib/watch';
  import { Downloads } from '../../lib/downloads.svelte';
  import { encoding, toastQueued } from '../../lib/encoding.svelte';
  import { searchNote, type SearchAnswer } from '../../lib/history';
  import { visible } from '../../lib/libraryPrefs.svelte';
  import { filters, keep, sorts } from './RadarrMovies.svelte';

  // LIB-04: one movie: its poster and details. LIB-12: search for it, and delete its file. LIB-19: an interactive search, picking the release to grab.
  interface Movie {
    id: number; title: string; year: number; status: string | null; studio: string | null; monitored: boolean; has_file: boolean;
    is_available: boolean; size_on_disk: number; overview: string | null; runtime: number; quality: string | null; images: ArrImage[] | null; link: string | null;
    movie_file_id: number; encoded: boolean; encoding: 'queued' | 'running' | 'held' | null; // VENC-05
    favorite: boolean; // LIB-34
    quality_profile_id: number; // LIB-66
    files: MovieFile[]; // LIB-35: Radarr's file, then its encoded copies
    queue: { preset: string; version: boolean; status: 'queued' | 'running' | 'held' }[]; // VENC-18
  }

  let { id, movieId }: { id: string; movieId: string } = $props();
  let movie = $state<Movie | null>(null);
  let error = $state('');
  let profileOpen = $state(false); // LIB-66
  let profileName = $state('');
  let picking = $state<ReleaseSearch | null>(null);

  // CACHE-02: painted from RnHuntarr's cache, then from Radarr when that was stale. After an action the server has
  // invalidated the movie, so load() is live (CACHE-04).
  const data = new Cached<Movie>(() => `/api/instances/${id}/movies/${movieId}`, (m) => (movie = m));
  const load = () => data.load();
  $effect(() => {
    load().catch((e) => (error = message(e)));
  });

  const downloads = new Downloads('radarr', () => id, (d) => d.media_id === Number(movieId), () => data.load(true)); // LIB-87

  // LIB-42: Prev and Next, through the library gallery's movies in its order, keeping its filters and the show-unmonitored choice.
  type Listed = { id: number; title: string; year: number; monitored: boolean; has_file: boolean; size_on_disk: number; certification: string | null; favorite: boolean; images: ArrImage[] | null };
  let movies = $state<Listed[] | null>(null);
  const all = new Cached<Listed[]>(() => `/api/instances/${id}/movies`, (m) => (movies = m));
  $effect(() => {
    all.load().catch(() => {}); // only the buttons depend on it
  });
  const choices = $derived<Choice[] | null>(movies && movies.map((m) => ({ id: m.id, title: m.title, year: m.year, image: cover(id, m.images, 'poster'), href: `/radarr/${id}/${m.id}` }))); // LIB-101
  const around = $derived.by(() => {
    const shown = sortGallery(visible(movies ?? []).filter((m) => keep(m, filters[id]) || String(m.id) === movieId), sorts[savedGallerySort('radarr', sorts)]?.[1], (m) => m.title);
    return neighbours(shown, movieId, 'movie', (m) => m.title, (m) => `/radarr/${id}/${m.id}`);
  });

  let progress = $state<Record<number, Progress | undefined>>({}); // WATCH-08
  $effect(() => {
    loadProgress(id).then((p) => (progress = p)).catch(() => {}); // only the mark depends on it
  });

  function movieState(m: Movie): [string, Tone] {
    if (m.has_file) return ['Downloaded', 'good'];
    if (!m.monitored) return ['Unmonitored', 'muted'];
    return m.is_available ? ['Missing', 'bad'] : ['Unreleased', 'muted'];
  }

  let searching = $state(false);
  async function toggleFavorite() {
    if (!movie) return;
    const on = !movie.favorite;
    movie.favorite = on;
    try {
      await setFavorite(id, movie.id, on);
    } catch (err) {
      movie.favorite = !on;
      toast(message(err), false);
    }
  }

  async function search() {
    searching = true;
    try {
      toast(searchNote(movie?.title ?? 'the movie', await post<SearchAnswer>(`/api/instances/${id}/movies/${movieId}/search`)));
    } catch (err) {
      toast(message(err), false);
    } finally {
      searching = false;
    }
  }

  // VENC-02: encode the movie to the video folder; VENC-05/06: download either file, delete the encoded one.
  let info = $state<string | null>(null); // LIB-79: the file whose media info is open
  const fileUrl = $derived(`/api/instances/${id}/videofiles/${movie?.movie_file_id ?? 0}`);
  const encodeLabel: Record<string, string> = { queued: 'Queued to encode', running: 'Encoding', held: 'Encode held' };
  let encodingBusy = $state(false);
  async function encode() {
    encodingBusy = true;
    try {
      const r = await post<{ queued: number }>(`${fileUrl}/encode`);
      toastQueued(r.queued, 'Queued to encode.', 'Nothing to encode: already encoded or queued.');
      await load();
    } catch (err) {
      toast(message(err), false);
    } finally {
      encodingBusy = false;
    }
  }
  // VENC-18: more versions, each with its own preset; Encode makes the plain copy, with the preset in Settings.
  let encodingAs = $state(false);
  const plain = $derived(!!movie && (movie.files.some((f) => f.kind === 'encoded' && f.version === null) || movie.queue.some((q) => !q.version)));
  const taken = $derived(new Map([
    ...(movie?.queue ?? []).map((q) => [q.preset, 'in the queue'] as [string, string]),
    ...(movie?.files ?? []).filter((f) => f.preset).map((f) => [f.preset!, 'already encoded'] as [string, string]),
  ]));
  // while something is queued, so a finished version shows up by itself
  const waiting = $derived(!!movie?.queue.length);
  $effect(() => (waiting ? poller(load, 10_000).start() : undefined));
  let removingEncoded = $state<MovieFile | null>(null);
  async function confirmRemoveEncoded(event: SubmitEvent) {
    event.preventDefault();
    if (!removingEncoded) return;
    const file = removingEncoded; // the dialog may be closed before the answer
    busy = true;
    try {
      await api('DELETE', `${fileUrl}/encoded?${versionQuery(file)}`);
      toast(`Deleted ${file.name}.`);
      if (removingEncoded === file) removingEncoded = null;
      await load();
    } catch (err) {
      if (removingEncoded) deleteError = message(err);
      else toast(message(err), false);
    } finally {
      busy = false;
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
      toast('Deleted the movie file.');
      deleting = false;
      await load(); // Radarr may also unmonitor it, depending on its settings
    } catch (err) {
      if (deleting) deleteError = message(err);
      else toast(message(err), false);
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
      toast(`Deleted ${movie?.title ?? 'the movie'} and its files.`);
      navigate(`/radarr/${id}`);
    } catch (err) {
      if (removing) deleteError = message(err);
      else toast(message(err), false);
      busy = false;
    }
  }
</script>

{#if error}
  <LoadError text={error} title={movie?.title ?? 'Movie'} crumbs={[['Radarr library', `/radarr/${id}`]]} />
{:else if movie === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {@const [label, tone] = movieState(movie)}
  {@const download = downloads.badge()}
  <CacheNotice meta={data.meta} app="Radarr" />
  <LibraryHead crumbs={[['Radarr library', `/radarr/${id}`]]} title={movie.title} src={cover(id, movie.images, 'poster')} link={['Radarr', movie.link]} prev={around.prev} next={around.next}
    reload={{ run: () => data.load(true).catch((e) => toast(message(e), false)), busy: data.reloading }}>
    <div class="facts">
      <span class="muted">{[movie.year || null, movie.studio, movie.runtime ? `${movie.runtime} min` : null].filter(Boolean).join(' · ')}</span>
      {#if movie.has_file || !download}<span class="badge {tone}">{label}</span>{/if}
      {#if download}<span class="badge {download.tone}" title={download.title || undefined}>{download.label}</span>{/if}
      {#if movie.encoded}<span class="badge good">Encoded</span>{/if}
      {#if movie.encoding}<span class="badge warn">{encodeLabel[movie.encoding]}</span>{/if}
      <WatchMark progress={progress[movie.id]} />
    </div>
    <dl class="summary">
      {#if movie.has_file}
        <div class="good"><dt>Quality</dt><dd>{movie.quality ?? 'Unknown'}</dd></div>
        <div><dt>Size</dt><dd>{gb(movie.size_on_disk)}</dd></div>
      {/if}
      <div class="upgrades"><dt>Quality profile</dt><dd>{profileName || '—'}</dd></div>
    </dl>
    {#if movie.overview}<Overview text={movie.overview} />{/if}
    {#snippet current()}
      {#if movie}<TitleSwitcher title={movie.title} current={movie.id} {choices} load={() => all.load()} noun="movie" />{/if}
    {/snippet}
    {#snippet actions()}
      {#if movie}
        {#if movie.has_file}<IconButton labelled sameTab icon={icons.play} text="Play" label={`Play ${movie.title}`} href={`/watch/radarr/${id}/${movie.id}`} />{/if}
        <IconButton labelled icon={icons.search} tone="primary" text="Search" label={`Search for ${movie.title}`} busy={searching} onclick={search} />
        <IconButton labelled icon={icons.releases} text="Pick release" label={`Pick release: interactive search for ${movie.title}`}
          onclick={() => movie && (picking = { url: `/api/instances/${id}/movies/${movie.id}/releases`, title: movie.title, what: movie.title })} />
        <MonitorToggle button bind:monitored={movie.monitored} url={`/api/instances/${id}/movies/${movie.id}/monitored`} />
        <IconButton labelled icon={icons.sliders} text="Change quality" label={`Change quality profile of ${movie.title}`} onclick={() => (profileOpen = true)} />
        <IconButton labelled icon={movie.favorite ? icons.liked : icons.like} text={movie.favorite ? 'Unfavourite' : 'Favourite'}
          label={movie.favorite ? `Unfavourite ${movie.title}` : `Favourite ${movie.title}`} onclick={toggleFavorite} />
        <IconButton labelled icon={icons.trash} tone="danger" text="Delete movie" label={`Delete movie and files: ${movie.title}`}
          onclick={() => { deleteError = ''; removing = true; }} />
      {/if}
    {/snippet}
  </LibraryHead>
  <QualityProfile {id} app="Radarr" noun="movie" name={movie.title} url={`/api/instances/${id}/movies/${movie.id}`} reload={() => data.load(true)}
    bind:open={profileOpen} bind:current={movie.quality_profile_id} bind:label={profileName} />

  <!-- LIB-35: the movie's file and, once encoded, its encoded copies, each with its own actions; then the versions still to come (VENC-18) -->
  <div class="card table-wrap">
    <table class="stack">
      <thead><tr><th>File</th><th>Version</th><th>Quality</th><th>Resolution</th><th>Codecs</th><th>Size</th><th></th></tr></thead>
      <tbody>
        {#each movie.files as f (f.kind + f.name)}
          {@const encoded = f.kind === 'encoded'}
          <tr>
            <td class="primary name">{f.name}</td>
            <td>{#if encoded}<span class="badge good">Encoded</span>{#if f.preset}{' '}<span class="small">{f.preset}</span>{/if}{:else}<span class="badge">Original</span>{/if}</td>
            <td class="muted nowrap">{f.quality ?? '—'}</td>
            <td class="muted">{f.resolution ?? '—'}</td>
            <td class="muted">{[f.video_codec, f.audio_codec].filter(Boolean).join(' / ') || '—'}</td>
            <td class="muted nowrap">{gb(f.size)}</td>
            <td class="full">
              <div class="icon-row">
                <IconButton labelled icon={icons.details} text="Media info" label={`Media info of ${f.name}`}
                  onclick={() => (info = `${fileUrl}/info${encoded ? `?encoded=true&${versionQuery(f)}` : ''}`)} />
                <IconButton labelled icon={icons.saveFile} text="Download" label={`Download ${f.name}`}
                  href={`${fileUrl}/download${encoded ? `?encoded=true&${versionQuery(f)}` : ''}`} />
                {#if !encoded && encoding.radarr}
                  {#if !plain}<IconButton labelled icon={icons.encodeVideo} text="Encode" label={`Encode ${movie.title}`} busy={encodingBusy} onclick={encode} />{/if}
                  <IconButton labelled icon={icons.encodeVideo} text="Encode as" label={`Encode ${movie.title} as another version`} onclick={() => (encodingAs = true)} />
                {/if}
                <IconButton labelled icon={icons.trash} text="Delete" tone="danger" label={`Delete ${f.name}`}
                  onclick={() => { deleteError = ''; if (encoded) removingEncoded = f; else deleting = true; }} />
              </div>
            </td>
          </tr>
        {:else}
          <tr><td colspan="7" class="muted">No file downloaded.</td></tr>
        {/each}
        {#each movie.queue as q (`${q.preset} ${q.version}`)}
          <tr>
            <td class="primary muted">{q.preset}</td>
            <td colspan="6"><span class="badge warn">{encodeLabel[q.status]}</span></td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}

<ReleasePicker instanceId={id} app="Radarr" bind:search={picking} ongrabbed={(text) => toast(text)} />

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

<MediaInfo bind:url={info} />

<EncodeAs bind:open={encodingAs} title={movie?.title ?? 'the movie'} url={fileUrl} {taken} onqueued={load} />

<Modal bind:open={() => removingEncoded !== null, (v) => { if (!v) removingEncoded = null; }} title="Delete encoded copy">
  <form onsubmit={confirmRemoveEncoded}>
    <p>Delete <strong class="name">{removingEncoded?.name}</strong>?</p>
    <p class="muted small">Only this encoded file in the video folder is deleted; the original and any other versions stay. This can't be undone.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (removingEncoded = null)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete encoded copy</button>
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

<style>
  .name { overflow-wrap: anywhere; }
  .icon-row { flex-wrap: wrap; }
  .nowrap { white-space: nowrap; }
</style>
