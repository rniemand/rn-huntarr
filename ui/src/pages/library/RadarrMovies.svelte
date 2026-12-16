<script module lang="ts">
  const filters: Record<string, string> = {}; // kept while the app is open, so coming back from an item keeps the search
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message } from '../../lib/api';
  import { cover, gb, instanceName, matches, type ArrImage, type Tone } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';

  // LIB-04: a Radarr instance's movies as a gallery of posters. LIB-16: a downloaded movie's tile shows its file quality and size.
  interface Movie {
    id: number; title: string; year: number; monitored: boolean; has_file: boolean; is_available: boolean; images: ArrImage[] | null;
    quality: string | null; size_on_disk: number; encoded: boolean; // VENC-05
  }

  let { id }: { id: string } = $props();
  let name = $state('');
  let movies = $state<Movie[] | null>(null);
  let error = $state('');
  let filter = $state(untrack(() => filters[id] ?? '')); // the page is re-created for each id
  $effect(() => {
    filters[id] = filter;
  });

  $effect(() => {
    instanceName(id, 'Radarr').then((n) => (name = n)).catch(() => {});
    get<Movie[]>(`/api/instances/${id}/movies`).then((m) => (movies = m)).catch((e) => (error = message(e)));
  });

  // Downloaded is the usual case, so only the others get a badge on the poster.
  function badge(m: Movie): [string, Tone] | null {
    if (m.has_file) return null;
    if (!m.monitored) return ['Unmonitored', 'muted'];
    return m.is_available ? ['Missing', 'bad'] : ['Unreleased', 'muted'];
  }
  const shown = $derived(visible(movies ?? []).filter((m) => matches(m.title, filter)));
</script>

<div class="page-head">
  <h1>Radarr library{#if name} <span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    {#if movies}
      <UnmonitoredToggle />
      <input type="search" placeholder="Filter movies" aria-label="Filter movies" bind:value={filter} />
    {/if}
    <IconButton icon={icons.calendar} label="Calendar" href={`/radarr/${id}/calendar`} sameTab />
  </div>
</div>

{#if error}
  <p class="error">{error}</p>
{:else if movies === null}
  <p class="muted">Loading…</p>
{:else}
  <p class="muted small">{filter.trim() || !libraryPrefs.showUnmonitored ? `${shown.length} of ${movies.length}` : movies.length} movies · {movies.filter((m) => m.has_file).length} downloaded</p>
  <div class="gallery">
    {#each shown as m (m.id)}
      <PosterTile href={`/radarr/${id}/${m.id}`} src={cover(id, m.images, 'poster')} title={m.title} subtitle={[m.year || null, ...(m.has_file ? [m.quality ?? 'Unknown quality', gb(m.size_on_disk)] : [])].filter(Boolean).join(' · ')} badge={badge(m)} corner={m.encoded ? 'Encoded' : ''} />
    {/each}
  </div>
  {#if !shown.length}<p class="muted">No movies match.</p>{/if}
{/if}
