<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { onDestroy } from 'svelte';
  import { get, post, put, message } from '../../lib/api';
  import { BatchSearch } from '../../lib/batchSearch.svelte';
  import { Picker } from '../../lib/pick.svelte';
  import { pickPage } from '../../lib/pick';
  import { toast } from '../../lib/toast.svelte';
  import { Downloads } from '../../lib/downloads.svelte';
  import { encoding, toastQueued } from '../../lib/encoding.svelte';
  import { searchNote, type SearchAnswer } from '../../lib/history';
  import { cover, albumState, showStatus, albumOrderKey, albumOrders, matches, neighbours, savedAlbumOrder, savedGallerySort, sortAlbums, sortGallery, toggleFavorite, type Album, type ArrImage, type LidarrStats } from '../../lib/library';
  import { bytes } from '../../lib/sabnzbd';
  import TitleSwitcher, { type Choice } from '../../components/TitleSwitcher.svelte';
  import AddToPlaylist from '../../components/AddToPlaylist.svelte';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import Overview from '../../components/Overview.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import QualityProfile from '../../components/QualityProfile.svelte';
  import * as icons from '../../lib/icons';
  import { playNow, enqueue, type QueueItem } from '../../lib/player.svelte';
  import { artistSongs, shufflePlay, toSaved } from '../../lib/savedTracks';
  import { Cached, worst } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import { favoritesOnly, filters, gaps, missingOnly, sorts } from './LidarrArtists.svelte';
  import { isAlbumSkipped, isArtistSkipped, loadSkipped, toggleArtist } from '../../lib/skipped.svelte';
  import { loadRatings, ratedIn, summary } from '../../lib/ratings.svelte';
  import Count from '../../components/Count.svelte';
  import { formatCount } from '../../lib/count';

  // LIB-06: one artist: details, then the albums as a gallery of covers.
  interface Artist { favorite: boolean; id: number; artist_name: string; status: string | null; monitored: boolean; overview: string | null; statistics: LidarrStats | null; images: ArrImage[] | null; link: string | null; quality_profile_id: number }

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
  const downloads = new Downloads('lidarr', () => id, (d) => d.media_id === Number(artistId), () => list.load(true)); // LIB-91
  // LIB-36, LIB-83: Prev and Next artist, in the library gallery's order, keeping its filter and the show-unmonitored choice.
  let artists = $state<{ favorite: boolean; id: number; artist_name: string; monitored: boolean; statistics?: LidarrStats | null; images: ArrImage[] | null }[] | null>(null);
  const all = new Cached<NonNullable<typeof artists>>(() => `/api/instances/${id}/artists`, (a) => (artists = a));
  $effect(() => {
    all.load().catch(() => {}); // only the buttons depend on it
  });
  const choices = $derived<Choice[] | null>(artists && artists.map((a) => ({ id: a.id, title: a.artist_name, image: cover(id, a.images, 'poster'), href: `/lidarr/${id}/${a.id}` }))); // LIB-101
  const around = $derived.by(() => {
    const shown = sortGallery(visible(artists ?? []).filter((a) => (matches(a.artist_name, filters[id] ?? '') && (!missingOnly[id] || gaps(a) > 0) && (!favoritesOnly[id] || a.favorite)) || String(a.id) === artistId), sorts[savedGallerySort('lidarr', sorts)]?.[1], (a) => a.artist_name);
    return neighbours(shown, artistId, 'artist', (a) => a.artist_name, (a) => `/lidarr/${id}/${a.id}`);
  });
  // PLAY-03: Play all / Queue all: the artist's downloaded tracks, oldest album first (the album list's order), each album
  // by disc and number. Fetched on click, so a big artist doesn't slow the page down.
  interface Track { id: number; title: string | null; track_file_id: number; album_id: number }
  let loadingTracks = $state(false);

  async function allTracks(): Promise<QueueItem[]> {
    return artistSongs(id, artistId, artist?.artist_name ?? '', (albums ?? []).map((a) => ({ ...a, cover: cover(id, a.images, 'cover') })));
  }

  loadSkipped();
  const skipping = $derived(isArtistSkipped(id, Number(artistId))); // SKIP-01

  // LIB-38: shuffle plays all the artist's downloaded tracks in a random order, like an artist radio.
  async function playAll(add: boolean, shuffle = false) {
    loadingTracks = true;
    try {
      const items = await allTracks();
      if (shuffle && items.length) return await shufflePlay(items.filter((i) => !isAlbumSkipped(id, i.albumId)), false); // SKIP-02
      if (!items.length) toast('No downloaded tracks to play.', false);
      else if (add) {
        enqueue(items);
        toast(`Added ${formatCount(items.length)} ${items.length === 1 ? 'track' : 'tracks'} to the queue.`);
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
    return r.n ? `★ ${r.avg.toFixed(1)} · ${formatCount(r.n)} rated` : '';
  };

  // Downloaded is the usual case, so only the others get a badge on the cover.
  const badge = (a: Album) => downloads.tile((d) => d.part_id === a.id) ?? (albumState(a)[0] === 'Downloaded' ? null : albumState(a));
  // ENC-11 / ENC-26: Encode is offered for an album with files not in the encoding format and quality.
  let encodingId = $state<number | null>(null);
  async function encodeAlbum(a: Album) {
    encodingId = a.id;
    try {
      const r = await post<{ queued: number }>(`/api/instances/${id}/albums/${a.id}/encode`);
      toastQueued(r.queued, `Queued ${formatCount(r.queued)} ${r.queued === 1 ? 'track' : 'tracks'} of ${a.title} to encode.`, `Nothing to encode in ${a.title}: every track matches the encoding settings or is queued already.`);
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
      toastQueued(r.queued, `Queued ${formatCount(r.queued)} ${r.queued === 1 ? 'track' : 'tracks'} of ${artist?.artist_name} to encode.`, `Nothing to encode for ${artist?.artist_name}: every track matches the encoding settings or is queued already.`);
    } catch (e) {
      toast(message(e), false);
    } finally {
      encodingArtist = false;
    }
  }

  // LIB-55: change the artist's quality profile. LIB-57: its name, in the head.
  let profileOpen = $state(false);
  let profileName = $state('');

  // LIB-38: search for a monitored album from its tile.
  let searchingId = $state<number | null>(null);
  async function searchAlbum(a: Album) {
    searchingId = a.id;
    try {
      toast(searchNote(a.title, await post<SearchAnswer>(`/api/instances/${id}/albums/${a.id}/search`)));
    } catch (e) {
      toast(message(e), false);
    } finally {
      searchingId = null;
    }
  }

  // LIB-85: ticked albums, searched for, encoded or (un)monitored one after another. What was searched or encoded is unticked, so what fails stays.
  const picker = new Picker();
  const batch = new BatchSearch();
  onDestroy(batch.stop); // leaving the page
  let doing = $state('');
  let order = $state(savedAlbumOrder(albumOrderKey, 'oldest')); // LIB-102
  $effect(() => localStorage.setItem(albumOrderKey, order));
  const shown = $derived(sortAlbums(visible(albums ?? []), order));
  const picked = $derived(shown.filter((a) => picker.ids.has(a.id)));
  const toSearch = $derived(picked.filter((a) => a.monitored));
  const toEncode = $derived(picked.filter((a) => a.encodable));
  const untick = (a: Album) => (picker.ids = new Set([...picker.ids].filter((k) => k !== a.id)));
  async function runPicked(what: string, rows: Album[], did: string, act: (a: Album) => Promise<unknown>) {
    doing = what;
    await batch.run(rows, act, (n) => `${formatCount(n)} album${n === 1 ? '' : 's'}`, did);
    await list.load().catch((e) => toast(message(e), false));
  }
  const searchPicked = () => runPicked('Searching', toSearch, 'searched', async (a) => {
    const r = await post<SearchAnswer>(`/api/instances/${id}/albums/${a.id}/search`);
    untick(a);
    return r;
  });
  const encodePicked = () => runPicked('Queuing', toEncode, 'queued to encode', async (a) => {
    if (!(await post<{ queued: number }>(`/api/instances/${id}/albums/${a.id}/encode`)).queued) throw new Error(`${a.title} is already encoded or queued.`);
    untick(a);
  });
  const monitorPicked = (monitored: boolean) => runPicked('Changing', picked.filter((a) => a.monitored !== monitored), monitored ? 'monitored' : 'unmonitored',
    (a) => put(`/api/instances/${id}/albums/${a.id}/monitored`, { monitored }));

  // LIB-78: one search for everything the artist is missing. Lidarr skips an unmonitored artist, so there's no button then.
  const lacking = $derived(!!artist?.monitored && !!albums?.some((a) => a.monitored && ['Missing', 'Partial'].includes(albumState(a)[0])));
  let searchingAll = $state(false);
  async function searchMissing() {
    const name = artist?.artist_name;
    searchingAll = true;
    try {
      toast(searchNote(name ?? 'the artist', await post<SearchAnswer>(`/api/instances/${id}/artists/${artistId}/search-missing`)));
    } catch (e) {
      toast(message(e), false);
    } finally {
      searchingAll = false;
    }
  }

  // ENC-08: the files' format in the corner, to spot albums worth re-encoding.
  const format = (a: Album) => (!a.qualities?.length ? '' : a.qualities.length === 1 ? a.qualities[0] : 'Mixed');
</script>

{#if error}
  <LoadError text={error} title={artist?.artist_name ?? 'Artist'} crumbs={[['Lidarr library', `/lidarr/${id}`]]} />
{:else if artist === null || albums === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  <CacheNotice meta={worst(one.meta, list.meta)} app="Lidarr" />
  <LibraryHead crumbs={[['Lidarr library', `/lidarr/${id}`]]} title={artist.artist_name} src={cover(id, artist.images, 'poster')} square link={['Lidarr', artist.link]}
    prev={around.prev} next={around.next}
    reload={{ run: () => loadAll(true).catch((e) => toast(message(e), false)), busy: one.reloading || list.reloading }}>
    <div class="facts">
      {#if artist.status}<span class="badge {showStatus(artist.status)[1]}">{showStatus(artist.status)[0]}</span>{/if}
      {#if skipping}<span class="badge muted">Skipped in shuffle</span>{/if}
      {#if artistRating.n}<span class="small rated">★ {artistRating.avg.toFixed(1)} <span class="muted">average · <Count n={artistRating.n} /> songs rated</span></span>{/if}<!-- RATE-02 -->
    </div>
    <dl class="summary">
      {#if artist.statistics}
        <div class={artist.statistics.track_file_count >= artist.statistics.track_count ? 'good' : 'warn'}><dt>Tracks</dt><dd><Count n={artist.statistics.track_file_count} /> / <Count n={artist.statistics.track_count} /></dd></div>
        <div><dt>Size</dt><dd>{artist.statistics.size_on_disk ? bytes(artist.statistics.size_on_disk) : '—'}</dd></div>
      {/if}
      <div class="upgrades"><dt>Quality profile</dt><dd>{profileName || '—'}</dd></div>
    </dl>
    {#if artist.overview}<Overview text={artist.overview} />{/if}
    {#snippet current()}
      {#if artist}<TitleSwitcher title={artist.artist_name} current={artist.id} {choices} load={() => all.load()} noun="artist" />{/if}
    {/snippet}
    {#snippet actions()}
      {#if artist && albums}
        {#if artist.statistics?.track_file_count}
          <IconButton labelled icon={icons.play} text="Play all" label={`Play all of ${artist.artist_name}'s downloaded tracks`} busy={loadingTracks}
            onclick={() => playAll(false)} />
          <IconButton labelled icon={icons.shuffle} text="Shuffle" label={`Shuffle all of ${artist.artist_name}'s downloaded tracks`}
            disabled={loadingTracks} onclick={() => playAll(false, true)} />
          <IconButton labelled icon={icons.queue} text="Queue all" label={`Add all of ${artist.artist_name}'s downloaded tracks to the queue`}
            disabled={loadingTracks} onclick={() => playAll(true)} />
          <!-- QUEUE-20 -->
          <AddToPlaylist labelled text="Add to playlist" label={`Add all of ${artist.artist_name}'s downloaded tracks to a playlist`} songs={async () => (await allTracks()).map((t) => toSaved(t)!)} />
        {/if}
        {#if lacking}
          <IconButton labelled icon={icons.search} text="Search missing" label={`Search missing: ${artist.artist_name}'s monitored albums that are out and aren't complete`} busy={searchingAll} onclick={searchMissing} />
        {/if}
        <MonitorToggle button bind:monitored={artist.monitored} url={`/api/instances/${id}/artists/${artist.id}/monitored`} />
        {#if artist.statistics?.track_file_count && albums.some((a) => a.encodable)}
          <IconButton labelled icon={icons.encode} text="Encode artist" label={`Encode ${artist.artist_name}'s tracks that don't match the encoding settings to ${encoding.format.toUpperCase()}`}
            busy={encodingArtist} onclick={encodeArtist} />
        {/if}
        <IconButton labelled icon={artist.favorite ? icons.liked : icons.like} text={artist.favorite ? 'Unfavourite' : 'Favourite'}
          label={artist.favorite ? `Unfavourite ${artist.artist_name}` : `Favourite ${artist.artist_name}`} onclick={() => toggleFavorite(id, 'artists', artist!)} />
        <IconButton labelled on={skipping} tone="warn" icon={icons.skipArtist} text={skipping ? 'Skipped in shuffle' : 'Skip in shuffle'} onclick={() => toggleArtist(id, Number(artistId), artist!.artist_name)}
          label={skipping ? `Shuffle and continuous play skip ${artist.artist_name}. Stop skipping` : `Skip ${artist.artist_name} in Shuffle and continuous play`} />
        <IconButton labelled icon={icons.sliders} text="Change quality" label={`Change ${artist.artist_name}'s quality profile`} onclick={() => (profileOpen = true)} />
      {/if}
    {/snippet}
  </LibraryHead>
  <div class="section-head"><h2>Albums</h2>
    {#if shown.length || picker.on}<button type="button" class="link small select" disabled={!!batch.progress} onclick={() => picker.toggle()}>{picker.on ? 'Done' : 'Select'}</button>{/if}
    {#if shown.length > 1}
      <select aria-label="Sort albums" bind:value={order}>
        {#each Object.entries(albumOrders) as [key, label] (key)}<option value={key}>{label}</option>{/each}
      </select>
    {/if}
    <UnmonitoredToggle /></div>
  {#if picker.on}
    <div class="bulk pick" role="toolbar" aria-label="Selected albums">
      {#if batch.progress}
        <span class="spinner" aria-hidden="true"></span>
        <strong class="small" role="status">{doing} <Count n={batch.progress.at} /> of <Count n={batch.progress.of} />…</strong>
        <button type="button" class="small" onclick={batch.stop}>Stop after this one</button>
      {:else}
        <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
        <button type="button" class="link small" disabled={!shown.length} onclick={() => (picker.ids = pickPage(picker.ids, shown.map((a) => a.id)))}>{shown.length && picked.length === shown.length ? 'Select none' : 'Select all'}</button>
        <IconButton labelled icon={icons.search} text="Search" label="Search for the selected albums that are monitored, one after another" disabled={!toSearch.length} onclick={searchPicked} />
        {#if encoding.enabled}
          <IconButton labelled icon={icons.encode} text="Encode" label={`Encode the selected albums' tracks that don't match the encoding settings to ${encoding.format.toUpperCase()}`} disabled={!toEncode.length} onclick={encodePicked} />
        {/if}
        <IconButton labelled icon={icons.monitored} text="Monitor" label="Monitor the selected albums" disabled={picked.every((a) => a.monitored)} onclick={() => monitorPicked(true)} />
        <IconButton labelled icon={icons.unmonitored} text="Unmonitor" label="Stop monitoring the selected albums" disabled={!picked.some((a) => a.monitored)} onclick={() => monitorPicked(false)} />
        <button type="button" class="link small" onclick={() => picker.toggle()}>Done</button>
      {/if}
    </div>
  {/if}
  <div class="gallery small-tiles">
    {#each shown as a (a.id)}
      <div class="album">
        <PosterTile href={`/lidarr/${id}/${artist.id}/${a.id}`} src={cover(id, a.images, 'cover')} title={a.title} square
          subtitle={[a.album_type, a.release_date?.slice(0, 4)].filter(Boolean).join(' · ')} badge={badge(a)} corner={format(a)} detail={albumRating(a)}
          onpick={picker.on ? (e) => { if (!batch.progress) picker.pick(shown.map((x) => x.id), a.id, e.shiftKey); } : undefined} picked={picker.on && picker.ids.has(a.id)}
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
  <QualityProfile {id} app="Lidarr" noun="artist" name={artist.artist_name} url={`/api/instances/${id}/artists/${artist.id}`} reload={() => one.load(true)}
    bind:open={profileOpen} bind:current={artist.quality_profile_id} bind:label={profileName} />
  {#if !shown.length}<p class="muted">{albums.length ? 'No monitored albums.' : 'No albums.'}</p>{/if}
{/if}

<style>
  .rated { color: #ffc83d; }
  .pick { position: sticky; top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + 0.25rem); z-index: 6; } /* in view while the gallery scrolls */
  .select { margin-right: auto; }
  .album { display: flex; flex-direction: column; gap: 0.2rem; min-width: 0; }
</style>
