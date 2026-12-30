<script module lang="ts">
  import { matches } from '../../lib/library';

  // Kept while the app is open, so coming back from an item keeps the search and filters (and the movie page's Prev/Next follows them).
  export interface Filter { text: string; rating: string; size: string; favorites: boolean }
  export const filters: Record<string, Filter> = {};
  type Tab = 'browser' | 'collections' | 'monitored' | 'encoded' | 'subtitles' | 'non-english' | 'non-english-audio' | 'containers';
  const openTabs: Record<string, Tab> = {}; // the same, for the tab
  const copyFilters: Record<string, string> = {}; // and the Encoded tab's search
  const copySorts = { size: true };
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
  import { ApiError, api, message, post } from '../../lib/api';
  import { encoding, toastQueued } from '../../lib/encoding.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { cover, gb, gallerySortKey, instanceName, savedGallerySort, sortGallery, toggleFavorite, versionQuery, type ArrImage, type MovieFile, type Tone } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import * as icons from '../../lib/icons';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import BulkEdit from '../../components/BulkEdit.svelte';
  import { pickPage } from '../../lib/pick';
  import { Picker } from '../../lib/pick.svelte';
  import { bytes } from '../../lib/sabnzbd';
  import { Cached } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import Tabs from '../../components/Tabs.svelte';
  import Scrubber from '../../components/Scrubber.svelte';
  import RadarrCollections from '../../components/RadarrCollections.svelte';
  import MissingSubs from '../../components/MissingSubs.svelte';
  import NonEnglishTracks from '../../components/NonEnglishTracks.svelte';
  import OtherContainers from '../../components/OtherContainers.svelte';
  import MonitoredTable, { type Column } from '../../components/MonitoredTable.svelte';
  import { byTitle } from '../../lib/titleSort';
  import Count from '../../components/Count.svelte';
  import { formatCount } from '../../lib/count';

  // LIB-04: a Radarr instance's movies as a gallery of posters. LIB-16: a downloaded movie's tile shows its file quality and size.
  interface Movie {
    id: number; title: string; year: number; monitored: boolean; quality_profile_id: number; has_file: boolean; is_available: boolean; images: ArrImage[] | null;
    quality: string | null; size_on_disk: number;
    movie_file_id: number; encoded: boolean; encoding: 'queued' | 'running' | 'held' | null; // VENC-05
    certification: string | null; // LIB-31
    favorite: boolean; // LIB-34
    files: MovieFile[]; // VENC-18: its encoded copies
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
  // LIB-59: encode a movie's file from its poster.
  const encodeLabel = { queued: 'Queued', running: 'Encoding', held: 'Held' };
  let queuing = $state<Record<number, boolean>>({});
  async function encode(m: Movie) {
    queuing[m.id] = true;
    try {
      const r = await post<{ queued: number }>(`/api/instances/${id}/videofiles/${m.movie_file_id}/encode`);
      toastQueued(r.queued, `Queued ${m.title} to encode.`, 'Nothing to encode: already encoded or queued.');
      if (r.queued) m.encoding = 'queued';
      else await data.load();
    } catch (e) {
      toast(message(e), false);
    } finally {
      queuing[m.id] = false;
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
  const everything = () => { filter = ''; rating = ''; size = ''; favorites = false; };
  const shown = $derived(sortGallery(visible(movies ?? []).filter((m) => keep(m, { text: filter, rating, size, favorites })), sorts[sort]?.[1], (m) => m.title));
  // LIB-42: the Browser tab (the gallery), and a table of every encoded copy, a row for each version (VENC-18).
  let tab = $state<Tab>(untrack(() => openTabs[id] ?? 'browser'));
  $effect(() => {
    openTabs[id] = tab;
  });
  const tabs = $derived<[Tab, string][]>([['browser', 'Browser'], ['collections', 'Collections'], ['monitored', 'Monitored'], ['encoded', 'Encoded'], ['subtitles', 'Missing Subs'], ['non-english', 'Non-EN Subs'], ['non-english-audio', 'Non-EN Audio'], ['containers', `Non-${encoding.container.toUpperCase()}`]]);
  const encoded = $derived((movies ?? []).filter((m) => m.encoded));
  interface Copy { m: Movie; f: MovieFile }
  const copies = $derived(encoded.flatMap((m) => m.files.map((f): Copy => ({ m, f }))));
  // LIB-92: its search, sort and ticks, as Sonarr's Encoded tab (LIB-80/81)
  const copyKey = ({ m, f }: Copy) => `${m.id} ${f.name}`;
  const sum = (list: Copy[]) => bytes(list.reduce((n, { f }) => n + f.size, 0));
  let copyFilter = $state(untrack(() => copyFilters[id] ?? ''));
  $effect(() => {
    copyFilters[id] = copyFilter;
  });
  let copySort = $state(savedGallerySort('radarr-encoded', copySorts));
  $effect(() => localStorage.setItem(gallerySortKey('radarr-encoded'), copySort));
  const shownCopies = $derived(sortGallery(copies.filter(({ m, f }) => matches(`${m.title} ${m.year} ${f.preset ?? ''} ${f.name}`, copyFilter)),
    copySort ? ({ f }) => f.size : undefined, ({ m }) => m.title));
  const copyPicker = new Picker<string>();
  const picked = $derived(shownCopies.filter((c) => copyPicker.ids.has(copyKey(c)))); // only what is shown counts, so nothing unseen is deleted
  const unseen = $derived(copies.filter((c) => copyPicker.ids.has(copyKey(c))).length - picked.length);
  let barHeight = $state(0);
  $effect(() => { // so a jump by letter stops below the bar (Scrubber)
    if (tab !== 'encoded') return;
    document.documentElement.style.setProperty('--bulk-height', `${barHeight}px`);
    return () => document.documentElement.style.removeProperty('--bulk-height');
  });
  // LIB-60: delete encoded copies from the Encoded tab (VENC-06). `left` are the ones still to delete, so a retry carries on.
  let removing = $state.raw<{ left: Copy[]; total: number; size: string } | null>(null);
  let left = $state(0);
  let removeError = $state('');
  let busy = $state(false);
  function ask(list: Copy[]) {
    removeError = '';
    left = list.length;
    removing = { left: [...list], total: list.length, size: sum(list) };
  }
  async function removeEncoded(event: SubmitEvent) {
    event.preventDefault();
    if (!removing || busy) return;
    const job = removing;
    const first = job.left[0].f.name;
    busy = true;
    removeError = '';
    let error = '';
    try {
      // one at a time; closing the dialog stops it after the current file
      while (job.left.length && removing === job) {
        const { m, f } = job.left[0];
        try {
          await api('DELETE', `/api/instances/${id}/videofiles/${m.movie_file_id}/encoded?${versionQuery(f)}`);
        } catch (e) {
          if (!(job.total > 1 && e instanceof ApiError && e.status === 404)) throw e; // among several, one that's already gone is fine
        }
        const now = movies?.find((x) => x.id === m.id); // the list may have been read again meanwhile
        if (now) {
          now.files = now.files.filter((x) => x.name !== f.name);
          now.encoded = now.files.length > 0;
        }
        const key = copyKey(job.left.shift()!);
        copyPicker.ids = new Set([...copyPicker.ids].filter((k) => k !== key));
        left = job.left.length;
      }
    } catch (e) {
      error = message(e);
    }
    const some = `Deleted ${formatCount(job.total - job.left.length)} of ${formatCount(job.total)} encoded copies.`;
    if (!job.left.length) toast(job.total > 1 ? `Deleted ${formatCount(job.total)} encoded copies.` : `Deleted ${first}.`);
    else if (removing !== job) toast(`${some} ${error}`.trim(), !error);
    else removeError = job.total > 1 ? `${some} ${error}` : error;
    if (!job.left.length && removing === job) removing = null;
    busy = false;
  }
  const table = $derived(tab === 'encoded' || (tab === 'browser' && libraryPrefs.radarrTable));
  // LIB-53: a table of the monitored movies
  const monitored = $derived((movies ?? []).filter((m) => m.monitored).sort((a, b) => byTitle(a.title, b.title)));
  const stateOf = (m: Movie): [string, Tone] => badge(m) ?? ['Downloaded', 'good'];
  const columns: Column<Movie>[] = [
    { id: 'title', label: 'Movie', text: (m) => m.title, href: (m) => `/radarr/${id}/${m.id}` },
    { id: 'year', label: 'Year', text: (m) => String(m.year || '—'), by: (m) => m.year },
    { id: 'quality', label: 'Quality', text: (m) => (m.has_file ? (m.quality ?? 'Unknown') : '—') },
    { id: 'size', label: 'Size', num: true, text: (m) => (m.has_file ? gb(m.size_on_disk) : '—'), by: (m) => (m.has_file ? m.size_on_disk : -1) },
    { id: 'status', label: 'Status', text: (m) => stateOf(m)[0], tone: (m) => stateOf(m)[1] },
  ];
  let items = $state<HTMLElement>();
  const picker = new Picker(); // LIB-68
  let subs = $state<MissingSubs>(); // SUBS-01
  let foreign = $state<NonEnglishTracks>(); // SUBS-07/11: of the one open
  let others = $state<OtherContainers>(); // VENC-27
  let series = $state<RadarrCollections>(); // LIB-69
</script>

<div class="page-head">
  <h1>Radarr library{#if name}{' '}<span class="muted">· {name}</span>{/if}</h1>
  <div class="tools">
    {#if movies && table}<label class="check small"><input type="checkbox" bind:checked={libraryPrefs.radarrTablePosters} /> Posters</label>{/if}
    {#if movies && tab === 'browser'}
      <IconButton icon={libraryPrefs.radarrTable ? icons.posters : icons.table} label={libraryPrefs.radarrTable ? 'Show as posters' : 'Show as a table'}
        onclick={() => (libraryPrefs.radarrTable = !libraryPrefs.radarrTable)} />
    {/if}
    <IconButton icon={icons.refresh} label="Reload from Radarr" busy={data.reloading || subs?.reloading() || foreign?.reloading() || others?.reloading() || series?.reloading()}
      onclick={() => (tab === 'subtitles' ? subs?.load(true) : tab.startsWith('non-english') ? foreign?.load(true) : tab === 'containers' ? others?.load(true) : tab === 'collections' ? series?.load(true) : reload())} />
    <IconButton icon={icons.calendar} label="Calendar" href={`/radarr/${id}/calendar`} sameTab />
  </div>
</div>
<Tabs {tabs} bind:active={tab} label="Library views" prefix="lib-" />
<!-- LIB-72: as on the shows and artists pages -->
{#if movies && tab === 'browser'}
  <div class="library-filters">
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
    {#if narrowed}<button type="button" class="link" onclick={everything}>Clear</button>{/if}
  </div>
{/if}
{#if tab !== 'collections'}<CacheNotice meta={data.meta} app="Radarr" />{/if}

{#snippet movieTable(list: Movie[])}
  <div class="table-wrap">
    <table class="small stack movies">
      <thead><tr>{#if picker.on}<th class="tick" aria-label="Selected"></th>{/if}<th class="act" aria-label="Favourite"></th>{#if libraryPrefs.radarrTablePosters}<th class="thumb" aria-label="Poster"></th>{/if}<th>Title</th><th>Year</th><th>Rating</th><th>Quality</th><th class="num">Size</th><th>Status</th></tr></thead>
      <tbody bind:this={items}>
        {#each list as m (m.id)}
          {@const b = badge(m)}
          {@const src = libraryPrefs.radarrTablePosters ? cover(id, m.images, 'poster') : null}
          <tr>
            {#if picker.on}<td class="tick"><input type="checkbox" checked={picker.ids.has(m.id)} aria-label={`Select ${m.title}`}
              onclick={(e) => picker.pick(list.map((x) => x.id), m.id, e.shiftKey)} /></td>{/if}
            <td class="act"><IconButton plain icon={m.favorite ? icons.liked : icons.like}
              label={m.favorite ? `Remove ${m.title} from favourites` : `Add ${m.title} to favourites`} onclick={() => toggleFavorite(id, 'movies', m)} /></td>
            {#if libraryPrefs.radarrTablePosters}<td class="thumb">{#if src}<img {src} alt="" loading="lazy" />{:else}<span class="ph"></span>{/if}</td>{/if}
            <td class="primary"><a href={`/radarr/${id}/${m.id}`}>{m.title}</a>
              <span class="line muted">{[m.year || null, m.certification, ...(m.has_file ? [m.quality ?? 'Unknown', gb(m.size_on_disk)] : [])].filter(Boolean).join(' · ')}</span></td>
            <td class="wide">{m.year || '—'}</td>
            <td class="wide">{m.certification ?? '—'}</td>
            <td class="wide">{m.has_file ? (m.quality ?? 'Unknown') : '—'}</td>
            <td class="wide num">{m.has_file ? gb(m.size_on_disk) : '—'}</td>
            <td class="state">
              {#if b}<span class="badge {b[1]}">{b[0]}</span>{:else}<span class="muted">Downloaded</span>{/if}
              {#if m.encoded}<span class="badge good">Encoded</span>{/if}
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
{/snippet}

{#snippet copyTable()}
  <div class="table-wrap">
    <table class="small stack">
      <thead><tr><th class="tick" aria-label="Selected"></th>{#if libraryPrefs.radarrTablePosters}<th class="thumb" aria-label="Poster"></th>{/if}<th>Title</th><th>Year</th><th>Version</th><th>File</th><th class="num">Size</th><th class="num">Original</th><th class="act" aria-label="Actions"></th></tr></thead>
      <tbody bind:this={items}>
        {#each shownCopies as c (copyKey(c))}
          {@const { m, f } = c}
          {@const src = libraryPrefs.radarrTablePosters ? cover(id, m.images, 'poster') : null}
          <tr>
            <td class="tick"><input type="checkbox" checked={copyPicker.ids.has(copyKey(c))} aria-label={`Select ${f.name}`}
              onclick={(e) => copyPicker.pick(shownCopies.map(copyKey), copyKey(c), e.shiftKey)} /></td>
            {#if libraryPrefs.radarrTablePosters}<td class="thumb">{#if src}<img {src} alt="" loading="lazy" />{:else}<span class="ph"></span>{/if}</td>{/if}
            <td class="primary"><a href={`/radarr/${id}/${m.id}`}>{m.title}</a></td>
            <td data-label="Year">{m.year || '—'}</td>
            <td data-label="Version">{f.preset ?? '—'}</td>
            <td data-label="File" class="file muted">{f.name}</td>
            <td data-label="Size" class="num">{gb(f.size)}</td>
            <td data-label="Original" class="num muted">{gb(m.size_on_disk)}</td>
            <td class="act">
              <span class="icon-row tight">
                <IconButton plain icon={icons.saveFile} label={`Download ${f.name}`} href={`/api/instances/${id}/videofiles/${m.movie_file_id}/download?encoded=true&${versionQuery(f)}`} />
                <IconButton plain icon={icons.trash} label={`Delete ${f.name}`} tone="danger" onclick={() => ask([c])} />
              </span>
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
    <MonitoredTable {id} app="Radarr" selectable rows={monitored} {columns} what="monitored " noun="movie" placeholder="Filter movies" sizeKey="rn-huntarr.library.radarr-monitored-size"
      sort="title" setMonitored={({ id: of }, on) => { const m = movies?.find((x) => x.id === of); if (m) m.monitored = on; }}
      item={(m) => ({ url: `/api/instances/${id}/movies/${m.id}`, name: m.title, parts: [m.title], monitored: true })} />
  </div>
{:else if tab === 'collections'}
  <div role="tabpanel" id="lib-panel-collections" aria-labelledby="lib-tab-collections"><RadarrCollections bind:this={series} {id} /></div>
{:else if tab === 'encoded'}
  <div role="tabpanel" id="lib-panel-encoded" aria-labelledby="lib-tab-encoded">
    {#if encoded.length}
      {@const films = new Set(shownCopies.map(({ m }) => m.id)).size}
      <div class="library-filters">
        <input type="search" placeholder="Search movies, versions or files" aria-label="Search encoded movies" bind:value={copyFilter} />
        <select aria-label="Sort encoded movies" bind:value={copySort}>
          <option value="">A–Z</option>
          <option value="size">Largest first</option>
        </select>
      </div>
      <p class="muted small" role="status"><Count n={films} /> encoded {films === 1 ? 'movie' : 'movies'} · <Count n={shownCopies.length} /> {shownCopies.length === 1 ? 'version' : 'versions'} · {sum(shownCopies)}</p>
      <div class="bulk pick" bind:offsetHeight={barHeight} role="toolbar" aria-label="Selected encoded copies">
        <strong class="small" role="status"><Count n={picked.length} /> selected{picked.length ? ` · ${sum(picked)}` : ''}</strong>
        {#if unseen > 0}<span class="muted small">{formatCount(unseen)} more outside the search, left alone</span>{/if}
        <button type="button" class="link small" disabled={busy || !shownCopies.length} onclick={() => (copyPicker.ids = pickPage(copyPicker.ids, shownCopies.map(copyKey)))}>
          {shownCopies.length && picked.length === shownCopies.length ? 'Select none' : 'Select all'}</button>
        <IconButton labelled icon={icons.trash} text="Delete" label="Delete the selected encoded copies" tone="danger" disabled={busy || !picked.length} onclick={() => ask(picked)} />
      </div>
      {#if shownCopies.length}
        <Scrubber names={copySort ? [] : shownCopies.map(({ m }) => m.title)} {items} label="Jump to movies by letter">{@render copyTable()}</Scrubber>
      {:else}
        <p class="muted">No encoded movie matches. <button type="button" class="link" onclick={() => (copyFilter = '')}>Clear the search</button></p>
      {/if}
    {:else}
      <p class="muted">No movie has an encoded copy yet.</p>
    {/if}
  </div>
{:else if tab === 'subtitles'}
  <div role="tabpanel" id="lib-panel-subtitles" aria-labelledby="lib-tab-subtitles"><MissingSubs bind:this={subs} {id} app="radarr" /></div>
{:else if tab === 'non-english'}
  <div role="tabpanel" id="lib-panel-non-english" aria-labelledby="lib-tab-non-english"><NonEnglishTracks bind:this={foreign} {id} app="radarr" kind="subtitles" /></div>
{:else if tab === 'non-english-audio'}
  <div role="tabpanel" id="lib-panel-non-english-audio" aria-labelledby="lib-tab-non-english-audio"><NonEnglishTracks bind:this={foreign} {id} app="radarr" kind="audio" /></div>
{:else if tab === 'containers'}
  <div role="tabpanel" id="lib-panel-containers" aria-labelledby="lib-tab-containers"><OtherContainers bind:this={others} {id} app="radarr" /></div>
{:else}
  <div role="tabpanel" id="lib-panel-browser" aria-labelledby="lib-tab-browser">
  <p class="muted small">{narrowed || !libraryPrefs.showUnmonitored ? `${formatCount(shown.length)} of ${formatCount(movies.length)}` : formatCount(movies.length)} movies · <Count n={movies.filter((m) => m.has_file).length} /> downloaded{#if shown.length || picker.on}{' '}· <button type="button" class="link" onclick={() => picker.toggle()}>{picker.on ? 'Done' : 'Select'}</button>{/if}</p>
  <BulkEdit {picker} app="Radarr" noun="movie" url={`/api/instances/${id}/movies`} {id} items={shown} reload={() => data.load()} />
  <Scrubber names={sort ? [] : shown.map((m) => m.title)} {items} label="Jump to movies by letter">
  {#if libraryPrefs.radarrTable}
    {@render movieTable(shown)}
  {:else}
  <div class="gallery" bind:this={items}>
    {#each shown as m (m.id)}
      <div class="movie">
      <PosterTile href={`/radarr/${id}/${m.id}`} src={cover(id, m.images, 'poster')} title={m.title} subtitle={[m.year || null, m.has_file ? (m.quality ?? 'Unknown quality') : null].filter(Boolean).join(' · ')} badge={badge(m)} corner={m.encoded ? 'Encoded' : m.encoding ? encodeLabel[m.encoding] : ''}
        size={m.has_file ? gb(m.size_on_disk) : ''} favorite={m.favorite}
        onpick={picker.on ? (e) => picker.pick(shown.map((x) => x.id), m.id, e.shiftKey) : undefined} picked={picker.on && picker.ids.has(m.id)} />
      {#if !picker.on && encoding.radarr && m.has_file && !m.encoded && !m.encoding}
        <!-- beside the tile, not in it: the tile is a link -->
        <div class="over"><span><IconButton icon={icons.encodeVideo} label={`Encode this file: ${m.title}`} busy={queuing[m.id]} onclick={() => encode(m)} /></span></div>
      {/if}
      </div>
    {/each}
  </div>
  {/if}
  </Scrubber>
  {#if !shown.length}<p class="muted">No movies match.{#if narrowed} <button type="button" class="link" onclick={everything}>Show all movies</button>{/if}</p>{/if}
  </div>
{/if}

<Modal bind:open={() => removing !== null, (v) => { if (!v) removing = null; }} title={removing && removing.total > 1 ? 'Delete encoded copies' : 'Delete encoded copy'}>
  <form onsubmit={removeEncoded}>
    {#if removing && removing.total > 1}
      <p>Delete the <Count n={removing.total} /> selected encoded copies ({removing.size})?</p>
      <p class="muted small">Only these encoded files in the video folder are deleted; the originals and any other versions stay. This can't be undone.</p>
      {#if busy}<p class="muted small" role="status"><Count n={removing.total - left} /> of <Count n={removing.total} /> deleted. Cancel stops after the current file.</p>{/if}
    {:else}
      <p>Delete <strong class="file">{removing?.left[0]?.f.name}</strong>?</p>
      <p class="muted small">Only this encoded file in the video folder is deleted; the original and any other versions stay. This can't be undone.</p>
    {/if}
    {#if removeError}<p class="error small" role="alert">{removeError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (removing = null)}>Cancel</button>
      <button class="danger" disabled={busy}>{removing && removing.total > 1 ? `Delete ${formatCount(left)} encoded ${left === 1 ? 'copy' : 'copies'}` : 'Delete encoded copy'}</button>
    </div>
  </form>
</Modal>

<style>
  .movie { position: relative; min-width: 0; }
  /* covers the poster (PosterTile's 2 / 3 art); only the button takes clicks */
  .over { position: absolute; inset: 0 0 auto; aspect-ratio: 2 / 3; display: flex; align-items: flex-end; padding: 0.4rem; pointer-events: none; }
  .over span { display: flex; border-radius: var(--radius-sm); background: var(--panel); pointer-events: auto; }
  /* in view while the table scrolls: under the player, over the rows and the letter bar */
  .pick { position: sticky; top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + 0.25rem); z-index: 6; }
  .num { text-align: right; white-space: nowrap; }
  .tick { width: 1%; }
  .tick input { margin: 0; vertical-align: middle; }
  .file { overflow-wrap: anywhere; }
  .line { display: none; }
  /* LIB-73: on a phone a movie is its title over one line of details, with its state and heart at the end */
  @media (max-width: 600px) {
    .movies tbody tr { flex-wrap: nowrap; padding: 0.35rem 0; gap: 0.6rem; }
    .movies td.primary { flex: 1 1 0; }
    .movies .line { display: block; font-weight: normal; font-size: 0.78rem; }
    .movies td.wide, .movies .state > .muted:not(.badge) { display: none; }
    .movies .state { display: flex; flex-direction: column; align-items: flex-end; gap: 0.2rem; }
    .movies .state .badge { margin: 0; }
    .movies td.act { order: 1; }
    .movies td.tick { flex: none; }
  }
  td > * + .badge { margin-left: 0.3rem; }
  .thumb { width: 2.5rem; padding-top: 0.25rem; padding-bottom: 0.25rem; }
  .thumb img, .thumb .ph { display: block; background: var(--panel-2); width: 2.5rem; aspect-ratio: 2 / 3; object-fit: cover; border-radius: 3px; }
</style>
