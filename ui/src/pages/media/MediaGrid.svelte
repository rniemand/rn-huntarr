<script module lang="ts">
  import type { Filter, MediaTitles } from '../../lib/media';

  // Kept while the app is open: the filters, and the titles, so going between the pages and Back doesn't start from nothing.
  const filters: Record<string, Filter> = {};
  let last: MediaTitles | null = null;
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { message } from '../../lib/api';
  import { ago, Cached } from '../../lib/cache.svelte';
  import * as icons from '../../lib/icons';
  import { keep, sorted, sorts } from '../../lib/media';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaTiles from '../../components/media/MediaTiles.svelte';
  import Scrubber from '../../components/Scrubber.svelte';

  // MEDIA-09: every movie or show that can be played, as posters.
  let { kind }: { kind: 'movie' | 'show' } = $props(); // the page is built again for each
  const noun = $derived(kind === 'movie' ? 'movies' : 'shows');

  let data = $state.raw<MediaTitles | null>(last);
  let error = $state('');
  const load = new Cached<MediaTitles>(() => '/api/media/titles', (d) => (data = last = d));
  const failed = (e: unknown) => (data ? toast(message(e), false) : (error = message(e)));
  $effect(() => {
    load.load().catch(failed);
  });

  const saved = untrack(() => filters[kind]);
  let genre = $state(saved?.genre ?? '');
  let unwatched = $state(saved?.unwatched ?? false);
  $effect(() => {
    filters[kind] = { genre, unwatched };
  });
  const sortKey = untrack(() => `rn-huntarr.media-${kind}.sort`);
  const savedSort = localStorage.getItem(sortKey) ?? '';
  let sort = $state(savedSort in sorts ? savedSort : '');
  $effect(() => localStorage.setItem(sortKey, sort));

  const all = $derived((data?.titles ?? []).filter((t) => t.kind === kind));
  const genres = $derived([...new Set(all.flatMap((t) => t.genres))].sort());
  const shown = $derived(sorted(all.filter((t) => keep(t, { genre, unwatched })), sort));
  let items = $state<HTMLElement>();
</script>

<MediaHeader {data}>
  <div class="page-head">
    <!-- beside the heading, which is also the browser tab's title -->
    <div class="title"><h1>{kind === 'movie' ? 'Movies' : 'Shows'}</h1>{#if data}<span class="muted">{shown.length}</span>{/if}</div>
    <div class="tools">
      {#if all.length}
        <select aria-label="Genre" bind:value={genre}>
          <option value="">All genres</option>
          {#each genres as g (g)}<option value={g}>{g}</option>{/each}
          {#if genre && !genres.includes(genre)}<option value={genre}>{genre}</option>{/if}
        </select>
        <select aria-label={`Sort ${noun}`} bind:value={sort}>
          <option value="">A–Z</option>
          {#each Object.entries(sorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
        </select>
        <label class="check small"><input type="checkbox" bind:checked={unwatched} /> Unwatched</label>
      {/if}
      <IconButton icon={icons.refresh} label="Reload from Sonarr and Radarr" busy={load.reloading} onclick={() => load.load(true).catch(failed)} />
    </div>
  </div>
  {#each data?.unreachable ?? [] as u (u.name)}
    <p class="warning small" role="status">{u.name} is unreachable, so {u.age === null ? "its titles aren't here" : `its titles are from ${ago(u.age)} ago`}. {u.error}</p>
  {/each}

  {#if error}
    <LoadError text={error} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !all.length}
    {#if !data.unreachable.length}<p class="muted">No {noun} to play yet. They show here once {kind === 'movie' ? 'Radarr' : 'Sonarr'} has downloaded one.</p>{/if}
  {:else if !shown.length}
    <p class="muted">No {noun} match. <button type="button" class="link" onclick={() => { genre = ''; unwatched = false; }}>Clear the filters</button></p>
  {:else}
    <Scrubber names={sort ? [] : shown.map((t) => t.title)} {items} label={`Jump to ${noun} by letter`}>
      <MediaTiles titles={shown} bind:items />
    </Scrubber>
  {/if}
</MediaHeader>

<style>
  .title { display: flex; align-items: baseline; gap: 0.5rem; }
</style>
