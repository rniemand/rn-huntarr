<script lang="ts">
  import { get, message } from '../../lib/api';
  import { cover, gb, type ArrImage, type Tone } from '../../lib/library';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';

  // LIB-04: one movie: its poster and details.
  interface Movie {
    id: number; title: string; year: number; status: string | null; studio: string | null; monitored: boolean; has_file: boolean;
    is_available: boolean; size_on_disk: number; overview: string | null; runtime: number; quality: string | null; images: ArrImage[] | null; link: string | null;
  }

  let { id, movieId }: { id: string; movieId: string } = $props();
  let movie = $state<Movie | null>(null);
  let error = $state('');

  $effect(() => {
    get<Movie>(`/api/instances/${id}/movies/${movieId}`).then((m) => (movie = m)).catch((e) => (error = message(e)));
  });

  function movieState(m: Movie): [string, Tone] {
    if (m.has_file) return ['Downloaded', 'good'];
    if (!m.monitored) return ['Unmonitored', 'muted'];
    return m.is_available ? ['Missing', 'bad'] : ['Unreleased', 'muted'];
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
    </div>
    {#if movie.has_file}<p class="muted small">{movie.quality ?? 'Unknown quality'} · {gb(movie.size_on_disk)}</p>{/if}
    {#if movie.overview}<p class="overview">{movie.overview}</p>{/if}
  </LibraryHead>
{/if}
