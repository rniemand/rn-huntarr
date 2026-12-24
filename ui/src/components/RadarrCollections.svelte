<script module lang="ts">
  const missingOnlyOf: Record<string, boolean> = {}; // UI-71: kept while the app is open
</script>

<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { api, get, message, post, put } from '../lib/api';
  import { BatchSearch } from '../lib/batchSearch.svelte';
  import { Cached } from '../lib/cache.svelte';
  import { collectionSorts, isMissing, listed, tally, type CollectionMovie, type MovieCollection } from '../lib/collections';
  import * as icons from '../lib/icons';
  import { gallerySortKey, savedGallerySort, sortGallery, type Tone } from '../lib/library';
  import { listSize } from '../lib/listSize.svelte';
  import { listView } from '../lib/paged.svelte';
  import type { InstanceStatus } from '../lib/settings';
  import { toast } from '../lib/toast.svelte';
  import CacheNotice from './CacheNotice.svelte';
  import IconButton from './IconButton.svelte';
  import LoadError from './LoadError.svelte';
  import Modal from './Modal.svelte';
  import ListSize from './ListSize.svelte';
  import Pager from './Pager.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // LIB-69: the Radarr library's Collections tab: film series, what's missing from each, and adding it.
  let { id }: { id: string } = $props();
  interface Profile { id: number; name: string }

  let collections = $state<MovieCollection[] | null>(null);
  let profiles = $state<Profile[]>([]);
  let folders = $state<string[]>([]);
  let error = $state('');
  // the profile and folder last chosen, here or on Discover (DISC-01), which keeps its other choices
  const prefKey = untrack(() => `rn-huntarr.home.discover.${id}`);
  const saved = () => { try { return JSON.parse(localStorage.getItem(prefKey) ?? 'null') ?? {}; } catch { return {}; } };
  let profile = $state(Number(saved().profile) || 0);
  let folder = $state(typeof saved().folder === 'string' ? (saved().folder as string) : '');
  $effect(() => localStorage.setItem(prefKey, JSON.stringify({ ...saved(), profile, folder })));

  const data = new Cached<{ collections: MovieCollection[]; profiles: Profile[]; root_folders: string[] }>(() => `/api/instances/${id}/collections`, (d) => {
    [collections, profiles, folders, error] = [d.collections, d.profiles, d.root_folders, ''];
    if (!profiles.some((p) => p.id === profile)) profile = profiles[0]?.id ?? 0;
    if (!folders.includes(folder)) folder = folders[0] ?? '';
  });
  export const load = (refresh = false) => data.load(refresh).catch((e) => (collections ? toast(message(e), false) : (error = message(e))));
  export const reloading = () => data.reloading;
  $effect(() => {
    untrack(async () => {
      // LPROF-01: the profile chosen for searches comes first
      const all = await get<InstanceStatus[]>('/api/status').catch(() => []);
      profile = all.find((i) => i.instance_id === id)?.quality_profile_id ?? profile;
      load();
    });
  });

  const view = untrack(() => listView(`collections ${id}`)); // UI-71
  let search = $state(view.query);
  let missingOnly = $state(untrack(() => missingOnlyOf[id] ?? true));
  let page = $state(view.page);
  $effect(() => {
    [view.query, view.page, missingOnlyOf[id]] = [search, page, missingOnly];
  });
  let sort = $state(savedGallerySort('radarr-collections', collectionSorts)); // LIB-104
  $effect(() => localStorage.setItem(gallerySortKey('radarr-collections'), sort));
  const shown = $derived(sortGallery(listed(collections ?? [], search, missingOnly), collectionSorts[sort]?.[1], (c) => c.title));
  const pages = $derived(Math.max(1, Math.ceil(shown.length / listSize.n)));
  const current = $derived(Math.min(page, pages));
  const paged = $derived(shown.slice((current - 1) * listSize.n, current * listSize.n));
  const profileName = (n: number) => profiles.find((p) => p.id === n)?.name ?? `profile ${n}`;

  const name = (m: CollectionMovie) => (m.year ? `${m.title} (${m.year})` : m.title);
  function stateOf(m: CollectionMovie): [string, Tone] {
    if (m.movie_id !== null) return m.has_file ? ['Downloaded', 'good'] : m.monitored ? ['No file yet', 'warn'] : ['Unmonitored', 'muted'];
    return m.ignored ? ['Ignored', 'muted'] : m.out ? ['Missing', 'bad'] : ['Not out yet', 'muted'];
  }

  let working = $state<Record<number, boolean>>({});
  const add = (m: CollectionMovie) => post(`/api/instances/${id}/discover/${m.tmdb_id}/add`, { quality_profile_id: profile, root_folder: folder || null });
  async function act(m: CollectionMovie, what: 'add' | 'ignore') {
    working[m.tmdb_id] = true;
    try {
      await (what === 'add' ? add(m) : post(`/api/instances/${id}/discover/${m.tmdb_id}/ignore`));
      toast(what === 'add' ? `Added ${name(m)} as ${profileName(profile)}; Radarr is searching for it.` : `Ignored ${name(m)}: Radarr won't suggest or add it.`,
        true, what === 'ignore' ? { label: 'Undo', run: () => api('DELETE', `/api/instances/${id}/discover/${m.tmdb_id}/ignore`).then(() => load()).catch((e) => toast(message(e), false)) } : undefined); // DISC-06
      await load();
    } catch (e) {
      toast(message(e), false);
    } finally {
      delete working[m.tmdb_id];
    }
  }

  // Add all missing, after a confirmation
  const batch = new BatchSearch();
  onDestroy(batch.stop);
  let adding = $state<MovieCollection | null>(null);
  const toAdd = $derived(adding?.movies.filter(isMissing) ?? []);
  async function addAll(event: SubmitEvent) {
    event.preventDefault();
    const movies = toAdd;
    adding = null;
    await batch.run(movies, add, (n) => `${formatCount(n)} ${n === 1 ? 'movie' : 'movies'}`, 'added');
    await load();
  }

  // Radarr's monitored flag on the collection
  let turningOn = $state<MovieCollection | null>(null);
  let switching = $state(false);
  async function automatic(c: MovieCollection, on: boolean) {
    switching = true;
    try {
      await put(`/api/instances/${id}/collections/${c.id}/monitored`, { monitored: on });
      c.monitored = on;
      turningOn = null;
      toast(on ? `Radarr now adds films in ${c.title} by itself.` : `Radarr no longer adds films in ${c.title} by itself.`);
    } catch (e) {
      toast(message(e), false);
    } finally {
      switching = false;
    }
  }
  function toggle(c: MovieCollection, box: HTMLInputElement) {
    const on = box.checked;
    box.checked = c.monitored; // it follows Radarr's answer
    if (on && c.movies.some(isMissing)) turningOn = c;
    else automatic(c, on).then(() => (box.checked = c.monitored));
  }
