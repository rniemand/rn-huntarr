<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { get, post, put, message } from '../../lib/api';
  import { toast } from '../../lib/toast.svelte';
  import { encoding } from '../../lib/encoding.svelte';
  import { cover, albumState, matches, savedGallerySort, sortGallery, type Album, type ArrImage, type LidarrStats } from '../../lib/library';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import type { InstanceStatus } from '../../lib/settings';
  import * as icons from '../../lib/icons';
  import { entry, playNow, enqueue, type QueueItem } from '../../lib/player.svelte';
  import { Cached, worst } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { filters, gaps, missingOnly, sorts } from './LidarrArtists.svelte';
  import { isAlbumSkipped, isArtistSkipped, loadSkipped, toggleArtist } from '../../lib/skipped.svelte';
  import { loadRatings, ratedIn, summary } from '../../lib/ratings.svelte';

  // LIB-06: one artist: details, then the albums as a gallery of covers.
  interface Artist { id: number; artist_name: string; status: string | null; monitored: boolean; overview: string | null; statistics: LidarrStats | null; images: ArrImage[] | null; link: string | null; quality_profile_id: number }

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
  let artists = $state<{ id: number; artist_name: string; monitored: boolean; statistics?: LidarrStats | null }[] | null>(null);
  const all = new Cached<NonNullable<typeof artists>>(() => `/api/instances/${id}/artists`, (a) => (artists = a));
  $effect(() => {
    all.load().catch(() => {}); // only the button depends on it
  });
  const nextArtist = $derived.by(() => {
    const shown = sortGallery(visible(artists ?? []).filter((a) => (matches(a.artist_name, filters[id] ?? '') && (!missingOnly[id] || gaps(a) > 0)) || String(a.id) === artistId), sorts[savedGallerySort('lidarr', sorts)]?.[1], (a) => a.artist_name);
    const at = shown.findIndex((a) => String(a.id) === artistId);
    return at >= 0 ? shown[at + 1] ?? null : null;
  });
  // PLAY-03: Play all / Queue all: the artist's downloaded tracks, oldest album first (the album list's order), each album
  // by disc and number. Fetched on click, so a big artist doesn't slow the page down.
  interface Track { id: number; title: string | null; track_file_id: number; album_id: number }
  let loadingTracks = $state(false);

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

  loadSkipped();
  const skipping = $derived(isArtistSkipped(id, Number(artistId))); // SKIP-01

  // LIB-38: shuffle plays all the artist's downloaded tracks in a random order, like an artist radio.
  async function playAll(add: boolean, shuffle = false) {
    loadingTracks = true;
    try {
      let items = await allTracks();
      if (shuffle) items = items.filter((i) => !isAlbumSkipped(id, i.albumId)); // SKIP-02
      if (shuffle) for (let i = items.length - 1; i > 0; i--) {
        const j = Math.floor(Math.random() * (i + 1));
        [items[i], items[j]] = [items[j], items[i]];
      }
      if (!items.length) toast('No downloaded tracks to play.', false);
      else if (add) {
        enqueue(items);
        toast(`Added ${items.length} ${items.length === 1 ? 'track' : 'tracks'} to the queue.`);
      } else playNow(items);
    } catch (e) {
      toast(message(e), false);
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
  // ENC-11 / ENC-26: Encode is offered for an album with files not in the encoding format and quality.
  let encodingId = $state<number | null>(null);
  async function encodeAlbum(a: Album) {
    encodingId = a.id;
    try {
      const r = await post<{ queued: number }>(`/api/instances/${id}/albums/${a.id}/encode`);
      toast(r.queued ? `Queued ${r.queued} ${r.queued === 1 ? 'track' : 'tracks'} of ${a.title} to encode.` : `Nothing to encode in ${a.title}: every track matches the encoding settings or is queued already.`);
    } catch (e) {
      toast(message(e), false);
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
      toast(r.queued ? `Queued ${r.queued} ${r.queued === 1 ? 'track' : 'tracks'} of ${artist?.artist_name} to encode.` : `Nothing to encode for ${artist?.artist_name}: every track matches the encoding settings or is queued already.`);
    } catch (e) {
      toast(message(e), false);
    } finally {
      encodingArtist = false;
    }
  }

  // LIB-55: change the artist's quality profile. Opening reads the artist from Lidarr, as a search may have moved it (LPROF-01).
  let profileOpen = $state(false);
  // LIB-57: the profiles' names, for the artist's current one in the head.
  let profileNames = $state<{ id: number; name: string }[]>([]);
  $effect(() => {
    get<typeof profileNames>(`/api/instances/${id}/quality-profiles`).then((p) => (profileNames = p)).catch(() => {}); // only the label depends on it
  });
  const profileName = $derived(profileNames.find((p) => p.id === artist?.quality_profile_id)?.name);
  let profiles = $state<{ id: number; name: string }[] | null>(null);
  let profile = $state(0);
  let searchProfile = $state<number | null>(null);
  let profileError = $state('');
  let savingProfile = $state(false);
  async function openProfile() {
    [profileOpen, profiles, profileError] = [true, null, ''];
    try {
      const [list, instances] = await Promise.all([get<{ id: number; name: string }[]>(`/api/instances/${id}/quality-profiles`),
        get<InstanceStatus[]>('/api/status'), one.load(true)]);
      searchProfile = instances.find((i) => i.instance_id === id)?.quality_profile_id ?? null;
      profile = artist?.quality_profile_id ?? 0;
      profiles = profileNames = list;
    } catch (e) {
      profileError = message(e);
    }
  }
  async function saveProfile(event: SubmitEvent) {
    event.preventDefault();
    if (!artist) return;
    savingProfile = true;
    profileError = '';
    try {
      await put(`/api/instances/${id}/artists/${artist.id}/quality-profile`, { quality_profile_id: profile });
      artist.quality_profile_id = profile;
      profileOpen = false;
      toast(`${artist.artist_name} now uses the ${profiles?.find((p) => p.id === profile)?.name} profile.`);
    } catch (e) {
      profileError = message(e);
    } finally {
      savingProfile = false;
    }
  }

  // LIB-38: search for a monitored album from its tile.
  let searchingId = $state<number | null>(null);
  async function searchAlbum(a: Album) {
    searchingId = a.id;
    try {
      await post(`/api/instances/${id}/albums/${a.id}/search`);
      toast(`Search finished for ${a.title}.`);
    } catch (e) {
      toast(message(e), false);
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
    reload={{ run: () => loadAll(true).catch((e) => toast(message(e), false)), busy: one.reloading || list.reloading }}>
    <div class="facts">
      {#if artist.status}<span class="badge muted">{artist.status}</span>{/if}
      <MonitorToggle bind:monitored={artist.monitored} url={`/api/instances/${id}/artists/${artist.id}/monitored`} />
      {#if artist.statistics}<span class="muted small">{artist.statistics.track_file_count} / {artist.statistics.track_count} tracks downloaded</span>{/if}
      {#if skipping}<span class="badge muted">Skipped in shuffle</span>{/if}
      {#if profileName}<span class="muted small">Quality profile: {profileName}</span>{/if}
      {#if artistRating.n}<span class="small rated">★ {artistRating.avg.toFixed(1)} <span class="muted">average · {artistRating.n} songs rated</span></span>{/if}<!-- RATE-02 -->
    </div>
    {#if artist.overview}<p class="overview">{artist.overview}</p>{/if}
    <div class="icon-row tight">
      {#if artist.statistics?.track_file_count}
        <IconButton plain icon={icons.play} text="Play all" label={`Play all of ${artist.artist_name}'s downloaded tracks`} busy={loadingTracks}
          onclick={() => playAll(false)} />
        <IconButton plain icon={icons.shuffle} text="Shuffle" label={`Shuffle all of ${artist.artist_name}'s downloaded tracks`}
          disabled={loadingTracks} onclick={() => playAll(false, true)} />
        <IconButton plain icon={icons.queue} text="Queue all" label={`Add all of ${artist.artist_name}'s downloaded tracks to the queue`}
          disabled={loadingTracks} onclick={() => playAll(true)} />
        {#if albums.some((a) => a.encodable)}
          <IconButton plain icon={icons.encode} text="Encode artist" label={`Encode ${artist.artist_name}'s tracks that don't match the encoding settings to ${encoding.format.toUpperCase()}`}
            busy={encodingArtist} onclick={encodeArtist} />
        {/if}
      {/if}
      <span class:skipping>
        <IconButton plain icon={icons.skipArtist} text={skipping ? 'Skipped in shuffle' : 'Skip in shuffle'} onclick={() => toggleArtist(id, Number(artistId), artist!.artist_name)}
          label={skipping ? `Shuffle and continuous play skip ${artist.artist_name}. Stop skipping` : `Skip ${artist.artist_name} in Shuffle and continuous play`} />
      </span>
      <IconButton plain icon={icons.sliders} text="Quality profile" label={`Change ${artist.artist_name}'s quality profile`} onclick={openProfile} />
    </div>
  </LibraryHead>
  <div class="section-head"><h2>Albums</h2><UnmonitoredToggle /></div>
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
          {#if a.encodable}
            <IconButton plain icon={icons.encode} label={`Encode ${a.title} to ${encoding.format.toUpperCase()}`} busy={encodingId === a.id}
              disabled={encodingId !== null && encodingId !== a.id} onclick={() => encodeAlbum(a)} />
          {/if}
        </div>
      </div>
    {/each}
  </div>
  <Modal bind:open={profileOpen} title="Quality profile">
    <form onsubmit={saveProfile}>
      {#if profiles}
        <label>Quality profile for {artist.artist_name}
          <select bind:value={profile} disabled={savingProfile}>
            {#each profiles as p (p.id)}<option value={p.id}>{p.name}</option>{/each}
          </select>
        </label>
        <p class="muted small">Lidarr uses it for this artist's next downloads. Files you already have are not changed.</p>
        {#if searchProfile !== null && profile !== searchProfile}
          <p class="warn small">This Lidarr has a quality profile for searches ({profiles.find((p) => p.id === searchProfile)?.name ?? `profile ${searchProfile}`}), so RnHuntarr's next search for this artist moves it back to that one.
            Change that on the <a href="/apps/lidarr">Lidarr settings page</a>.</p>
        {/if}
      {:else if !profileError}<p class="muted small" role="status">Loading…</p>{/if}
      {#if profileError}<p class="error small" role="alert">{profileError}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (profileOpen = false)}>Cancel</button>
        <button class="primary" disabled={!profiles || savingProfile || !profile || profile === artist.quality_profile_id}>Save</button>
      </div>
    </form>
  </Modal>
  {#if !visible(albums).length}<p class="muted">{albums.length ? 'No monitored albums.' : 'No albums.'}</p>{/if}
{/if}

<style>
  .skipping :global(.icon-btn) { color: var(--accent); }
  .rated { color: #ffc83d; }
  .warn { color: var(--warning); }
  .album { display: flex; flex-direction: column; gap: 0.2rem; min-width: 0; }
</style>
