<script lang="ts">
  import { get, message } from '../../lib/api';
  import { cover, albumState, type Album, type ArrImage, type LidarrStats } from '../../lib/library';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import { entry, playNow, enqueue, type QueueItem } from '../../lib/player.svelte';

  // LIB-06: one artist: details, then the albums as a gallery of covers.
  interface Artist { id: number; artist_name: string; status: string | null; monitored: boolean; overview: string | null; statistics: LidarrStats | null; images: ArrImage[] | null; link: string | null }

  let { id, artistId }: { id: string; artistId: string } = $props();
  let artist = $state<Artist | null>(null);
  let albums = $state<Album[] | null>(null);
  let error = $state('');

  $effect(() => {
    Promise.all([get<Artist>(`/api/instances/${id}/artists/${artistId}`), get<Album[]>(`/api/instances/${id}/artists/${artistId}/albums`)])
      .then(([a, list]) => ([artist, albums] = [a, list]))
      .catch((e) => (error = message(e)));
  });
  // PLAY-03: Play all / Queue all: the artist's downloaded tracks, oldest album first (the album list's order), each album
  // by disc and number. Fetched on click, so a big artist doesn't slow the page down.
  interface Track { id: number; title: string | null; track_file_id: number; album_id: number }
  let loadingTracks = $state(false);
  let note = $state<{ ok: boolean; text: string } | null>(null);

  async function allTracks(): Promise<QueueItem[]> {
    const tracks = await get<Track[]>(`/api/instances/${id}/artists/${artistId}/tracks`);
    const order = new Map((albums ?? []).map((a, i) => [a.id, i]));
    return tracks
      .map((t, i) => ({ t, i, at: order.get(t.album_id) ?? Number.MAX_SAFE_INTEGER }))
      .sort((x, y) => x.at - y.at || x.i - y.i) // the server already orders each album by disc and number
      .map(({ t }) => {
        const album = albums?.find((a) => a.id === t.album_id);
        return entry({
          instanceId: id, trackFileId: t.track_file_id, trackId: t.id, artistId: Number(artistId), albumId: t.album_id, title: t.title ?? 'Track', artist: artist?.artist_name ?? '',
          album: album?.title ?? '', albumUrl: `/lidarr/${id}/${artistId}/${t.album_id}`, cover: album ? cover(id, album.images, 'cover') : null,
        });
      });
  }

  async function playAll(add: boolean) {
    loadingTracks = true;
    note = null;
    try {
      const items = await allTracks();
      if (!items.length) note = { ok: false, text: 'No downloaded tracks to play.' };
      else if (add) {
        enqueue(items);
        note = { ok: true, text: `Added ${items.length} ${items.length === 1 ? 'track' : 'tracks'} to the queue.` };
      } else playNow(items);
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      loadingTracks = false;
    }
  }

  // Downloaded is the usual case, so only the others get a badge on the cover.
  const badge = (a: Album) => (albumState(a)[0] === 'Downloaded' ? null : albumState(a));
  // ENC-08: the files' format in the corner, to spot albums worth re-encoding.
  const format = (a: Album) => (!a.qualities?.length ? '' : a.qualities.length === 1 ? a.qualities[0] : 'Mixed');
</script>

{#if error}
  <p class="error">{error}</p>
{:else if artist === null || albums === null}
  <p class="muted">Loading…</p>
{:else}
  <LibraryHead crumbs={[['Lidarr library', `/lidarr/${id}`]]} title={artist.artist_name} src={cover(id, artist.images, 'poster')} square link={['Lidarr', artist.link]}>
    <div class="facts">
      {#if artist.status}<span class="badge muted">{artist.status}</span>{/if}
      <MonitorToggle bind:monitored={artist.monitored} url={`/api/instances/${id}/artists/${artist.id}/monitored`} />
      {#if artist.statistics}<span class="muted small">{artist.statistics.track_file_count} / {artist.statistics.track_count} tracks downloaded</span>{/if}
    </div>
    {#if artist.overview}<p class="overview">{artist.overview}</p>{/if}
    {#if artist.statistics?.track_file_count}
      <div class="icon-row tight">
        <IconButton plain icon={icons.play} text="Play all" label={`Play all of ${artist.artist_name}'s downloaded tracks`} busy={loadingTracks}
          onclick={() => playAll(false)} />
        <IconButton plain icon={icons.queue} text="Queue all" label={`Add all of ${artist.artist_name}'s downloaded tracks to the queue`}
          disabled={loadingTracks} onclick={() => playAll(true)} />
        {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
      </div>
    {/if}
  </LibraryHead>
  <div class="section-head"><h2>Albums</h2><UnmonitoredToggle /></div>
  <div class="gallery small-tiles">
    {#each visible(albums) as a (a.id)}
      <PosterTile href={`/lidarr/${id}/${artist.id}/${a.id}`} src={cover(id, a.images, 'cover')} title={a.title} square
        subtitle={[a.album_type, a.release_date?.slice(0, 4)].filter(Boolean).join(' · ')} badge={badge(a)} corner={format(a)} />
    {/each}
  </div>
  {#if !visible(albums).length}<p class="muted">{albums.length ? 'No monitored albums.' : 'No albums.'}</p>{/if}
{/if}
