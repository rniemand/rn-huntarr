<script lang="ts">
  import { untrack } from 'svelte';
  import { get, post, message } from '../lib/api';
  import type { InstanceStatus } from '../lib/settings';
  import IconButton from './IconButton.svelte';
  import * as icons from '../lib/icons';

  // DISC-01/02/03: the Discover tab of the Radarr card: Radarr's suggestions (import lists, recommendations, trending,
  // popular) not yet in Radarr; add one with the chosen quality profile, or ignore it (a Radarr import list exclusion).
  let { instance }: { instance: InstanceStatus } = $props();

  interface Movie { tmdb_id: number; title: string; year: number; overview: string | null; genres: string[] | null;
    recommended: boolean; trending: boolean; popular: boolean; link: string; poster: string | null }
  interface Profile { id: number; name: string }
  const PAGE_SIZE = 10;

  const id = untrack(() => instance.instance_id);
  let movies = $state<Movie[] | null>(null);
  let profiles = $state<Profile[]>([]);
  let folders = $state<string[]>([]);
  let error = $state('');
  // The chosen profile and folder, kept in this browser per instance; one Radarr no longer has falls back to its first.
  const prefKey = `rn-huntarr.home.discover.${id}`;
  const saved = (() => { try { return JSON.parse(localStorage.getItem(prefKey) ?? 'null') ?? {}; } catch { return {}; } })();
  let profile = $state<number>(Number(saved.profile) || 0);
  let folder = $state<string>(typeof saved.folder === 'string' ? saved.folder : '');
  $effect(() => localStorage.setItem(prefKey, JSON.stringify({ profile, folder })));

  get<{ movies: Movie[]; profiles: Profile[]; root_folders: string[] }>(`/api/instances/${id}/discover`)
    .then((d) => {
      [movies, profiles, folders] = [d.movies, d.profiles, d.root_folders];
      if (!profiles.some((p) => p.id === profile)) profile = profiles[0]?.id ?? 0;
      if (!folders.includes(folder)) folder = folders[0] ?? '';
    })
    .catch((e) => (error = message(e)));

  let search = $state('');
  let page = $state(1);
  const shown = $derived.by(() => {
    const q = search.trim().toLowerCase();
    return (movies ?? []).filter((m) => !q || m.title.toLowerCase().includes(q) || m.genres?.some((g) => g.toLowerCase().includes(q)));
  });
  const pages = $derived(Math.max(1, Math.ceil(shown.length / PAGE_SIZE)));
  const current = $derived(Math.min(page, pages));
  const pageItems = $derived(shown.slice((current - 1) * PAGE_SIZE, current * PAGE_SIZE));

  let note = $state<{ ok: boolean; text: string } | null>(null);
  let working = $state<Record<number, string>>({});
  const name = (m: Movie) => `${m.title} (${m.year})`;

  async function act(m: Movie, what: 'add' | 'ignore') {
    working[m.tmdb_id] = what === 'add' ? 'Adding…' : 'Ignoring…';
    try {
      await post(`/api/instances/${id}/discover/${m.tmdb_id}/${what}`,
        what === 'add' ? { quality_profile_id: profile, root_folder: folder || null } : undefined);
      movies = movies?.filter((x) => x.tmdb_id !== m.tmdb_id) ?? null;
      note = { ok: true, text: what === 'add'
        ? `Added ${name(m)} as ${profiles.find((p) => p.id === profile)?.name}; Radarr is searching for it.`
        : `Ignored ${name(m)}: Radarr won't suggest it again.` };
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      delete working[m.tmdb_id];
    }
  }

  const plural = (n: number) => `${n.toLocaleString()} ${n === 1 ? 'movie' : 'movies'}`;
</script>

