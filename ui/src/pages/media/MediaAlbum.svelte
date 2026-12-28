<script lang="ts">
  import { message } from '../../lib/api';
  import { Cached } from '../../lib/cache.svelte';
  import * as icons from '../../lib/icons';
  import { day } from '../../lib/library';
  import { lasts, type AlbumPage, type MediaSong } from '../../lib/media';
  import { current, enqueue, entry, player, playNow } from '../../lib/player.svelte';
  import { songCount } from '../../lib/playlists.svelte';
  import { shufflePlay, toSaved } from '../../lib/savedTracks';
  import { clock } from '../../lib/scrub.svelte';
  import { isAlbumSkipped, loadSkipped, toggleAlbum } from '../../lib/skipped.svelte';
  import { openSongMenu } from '../../lib/songMenu.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { Picker } from '../../lib/pick.svelte';
  import { pickPage } from '../../lib/pick';
  import SaveOffline from '../../components/SaveOffline.svelte';
  import FromOthers from '../../components/media/FromOthers.svelte';
  import ReportProblem from '../../components/media/ReportProblem.svelte';
  import Recommend from '../../components/media/Recommend.svelte';
  import ShareTitle from '../../components/media/ShareTitle.svelte';
  import SongBulk from '../../components/SongBulk.svelte';
  import AddToPlaylist from '../../components/AddToPlaylist.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import LikeButton from '../../components/LikeButton.svelte';
  import LoadError from '../../components/LoadError.svelte';
  import MediaHeader from '../../components/media/MediaHeader.svelte';
  import PlayCount from '../../components/PlayCount.svelte';
  import RatingStars from '../../components/RatingStars.svelte';

  // USERS-28: an album to play. Its files are managed in the Lidarr library.
  let { id, artistId, albumId }: { id: string; artistId: string; albumId: string } = $props(); // the page is built again for each

  let album = $state<AlbumPage | null>(null);
  let error = $state('');
  const data = new Cached<AlbumPage>(() => `/api/media/${id}/albums/${albumId}`, (a) => (album = a));
  const load = (refresh = false) => data.load(refresh).catch((e) => (album ? toast(message(e), false) : (error = message(e))));
  $effect(() => void load());

  loadSkipped();
  const skipping = $derived(isAlbumSkipped(id, Number(albumId)));
  let adder = $state<AddToPlaylist>();

  const toItem = (s: MediaSong) => entry({ instanceId: id, trackFileId: s.file_id, trackId: s.id, artistId: album!.artist_id, albumId: album!.id, title: s.title ?? 'Track',
    artist: album!.artist, album: album!.title, albumUrl: `/lidarr/${id}/${artistId}/${albumId}`, cover: album!.cover });
  const here = (s: MediaSong) => current()?.instanceId === id && current()?.trackFileId === s.file_id;
  /** The album from that song on; on the playing song: pause or resume. */
  function play(s: MediaSong) {
    if (here(s)) player.paused = !player.paused;
    else playNow(album!.songs.map(toItem), album!.songs.indexOf(s));
  }
  function queue() {
    enqueue(album!.songs.map(toItem));
    toast(`Added ${songCount(album!.songs.length)} to the queue.`);
  }
  const picker = new Picker(); // QUEUE-22
  const order = $derived(album?.songs.map((s) => s.id) ?? []);
  const failed = (text: string) => toast(text, false);
  const discs = $derived(new Set(album?.songs.map((s) => s.disc)).size);
</script>

