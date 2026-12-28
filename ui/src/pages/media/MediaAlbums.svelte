<script module lang="ts">
  import type { AlbumRow } from '../../lib/media';
  const kept = { genre: '' }; // while the app is open
  const time = (at: string | null) => (at ? Date.parse(at) : 0);
  const sorts: Record<string, [string, ((a: AlbumRow) => number) | undefined]> = {
    artist: ['By artist', undefined], added: ['Recently added', (a) => time(a.added)], released: ['Newest first', (a) => time(a.released)], plays: ['Most played', (a) => a.plays],
  };
</script>

<script lang="ts">
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { gallerySortKey, savedGallerySort, sortGallery } from '../../lib/library';
  import { allAlbums } from '../../lib/titles.svelte';
  import { byTitle } from '../../lib/titleSort';
  import { toast } from '../../lib/toast.svelte';
  import Count from '../../components/Count.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import PosterTile from '../../components/PosterTile.svelte';
  import Scrubber from '../../components/Scrubber.svelte';

  // MEDIA-102: every album with something downloaded.
  const data = $derived(allAlbums.data);
  let error = $state('');
  const failed = (e: unknown) => (data ? toast(message(e), false) : (error = message(e)));
  $effect(() => void allAlbums.read.load().catch(failed));

  // both in the address too: the rows of the Music page link to a sort
  const asked = new URLSearchParams(location.search);
  let sort = $state(asked.get('sort')! in sorts ? asked.get('sort')! : savedGallerySort('media-albums', sorts));
  let genre = $state(asked.get('genre') ?? kept.genre);
  $effect(() => {
    kept.genre = genre;
    localStorage.setItem(gallerySortKey('media-albums'), sort);
    const url = new URL(location.href);
    for (const [k, v] of [['genre', genre], ['sort', sort]]) if (v) url.searchParams.set(k, v); else url.searchParams.delete(k);
    if (url.href !== location.href) history.replaceState(history.state, '', url);
  });
  const genres = $derived([...new Set([...(data?.albums ?? []).flatMap((a) => a.genres), ...(genre ? [genre] : [])])].sort());
  const all = $derived.by(() => {
    const some = (data?.albums ?? []).filter((a) => !genre || a.genres.includes(genre)).sort((a, b) => byTitle(a.title, b.title));
    return sort === 'artist' ? some.sort((a, b) => byTitle(a.artist, b.artist) || time(a.released) - time(b.released)) : sortGallery(some, sorts[sort]?.[1], (a) => a.title);
  });
  let items = $state<HTMLElement>();
</script>

<MediaHeader>
  <div class="page-head">
    <div class="title"><h1>Albums</h1>{#if data}<span class="muted" role="status"><Count n={all.length} /></span>{/if}</div>
    <div class="tools">
      {#if data?.albums.length}
        {#if genres.length}
          <select aria-label="Genre" bind:value={genre}>
            <option value="">All genres</option>
            {#each genres as g (g)}<option value={g}>{g}</option>{/each}
          </select>
        {/if}
        <select aria-label="Sort albums" bind:value={sort}>
          <option value="">A–Z</option>
          {#each Object.entries(sorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
        </select>
      {/if}
      <IconButton icon={icons.refresh} label="Reload from Lidarr" busy={allAlbums.read.reloading} onclick={() => void allAlbums.read.load(true).catch(failed)} />
    </div>
  </div>
  <MediaUnreachable list={data?.unreachable} />
  {#if error}
    <LoadError text={error} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !data.albums.length}
    {#if !data.unreachable.length}<p class="muted">No albums to play yet. They show here once Lidarr has downloaded one.</p>{/if}
  {:else}
    {#if !all.length}<p class="muted">No album has this genre. <button type="button" class="link" onclick={() => (genre = '')}>Show all</button></p>{/if}
    <Scrubber names={!sort ? all.map((a) => a.title) : sort === 'artist' ? all.map((a) => a.artist) : []} {items} label={`Jump to albums by ${sort === 'artist' ? 'the artist\'s ' : ''}letter`}>
      <div class="gallery small-tiles" bind:this={items}>
        {#each all as a (`${a.instance_id}/${a.id}`)}
          <PosterTile square href={`/media/music/${a.instance_id}/${a.artist_id}/${a.id}`} src={a.cover} title={a.title} subtitle={a.artist} detail={[a.released?.slice(0, 4), a.instance_name].filter(Boolean).join(' · ')} />
        {/each}
      </div>
    </Scrubber>
  {/if}
</MediaHeader>

<style>
  .title { display: flex; align-items: baseline; gap: 0.5rem; }
  @media (max-width: 480px) { .gallery { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
