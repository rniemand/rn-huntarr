<script module lang="ts">
  interface Result { key: string; title: string; year: number | null; comment: string | null; overview: string | null; genres: string[];
    link: string; poster: string | null; path: string | null }
  interface Profile { id: number; name: string }
  // FIND-04: each instance's last search, kept while the app is open
  interface Kept { term: string; searched: string; results: Result[] | null; profiles: Profile[]; folders: string[]; profile: number; folder: string; added: Record<string, true> }
  const lookups: Record<string, Kept> = {};
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { get, post, message } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { afterAdding, episodeChoices, episodesFrom, type Episodes } from '../lib/episodes';
  import { urlParam, setUrlParam } from '../lib/url';
  import { appTitles, type AppName, type InstanceStatus } from '../lib/settings';
  import Count from './Count.svelte';
  import LoadError from './LoadError.svelte';

  // FIND-01/02: the Search tab of the Lidarr, Sonarr and Radarr cards: find an artist, show or movie by name with the *arr's own
  // lookup; open it if it is in the library, or add it with the chosen quality profile.
  let { instance, app }: { instance: InstanceStatus; app: AppName } = $props();
  const [kind, route, wanted] = untrack(() => ({
    sonarr: ['show', 'series-lookup', 'its episodes'], radarr: ['movie', 'discover', 'it'], lidarr: ['artist', 'artist-discover', 'the albums'],
  })[app]);
  const arr = untrack(() => appTitles[app]);

  const id = untrack(() => instance.instance_id);
  const param = untrack(() => `${app}-find`); // UI-52: global search opens this with the words in the address; taken out once read (UI-27)
  const was = urlParam(param) ? undefined : lookups[id];
  let term = $state(urlParam(param) ?? was?.term ?? '');
  let searched = $state(was?.searched ?? '');
  let results = $state<Result[] | null>(was?.results ?? null);
  let profiles = $state<Profile[]>(was?.profiles ?? []);
  let folders = $state<string[]>(was?.folders ?? []);
  let busy = $state(false);
  let error = $state('');
  // The same choice as on the Discover tab, kept in this browser per instance.
  const prefKey = `rn-huntarr.home.discover.${id}`;
  const saved = (() => { try { return JSON.parse(localStorage.getItem(prefKey) ?? 'null') ?? {}; } catch { return {}; } })();
  let profile = $state<number>(was?.profile ?? (Number(saved.profile) || 0));
  let folder = $state<string>(was?.folder ?? (typeof saved.folder === 'string' ? saved.folder : ''));
  let episodes = $state<Episodes>(episodesFrom(saved.episodes)); // SDISC-04

  let added = $state<Record<string, true>>(was?.added ?? {});
  const keep = () => (lookups[id] = { term, searched, results, profiles, folders, profile, folder, added });
  $effect(() => void keep());

  async function find(e?: SubmitEvent) {
    e?.preventDefault();
    const q = term.trim();
    if (!q || busy) return;
    [busy, error] = [true, ''];
    try {
      const d = await get<{ results: Result[]; profiles: Profile[]; root_folders: string[] }>(`/api/instances/${id}/lookup?term=${encodeURIComponent(q)}`);
      // LPROF-01: the profile chosen for searches comes first, until another is picked here
      if (!results && d.profiles.some((p) => p.id === instance.quality_profile_id)) profile = instance.quality_profile_id!;
      if (!d.profiles.some((p) => p.id === profile)) profile = d.profiles[0]?.id ?? 0;
      if (!d.root_folders.includes(folder)) folder = d.root_folders[0] ?? '';
      [results, profiles, folders, searched, added, noImage] = [d.results, d.profiles, d.root_folders, q, {}, {}];
      keep(); // also when another tab was opened meanwhile
    } catch (err) {
      error = message(err);
    } finally {
      busy = false;
    }
  }
  if (urlParam(param)) {
    setUrlParam(param, null);
    void find();
  }

  let working = $state<Record<string, true>>({});
  let noImage = $state<Record<string, true>>({});
  const name = (r: Result) => (r.year ? `${r.title} (${r.year})` : r.title);
  const profileName = $derived(profiles.find((p) => p.id === profile)?.name ?? '');

  async function add(r: Result) {
    working[r.key] = true;
    const [as, chosen] = [profileName, episodes];
    try {
      await post(`/api/instances/${id}/${route}/${r.key}/add`, { quality_profile_id: profile, root_folder: folder || null, ...(kind === 'show' && { monitor: chosen }) });
      added[r.key] = true;
      localStorage.setItem(prefKey, JSON.stringify({ profile, folder, episodes: chosen }));
      toast(`Added ${name(r)} as ${as}; ${kind === 'show' ? afterAdding(chosen) : `${arr} is searching for ${wanted}`}.`);
      // FIND-03: the *arr now knows its id, so the lookup gives its library page
      get<{ results: Result[] }>(`/api/instances/${id}/lookup?term=${encodeURIComponent(searched)}`)
        .then((d) => { r.path = d.results.find((x) => x.key === r.key)?.path ?? null; }).catch(() => {});
    } catch (e) {
      toast(message(e), false);
    } finally {
      delete working[r.key];
    }
  }
