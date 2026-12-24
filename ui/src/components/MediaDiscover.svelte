<script module lang="ts">
  const lists: Record<string, string> = {}; // DISC-07: kept while the app is open
</script>

<script lang="ts">
  import { onDestroy, untrack } from 'svelte';
  import { api, getLatest, post, message } from '../lib/api';
  import type { InstanceStatus } from '../lib/settings';
  import { toast } from '../lib/toast.svelte';
  import { BatchSearch } from '../lib/batchSearch.svelte';
  import { Picker } from '../lib/pick.svelte';
  import { pickPage } from '../lib/pick';
  import Count from './Count.svelte';
  import IconButton from './IconButton.svelte';
  import Pager from './Pager.svelte';
  import ListSize from './ListSize.svelte';
  import { listSize } from '../lib/listSize.svelte';
  import { listView } from '../lib/paged.svelte';
  import * as icons from '../lib/icons';
  import { afterAdding, episodeChoices, episodesFrom, type Episodes } from '../lib/episodes';
  import { formatCount } from '../lib/count';
  import LoadError from './LoadError.svelte';

  // DISC-01/02/03: the Discover tab of the Radarr card: Radarr's suggestions (import lists, recommendations, trending,
  // popular) not yet in Radarr; add one with the chosen quality profile, or ignore it (a Radarr import list exclusion).
  // SDISC-01/02/03: the same on the Sonarr card, from TMDB's recommendations for the shows last added to Sonarr.
  let { instance, app }: { instance: InstanceStatus; app: 'radarr' | 'sonarr' } = $props();
  const [arr, kind, route] = untrack(() => app) === 'sonarr' ? ['Sonarr', 'show', 'series-discover'] : ['Radarr', 'movie', 'discover'];

  interface Movie { tmdb_id: number; title: string; year: number; overview: string | null; genres: string[] | null;
    recommended?: boolean; trending?: boolean; popular?: boolean; similar_to?: string[]; link: string; poster: string | null;
    certification?: string | null } // DISC-05: Radarr only
  interface Profile { id: number; name: string }

  const id = untrack(() => instance.instance_id);
  let configured = $state(true);
  let movies = $state<Movie[] | null>(null);
  let profiles = $state<Profile[]>([]);
  let folders = $state<string[]>([]);
  let error = $state('');
  // The chosen profile and folder, kept in this browser per instance; one the *arr no longer has falls back to its first.
  const prefKey = `rn-huntarr.home.discover.${id}`;
  const saved = (() => { try { return JSON.parse(localStorage.getItem(prefKey) ?? 'null') ?? {}; } catch { return {}; } })();
  let profile = $state<number>(Number(saved.profile) || 0);
  let folder = $state<string>(typeof saved.folder === 'string' ? saved.folder : '');
  let episodes = $state<Episodes>(episodesFrom(saved.episodes)); // SDISC-04
  $effect(() => localStorage.setItem(prefKey, JSON.stringify({ profile, folder, episodes })));

  const load = () => getLatest<{ configured?: boolean; movies?: Movie[]; shows?: Movie[]; profiles: Profile[]; root_folders: string[] }>(`/api/instances/${id}/${route}`)
    .then((d) => {
      error = '';
      [configured, movies, profiles, folders] = [d.configured ?? true, d.movies ?? d.shows ?? [], d.profiles, d.root_folders];
      // LPROF-01: the profile chosen for searches comes first
      if (profiles.some((p) => p.id === instance.quality_profile_id)) profile = instance.quality_profile_id!;
      if (!profiles.some((p) => p.id === profile)) profile = profiles[0]?.id ?? 0;
      if (!folders.includes(folder)) folder = folders[0] ?? '';
    })
    .catch((e) => (error = message(e)));
  load();

  const view = listView(`discover ${id}`); // UI-71
  let search = $state(view.query);
  let page = $state(view.page);
  $effect(() => void ([view.query, view.page] = [search, page]));
  type List = 'recommended' | 'trending' | 'popular';
  let from = $state<'' | List>((lists[id] as List | undefined) ?? '');
  $effect(() => void (lists[id] = from));
  const shown = $derived.by(() => {
    const q = search.trim().toLowerCase();
    return (movies ?? []).filter((m) => (!from || m[from]) && (!q || m.title.toLowerCase().includes(q) || m.genres?.some((g) => g.toLowerCase().includes(q))));
  });
  const pages = $derived(Math.max(1, Math.ceil(shown.length / listSize.n)));
  const current = $derived(Math.min(page, pages));
  const pageItems = $derived(shown.slice((current - 1) * listSize.n, current * listSize.n));

  let working = $state<Record<number, string>>({});
  const name = (m: Movie) => `${m.title} (${m.year})`;

  // DISC-06: back where it was in the list
  async function unignore(m: Movie, at: number) {
    try {
      await api('DELETE', `/api/instances/${id}/${route}/${m.tmdb_id}/ignore`);
      if (!movies?.some((x) => x.tmdb_id === m.tmdb_id)) movies?.splice(at, 0, m);
    } catch (e) {
      toast(message(e), false);
    }
  }

  // DISC-07: several at once; what fails stays ticked, and only what the search leaves counts.
  const picker = new Picker<number>();
  const batch = new BatchSearch();
  onDestroy(batch.stop);
  const picked = $derived(shown.filter((x) => picker.ids.has(x.tmdb_id)));
  const pageKeys = $derived(pageItems.map((x) => x.tmdb_id));
  let doing = $state('');
  async function actPicked(what: 'add' | 'ignore') {
    doing = what === 'add' ? 'Adding' : 'Ignoring';
    const body = what === 'add' ? { quality_profile_id: profile, root_folder: folder || null, ...(kind === 'show' && { monitor: episodes }) } : undefined;
    const at = new Map(movies?.map((x, i) => [x.tmdb_id, i]));
    await batch.run(picked, async (x) => {
      await post(`/api/instances/${id}/${route}/${x.tmdb_id}/${what}`, body);
      movies = movies?.filter((o) => o.tmdb_id !== x.tmdb_id) ?? null;
      picker.ids = new Set([...picker.ids].filter((k) => k !== x.tmdb_id));
    }, plural, what === 'add' ? 'added' : 'ignored',
      what === 'ignore' ? async (rows) => { for (const x of rows.sort((a, b) => at.get(a.tmdb_id)! - at.get(b.tmdb_id)!)) await unignore(x, at.get(x.tmdb_id)!); } : undefined);
  }

  async function act(m: Movie, what: 'add' | 'ignore') {
    const chosen = episodes;
    working[m.tmdb_id] = what === 'add' ? 'Adding…' : 'Ignoring…';
    try {
      await post(`/api/instances/${id}/${route}/${m.tmdb_id}/${what}`,
        what === 'add' ? { quality_profile_id: profile, root_folder: folder || null, ...(kind === 'show' && { monitor: chosen }) } : undefined);
      const at = movies?.findIndex((x) => x.tmdb_id === m.tmdb_id) ?? 0;
      movies = movies?.filter((x) => x.tmdb_id !== m.tmdb_id) ?? null;
      toast(what === 'add'
        ? `Added ${name(m)} as ${profiles.find((p) => p.id === profile)?.name}; ${kind === 'show' ? afterAdding(chosen) : `${arr} is searching for it`}.`
        : `Ignored ${name(m)}: ${arr} won't suggest it again.`, true, what === 'ignore' ? { label: 'Undo', run: () => unignore(m, at) } : undefined);
    } catch (e) {
      toast(message(e), false);
    } finally {
      delete working[m.tmdb_id];
    }
  }

  const plural = (n: number) => `${formatCount(n)} ${n === 1 ? kind : `${kind}s`}`;
