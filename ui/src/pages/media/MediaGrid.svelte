<script module lang="ts">
  import type { Filter } from '../../lib/media';

  // Kept while the app is open.
  const filters: Record<string, Filter> = {};
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { isLength, keep, lengths, pictures, readFilter, seens, sorted, sorts, writeFilter } from '../../lib/media';
  import { Picker } from '../../lib/pick.svelte';
  import { filesOf, loadShowCodecs, titles } from '../../lib/titles.svelte';
  import { navigate } from '../../lib/router.svelte';
  import { toast } from '../../lib/toast.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaBulk from '../../components/media/MediaBulk.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaTiles from '../../components/media/MediaTiles.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import Scrubber from '../../components/Scrubber.svelte';
  import Count from '../../components/Count.svelte';

  // MEDIA-09: every movie or show that can be played, as posters. MEDIA-14: or both, on My List.
  let { kind }: { kind: 'movie' | 'show' | 'list' } = $props(); // the page is built again for each
  const noun = $derived({ movie: 'movies', show: 'shows', list: 'titles' }[kind]);
  const heading = $derived({ movie: 'Movies', show: 'Shows', list: 'My List' }[kind]);

  const data = $derived(titles.data);
  let error = $state('');
  const failed = (e: unknown) => (data ? toast(message(e), false) : (error = message(e)));
  $effect(() => {
    titles.read.load().catch(failed);
  });

  // MEDIA-19: after the titles, and again when they change: a new episode may be another codec
  $effect(() => {
    if (data && kind !== 'movie') loadShowCodecs().catch(() => {}); // the posters just go without
  });

  // MEDIA-29: in the address too, so a reload, Back and a link keep them
  const saved = untrack(() => readFilter(new URLSearchParams(location.search)) ?? filters[kind]);
  let genre = $state(saved?.genre ?? '');
  let seen = $state(saved?.seen ?? '');
  let picture = $state(saved?.picture ?? ''); // MEDIA-21
  let codec = $state(saved?.codec ?? '');
  let length = $state(saved?.length ?? ''); // MEDIA-45
  $effect(() => {
    filters[kind] = { genre, seen, picture, codec, length };
    const url = new URL(location.href);
    writeFilter(url.searchParams, filters[kind]);
    if (url.href !== location.href) history.replaceState(history.state, '', url);
  });
  const sortKey = untrack(() => `rn-huntarr.media-${kind}.sort`);
  const savedSort = localStorage.getItem(sortKey) ?? '';
  let sort = $state(savedSort in sorts ? savedSort : '');
  $effect(() => localStorage.setItem(sortKey, sort));

  const all = $derived((data?.titles ?? []).filter((t) => (kind === 'list' ? t.listed : t.kind === kind)));
  const genres = $derived([...new Set(all.flatMap((t) => t.genres))].sort());
  // MEDIA-21: only what some title has, so nothing until the shows' files are known
  const uhds = $derived(pictures.filter((p) => all.some((t) => filesOf(t)?.uhd?.includes(p))));
  const codecs = $derived([...new Set(all.flatMap((t) => filesOf(t)?.codecs ?? []))].sort());
  const long = $derived(Object.keys(lengths).filter((l) => l === length || all.some((t) => isLength(t, l))));
  const kept = $derived(all.filter((t) => keep(t, { genre, seen, picture, codec, length }, filesOf(t))));
  const shown = $derived(kind === 'list' && !sort ? [...kept].sort((a, b) => Date.parse(b.listed ?? '') - Date.parse(a.listed ?? '')) : sorted(kept, sort));
  const lettered = $derived(kind === 'list' ? sort === 'title' : !sort);
  // MEDIA-28
  function surprise() {
    const t = shown[Math.floor(Math.random() * shown.length)];
    navigate(`/media/${t.kind}/${t.instance_id}/${t.id}`);
  }
  const picker = new Picker<string>(); // MEDIA-30
  let items = $state<HTMLElement>();
</script>

{#snippet choose(label: string, any: string, options: string[], value: string, set: (v: string) => void)}
  <select aria-label={label} disabled={!options.length && !value} bind:value={() => value, set}>
    <option value="">{any}</option>
    {#each options as o (o)}<option value={o}>{o}</option>{/each}
    {#if value && !options.includes(value)}<option {value}>{value}</option>{/if}
  </select>
{/snippet}

<MediaHeader>
  <div class="page-head">
    <!-- beside the heading, which is also the browser tab's title -->
    <div class="title"><h1>{heading}</h1>{#if data}<span class="muted"><Count n={shown.length} /></span>{/if}</div>
    <div class="tools">
      {#if all.length}
        {@render choose('Genre', 'All genres', genres, genre, (v) => (genre = v))}
        {@render choose('Picture', 'Any picture', uhds, picture, (v) => (picture = v))}
        {@render choose('Codec', 'All codecs', codecs, codec, (v) => (codec = v))}
        <select aria-label={`Sort ${noun}`} bind:value={sort}>
          <option value="">{kind === 'list' ? 'Newest on the list' : 'A–Z'}</option>
          {#each Object.entries(sorts).filter(([k]) => kind === 'list' || k !== 'title') as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
        </select>
        <select aria-label={kind === 'movie' ? 'Length' : 'Length, of a show an episode\'s'} disabled={!long.length} bind:value={length}>
          <option value="">Any length</option>
          {#each long as l (l)}<option value={l}>{lengths[l][0]}</option>{/each}
        </select>
        <select aria-label="Watched or not" bind:value={seen}>
          <option value="">Watched or not</option>
          {#each Object.entries(seens) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
        </select>
        <IconButton labelled icon={icons.dice} text="Surprise me" label={`Surprise me: open one of these ${noun} at random`} disabled={!shown.length} onclick={surprise} />
        <button type="button" aria-pressed={picker.on} onclick={() => picker.toggle()}>{picker.on ? 'Done' : 'Select'}</button>
      {/if}
      <IconButton icon={icons.refresh} label="Reload from Sonarr and Radarr" busy={titles.read.reloading} onclick={() => titles.read.load(true).catch(failed)} />
    </div>
  </div>
  <MediaUnreachable list={data?.unreachable} />

  {#if error}
    <LoadError text={error} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !all.length && kind === 'list'}
    <p class="muted">Nothing here yet. Press My List on a movie's or show's page to keep it here for later.</p>
  {:else if !all.length}
    {#if !data.unreachable.length}<p class="muted">No {noun} to play yet. They show here once {kind === 'movie' ? 'Radarr' : 'Sonarr'} has downloaded one.</p>{/if}
  {:else if !shown.length}
    <p class="muted">No {noun} match. <button type="button" class="link" onclick={() => { genre = picture = codec = seen = length = ''; }}>Clear the filters</button></p>
  {:else}
    <MediaBulk {picker} {shown} />
    <Scrubber names={lettered ? shown.map((t) => t.title) : []} {items} label={`Jump to ${noun} by letter`}>
      <MediaTiles titles={shown} kinds={kind === 'list'} bind:items {picker} />
    </Scrubber>
  {/if}
</MediaHeader>

<style>
  .title { display: flex; align-items: baseline; gap: 0.5rem; }
</style>