{#if error}
  <p class="error small">{error}</p>
{:else if !movies}
  <p class="muted small">Loading…</p>
{:else if movies.length === 0}
  <p class="muted small">No suggestions: Radarr's Discover list has nothing that isn't in Radarr or ignored already.</p>
{:else}
  <div class="opts small">
    <label>Quality profile
      <select bind:value={profile} disabled={!profiles.length}>
        {#each profiles as p (p.id)}<option value={p.id}>{p.name}</option>{/each}
      </select>
    </label>
    {#if folders.length > 1}
      <label>Root folder
        <select bind:value={folder}>
          {#each folders as f (f)}<option value={f}>{f}</option>{/each}
        </select>
      </label>
    {/if}
    <input type="search" bind:value={search} oninput={() => (page = 1)} placeholder="Search" aria-label="Search suggestions" />
  </div>
  {#if shown.length === 0}
    <p class="muted small">No suggestion matches this search.</p>
  {:else}
    <div class="table-wrap">
      <table class="small disc">
        <thead><tr><th>Movie</th><th>Genres</th><th></th></tr></thead>
        <tbody>
          {#each pageItems as m (m.tmdb_id)}
            <tr aria-busy={m.tmdb_id in working}>
              <td class="name">
                <div class="movie">
                  {#if m.poster}<img src={m.poster} alt="" loading="lazy" />{:else}<span class="noposter"></span>{/if}
                  <div>
                    <a href={m.link} target="_blank" rel="noopener noreferrer" title="Open on TMDB">{name(m)}</a>
                    {#if m.recommended}<span class="badge muted">Recommended</span>{/if}
                    {#if m.trending}<span class="badge muted">Trending</span>{/if}
                    {#if m.popular}<span class="badge muted">Popular</span>{/if}
                    {#if m.overview}<p class="overview muted" title={m.overview}>{m.overview}</p>{/if}
                  </div>
                </div>
              </td>
              <td class="muted">{m.genres?.slice(0, 3).join(', ') || '—'}</td>
              <td class="row-action">
                {#if working[m.tmdb_id]}<span class="spinner" role="status" aria-label={`${working[m.tmdb_id]} ${name(m)}`}></span>{/if}
                <IconButton icon={icons.download} text="Download" disabled={!profile || m.tmdb_id in working}
                  label={`Add ${name(m)} to Radarr with the ${profiles.find((p) => p.id === profile)?.name ?? ''} profile and search for it`}
                  onclick={() => act(m, 'add')} />
                <IconButton icon={icons.ignore} tone="danger" text="Ignore" disabled={m.tmdb_id in working}
                  label={`Ignore ${name(m)}: add it to Radarr's import list exclusions`} onclick={() => act(m, 'ignore')} />
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
  <div class="pager small">
    <IconButton icon={icons.previous} label="Previous page" onclick={() => (page = current - 1)} disabled={current <= 1} />
    <span class="muted">Page {current} of {pages}</span>
    <IconButton icon={icons.next} label="Next page" onclick={() => (page = current + 1)} disabled={current >= pages} />
    <span class="spacer"></span>
    <span class="muted" role="status">{search.trim() ? `${shown.length.toLocaleString()} of ${plural(movies.length)}` : plural(movies.length)}</span>
  </div>
{/if}
{#if note}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}

<style>
  .opts { display: flex; flex-wrap: wrap; gap: 0.5rem 0.75rem; align-items: end; margin-bottom: 0.5rem; }
  .opts label { display: flex; flex-direction: column; gap: 0.15rem; }
  .opts input { flex: 1; min-width: 10rem; padding-block: 0.2rem; }
  .disc td { padding-block: 0.15rem; }
  .disc .badge { margin-left: 0.35rem; }
  .movie { display: flex; gap: 0.6rem; align-items: flex-start; }
  .movie img, .noposter { flex: none; width: 46px; aspect-ratio: 2 / 3; border-radius: 3px; background: var(--border); object-fit: cover; }
  .overview { margin: 0.15rem 0 0; display: -webkit-box; -webkit-line-clamp: 2; line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
  .row-action { width: 1%; text-align: right; white-space: nowrap; }
  .row-action .spinner { vertical-align: middle; margin-right: 0.35rem; }
  /* MOB-05: on narrow screens the actions go on their own line */
  @media (max-width: 600px) {
    .disc thead { display: none; }
    .disc tr { display: flex; flex-wrap: wrap; align-items: baseline; column-gap: 0.75rem; border-bottom: 1px solid var(--border); }
    .disc td { border: none; }
    .disc .name { flex: 1; }
    .disc .row-action { flex-basis: 100%; text-align: left; padding-bottom: 0.4rem; }
  }
  .pager { display: flex; align-items: center; gap: 0.6rem; margin-top: 0.6rem; }
  .spacer { flex: 1; }
</style>
