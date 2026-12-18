<script module lang="ts">
  import { matches } from '../../lib/library';

  // Kept while the app is open, so coming back from an item keeps the search and filters (and the movie page's Prev/Next follows them).
  export interface Filter { text: string; rating: string; size: string; favorites: boolean }
  export const filters: Record<string, Filter> = {};
  type Tab = 'browser' | 'monitored' | 'encoded';
  const openTabs: Record<string, Tab> = {}; // the same, for the tab
  // LIB-31: file-size bands, in GB (the tiles show GiB as GB too).
  const sizes: [string, string, number, number][] = [
    ['lt2', 'Under 2 GB', 0, 2], ['2-5', '2–5 GB', 2, 5], ['5-10', '5–10 GB', 5, 10], ['10-20', '10–20 GB', 10, 20], ['gt20', 'Over 20 GB', 20, Infinity],
  ];
  type Filtered = { title: string; year: number; has_file: boolean; size_on_disk: number; certification: string | null; favorite: boolean };
  /** Whether a movie passes the gallery's filters: rating '' any, '-' not rated; size '' any, 'none' no file, else a band. */
  export function keep(m: Filtered, f: Filter | undefined) {
    if (!f) return true;
    const band = sizes.find(([k]) => k === f.size);
    const g = m.size_on_disk / 1024 ** 3;
    const sized = !f.size || (f.size === 'none' ? !m.has_file : !!band && m.has_file && g >= band[2] && g < band[3]);
    const rated = !f.rating || (f.rating === '-' ? !m.certification : m.certification === f.rating);
    return matches(m.title, f.text) && rated && sized && (!f.favorites || m.favorite);
  }
  // UI-43: the gallery's sorts (the movie page's Prev / Next follows the same order)
  export const sorts: Record<string, [string, (m: Filtered) => number]> = {
    year: ['Newest', (m) => m.year], size: ['Largest', (m) => (m.has_file ? m.size_on_disk : -1)],
  };
</script>

<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { untrack } from 'svelte';
  import { message } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';
  import { cover, gb, gallerySortKey, instanceName, savedGallerySort, setFavorite, sortGallery, type ArrImage, type Tone } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import Tabs from '../../components/Tabs.svelte';
  import Scrubber from '../../components/Scrubber.svelte';
  import MonitoredTable, { type Column } from '../../components/MonitoredTable.svelte';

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
  let sort = $state(savedGallerySort('radarr', sorts));
  $effect(() => localStorage.setItem(gallerySortKey('radarr'), sort));
  async function toggleFavorite(m: Movie) {
    const on = !m.favorite;
    m.favorite = on;
    try {
      await setFavorite(id, m.id, on);
    } catch (e) {
      m.favorite = !on;
      toast(message(e), false);
    }
  }
  // The ratings this library has, most common first.
  const ratings = $derived.by(() => {
    const count = new Map<string, number>();
    for (const m of movies ?? []) if (m.certification) count.set(m.certification, (count.get(m.certification) ?? 0) + 1);
    return [...count].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0])).map(([r]) => r);
  });
  const narrowed = $derived(!!(filter.trim() || rating || size || favorites));

  $effect(() => {
    instanceName(id, 'Radarr').then((n) => (name = n)).catch(() => {});
    data.load().catch(failed);
  });
  // CACHE-02: painted from RnHuntarr's cache, then from Radarr when that was stale.
  const data = new Cached<Movie[]>(() => `/api/instances/${id}/movies`, (m) => (movies = m));
  // a gallery already shown stays when a reload fails (UI-48)
  const failed = (e: unknown) => (movies ? toast(message(e), false) : (error = message(e)));
  const reload = () => data.load(true).catch(failed);

  // Downloaded is the usual case, so only the others get a badge on the poster.
  function badge(m: Movie): [string, Tone] | null {
    if (m.has_file) return null;
    if (!m.monitored) return ['Unmonitored', 'muted'];
    return m.is_available ? ['Missing', 'bad'] : ['Unreleased', 'muted'];
  }
  const shown = $derived(sortGallery(visible(movies ?? []).filter((m) => keep(m, { text: filter, rating, size, favorites })), sorts[sort]?.[1], (m) => m.title));
  // LIB-42: the Browser tab (the gallery), and a table of every movie with an encoded copy.
  let tab = $state<Tab>(untrack(() => openTabs[id] ?? 'browser'));
  $effect(() => {
    openTabs[id] = tab;
  });
  const tabs: [Tab, string][] = [['browser', 'Browser'], ['monitored', 'Monitored'], ['encoded', 'Encoded']];
  const encoded = $derived((movies ?? []).filter((m) => m.encoded));
  const table = $derived(tab === 'encoded' || (tab === 'browser' && libraryPrefs.radarrTable));
  // LIB-53: a table of the monitored movies
  const monitored = $derived((movies ?? []).filter((m) => m.monitored).sort((a, b) => a.title.localeCompare(b.title)));
  const stateOf = (m: Movie): [string, Tone] => badge(m) ?? ['Downloaded', 'good'];
  const columns: Column<Movie>[] = [
    { id: 'title', label: 'Movie', text: (m) => m.title, href: (m) => `/radarr/${id}/${m.id}` },
    { id: 'year', label: 'Year', text: (m) => String(m.year || '—'), by: (m) => m.year },
    { id: 'quality', label: 'Quality', text: (m) => (m.has_file ? (m.quality ?? 'Unknown') : '—') },
    { id: 'size', label: 'Size', num: true, text: (m) => (m.has_file ? gb(m.size_on_disk) : '—'), by: (m) => (m.has_file ? m.size_on_disk : -1) },
    { id: 'status', label: 'Status', text: (m) => stateOf(m)[0], tone: (m) => stateOf(m)[1] },
  ];
  let items = $state<HTMLElement>();
