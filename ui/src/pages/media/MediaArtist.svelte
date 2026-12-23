<script lang="ts">
  import { message } from '../../lib/api';
  import { Cached } from '../../lib/cache.svelte';
  import * as icons from '../../lib/icons';
  import type { ArtistPage } from '../../lib/media';
  import { playNow } from '../../lib/player.svelte';
  import { songCount } from '../../lib/playlists.svelte';
  import { artistSongs, shuffled } from '../../lib/savedTracks';
  import { isAlbumSkipped, isArtistSkipped, loadSkipped, toggleArtist } from '../../lib/skipped.svelte';
  import { toast } from '../../lib/toast.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import Overview from '../../components/Overview.svelte';
  import PosterTile from '../../components/PosterTile.svelte';
  import Count from '../../components/Count.svelte';

  // USERS-27: an artist to play. What is missing, and the files, are in the Lidarr library.
  let { id, artistId }: { id: string; artistId: string } = $props(); // the page is built again for each

  let artist = $state<ArtistPage | null>(null);
  let error = $state('');
  const data = new Cached<ArtistPage>(() => `/api/media/${id}/artists/${artistId}`, (a) => (artist = a));
  const load = (refresh = false) => data.load(refresh).catch((e) => (artist ? toast(message(e), false) : (error = message(e))));
  $effect(() => void load());

  loadSkipped();
  const skipping = $derived(isArtistSkipped(id, Number(artistId)));

  let busy = $state(false);
  async function play(shuffle: boolean) {
    busy = true;
    try {
      let songs = await artistSongs(id, artistId, artist!.name, artist!.albums);
      if (shuffle) {
        await loadSkipped();
        songs = shuffled(songs.filter((s) => !isAlbumSkipped(id, s.albumId))); // SKIP-02
      }
      if (songs.length) playNow(songs);
      else toast('No downloaded songs to play.', false);
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

<MediaHeader>
  <CacheNotice meta={data.meta} app="Lidarr" />
  {#if error}
    <LoadError text={error} title={artist?.name ?? 'Artist'} crumbs={[['Music', '/media/music']]} />
  {:else if !artist}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    {@const { name, albums } = artist}
    <LibraryHead crumbs={[['Music', '/media/music']]} title={name} src={artist.poster} square reload={{ run: () => load(true), busy: data.reloading }}>
      <p class="muted facts"><Count n={albums.length} /> {albums.length === 1 ? 'album' : 'albums'} · {songCount(albums.reduce((n, a) => n + a.songs, 0))}{skipping ? ' · Skipped in shuffle' : ''}</p>
      {#if artist.overview}<Overview text={artist.overview} />{/if}
      {#snippet actions()}
        {#if albums.length}
          <IconButton labelled tone="primary" icon={icons.play} text="Play all" label={`Play all of ${name}'s songs`} {busy} onclick={() => play(false)} />
          <IconButton labelled icon={icons.shuffle} text="Shuffle" label={`Shuffle all of ${name}'s songs`} disabled={busy} onclick={() => play(true)} />
        {/if}
        <IconButton labelled tone="warn" icon={icons.skipArtist} text={skipping ? 'Skipped in shuffle' : 'Skip in shuffle'} onclick={() => toggleArtist(id, Number(artistId), name)}
          label={skipping ? `Shuffle and continuous play skip ${name}. Stop skipping` : `Skip ${name} in Shuffle and continuous play`} />
      {/snippet}
    </LibraryHead>
    {#if albums.length}
      <h2>Albums</h2>
      <div class="gallery small-tiles">
        {#each albums as a (a.id)}
          <PosterTile square href={`/media/music/${id}/${artistId}/${a.id}`} src={a.cover} title={a.title}
            subtitle={[a.release_date?.slice(0, 4), a.type !== 'Album' && a.type, songCount(a.songs)].filter(Boolean).join(' · ')} />
        {/each}
      </div>
    {:else}
      <p class="muted">Nothing of {name} is downloaded.</p>
    {/if}
  {/if}
</MediaHeader>

<style>
  .facts { margin: 0; }
  @media (max-width: 480px) { .gallery { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