</script>

<CacheNotice meta={data.meta} app="Radarr" />
{#if error}
  <LoadError text={error} />
{:else if !collections}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else if !collections.length}
  <p class="muted">Radarr has no collections: none of your movies belongs to a film series it knows.</p>
{:else}
  <div class="opts small">
    <label>Quality profile
      <select bind:value={profile} disabled={!!batch.progress}>{#each profiles as p (p.id)}<option value={p.id}>{p.name}</option>{/each}</select>
    </label>
    {#if folders.length > 1}
      <label>Root folder
        <select bind:value={folder} disabled={!!batch.progress}>{#each folders as f (f)}<option value={f}>{f}</option>{/each}</select>
      </label>
    {/if}
    <input type="search" placeholder="Search collections and movies" aria-label="Search collections and movies" bind:value={search} oninput={() => (page = 1)} />
    <select aria-label="Sort collections" bind:value={sort} onchange={() => (page = 1)}>
      <option value="">A–Z</option>
      {#each Object.entries(collectionSorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
    </select>
    <label class="check"><input type="checkbox" bind:checked={missingOnly} onchange={() => (page = 1)} /> With missing films only</label>
  </div>
  {#if batch.progress}
    <div class="bulk" role="status">
      <span class="spinner" aria-hidden="true"></span>
      <span class="small">Adding <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</span>
      <button type="button" class="link small" onclick={batch.stop}>Stop after this one</button>
    </div>
  {/if}
  {#each paged as c (c.id)}
    {@const missing = c.movies.filter(isMissing).length}
    <section class="card collection" aria-label={c.title}>
      <div class="head">
        <div class="what"><h2>{c.title}</h2><p class="muted small">{tally(c)}</p></div>
        <label class="check small"><input type="checkbox" checked={c.monitored} disabled={switching} onchange={(e) => toggle(c, e.currentTarget)} /> Add new films automatically</label>
        {#if missing > 1}<button type="button" disabled={!profile || !!batch.progress} onclick={() => (adding = c)}>Add all <Count n={missing} /> missing</button>{/if}
      </div>
      <ul>
        {#each c.movies as m (m.tmdb_id)}
          {@const [label, tone] = stateOf(m)}
          <li class:absent={m.movie_id === null}>
            {#if m.poster}<img src={m.poster} alt="" loading="lazy" />{:else}<span class="noposter"></span>{/if}
            <div class="film">
              {#if m.movie_id !== null}<a href={`/radarr/${id}/${m.movie_id}`}>{name(m)}</a>
              {:else}<a href={m.link} target="_blank" rel="noopener noreferrer" title="Open on TMDB">{name(m)}</a>{/if}
              <span class="badge {tone}">{label}</span>
              {#if m.movie_id === null && !m.ignored}
                <span class="icon-row tight">
                  <IconButton plain icon={icons.download} busy={working[m.tmdb_id]} disabled={!profile || !!batch.progress}
                    label={`Add ${name(m)} to Radarr with the ${profileName(profile)} profile and search for it`} onclick={() => act(m, 'add')} />
                  <IconButton plain icon={icons.ignore} tone="danger" disabled={working[m.tmdb_id] || !!batch.progress}
                    label={`Ignore ${name(m)}: add it to Radarr's import list exclusions`} onclick={() => act(m, 'ignore')} />
                </span>
              {/if}
            </div>
          </li>
        {/each}
      </ul>
    </section>
  {:else}
    <p class="muted">{#if search.trim()}No collection matches. <button type="button" class="link" onclick={() => (search = '')}>Clear the search</button>{:else}Nothing is missing from your collections.{/if}</p>
  {/each}
  <Pager bind:page {pages}>
    <span class="spacer"></span>
    <ListSize total={shown.length} onchange={() => (page = 1)} />
    <span class="muted" role="status">{shown.length === collections.length ? formatCount(collections.length) : `${formatCount(shown.length)} of ${formatCount(collections.length)}`} collections</span>
  </Pager>
{/if}

<Modal bind:open={() => adding !== null, (v) => { if (!v) adding = null; }} title="Add all missing">
  <form onsubmit={addAll}>
    <p>Add <Count n={toAdd.length} /> movies from <strong>{adding?.title}</strong> to Radarr and search for them?</p>
    <ul class="names small">{#each toAdd as m (m.tmdb_id)}<li>{name(m)}</li>{/each}</ul>
    <p class="muted small">With the {profileName(profile)} profile{folder ? `, in ${folder}` : ''}.</p>
    <div class="actions">
      <button type="button" onclick={() => (adding = null)}>Cancel</button>
      <button class="primary">Add <Count n={toAdd.length} /> movies</button>
    </div>
  </form>
</Modal>

<Modal bind:open={() => turningOn !== null, (v) => { if (!v) turningOn = null; }} title="Add new films automatically">
  {#if turningOn}
    {@const c = turningOn}
    {@const n = c.movies.filter(isMissing).length}
    <form onsubmit={(e) => { e.preventDefault(); automatic(c, true); }}>
      <p>Radarr will also add the {n === 1 ? 'film' : `${formatCount(n)} films`} missing from <strong>{c.title}</strong>, within a day{c.search_on_add ? ', and search for them' : ''}.</p>
      <p class="muted small">It uses the collection's own settings in Radarr: the {profileName(c.quality_profile_id)} profile{c.root_folder ? `, in ${c.root_folder}` : ''}. Ignore a film first if you don't want it.</p>
      <div class="actions">
        <button type="button" onclick={() => (turningOn = null)}>Cancel</button>
        <button class="primary" disabled={switching}>Turn on</button>
      </div>
    </form>
  {/if}
</Modal>

<style>
  .opts { display: flex; flex-wrap: wrap; gap: 0.5rem 0.75rem; align-items: end; margin-bottom: 1rem; }
  .opts label:not(.check) { display: flex; flex-direction: column; gap: 0.15rem; }
  .opts .check { min-height: var(--control-h); }
  .opts input[type='search'] { flex: 1; min-width: 12rem; max-width: 22rem; }
  .collection { margin-bottom: 0.75rem; padding: 0.9rem 1rem; }
  .head { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; }
  .what { flex: 1 1 14rem; }
  .what p { margin: 0.1rem 0 0; }
  .collection ul { display: grid; grid-template-columns: repeat(auto-fill, minmax(15rem, 1fr)); gap: 0.75rem 1rem; list-style: none; margin: 0.75rem 0 0; padding: 0; }
  .collection li { display: flex; gap: 0.6rem; min-width: 0; }
  .collection li img, .noposter { flex: none; width: 46px; height: 69px; border-radius: 3px; background: var(--border); object-fit: cover; }
  .absent img { opacity: 0.55; }
  .film { display: flex; flex-direction: column; align-items: flex-start; gap: 0.2rem; min-width: 0; overflow-wrap: anywhere; }
  .names { margin: 0; padding-left: 1.2rem; max-height: 12rem; overflow: auto; }
</style>
