<script module lang="ts">
  const kept = { genre: '' }; // while the app is open
  const sorts: Record<string, [string, (a: { songs: number }) => number]> = { songs: ['Most songs', (a) => a.songs] };
</script>

<script lang="ts">
  import Elsewhere from '../../components/Elsewhere.svelte';
  import { message } from '../../lib/api';
  import * as icons from '../../lib/icons';
  import { gallerySortKey, savedGallerySort, sortGallery } from '../../lib/library';
  import { songCount } from '../../lib/playlists.svelte';
  import { albums, artists } from '../../lib/titles.svelte';
  import { byTitle } from '../../lib/titleSort';
  import { toast } from '../../lib/toast.svelte';
  import type { AlbumCard } from '../../lib/media';
  import MediaRow from '../../components/media/MediaRow.svelte';
  import MixTile from '../../components/media/MixTile.svelte';
  import { get } from '../../lib/api';
  import type { MixCard } from '../../lib/mixes';
  import IconButton from '../../components/IconButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import { listening, listenRooms } from '../../lib/listen.svelte';
  import type { ListenState } from '../../lib/listen';
  import { poller } from '../../lib/poll';
  import { names } from '../../lib/together';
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

  let rooms = $state.raw<ListenState[]>([]); // PLAY-47
  $effect(() => (listening.code ? undefined : poller(() => listenRooms().then((r) => void (rooms = r)), 15_000).start()));

  let mixes = $state.raw<MixCard[]>([]); // MEDIA-70: an extra too
  $effect(() => void get<MixCard[]>('/api/media/mixes').then((m) => (mixes = m)).catch(() => {}));

  let sort = $state(savedGallerySort('media-music', sorts)); // USERS-32
  $effect(() => localStorage.setItem(gallerySortKey('media-music'), sort));
  // MEDIA-59: in the address too, as the grids' filters
  let genre = $state(new URLSearchParams(location.search).get('genre') ?? kept.genre);
  $effect(() => {
    kept.genre = genre;
    const url = new URL(location.href);
    if (genre) url.searchParams.set('genre', genre);
    else url.searchParams.delete('genre');
    if (url.href !== location.href) history.replaceState(history.state, '', url);
  });
  const genres = $derived([...new Set([...(data?.artists ?? []).flatMap((a) => a.genres), ...(genre ? [genre] : [])])].sort());
  const all = $derived(sortGallery((data?.artists ?? []).filter((a) => !genre || a.genres.includes(genre)).sort((a, b) => byTitle(a.name, b.name)), sorts[sort]?.[1], (a) => a.name));
  let items = $state<HTMLElement>();
</script>

{#snippet album(a: AlbumCard)}
  <PosterTile square href={`/media/music/${a.instance_id}/${a.artist_id}/${a.id}`} src={a.cover} title={a.title} subtitle={a.artist} detail={a.instance_name ?? ''} />
{/snippet}

{#snippet mix(m: MixCard)}<MixTile mix={m} />{/snippet}

<MediaHeader>
  <Elsewhere />
  {#if !listening.code}{#each rooms as r (r.code)}<p class="room"><span><strong>{names(r.members)}</strong> {r.members.length > 1 ? 'are' : 'is'} listening to {r.title}</span> <button type="button" class="primary" onclick={() => listening.join(r.code)}>Join in</button></p>{/each}{/if}
  <div class="page-head">
    <div class="title"><h1>Music</h1>{#if data}<span class="muted" role="status"><Count n={all.length} /></span>{/if}</div>
    <div class="tools">
      {#if data?.artists.length}
        {#if genres.length}
          <select aria-label="Genre" bind:value={genre}>
            <option value="">All genres</option>
            {#each genres as g (g)}<option value={g}>{g}</option>{/each}
          </select>
        {/if}
        <select aria-label="Sort artists" bind:value={sort}>
          <option value="">A–Z</option>
          {#each Object.entries(sorts) as [k, [label]] (k)}<option value={k}>{label}</option>{/each}
        </select>
      {/if}
      <IconButton labelled sameTab icon={icons.skipAlbum} href="/media/albums" label="Every album, to sort and filter" text="All albums" />
      <IconButton labelled sameTab icon={icons.history} href="/media/listening" label="Your listening: hours, songs and artists by year" text="Your listening" />
      <IconButton labelled sameTab icon={icons.follow} href="/media/following" label="The artists you follow" text="Following" />
      <IconButton icon={icons.refresh} label="Reload from Lidarr" busy={artists.read.reloading} onclick={() => { artists.read.load(true).catch(failed); albums.read.load(true).catch(() => {}); }} />
    </div>
  </div>
  <MediaUnreachable list={data?.unreachable} />

  {#if error}
    <LoadError text={error} />
  {:else if !data}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else if !data.artists.length}
    {#if !data.unreachable.length}<p class="muted">No music to play yet. Artists show here once Lidarr has downloaded something of theirs.</p>{/if}
  {:else}
    {#if !genre}<MediaRow title="Made for you" list={mixes} key={(m) => m.key} card={mix} />{/if}
    {#if albums.data && !genre}
      {@const key = (a: AlbumCard) => `${a.instance_id}/${a.id}`}
      <MediaRow title="Recently played" list={albums.data.recent} {key} card={album} />
      <MediaRow title="Recently added albums" href="/media/albums?sort=added" list={albums.data.added} {key} card={album} />
      <MediaRow title="Most played" href="/media/albums?sort=plays" list={albums.data.most} {key} card={album} />
    {/if}
    {#if (albums.data || mixes.length) && !genre}<h2>Artists</h2>{/if}
    {#if !all.length}<p class="muted">No artist has this genre. <button type="button" class="link" onclick={() => (genre = '')}>Show all</button></p>{/if}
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
  .room { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; }
  .title { display: flex; align-items: baseline; gap: 0.5rem; }
  @media (max-width: 480px) { .gallery { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