</script>

<form class="opts small" onsubmit={find}>
  <input type="search" bind:value={term} maxlength="200" placeholder={`Find ${kind === 'artist' ? 'an' : 'a'} ${kind} by name`} aria-label={`Find ${kind === 'artist' ? 'an' : 'a'} ${kind} by name`} />
  <button class="primary" disabled={busy || !term.trim()}>{busy ? 'Searching…' : 'Search'}</button>
</form>
{#if error}<LoadError small text={error} retry={() => find()} />{/if}

{#if results && results.length === 0}
  <p class="muted small" role="status">{arr} found no {kind} for “{searched}”.</p>
{:else if results}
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
    <span class="muted" role="status"><Count n={results.length} /> {results.length === 1 ? 'result' : 'results'} for “{searched}”</span>
  </div>
  <ul class="found small" aria-busy={busy}>
    {#each results as r (r.key)}
      <li>
        {#if r.poster && !noImage[r.key]}<img class:square={app === 'lidarr'} src={r.poster} alt="" loading="lazy" onerror={() => (noImage[r.key] = true)} />
        {:else}<span class="noimage" class:square={app === 'lidarr'}></span>{/if}
        <div class="about">
          <a href={r.link} target="_blank" rel="noopener noreferrer" title={`Open on ${{ sonarr: 'TheTVDB', radarr: 'TMDB', lidarr: 'MusicBrainz' }[app]}`}>{name(r)}</a>
          {#if r.comment}<span class="muted"> · {r.comment}</span>{/if}
          {#if r.genres.length}<p class="muted genres">{r.genres.slice(0, 3).join(', ')}</p>{/if}
          {#if r.overview}<p class="muted overview" title={r.overview}>{r.overview}</p>{/if}
        </div>
        <div class="act">
          {#if r.path}
            <a class="badge good" href={r.path} aria-label={`${added[r.key] ? 'Added' : 'In library'}: open ${name(r)}`}>{added[r.key] ? 'Added · Open' : 'In library'}</a>
          {:else if added[r.key]}
            <span class="badge good">Added</span>
          {:else}
            {#if working[r.key]}<span class="spinner" role="status" aria-label={`Adding ${name(r)}`}></span>{/if}
            <button type="button" disabled={!profile || r.key in working} title={`Add to ${arr} with the ${profileName} profile${kind === 'show' ? `: ${episodeChoices.find(([v]) => v === episodes)![1].toLowerCase()}` : ` and search for ${wanted}`}`}
              aria-label={`Add ${name(r)} to ${arr}`} onclick={() => add(r)}>Add</button>
          {/if}
        </div>
      </li>
    {/each}
  </ul>
{/if}

<style>
  .opts { display: flex; flex-flow: row wrap; gap: 0.5rem 0.75rem; align-items: end; margin-block: 0.5rem; }
  .opts label { display: flex; flex-direction: column; gap: 0.15rem; }
  .opts input { flex: 1; min-width: 10rem; }
  .found { list-style: none; margin: 0; padding: 0; }
  .found li { display: flex; gap: 0.6rem; align-items: center; padding-block: 0.4rem; border-top: 1px solid var(--border); }
  .found img, .noimage { flex: none; width: 46px; aspect-ratio: 2 / 3; border-radius: 3px; background: var(--border); object-fit: cover; }
  .found .square { aspect-ratio: 1; }
  .about { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  .about p { margin: 0.1rem 0 0; }
  .overview { display: -webkit-box; -webkit-line-clamp: 2; line-clamp: 2; -webkit-box-orient: vertical; overflow: hidden; }
  .act { flex: none; white-space: nowrap; }
  .act .spinner { vertical-align: middle; margin-right: 0.35rem; }
</style>