<MediaHeader>
  <CacheNotice meta={data.meta} app="Lidarr" />
  {#if error}
    <LoadError text={error} title={album?.title ?? 'Album'} crumbs={[['Music', '/media/music'], [album?.artist ?? 'Artist', `/media/music/${id}/${artistId}`]]} />
  {:else if !album}
    <div class="skeleton" role="status" aria-label="Loading"></div>
  {:else}
    {@const { title, songs } = album}
    <LibraryHead crumbs={[['Music', '/media/music'], [album.artist, `/media/music/${id}/${artistId}`]]} {title} src={album.cover} square
      reload={{ run: () => load(true), busy: data.reloading }}>
      <p class="muted facts">{[album.artist, album.type, album.release_date && day(album.release_date), songCount(songs.length), lasts(Math.round(songs.reduce((n, s) => n + s.duration, 0) / 60_000)), skipping && 'Skipped in shuffle'].filter(Boolean).join(' · ')}</p>
      {#snippet actions()}
        {#if songs.length}
          <IconButton labelled tone="primary" icon={icons.play} text="Play" label={`Play ${title}`} onclick={() => playNow(songs.map(toItem))} />
          <IconButton labelled icon={icons.shuffle} text="Shuffle" label={`Shuffle ${title}`} onclick={() => shufflePlay(songs.map(toItem), false)} />
          <IconButton labelled icon={icons.queue} text="Queue" label={`Add ${title} to the queue`} onclick={queue} />
          <IconButton labelled icon={icons.playlistAdd} text="Add to playlist" label={`Add ${title} to a playlist`} onclick={() => adder?.show()} />
          <IconButton labelled icon={icons.saveFile} text="Download" label={`Download ${title} as a zip`} href={`/api/instances/${id}/albums/${albumId}/download`} />
          <SaveOffline songs={() => songs.map(toItem)} name={title} />
          <Recommend music album {id} itemId={albumId} {title} />
          <ShareTitle path={`/media/music/${id}/${artistId}/${albumId}`} {title} />
          <ReportProblem music="album" {id} itemId={albumId} {title} />
        {/if}
        <IconButton labelled tone="warn" icon={icons.skipAlbum} text={skipping ? 'Skipped in shuffle' : 'Skip in shuffle'} onclick={() => toggleAlbum(id, Number(albumId), title, Number(artistId), album!.artist)}
          label={skipping ? `Shuffle and continuous play skip ${title}. Stop skipping` : `Skip ${title} in Shuffle and continuous play`} />
      {/snippet}
    </LibraryHead>
    <FromOthers url={`/media/music/${id}/${artistId}/${albumId}`} />
    <SongBulk items={songs.filter((s) => picker.ids.has(s.id)).map(toItem)} onclear={() => picker.clear()} />
    <div class="card table-wrap">
      <table class="stack">
        <thead><tr><th class="tick"><input type="checkbox" checked={order.length > 0 && order.every((k) => picker.ids.has(k))} onclick={() => (picker.ids = pickPage(picker.ids, order))} aria-label="Select every song" /></th><th class="play" aria-label="Play"></th><th>#</th><th>Title</th><th>Rating</th><th>Plays</th><th>Length</th><th aria-label="Actions"></th></tr></thead>
        <tbody>
          {#each songs as s (s.id)}
            {@const on = here(s) && !player.paused}
            {@const name = s.title ?? 'this song'}
            <tr class:current={here(s)} oncontextmenu={(e) => openSongMenu(e, toItem(s))}>
              <td class="tick"><input type="checkbox" checked={picker.ids.has(s.id)} onclick={(e) => picker.pick(order, s.id, e.shiftKey)} aria-label={`Select ${name}`} /></td>
              <td class="play"><IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${name}`} onclick={() => play(s)} /></td>
              <td class="num muted">{discs > 1 ? `${s.disc}-` : ''}{s.number ?? ''}</td>
              <td class="primary"><button type="button" class="song-title" tabindex="-1" onclick={() => play(s)}>{s.title ?? ''}</button></td><!-- PLAY-38: Tab stops at the button beside it only -->
              <td class="rate"><RatingStars item={toItem(s)} onerror={failed} /></td>
              <td class="muted" data-label="Plays"><PlayCount item={toItem(s)} /></td>
              <td class="muted">{s.duration > 0 ? clock(s.duration / 1000) : '—'}</td>
              <td class="acts"><span class="track-actions">
                <LikeButton item={toItem(s)} onerror={failed} />
                <IconButton plain icon={icons.more} label={`More for ${name}`} onclick={(e) => openSongMenu(e, toItem(s))} />
              </span></td>
            </tr>
          {:else}
            <tr><td colspan="8" class="muted">Nothing of this album is downloaded.</td></tr>
          {/each}
        </tbody>
      </table>
    </div>
  {/if}
</MediaHeader>

<AddToPlaylist bind:this={adder} button={false} songs={() => album?.songs.map((s) => toSaved(toItem(s))!) ?? []} />

<style>
  .facts { margin: 0; }
  .play, .acts, .rate { width: 1%; white-space: nowrap; }
  .acts { text-align: right; }
  .track-actions { display: inline-flex; }
  .tick { width: 1%; }
  .tick input { margin: 0; vertical-align: middle; }
  /* as on the Lidarr page (LIB-51): on a phone, play, the title and the menu share a line; the details flow under it */
  @media (max-width: 600px) {
    table.stack td { order: 1; }
    table.stack td.tick, table.stack td.play, table.stack td.primary, table.stack td.acts { order: 0; }
    table.stack td.primary { flex: 1 1 calc(100% - 12rem); }
    table.stack .num::before { content: 'Track '; }
  }
</style>