</script>

{#if error}
  <LoadError small text={error} retry={load} />
{:else if !movies}
  <div class="skeleton small" role="status" aria-label="Loading"></div>
{:else if !configured}
  <p class="muted small">Discover suggests shows like the ones you added last, from TMDB. Add a TMDB API key in <a href="/settings#discover">Settings → Discover</a> to turn it on.</p>
{:else if movies.length === 0}
  <p class="muted small">No suggestions: {app === 'sonarr' ? "TMDB recommends nothing for your latest shows" : "Radarr's Discover list has nothing"} that isn't in {arr} or ignored already.</p>
{:else}
  <div class="opts small">
    <label>Quality profile
      <select bind:value={profile} disabled={!profiles.length}>
        {#each profiles as p (p.id)}<option value={p.id}>{p.name}</option>{/each}
      </select>
    </label>
    {#if kind === 'show'}
      <label>Download
        <select bind:value={episodes}>
          {#each episodeChoices as [value, text] (value)}<option {value}>{text}</option>{/each}
        </select>
      </label>
    {/if}
    {#if folders.length > 1}
      <label>Root folder
        <select bind:value={folder}>
          {#each folders as f (f)}<option value={f}>{f}</option>{/each}
        </select>
      </label>
    {/if}
    {#if kind === 'movie'}
      <label>Show
        <select bind:value={from} onchange={() => (page = 1)}>
          <option value="">All suggestions</option><option value="recommended">Recommended</option><option value="trending">Trending</option><option value="popular">Popular</option>
        </select>
      </label>
    {/if}
    <input type="search" bind:value={search} oninput={() => (page = 1)} placeholder="Search" aria-label="Search suggestions" />
  </div>
  {#if shown.length === 0}
    <p class="muted small">No suggestion matches. <button type="button" class="link" onclick={() => { search = ''; from = ''; }}>Clear the filters</button></p>
  {:else}
    {#if picked.length || batch.progress}
      <div class="bulk" role="toolbar" aria-label="Selected suggestions">
        {#if batch.progress}
          <span class="spinner" aria-hidden="true"></span>
          <strong class="small" role="status">{doing} <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
          <button type="button" class="link small" onclick={batch.stop}>Stop after this one</button>
        {:else}
          <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
          <IconButton labelled icon={icons.download} text="Download" disabled={!profile} label={`Add the selected suggestions to ${arr} with the ${profiles.find((p) => p.id === profile)?.name ?? ''} profile`} onclick={() => actPicked('add')} />
          <IconButton labelled icon={icons.ignore} tone="danger" text="Ignore" label="Ignore the selected suggestions: add them to {arr}'s import list exclusions" onclick={() => actPicked('ignore')} />
          <button type="button" class="link small" onclick={() => picker.clear()}>Clear selection</button>
        {/if}
      </div>
    {/if}
    <div class="table-wrap">
      <table class="small disc">
        <thead><tr><th class="tick"><input type="checkbox" checked={pageKeys.every((k) => picker.ids.has(k))} disabled={!!batch.progress}
          onclick={() => (picker.ids = pickPage(picker.ids, pageKeys))} aria-label="Select every suggestion on this page" /></th><th>{kind === 'show' ? 'Show' : 'Movie'}</th>{#if kind === 'movie'}<th class="rating">Age rating</th>{/if}<th>Genres</th><th></th></tr></thead>
        <tbody>
          {#each pageItems as m (m.tmdb_id)}
            <tr aria-busy={m.tmdb_id in working}>
              <td class="tick"><input type="checkbox" checked={picker.ids.has(m.tmdb_id)} disabled={!!batch.progress} onclick={(e) => picker.pick(pageKeys, m.tmdb_id, e.shiftKey)} aria-label={`Select ${name(m)}`} /></td>
              <td class="name">
                <div class="movie">
                  {#if m.poster}<img src={m.poster} alt="" loading="lazy" />{:else}<span class="noposter"></span>{/if}
                  <div>
                    <a href={m.link} target="_blank" rel="noopener noreferrer" title="Open on TMDB">{name(m)}</a>
                    {#if m.recommended}<span class="badge muted">Recommended</span>{/if}
                    {#if m.trending}<span class="badge muted">Trending</span>{/if}
                    {#if m.popular}<span class="badge muted">Popular</span>{/if}
                    {#if m.similar_to?.length}<p class="muted because">Similar to {m.similar_to.slice(0, 3).join(', ')}</p>{/if}
                    {#if m.overview}<p class="overview muted" title={m.overview}>{m.overview}</p>{/if}
                  </div>
                </div>
              </td>
              {#if kind === 'movie'}<td class="muted rating" class:unrated={!m.certification}>{m.certification ?? '—'}</td>{/if}
              <td class="muted">{m.genres?.slice(0, 3).join(', ') || '—'}</td>
              <td class="row-action">
                {#if working[m.tmdb_id]}<span class="spinner" role="status" aria-label={`${working[m.tmdb_id]} ${name(m)}`}></span>{/if}
                <IconButton icon={icons.download} text="Download" disabled={!profile || !!batch.progress || m.tmdb_id in working}
                  label={`Add ${name(m)} to ${arr} with the ${profiles.find((p) => p.id === profile)?.name ?? ''} profile${kind === 'show' ? `: ${episodeChoices.find(([v]) => v === episodes)![1].toLowerCase()}` : ' and search for it'}`}
                  onclick={() => act(m, 'add')} />
                <IconButton icon={icons.ignore} tone="danger" text="Ignore" disabled={!!batch.progress || m.tmdb_id in working}
                  label={`Ignore ${name(m)}: add it to ${arr}'s import list exclusions`} onclick={() => act(m, 'ignore')} />
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
  <Pager bind:page {pages}>
    <span class="spacer"></span>
    <ListSize total={shown.length} onchange={() => (page = 1)} />
    <span class="muted" role="status">{search.trim() || from ? `${formatCount(shown.length)} of ${plural(movies.length)}` : plural(movies.length)}</span>
  </Pager>
{/if}

<style>
  .opts { display: flex; flex-wrap: wrap; gap: 0.5rem 0.75rem; align-items: end; margin-bottom: 0.5rem; }
  .opts label { display: flex; flex-direction: column; gap: 0.15rem; }
  .opts input { flex: 1; min-width: 10rem; padding-block: 0.2rem; }
  .disc td { padding-block: 0.15rem; }
  .disc .badge { margin-left: 0.35rem; }
  .tick { width: 1%; }
  .tick input { margin: 0; }
  .because { margin: 0.1rem 0 0; }
  .movie { display: flex; gap: 0.6rem; align-items: flex-start; }
  .movie img, .noposter { flex: none; width: 46px; aspect-ratio: 2 / 3; border-radius: 3px; background: var(--border); object-fit: cover; }
  .overview { margin: 0.15rem 0 0; display: -webkit-box; -webkit-line-clamp: 2; line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
  .rating { white-space: nowrap; }
  .row-action { width: 1%; text-align: right; white-space: nowrap; }
  .row-action .spinner { vertical-align: middle; margin-right: 0.35rem; }
  /* MOB-05: on narrow screens the actions go on their own line */
  @media (max-width: 600px) {
    .disc thead { display: none; }
    .disc tr { display: flex; flex-wrap: wrap; align-items: baseline; column-gap: 0.75rem; border-bottom: 1px solid var(--border); }
    .disc td { border: none; }
    .disc .tick { width: auto; align-self: flex-start; }
    .disc .name { flex: 1 1 calc(100% - 4.5rem); min-width: 0; }
    .disc .unrated { display: none; }
    .disc .row-action { flex-basis: 100%; text-align: left; padding-bottom: 0.4rem; }
  }
</style>
