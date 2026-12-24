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
  import { formatCount } from '../lib/count';
  import LoadError from './LoadError.svelte';

  // LDISC-01/02/03: the Discover tab of the Lidarr card: ListenBrainz's artists similar to the ones last added to Lidarr; add
  // one with the chosen quality profile, or ignore it (a Lidarr import list exclusion).
  let { instance }: { instance: InstanceStatus } = $props();

  interface Artist { mbid: string; name: string; comment: string | null; score: number; similar_to: string[]; link: string }
  interface Profile { id: number; name: string }

  const id = untrack(() => instance.instance_id);
  let artists = $state<Artist[] | null>(null);
  let profiles = $state<Profile[]>([]);
  let folders = $state<string[]>([]);
  let error = $state('');
  // The chosen profile and folder, kept in this browser per instance; one Lidarr no longer has falls back to its first.
  const prefKey = `rn-huntarr.home.discover.${id}`;
  const saved = (() => { try { return JSON.parse(localStorage.getItem(prefKey) ?? 'null') ?? {}; } catch { return {}; } })();
  let profile = $state<number>(Number(saved.profile) || 0);
  let folder = $state<string>(typeof saved.folder === 'string' ? saved.folder : '');
  $effect(() => localStorage.setItem(prefKey, JSON.stringify({ profile, folder })));

  const load = () => getLatest<{ artists: Artist[]; profiles: Profile[]; root_folders: string[] }>(`/api/instances/${id}/artist-discover`)
    .then((d) => {
      error = '';
      [artists, profiles, folders] = [d.artists, d.profiles, d.root_folders];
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
  const shown = $derived.by(() => {
    const q = search.trim().toLowerCase();
    return (artists ?? []).filter((a) => !q || a.name.toLowerCase().includes(q) || a.similar_to.some((s) => s.toLowerCase().includes(q)));
  });
  const pages = $derived(Math.max(1, Math.ceil(shown.length / listSize.n)));
  const current = $derived(Math.min(page, pages));
  const pageItems = $derived(shown.slice((current - 1) * listSize.n, current * listSize.n));

  let working = $state<Record<string, string>>({});

  // DISC-06: back where it was in the list
  async function unignore(a: Artist, at: number) {
    try {
      await api('DELETE', `/api/instances/${id}/artist-discover/${a.mbid}/ignore`);
      if (!artists?.some((x) => x.mbid === a.mbid)) artists?.splice(at, 0, a);
    } catch (e) {
      toast(message(e), false);
    }
  }

  // DISC-07: several at once; what fails stays ticked, and only what the search leaves counts.
  const picker = new Picker<string>();
  const batch = new BatchSearch();
  onDestroy(batch.stop);
  const picked = $derived(shown.filter((x) => picker.ids.has(x.mbid)));
  const pageKeys = $derived(pageItems.map((x) => x.mbid));
  let doing = $state('');
  async function actPicked(what: 'add' | 'ignore') {
    doing = what === 'add' ? 'Adding' : 'Ignoring';
    const body = what === 'add' ? { quality_profile_id: profile, root_folder: folder || null } : undefined;
    const at = new Map(artists?.map((x, i) => [x.mbid, i]));
    await batch.run(picked, async (x) => {
      await post(`/api/instances/${id}/artist-discover/${x.mbid}/${what}`, body);
      artists = artists?.filter((o) => o.mbid !== x.mbid) ?? null;
      picker.ids = new Set([...picker.ids].filter((k) => k !== x.mbid));
    }, plural, what === 'add' ? 'added' : 'ignored',
      what === 'ignore' ? async (rows) => { for (const x of rows.sort((a, b) => at.get(a.mbid)! - at.get(b.mbid)!)) await unignore(x, at.get(x.mbid)!); } : undefined);
  }

  async function act(a: Artist, what: 'add' | 'ignore') {
    working[a.mbid] = what === 'add' ? 'Adding…' : 'Ignoring…';
    try {
      await post(`/api/instances/${id}/artist-discover/${a.mbid}/${what}`,
        what === 'add' ? { quality_profile_id: profile, root_folder: folder || null } : undefined);
      const at = artists?.findIndex((x) => x.mbid === a.mbid) ?? 0;
      artists = artists?.filter((x) => x.mbid !== a.mbid) ?? null;
      toast(what === 'add'
        ? `Added ${a.name} as ${profiles.find((p) => p.id === profile)?.name}; Lidarr is searching for the albums.`
        : `Ignored ${a.name}: Lidarr won't suggest it again.`, true, what === 'ignore' ? { label: 'Undo', run: () => unignore(a, at) } : undefined);
    } catch (e) {
      toast(message(e), false);
    } finally {
      delete working[a.mbid];
    }
  }

  let noImage = $state<Record<string, true>>({}); // LDISC-04: Lidarr knows no picture, or it didn't load

  const plural = (n: number) => `${formatCount(n)} ${n === 1 ? 'artist' : 'artists'}`;
  const because = (a: Artist) => `Similar to ${a.similar_to.slice(0, 3).join(', ')}${a.similar_to.length > 3 ? ` and ${formatCount(a.similar_to.length - 3)} more` : ''}`;
</script>

{#if error}
  <LoadError small text={error} retry={load} />
{:else if !artists}
  <div class="skeleton small" role="status" aria-label="Loading"></div>
{:else if artists.length === 0}
  <p class="muted small">No suggestions: ListenBrainz found nothing like your latest artists that isn't in Lidarr or ignored already.</p>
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
    <p class="muted small">No suggestion matches this search. <button type="button" class="link" onclick={() => (search = '')}>Clear the search</button></p>
  {:else}
    {#if picked.length || batch.progress}
      <div class="bulk" role="toolbar" aria-label="Selected suggestions">
        {#if batch.progress}
          <span class="spinner" aria-hidden="true"></span>
          <strong class="small" role="status">{doing} <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
          <button type="button" class="link small" onclick={batch.stop}>Stop after this one</button>
        {:else}
          <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
          <IconButton labelled icon={icons.download} text="Download" disabled={!profile} label={`Add the selected suggestions to Lidarr with the ${profiles.find((p) => p.id === profile)?.name ?? ''} profile`} onclick={() => actPicked('add')} />
          <IconButton labelled icon={icons.ignore} tone="danger" text="Ignore" label="Ignore the selected suggestions: add them to Lidarr's import list exclusions" onclick={() => actPicked('ignore')} />
          <button type="button" class="link small" onclick={() => picker.clear()}>Clear selection</button>
        {/if}
      </div>
    {/if}
    <div class="table-wrap">
      <table class="small disc">
        <thead><tr><th class="tick"><input type="checkbox" checked={pageKeys.every((k) => picker.ids.has(k))} disabled={!!batch.progress}
          onclick={() => (picker.ids = pickPage(picker.ids, pageKeys))} aria-label="Select every suggestion on this page" /></th><th>Artist</th><th></th></tr></thead>
        <tbody>
          {#each pageItems as a (a.mbid)}
            <tr aria-busy={a.mbid in working}>
              <td class="tick"><input type="checkbox" checked={picker.ids.has(a.mbid)} disabled={!!batch.progress} onclick={(e) => picker.pick(pageKeys, a.mbid, e.shiftKey)} aria-label={`Select ${a.name}`} /></td>
              <td class="name">
                <div class="artist">
                  {#if noImage[a.mbid]}<span class="noimage"></span>
                  {:else}<img src={`/api/instances/${id}/artist-discover/${a.mbid}/image`} alt="" loading="lazy" onerror={() => (noImage[a.mbid] = true)} />{/if}
                  <div>
                    <a href={a.link} target="_blank" rel="noopener noreferrer" title="Open on MusicBrainz">{a.name}</a>
                    {#if a.comment}<span class="muted"> · {a.comment}</span>{/if}
                    <p class="muted because">{because(a)}</p>
                  </div>
                </div>
              </td>
              <td class="row-action">
                {#if working[a.mbid]}<span class="spinner" role="status" aria-label={`${working[a.mbid]} ${a.name}`}></span>{/if}
                <IconButton icon={icons.download} text="Download" disabled={!profile || !!batch.progress || a.mbid in working}
                  label={`Add ${a.name} to Lidarr with the ${profiles.find((p) => p.id === profile)?.name ?? ''} profile and search for the albums`}
                  onclick={() => act(a, 'add')} />
                <IconButton icon={icons.ignore} tone="danger" text="Ignore" disabled={!!batch.progress || a.mbid in working}
                  label={`Ignore ${a.name}: add it to Lidarr's import list exclusions`} onclick={() => act(a, 'ignore')} />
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
    <span class="muted" role="status">{search.trim() ? `${formatCount(shown.length)} of ${plural(artists.length)}` : plural(artists.length)}</span>
  </Pager>
{/if}

<style>
  .opts { display: flex; flex-wrap: wrap; gap: 0.5rem 0.75rem; align-items: end; margin-bottom: 0.5rem; }
  .opts label { display: flex; flex-direction: column; gap: 0.15rem; }
  .opts input { flex: 1; min-width: 10rem; padding-block: 0.2rem; }
  .disc td { padding-block: 0.15rem; }
  .artist { display: flex; gap: 0.6rem; align-items: center; }
  .artist img, .noimage { flex: none; width: 46px; aspect-ratio: 1; border-radius: 3px; background: var(--border); object-fit: cover; }
  .tick { width: 1%; }
  .tick input { margin: 0; }
  .because { margin: 0.1rem 0 0; }
  .row-action { width: 1%; text-align: right; white-space: nowrap; }
  .row-action .spinner { vertical-align: middle; margin-right: 0.35rem; }
  /* MOB-05: on narrow screens the actions go on their own line */
  @media (max-width: 600px) {
    .disc thead { display: none; }
    .disc tr { display: flex; flex-wrap: wrap; align-items: baseline; column-gap: 0.75rem; border-bottom: 1px solid var(--border); }
    .disc td { border: none; }
    .disc .tick { width: auto; align-self: flex-start; }
    .disc .name { flex: 1; }
    .disc .row-action { flex-basis: 100%; text-align: left; padding-bottom: 0.4rem; }
  }
</style>
