<script lang="ts">
  import { get, message } from '../../lib/api';
  import type { ArtistMore } from '../../lib/mixes';
  import { Cached } from '../../lib/cache.svelte';
  import * as icons from '../../lib/icons';
  import { albumOrders, savedAlbumOrder, sortAlbums } from '../../lib/library';
  import { openSongMenu } from '../../lib/songMenu.svelte';
  import type { ArtistPage, MediaArtist } from '../../lib/media';
  import { current, enqueue, player, playNow } from '../../lib/player.svelte';
  import { songCount } from '../../lib/playlists.svelte';
  import { artistSongs, shufflePlay, toItem, toSaved, type SavedTrack } from '../../lib/savedTracks';
  import { isAlbumSkipped, isArtistSkipped, loadSkipped, toggleArtist } from '../../lib/skipped.svelte';
  import { toast } from '../../lib/toast.svelte';
  import AddToPlaylist from '../../components/AddToPlaylist.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MissingAlbums from '../../components/media/MissingAlbums.svelte';
  import Modal from '../../components/Modal.svelte';
  import RadioChoices from '../../components/RadioChoices.svelte';
  import MediaRow from '../../components/media/MediaRow.svelte';
  import PlayCount from '../../components/PlayCount.svelte';
  import FollowButton from '../../components/media/FollowButton.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import FromOthers from '../../components/media/FromOthers.svelte';
  import Recommend from '../../components/media/Recommend.svelte';
  import ShareTitle from '../../components/media/ShareTitle.svelte';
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

  let more = $state.raw<ArtistMore | null>(null); // MEDIA-69: an extra: the page is whole without it
  $effect(() => void get<ArtistMore>(`/api/media/${id}/artists/${artistId}/more`).then((m) => (more = m)).catch(() => {}));
  const here = (s: SavedTrack) => current()?.instanceId === s.instance_id && current()?.trackId === s.track_id;
  function playFrom(s: SavedTrack) {
    if (here(s)) player.paused = !player.paused;
    else playNow(more!.played.map(toItem), more!.played.indexOf(s));
  }

  loadSkipped();
  const skipping = $derived(isArtistSkipped(id, Number(artistId)));

  // LIB-102: no sizes here, so not by size
  const orderKey = 'rn-huntarr.media-albums.order';
  const orders = Object.entries(albumOrders).filter(([key]) => key !== 'size');
  let order = $state(savedAlbumOrder(orderKey, 'newest'));
  $effect(() => localStorage.setItem(orderKey, order));

  const allSongs = () => artistSongs(id, artistId, artist!.name, artist!.albums);
  let busy = $state(false);
  let radio = $state(false); // PLAY-33
  async function play(shuffle: boolean, add = false) {
    busy = true;
    try {
      const songs = await allSongs();
      if (shuffle && songs.length) {
        await loadSkipped();
        return await shufflePlay(songs.filter((s) => !isAlbumSkipped(id, s.albumId)), false); // SKIP-02
      }
      if (!songs.length) toast('No downloaded songs to play.', false);
      else if (add) {
        enqueue(songs);
        toast(`Added ${songCount(songs.length)} to the queue.`);
      } else playNow(songs);
    } catch (e) {
      toast(message(e), false);
    } finally {
      busy = false;
    }
  }
</script>

{#snippet singer(a: MediaArtist)}
  <PosterTile square href={`/media/music/${a.instance_id}/${a.id}`} src={a.poster} title={a.name} subtitle={songCount(a.songs)} />
{/snippet}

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
          <!-- QUEUE-20 -->
          <IconButton labelled icon={icons.queue} text="Queue all" label={`Add all of ${name}'s songs to the queue`} disabled={busy} onclick={() => play(false, true)} />
          <IconButton labelled icon={icons.radio} text="Radio" label={`Start a radio of ${name}, or of one of its genres`} onclick={() => (radio = true)} />
          <AddToPlaylist labelled text="Add to playlist" label={`Add all of ${name}'s songs to a playlist`} songs={async () => (await allSongs()).map((s) => toSaved(s)!)} />
        {/if}
        <FollowButton music {id} itemId={artistId} title={name} />
        <Recommend music {id} itemId={artistId} title={name} />
        <ShareTitle path={`/media/music/${id}/${artistId}`} title={name} />
        <IconButton labelled tone="warn" icon={icons.skipArtist} text={skipping ? 'Skipped in shuffle' : 'Skip in shuffle'} onclick={() => toggleArtist(id, Number(artistId), name)}
          label={skipping ? `Shuffle and continuous play skip ${name}. Stop skipping` : `Skip ${name} in Shuffle and continuous play`} />
      {/snippet}
    </LibraryHead>
    <FromOthers url={`/media/music/${id}/${artistId}`} />
    <Modal bind:open={radio} title="Start a radio">
      <p class="muted small">Random songs, one after another. They replace the queue.</p>
      <RadioChoices track={{ instanceId: id, artistId: Number(artistId), artist: name }} from={null} known={artist.genres} onstart={() => (radio = false)} />
    </Modal>
    {#if more?.played.length}
      <h2>Your most played</h2>
      <ol class="played">
        {#each more.played as s (s.track_id)}
          {@const on = here(s) && !player.paused}
          <li class:current={here(s)} oncontextmenu={(e) => openSongMenu(e, toItem(s))}>
            <IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${s.title}`} onclick={() => playFrom(s)} />
            <span class="what"><strong>{s.title}</strong> <span class="muted small">{s.album}</span></span>
            <span class="muted small"><PlayCount item={toItem(s)} />×</span>
            <IconButton plain icon={icons.more} label={`More for ${s.title}`} onclick={(e) => openSongMenu(e, toItem(s))} />
          </li>
        {/each}
      </ol>
    {/if}
    {#if albums.length}
      <div class="section-head"><h2>Albums</h2>
        {#if albums.length > 1}
          <select aria-label="Sort albums" bind:value={order}>
            {#each orders as [key, label] (key)}<option value={key}>{label}</option>{/each}
          </select>
        {/if}
      </div>
      <div class="gallery small-tiles">
        {#each sortAlbums(albums, order) as a (a.id)}
          <PosterTile square href={`/media/music/${id}/${artistId}/${a.id}`} src={a.cover} title={a.title}
            subtitle={[a.release_date?.slice(0, 4), a.type !== 'Album' && a.type, songCount(a.songs)].filter(Boolean).join(' · ')} />
        {/each}
      </div>
    {:else}
      <p class="muted">Nothing of {name} is downloaded.</p>
    {/if}
    {#if more}
      <div class="others">
        <MissingAlbums {id} {artistId} artist={name} albums={more.missing} />
        <MediaRow title="Similar artists" list={more.similar} key={(a) => String(a.id)} card={singer} />
      </div>
    {/if}
  {/if}
</MediaHeader>

<style>
  .facts { margin: 0; }
  .others { margin-top: 1.75rem; }
  .played { list-style: none; margin: 0 0 1.5rem; padding: 0; columns: 24rem 2; column-gap: 2rem; }
  .played li { display: flex; align-items: center; gap: 0.5rem; padding: 0.2rem 0; break-inside: avoid; border-bottom: 1px solid var(--border); }
  .played .current strong { color: var(--accent); }
  .what { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
  @media (max-width: 480px) { .gallery { grid-template-columns: repeat(2, minmax(0, 1fr)); } }
</style>
