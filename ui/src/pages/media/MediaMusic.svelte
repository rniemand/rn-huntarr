<script module lang="ts">
  const sorts: Record<string, [string, (a: { songs: number }) => number]> = { songs: ['Most songs', (a) => a.songs] };
</script>

<script lang="ts">
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { gallerySortKey, savedGallerySort, sortGallery } from '../../lib/library';
  import { songCount } from '../../lib/playlists.svelte';
  import { albums, artists } from '../../lib/titles.svelte';
  import { byTitle } from '../../lib/titleSort';
  import { toast } from '../../lib/toast.svelte';
  import type { AlbumCard } from '../../lib/media';
  import MediaRow from '../../components/media/MediaRow.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import MediaUnreachable from '../../components/media/MediaUnreachable.svelte';
  import PosterTile from '../../components/PosterTile.svelte';
  import Scrubber from '../../components/Scrubber.svelte';
  import Count from '../../components/Count.svelte';

  // USERS-26: every artist with something downloaded, from all enabled Lidarrs.
  const data = $derived(artists.data);
  let error = $state('');
  const failed = (e: unknown) => (data ? toast(message(e), false) : (error = message(e)));
  $effect(() => {
    artists.read.load().catch(failed);
    albums.read.load().catch(() => {}); // MEDIA-36: extra; the artists say what's wrong
  });

  let sort = $state(savedGallerySort('media-music', sorts)); // USERS-32
  $effect(() => localStorage.setItem(gallerySortKey('media-music'), sort));
  const all = $derived(sortGallery([...(data?.artists ?? [])].sort((a, b) => byTitle(a.name, b.name)), sorts[sort]?.[1], (a) => a.name));
  let items = $state<HTMLElement>();
</script>

{#snippet album(a: AlbumCard)}
  <PosterTile square href={`/media/music/${a.instance_id}/${a.artist_id}/${a.id}`} src={a.cover} title={a.title} subtitle={a.artist} detail={a.instance_name ?? ''} />
{/snippet}

<MediaHeader>
  <div class="page-head">
    <div class="title"><h1>Music</h1>{#if data}<span class="muted" role="status"><Count n={all.length} /></span>{/if}</div>
    <div class="tools">
      {#if all.length}
        <select aria-label="Sort artists" bind:value={sort}>
          <option value="">A–Z</option>
          {#each Object.entries(sorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
        </select>
      {/if}
      <IconButton icon={icons.refresh} label="Reload from Lidarr" busy={artists.read.reloading} onclick={() => { artists.read.load(true).catch(failed); albums.read.load(true).catch(() => {}); }} />
    </div>
  </div>
  <MediaUnreachable list={data?.unreachable} />

  {#if error}
    <LoadError text={error} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !all.length}
    {#if !data.unreachable.length}<p class="muted">No music to play yet. Artists show here once Lidarr has downloaded something of theirs.</p>{/if}
  {:else}
    {#if albums.data}
      {@const key = (a: AlbumCard) => `${a.instance_id}/${a.id}`}
      <MediaRow title="Recently played" list={albums.data.recent} {key} card={album} />
      <MediaRow title="Recently added albums" list={albums.data.added} {key} card={album} />
      <MediaRow title="Most played" list={albums.data.most} {key} card={album} />
      <h2>Artists</h2>
    {/if}
    <Scrubber names={sort ? [] : all.map((a) => a.name)} {items} label="Jump to artists by letter">
      <div class="gallery small-tiles" bind:this={items}>
        {#each all as a (`${a.instance_id}/${a.id}`)}
          <PosterTile square href={`/media/music/${a.instance_id}/${a.id}`} src={a.poster} title={a.name} subtitle={[songCount(a.songs), a.instance_name].filter(Boolean).join(' · ')} />
        {/each}
      </div>
    </Scrubber>
  {/if}
</MediaHeader>

<style>
  .title { display: flex; align-items: baseline; gap: 0.5rem; }
  @media (max-width: 480px) { .gallery { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
