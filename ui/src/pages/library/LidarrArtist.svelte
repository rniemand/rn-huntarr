<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { get, post, message } from '../../lib/api';
  import { encoding } from '../../lib/encoding.svelte';
  import { cover, albumState, matches, savedGallerySort, sortGallery, type Album, type ArrImage, type LidarrStats } from '../../lib/library';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import { entry, playNow, enqueue, type QueueItem } from '../../lib/player.svelte';
  import { Cached, worst } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { filters, sorts } from './LidarrArtists.svelte';
  import { loadRatings, ratedIn, summary } from '../../lib/ratings.svelte';

  // LIB-06: one artist: details, then the albums as a gallery of covers.
  interface Artist { id: number; artist_name: string; status: string | null; monitored: boolean; overview: string | null; statistics: LidarrStats | null; images: ArrImage[] | null; link: string | null }

  let { id, artistId }: { id: string; artistId: string } = $props();
  let artist = $state<Artist | null>(null);
  let albums = $state<Album[] | null>(null);
  let error = $state('');

  $effect(() => {
    loadAll().catch((e) => (error = message(e)));
  });
  // CACHE-02: painted from RnHuntarr's cache, then from Lidarr when that was stale.
  const one = new Cached<Artist>(() => `/api/instances/${id}/artists/${artistId}`, (a) => (artist = a));
  const list = new Cached<Album[]>(() => `/api/instances/${id}/artists/${artistId}/albums`, (a) => (albums = a));
  const loadAll = (refresh = false) => Promise.all([one.load(refresh), list.load(refresh)]);
  // LIB-36: Next artist, in the library gallery's order, keeping its filter and the show-unmonitored choice.
  let artists = $state<{ id: number; artist_name: string; monitored: boolean; statistics?: { size_on_disk: number; album_count: number } | null }[] | null>(null);
  const all = new Cached<NonNullable<typeof artists>>(() => `/api/instances/${id}/artists`, (a) => (artists = a));
  $effect(() => {
    all.load().catch(() => {}); // only the button depends on it
  });
  const nextArtist = $derived.by(() => {
    const shown = sortGallery(visible(artists ?? []).filter((a) => matches(a.artist_name, filters[id] ?? '') || String(a.id) === artistId), sorts[savedGallerySort('lidarr', sorts)]?.[1], (a) => a.artist_name);
    const at = shown.findIndex((a) => String(a.id) === artistId);
    return at >= 0 ? shown[at + 1] ?? null : null;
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

  // LIB-38: shuffle plays all the artist's downloaded tracks in a random order, like an artist radio.
  async function playAll(add: boolean, shuffle = false) {
    loadingTracks = true;
    note = null;
    try {
      const items = await allTracks();
      if (shuffle) for (let i = items.length - 1; i > 0; i--) {
        const j = Math.floor(Math.random() * (i + 1));
        [items[i], items[j]] = [items[j], items[i]];
      }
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

  // RATE-02: the artist's and each album's average rating. Its tracks (cached by RnHuntarr) are fetched only when the user has
  // rated songs in this Lidarr, so most visits cost nothing extra.
  let ratedTracks = $state<Track[] | null>(null);
  $effect(() => {
    const [inst, url] = [id, `/api/instances/${id}/artists/${artistId}/tracks`];
    ratedTracks = null;
    loadRatings().then(() => {
      if (ratedIn(inst)) get<Track[]>(url).then((t) => (ratedTracks = t), () => {});
    });
  });
  const artistRating = $derived(summary(id, (ratedTracks ?? []).map((t) => t.id)));
  const albumRating = (a: Album) => {
    const r = summary(id, (ratedTracks ?? []).filter((t) => t.album_id === a.id).map((t) => t.id));
    return r.n ? `★ ${r.avg.toFixed(1)} · ${r.n} rated` : '';
  };

  // Downloaded is the usual case, so only the others get a badge on the cover.
  const badge = (a: Album) => (albumState(a)[0] === 'Downloaded' ? null : albumState(a));
  // ENC-11: Encode is offered while encoding is on for an album with lossless files (Lidarr's quality name) not already in the
  // target format; lossy files are never re-encoded (ENC-03), so other albums would have nothing to queue.
  const lossless = /^(FLAC|ALAC|WAV|APE|WavPack)/i;
  const encodable = (a: Album) => encoding.enabled
    && !!a.qualities?.some((q) => lossless.test(q) && !(encoding.format === 'flac' && /^FLAC/i.test(q)));
  let encodingId = $state<number | null>(null);
  async function encodeAlbum(a: Album) {
    encodingId = a.id;
    try {
      const r = await post<{ queued: number }>(`/api/instances/${id}/albums/${a.id}/encode`);
      note = { ok: true, text: r.queued ? `Queued ${r.queued} ${r.queued === 1 ? 'track' : 'tracks'} of ${a.title} to encode.` : `Nothing to encode in ${a.title}: its lossless tracks are queued or encoded already.` };
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      encodingId = null;
    }
  }

  // ENC-02: every album of the artist at once.
  let encodingArtist = $state(false);
  async function encodeArtist() {
    encodingArtist = true;
    try {
      const r = await post<{ queued: number }>(`/api/instances/${id}/artists/${artistId}/encode`);
      note = { ok: true, text: r.queued ? `Queued ${r.queued} ${r.queued === 1 ? 'track' : 'tracks'} of ${artist?.artist_name} to encode.` : `Nothing to encode for ${artist?.artist_name}: the lossless tracks are queued or encoded already.` };
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      encodingArtist = false;
    }
  }

  // LIB-38: search for a monitored album from its tile.
  let searchingId = $state<number | null>(null);
  async function searchAlbum(a: Album) {
    searchingId = a.id;
    try {
      await post(`/api/instances/${id}/albums/${a.id}/search`);
      note = { ok: true, text: `Search finished for ${a.title}.` };
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      searchingId = null;
    }
  }

  // ENC-08: the files' format in the corner, to spot albums worth re-encoding.
  const format = (a: Album) => (!a.qualities?.length ? '' : a.qualities.length === 1 ? a.qualities[0] : 'Mixed');
</script>

{#if error}
  <LoadError text={error} />
{:else if artist === null || albums === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <CacheNotice meta={worst(one.meta, list.meta)} app="Lidarr" />
  <LibraryHead crumbs={[['Lidarr library', `/lidarr/${id}`]]} title={artist.artist_name} src={cover(id, artist.images, 'poster')} square link={['Lidarr', artist.link]}
    next={nextArtist && { href: `/lidarr/${id}/${nextArtist.id}`, label: `Next artist: ${nextArtist.artist_name}` }}
    reload={{ run: () => loadAll(true).catch((e) => (note = { ok: false, text: message(e) })), busy: one.reloading || list.reloading }}>
    <div class="facts">
      {#if artist.status}<span class="badge muted">{artist.status}</span>{/if}
      <MonitorToggle bind:monitored={artist.monitored} url={`/api/instances/${id}/artists/${artist.id}/monitored`} />
      {#if artist.statistics}<span class="muted small">{artist.statistics.track_file_count} / {artist.statistics.track_count} tracks downloaded</span>{/if}
      {#if artistRating.n}<span class="small rated">★ {artistRating.avg.toFixed(1)} <span class="muted">average · {artistRating.n} songs rated</span></span>{/if}<!-- RATE-02 -->
    </div>
    {#if artist.overview}<p class="overview">{artist.overview}</p>{/if}
    {#if artist.statistics?.track_file_count}
      <div class="icon-row tight">
        <IconButton plain icon={icons.play} text="Play all" label={`Play all of ${artist.artist_name}'s downloaded tracks`} busy={loadingTracks}
          onclick={() => playAll(false)} />
        <IconButton plain icon={icons.shuffle} text="Shuffle" label={`Shuffle all of ${artist.artist_name}'s downloaded tracks`}
          disabled={loadingTracks} onclick={() => playAll(false, true)} />
        <IconButton plain icon={icons.queue} text="Queue all" label={`Add all of ${artist.artist_name}'s downloaded tracks to the queue`}
          disabled={loadingTracks} onclick={() => playAll(true)} />
        {#if albums.some(encodable)}
          <IconButton plain icon={icons.encode} text="Encode artist" label={`Encode all of ${artist.artist_name}'s lossless tracks to ${encoding.format.toUpperCase()}`}
            busy={encodingArtist} onclick={encodeArtist} />
        {/if}
        {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
      </div>
    {/if}
  </LibraryHead>
  <div class="section-head"><h2>Albums</h2><UnmonitoredToggle /></div>
  {#if note && !artist.statistics?.track_file_count}<p class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</p>{/if}
  <div class="gallery small-tiles">
    {#each visible(albums) as a (a.id)}
      <div class="album">
        <PosterTile href={`/lidarr/${id}/${artist.id}/${a.id}`} src={cover(id, a.images, 'cover')} title={a.title} square
          subtitle={[a.album_type, a.release_date?.slice(0, 4)].filter(Boolean).join(' · ')} badge={badge(a)} corner={format(a)} detail={albumRating(a)}
          check={encoding.enabled && a.in_format ? `Every file is ${encoding.format.toUpperCase()}` : ''} />
        <!-- ENC-11: per-album actions -->
        <div class="icon-row tight">
          <MonitorToggle bind:monitored={a.monitored} url={`/api/instances/${id}/albums/${a.id}/monitored`} item={a.title} />
          {#if a.monitored}
            <IconButton plain icon={icons.search} label={`Search for ${a.title}`} busy={searchingId === a.id} onclick={() => searchAlbum(a)} />
          {/if}
          {#if encodable(a)}
            <IconButton plain icon={icons.encode} label={`Encode ${a.title} to ${encoding.format.toUpperCase()}`} busy={encodingId === a.id}
              disabled={encodingId !== null && encodingId !== a.id} onclick={() => encodeAlbum(a)} />
          {/if}
        </div>
      </div>
    {/each}
  </div>
  {#if !visible(albums).length}<p class="muted">{albums.length ? 'No monitored albums.' : 'No albums.'}</p>{/if}
{/if}

<style>
  .rated { color: #ffc83d; }
  .album { display: flex; flex-direction: column; gap: 0.2rem; min-width: 0; }
</style>
