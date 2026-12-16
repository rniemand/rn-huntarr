<script module lang="ts">
  // Kept while the app is open, so coming back from an item keeps the search and filters.
  const filters: Record<string, { text: string; rating: string; size: string; favorites: boolean }> = {};
  // LIB-31: file-size bands, in GB (the tiles show GiB as GB too).
  const sizes: [string, string, number, number][] = [
    ['lt2', 'Under 2 GB', 0, 2], ['2-5', '2–5 GB', 2, 5], ['5-10', '5–10 GB', 5, 10], ['10-20', '10–20 GB', 10, 20], ['gt20', 'Over 20 GB', 20, Infinity],
  ];
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { message } from '../../lib/api';
  import { cover, gb, instanceName, matches, setFavorite, type ArrImage, type Tone } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';

  // LIB-04: a Radarr instance's movies as a gallery of posters. LIB-16: a downloaded movie's tile shows its file quality and size.
  interface Movie {
    id: number; title: string; year: number; monitored: boolean; has_file: boolean; is_available: boolean; images: ArrImage[] | null;
    quality: string | null; size_on_disk: number; encoded: boolean; // VENC-05
    certification: string | null; // LIB-31
    favorite: boolean; // LIB-34
  }

  let { id }: { id: string } = $props();
  let name = $state('');
  let movies = $state<Movie[] | null>(null);
  let error = $state('');
  const saved = untrack(() => filters[id]); // the page is re-created for each id
  let filter = $state(saved?.text ?? '');
  let rating = $state(saved?.rating ?? ''); // '' any, '-' not rated
  let size = $state(saved?.size ?? ''); // '' any, 'none' no file, else a band
  let favorites = $state(saved?.favorites ?? false); // LIB-34: favourites only
  $effect(() => {
    filters[id] = { text: filter, rating, size, favorites };
  });
  async function toggleFavorite(m: Movie) {
    const on = !m.favorite;
    m.favorite = on;
    try {
      await setFavorite(id, m.id, on);
    } catch (e) {
      m.favorite = !on;
      error = message(e);
    }
  }
  // The ratings this library has, most common first.
  const ratings = $derived.by(() => {
    const count = new Map<string, number>();
    for (const m of movies ?? []) if (m.certification) count.set(m.certification, (count.get(m.certification) ?? 0) + 1);
    return [...count].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0])).map(([r]) => r);
  });
  function sized(m: Movie) {
    if (!size) return true;
    if (size === 'none') return !m.has_file;
    const band = sizes.find(([k]) => k === size);
    const g = m.size_on_disk / 1024 ** 3;
    return !!band && m.has_file && g >= band[2] && g < band[3];
  }
  const rated = (m: Movie) => !rating || (rating === '-' ? !m.certification : m.certification === rating);
  const narrowed = $derived(!!(filter.trim() || rating || size || favorites));

  $effect(() => {
    instanceName(id, 'Radarr').then((n) => (name = n)).catch(() => {});
    data.load().catch((e) => (error = message(e)));
  });
  // CACHE-02: painted from RnHuntarr's cache, then from Radarr when that was stale.
  const data = new Cached<Movie[]>(() => `/api/instances/${id}/movies`, (m) => (movies = m));
  const reload = () => data.load(true).catch((e) => (error = message(e)));

  // Downloaded is the usual case, so only the others get a badge on the poster.
  function badge(m: Movie): [string, Tone] | null {
    if (m.has_file) return null;
    if (!m.monitored) return ['Unmonitored', 'muted'];
    return m.is_available ? ['Missing', 'bad'] : ['Unreleased', 'muted'];
  }
  const shown = $derived(visible(movies ?? []).filter((m) => matches(m.title, filter) && rated(m) && sized(m) && (!favorites || m.favorite)));
</script>