</script>

<div class="page-head">
  <h1>Radarr library{#if name} <span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    {#if movies && table}<label class="check small"><input type="checkbox" bind:checked={libraryPrefs.radarrTablePosters} /> Posters</label>{/if}
    {#if movies && tab === 'browser'}
      <IconButton icon={libraryPrefs.radarrTable ? icons.posters : icons.table} label={libraryPrefs.radarrTable ? 'Show as posters' : 'Show as a table'}
        onclick={() => (libraryPrefs.radarrTable = !libraryPrefs.radarrTable)} />
    {/if}
    <IconButton icon={icons.refresh} label="Reload from Radarr" busy={data.reloading} onclick={reload} />
    <IconButton icon={icons.calendar} label="Calendar" href={`/radarr/${id}/calendar`} sameTab />
  </div>
</div>
<Tabs {tabs} bind:active={tab} label="Library views" prefix="lib-" />
<!-- the Browser tab's filters get their own row, so the buttons stay beside the heading -->
{#if movies && tab === 'browser'}
  <div class="filters">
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
    <select aria-label="Sort movies" bind:value={sort}>
      <option value="">A–Z</option>
      {#each Object.entries(sorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
    </select>
    {#if narrowed}<button type="button" class="link" onclick={() => { filter = ''; rating = ''; size = ''; favorites = false; }}>Clear</button>{/if}
  </div>
{/if}
<CacheNotice meta={data.meta} app="Radarr" />

{#snippet movieTable(list: Movie[])}
  <div class="table-wrap">
    <table class="small stack">
      <thead><tr><th class="act" aria-label="Favourite"></th>{#if libraryPrefs.radarrTablePosters}<th class="thumb" aria-label="Poster"></th>{/if}<th>Title</th><th>Year</th><th>Rating</th><th>Quality</th><th class="num">Size</th><th>Status</th></tr></thead>
      <tbody bind:this={items}>
        {#each list as m (m.id)}
          {@const b = badge(m)}
          {@const src = libraryPrefs.radarrTablePosters ? cover(id, m.images, 'poster') : null}
          <tr>
            <td class="act"><IconButton plain icon={m.favorite ? icons.liked : icons.like}
              label={m.favorite ? `Remove ${m.title} from favourites` : `Add ${m.title} to favourites`} onclick={() => toggleFavorite(m)} /></td>
            {#if libraryPrefs.radarrTablePosters}<td class="thumb">{#if src}<img {src} alt="" loading="lazy" />{:else}<span class="ph"></span>{/if}</td>{/if}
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
{/snippet}

{#if error}
  <LoadError text={error} />
{:else if movies === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else if tab === 'monitored'}
  <div role="tabpanel" id="lib-panel-monitored" aria-labelledby="lib-tab-monitored">
    <MonitoredTable {id} app="Radarr" rows={monitored} {columns} what="monitored " noun="movie" placeholder="Filter movies" sizeKey="rn-huntarr.library.radarr-monitored-size"
      sort="title" unmonitored={(m) => (m.monitored = false)}
      item={(m) => ({ url: `/api/instances/${id}/movies/${m.id}`, name: m.title, parts: [m.title], monitored: true })} />
  </div>
{:else if tab === 'encoded'}
  <div role="tabpanel" id="lib-panel-encoded" aria-labelledby="lib-tab-encoded">
    <p class="muted small">{encoded.length} encoded {encoded.length === 1 ? 'movie' : 'movies'}</p>
    {#if encoded.length}
      <Scrubber names={encoded.map((m) => m.title)} {items} label="Jump to movies by letter">{@render movieTable(encoded)}</Scrubber>
    {:else}
      <p class="muted">No movie has an encoded copy yet.</p>
    {/if}
  </div>
{:else}
  <div role="tabpanel" id="lib-panel-browser" aria-labelledby="lib-tab-browser">
  <p class="muted small">{narrowed || !libraryPrefs.showUnmonitored ? `${shown.length} of ${movies.length}` : movies.length} movies · {movies.filter((m) => m.has_file).length} downloaded</p>
  <Scrubber names={sort ? [] : shown.map((m) => m.title)} {items} label="Jump to movies by letter">
  {#if libraryPrefs.radarrTable}
    {@render movieTable(shown)}
  {:else}
  <div class="gallery" bind:this={items}>
    {#each shown as m (m.id)}
      <PosterTile href={`/radarr/${id}/${m.id}`} src={cover(id, m.images, 'poster')} title={m.title} subtitle={[m.year || null, m.has_file ? (m.quality ?? 'Unknown quality') : null].filter(Boolean).join(' · ')} badge={badge(m)} corner={m.encoded ? 'Encoded' : ''}
        size={m.has_file ? gb(m.size_on_disk) : ''} favorite={m.favorite} />
    {/each}
  </div>
  {/if}
  </Scrubber>
  {#if !shown.length}<p class="muted">No movies match.</p>{/if}
  </div>
{/if}

<style>
  .filters { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; margin-bottom: 1rem; }
  .filters input[type='search'] { flex: 1; min-width: 10rem; max-width: 22rem; }
  .num { text-align: right; white-space: nowrap; }
  td > * + .badge { margin-left: 0.3rem; }
  .thumb { width: 2.5rem; padding-top: 0.25rem; padding-bottom: 0.25rem; }
  .thumb img, .thumb .ph { display: block; background: var(--panel-2); width: 2.5rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: 3px; }
</style>