<div class="page-head">
  <h1>Radarr library{#if name} <span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    {#if movies}
      <UnmonitoredToggle />
      <input type="search" placeholder="Search movies" aria-label="Search movies" bind:value={filter} />
      <select aria-label="Age rating" bind:value={rating}>
        <option value="">Any rating</option>
        {#each ratings as r (r)}<option value={r}>{r}</option>{/each}
        <option value="-">Not rated</option>
      </select>
      <select aria-label="File size" bind:value={size}>
        <option value="">Any size</option>
        {#each sizes as [k, label] (k)}<option value={k}>{label}</option>{/each}
        <option value="none">No file</option>
      </select>
      <label class="check small"><input type="checkbox" bind:checked={favorites} /> Favourites</label>
      {#if narrowed}<button type="button" class="link" onclick={() => { filter = ''; rating = ''; size = ''; favorites = false; }}>Clear</button>{/if}
    {/if}
    {#if movies}
      <IconButton icon={libraryPrefs.radarrTable ? icons.posters : icons.table} label={libraryPrefs.radarrTable ? 'Show as posters' : 'Show as a table'}
        onclick={() => (libraryPrefs.radarrTable = !libraryPrefs.radarrTable)} />
    {/if}
    <IconButton icon={icons.refresh} label="Reload from Radarr" busy={data.reloading} onclick={reload} />
    <IconButton icon={icons.calendar} label="Calendar" href={`/radarr/${id}/calendar`} sameTab />
  </div>
</div>
<CacheNotice meta={data.meta} app="Radarr" />

{#if error}
  <p class="error">{error}</p>
{:else if movies === null}
  <p class="muted">Loading…</p>
{:else}
  <p class="muted small">{narrowed || !libraryPrefs.showUnmonitored ? `${shown.length} of ${movies.length}` : movies.length} movies · {movies.filter((m) => m.has_file).length} downloaded</p>
  {#if libraryPrefs.radarrTable}
    <div class="table-wrap">
      <table class="small stack">
        <thead><tr><th class="act" aria-label="Favourite"></th><th>Title</th><th>Year</th><th>Rating</th><th>Quality</th><th class="num">Size</th><th>Status</th></tr></thead>
        <tbody>
          {#each shown as m (m.id)}
            {@const b = badge(m)}
            <tr>
              <td class="act"><IconButton plain icon={m.favorite ? icons.liked : icons.like}
                label={m.favorite ? `Remove ${m.title} from favourites` : `Add ${m.title} to favourites`} onclick={() => toggleFavorite(m)} /></td>
              <td class="primary"><a href={`/radarr/${id}/${m.id}`}>{m.title}</a></td>
              <td data-label="Year">{m.year || '—'}</td>
              <td data-label="Rating">{m.certification ?? '—'}</td>
              <td data-label="Quality">{m.has_file ? (m.quality ?? 'Unknown') : '—'}</td>
              <td data-label="Size" class="num">{m.has_file ? gb(m.size_on_disk) : '—'}</td>
              <td>
                {#if b}<span class="badge {b[1]}">{b[0]}</span>{:else}<span class="muted">Downloaded</span>{/if}
                {#if m.encoded}<span class="badge good">Encoded</span>{/if}
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {:else}
  <div class="gallery">
    {#each shown as m (m.id)}
      <PosterTile href={`/radarr/${id}/${m.id}`} src={cover(id, m.images, 'poster')} title={m.title} subtitle={[m.year || null, m.has_file ? (m.quality ?? 'Unknown quality') : null].filter(Boolean).join(' · ')} badge={badge(m)} corner={m.encoded ? 'Encoded' : ''}
        size={m.has_file ? gb(m.size_on_disk) : ''} favorite={m.favorite} />
    {/each}
  </div>
  {/if}
  {#if !shown.length}<p class="muted">No movies match.</p>{/if}
{/if}

<style>
  .num { text-align: right; white-space: nowrap; }
  td > * + .badge { margin-left: 0.3rem; }
</style>
