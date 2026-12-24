<script lang="ts">
  import LoadError from '../../components/LoadError.svelte';
  import { toast } from '../../lib/toast.svelte';
  import { api, get, post, message } from '../../lib/api';
  import { cover, day, albumState, neighbours, albumOrderKey, savedAlbumOrder, sortAlbums, type Album } from '../../lib/library';
  import { visible } from '../../lib/libraryPrefs.svelte';
  import { lasts } from '../../lib/media';
  import * as icons from '../../lib/icons';
  import { openSongMenu, type SongAction } from '../../lib/songMenu.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';
  import IconButton from '../../components/IconButton.svelte';
  import Modal from '../../components/Modal.svelte';
  import ReleasePicker, { type ReleaseSearch } from '../../components/ReleasePicker.svelte';
  import { player, current, entry, playNow, enqueue } from '../../lib/player.svelte';
  import LikeButton from '../../components/LikeButton.svelte';
  import RatingStars from '../../components/RatingStars.svelte';
  import PlayCount from '../../components/PlayCount.svelte';
  import { isAlbumSkipped, loadSkipped, toggleAlbum } from '../../lib/skipped.svelte';
  import { summary } from '../../lib/ratings.svelte';
  import { Picker } from '../../lib/pick.svelte';
  import { pickPage } from '../../lib/pick';
  import SongBulk from '../../components/SongBulk.svelte';
  import AddToPlaylist from '../../components/AddToPlaylist.svelte';
  import { shufflePlay, toSaved } from '../../lib/savedTracks';
  import LyricsEditor from '../../components/LyricsEditor.svelte';
  import ProwlarrSearch from '../../components/ProwlarrSearch.svelte';
  import { bytes, type SabInstance } from '../../lib/sabnzbd';
  import { encoding, loadEncoding, toastQueued } from '../../lib/encoding.svelte';
  import { searchNote, type SearchAnswer } from '../../lib/history';
  import { Downloads } from '../../lib/downloads.svelte';
  import { Cached, worst } from '../../lib/cache.svelte';
  import CacheNotice from '../../components/CacheNotice.svelte';
  import Count from '../../components/Count.svelte';
  import { formatCount } from '../../lib/count';
  import { poller } from '../../lib/poll';

  // LIB-06: one album: its cover, then the tracks. LIB-13: search for it, and delete its track files. LIB-21: an interactive search, picking the release to grab.
  // PLAY-01/02: a downloaded track plays in the app-wide player (PlayerBar), with the album's next tracks queued after it;
  // tracks and the whole album can also be added to the end of the queue.
  interface Track { id: number; track_number: string | null; medium_number: number; title: string | null; duration: number; has_file: boolean;
    track_file_id: number; size: number | null; bitrate: string | null; quality: string | null;
    backup: { job_id: number; name: string; size: number | null } | null } // ENC-17: the original of an encoded file

  let { id, artistId, albumId }: { id: string; artistId: string; albumId: string } = $props();
  let artistName = $state('');
  let album = $state<Album | null>(null);
  let albums = $state.raw<Album[]>([]); // the artist's
  const around = $derived(neighbours(sortAlbums(visible(albums), savedAlbumOrder(albumOrderKey, 'oldest')), albumId, 'album', (a) => a.title, (a) => `/lidarr/${id}/${artistId}/${a.id}`)); // LIB-83
  let tracks = $state<Track[] | null>(null);
  let error = $state('');
  let picking = $state<ReleaseSearch | null>(null);

  // CACHE-02: painted from RnHuntarr's cache, then from Lidarr when that was stale. After an action the server has
  // invalidated what it touched, so load() is live (CACHE-04).
  const reads = [
    new Cached<{ artist_name: string }>(() => `/api/instances/${id}/artists/${artistId}`, (a) => (artistName = a.artist_name)),
    new Cached<Album[]>(() => `/api/instances/${id}/artists/${artistId}/albums`, (list) => {
      albums = list;
      album = list.find((x) => x.id === Number(albumId)) ?? null;
      error = album ? '' : 'This album is not in Lidarr.';
    }),
    new Cached<Track[]>(() => `/api/instances/${id}/albums/${albumId}/tracks`, (t) => (tracks = t)),
  ] as const;
  const load = (refresh = false) => Promise.all(reads.map((r) => r.load(refresh)));
  $effect(() => {
    load().catch((e) => (error = message(e)));
  });

  const downloads = new Downloads('lidarr', () => id, (d) => d.part_id === Number(albumId), () => load(true)); // LIB-87

  loadSkipped();
  const skipping = $derived(isAlbumSkipped(id, Number(albumId))); // SKIP-02

  // ENC-02 / ENC-05: queue the album to encode, or put back the originals of its encoded files.
  let encodeInfo = $state<{ queued: number; restorable: number } | null>(null);
  const loadEncodeInfo = () => get<{ queued: number; restorable: number }>(`/api/instances/${id}/albums/${albumId}/encoding`)
    .then((e) => {
      encodeInfo = e;
      if (e.queued) [following, quiet] = [true, 0];
    }).catch(() => {});
  // ENC-43: while tracks are queued, and for a minute after the last one: Lidarr then rescans the folder before it lists the new files
  let following = $state(false);
  let quiet = 0; // looks since nothing was queued
  const follow = poller(async () => {
    await Promise.all([loadEncodeInfo(), reads[2].load()]);
    if (!encodeInfo?.queued && ++quiet >= 6) following = false;
  }, 10_000);
  $effect(() => (following ? follow.start() : undefined));
  loadEncodeInfo();
  let encodingBusy = $state(false);
  let restoring = $state(false);

  async function encodeAlbum() {
    encodingBusy = true;
    try {
      const r = await post<{ queued: number }>(`/api/instances/${id}/albums/${albumId}/encode`);
      toastQueued(r.queued, `Queued ${formatCount(r.queued)} ${r.queued === 1 ? 'track' : 'tracks'} to encode.`, 'Nothing to encode: every track matches the encoding settings or is queued already.');
      loadEncoding().catch(() => {});
    } catch (err) {
      toast(message(err), false);
    } finally {
      encodingBusy = false;
      loadEncodeInfo();
    }
  }

  async function confirmRestore(event: SubmitEvent) {
    event.preventDefault();
    restoring = false;
    encodingBusy = true;
    try {
      const r = await post<{ restored: number }>(`/api/instances/${id}/albums/${albumId}/restore`);
      toast(`Restored ${formatCount(r.restored)} original ${r.restored === 1 ? 'file' : 'files'}. Lidarr is rescanning the folder.`);
    } catch (err) {
      toast(message(err), false);
    } finally {
      encodingBusy = false;
      loadEncodeInfo();
    }
  }

  // ENC-17: put back one track's original, from its row under the encoded track.
  let restoringJob = $state(0);
  let askingTrack = $state<Track | null>(null); // ENC-39
  async function restoreOne(t: Track) {
    if (!t.backup) return;
    restoringJob = t.backup.job_id;
    try {
      await post(`/api/encoding/jobs/${t.backup.job_id}/restore`);
      toast(`Restored the original of ${t.title ?? 'the track'}. Lidarr is rescanning the folder.`);
      await load();
    } catch (err) {
      toast(message(err), false);
    } finally {
      restoringJob = 0;
      loadEncodeInfo();
    }
  }

  // PSRCH-11: Lidarr only searches for whole albums, so a missing track is searched for in Prowlarr and sent to the primary
  // SABnzbd; offered when both are set up, as on Home (PSRCH-01).
  let sab = $state<SabInstance | null>(null);
  let finding = $state<Track | null>(null);
  Promise.all([get<{ configured: boolean }>('/api/prowlarr/status'), get<SabInstance[]>('/api/sabnzbd/instances')])
    .then(([p, list]) => (sab = p.configured ? (list.find((i) => i.primary) ?? null) : null)).catch(() => {});
  // Release names leave out a trailing "(Remastered 2011)" or "[feat. …]".
  const trackQuery = (t: Track) => `${artistName} ${t.title?.replace(/(?<=\S)\s*[([][^)\]]*[)\]]\s*$/, '') ?? ''}`.trim().slice(0, 200);

  let searching = $state(false);

  async function search() {
    searching = true;
    try {
      toast(searchNote(album?.title ?? 'the album', await post<SearchAnswer>(`/api/instances/${id}/albums/${albumId}/search`)));
    } catch (err) {
      toast(message(err), false);
    } finally {
      searching = false;
    }
  }

  let deleting = $state(false);
  let deleteError = $state('');
  let busy = $state(false);

  async function confirmDelete(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    try {
      await api('DELETE', `/api/instances/${id}/albums/${albumId}/files`);
      toast('Deleted the album\'s files.');
      deleting = false;
      await load(); // Lidarr may also unmonitor it, depending on its settings
    } catch (err) {
      if (deleting) deleteError = message(err);
      else toast(message(err), false);
    } finally {
      busy = false;
    }
  }

  const playable = $derived(tracks?.filter((t) => t.has_file && t.track_file_id > 0) ?? []);
  // QUEUE-22: ticked tracks, of those that can be played
  const picker = new Picker();
  const order = $derived(playable.map((t) => t.id));
  // RATE-02: the album's rating, from the user's ratings of its downloaded tracks.
  const downloaded = $derived((tracks ?? []).filter((t) => t.has_file));
  const rated = $derived(summary(id, downloaded.map((t) => t.id)));
  const toItem = (t: Track) => entry({
    instanceId: id, trackFileId: t.track_file_id, trackId: t.id, artistId: Number(artistId), albumId: Number(albumId), title: t.title ?? 'Track', artist: artistName, album: album?.title ?? '',
    albumUrl: `/lidarr/${id}/${artistId}/${albumId}`, cover: album ? cover(id, album.images, 'cover') : null,
  });
  // The track the player is on, if it's one of this album's.
  const playingHere = (t: Track) => current()?.instanceId === id && current()?.trackFileId === t.track_file_id;

  let lyricsOf = $state<Track | null>(null); // LYR-03
  const extras = (t: Track): SongAction[] => [{ label: 'Lyrics…', run: () => (lyricsOf = t) }];

  // Play on a track: the album from that track on becomes the queue; on the playing track: pause / resume.
  function play(t: Track) {
    if (playingHere(t)) player.paused = !player.paused;
    else playNow(playable.map(toItem), playable.indexOf(t));
  }
  function queued(text: string) {
    toast(text);
  }

  const length = (ms: number) => {
    const s = Math.round(ms / 1000);
    return ms > 0 ? `${Math.floor(s / 60)}:${String(s % 60).padStart(2, '0')}` : '—';
  };
  const discs = $derived(new Set(tracks?.map((t) => t.medium_number)).size);
</script>

{#if error}
  <LoadError text={error} title={album?.title ?? 'Album'} crumbs={[['Lidarr library', `/lidarr/${id}`], [artistName || 'Artist', `/lidarr/${id}/${artistId}`]]} />
{:else if album === null || tracks === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {@const [label, tone] = albumState(album)}
  {@const download = downloads.badge()}
  <CacheNotice meta={worst(...reads.map((r) => r.meta))} app="Lidarr" />
  <LibraryHead crumbs={[['Lidarr library', `/lidarr/${id}`], [artistName, `/lidarr/${id}/${artistId}`]]} title={album.title}
    src={cover(id, album.images, 'cover')} square link={['Lidarr', album.link]} prev={around.prev} next={around.next}
    reload={{ run: () => load(true).catch((e) => toast(message(e), false)), busy: reads.some((r) => r.reloading) }}>
    <div class="facts">
      <span class="muted">{[album.album_type, day(album.release_date), lasts(Math.round(tracks.reduce((n, t) => n + t.duration, 0) / 60_000))].filter(Boolean).join(' · ')}</span>
      {#if !download || label === 'Downloaded' || label === 'Partial'}<span class="badge {tone}">{label}</span>{/if}
      {#if download}<span class="badge {download.tone}" title={download.title || undefined}>{download.label}</span>{/if}
      {#if skipping}<span class="badge muted">Skipped in shuffle</span>{/if}
      {#if rated.n}<span class="small rated">★ {rated.avg.toFixed(1)} <span class="muted">average · <Count n={rated.n} /> of <Count n={downloaded.length} /> rated</span></span>{/if}<!-- RATE-02 -->
    </div>
    <dl class="summary">
      <div class={tracks.every((t) => t.has_file) ? 'good' : 'warn'}><dt>Tracks</dt><dd><Count n={tracks.filter((t) => t.has_file).length} /> / <Count n={tracks.length} /></dd></div>
      {#if album.statistics?.size_on_disk}<div><dt>Size</dt><dd>{bytes(album.statistics.size_on_disk)}</dd></div>{/if}
    </dl>
    {#snippet actions()}
      {#if album && tracks}
        {#if playable.length}
          <IconButton labelled icon={icons.play} text="Play" label={`Play ${album.title}`} onclick={() => playNow(playable.map(toItem))} />
          <IconButton labelled icon={icons.shuffle} text="Shuffle" label={`Shuffle ${album.title}`} onclick={() => shufflePlay(playable.map(toItem), false)} />
        {/if}
        <IconButton labelled icon={icons.search} tone="primary" text="Search" label={`Search for ${album.title}`} busy={searching} onclick={search} />
        <IconButton labelled icon={icons.releases} text="Pick release" label={`Interactive search for ${album.title}: pick the release`}
          onclick={() => album && (picking = { url: `/api/instances/${id}/albums/${album.id}/releases`, title: `${artistName} – ${album.title}`, what: album.title })} />
        <MonitorToggle button bind:monitored={album.monitored} url={`/api/instances/${id}/albums/${album.id}/monitored`} />
        {#if playable.length}
          <IconButton labelled icon={icons.queue} text="Queue" label={`Add ${album.title} to the queue`}
            onclick={() => { enqueue(playable.map(toItem)); queued(`Added ${formatCount(playable.length)} ${playable.length === 1 ? 'track' : 'tracks'} to the queue.`); }} />
          <AddToPlaylist labelled text="Add to playlist" label={`Add ${album.title} to a playlist`} songs={() => playable.map((t) => toSaved(toItem(t))!)} />
          <IconButton labelled icon={icons.saveFile} text="Download" label={`Download ${album.title} as a zip`} href={`/api/instances/${id}/albums/${albumId}/download`} />
          {#if encoding.enabled}
            <IconButton labelled icon={icons.encode} text="Encode" label={`Encode ${album.title}${encodeInfo?.queued ? ` (${formatCount(encodeInfo.queued)} queued)` : ''}`} busy={encodingBusy} onclick={encodeAlbum} />
          {/if}
        {/if}
        {#if encodeInfo?.restorable}
          <IconButton labelled icon={icons.restore} text="Restore" label={`Restore the ${formatCount(encodeInfo.restorable)} original files of ${album.title}`} disabled={encodingBusy}
            onclick={() => (restoring = true)} />
        {/if}
        <IconButton labelled on={skipping} tone="warn" icon={icons.skipAlbum} text={skipping ? 'Skipped in shuffle' : 'Skip in shuffle'} onclick={() => toggleAlbum(id, Number(albumId), album!.title, Number(artistId), artistName)}
          label={skipping ? `Shuffle and continuous play skip ${album.title}. Stop skipping` : `Skip ${album.title} in Shuffle and continuous play`} />
        <IconButton labelled icon={icons.trash} text="Delete files" label={`Delete the files for ${album.title}`} tone="danger" disabled={!tracks.some((t) => t.has_file)}
          onclick={() => { deleteError = ''; deleting = true; }} />
      {/if}
    {/snippet}
  </LibraryHead>
  <SongBulk items={playable.filter((t) => picker.ids.has(t.id)).map(toItem)} onclear={() => picker.clear()} />
  <div class="card table-wrap">
    <table class="stack">
      <thead><tr><th class="tick">{#if order.length}<input type="checkbox" checked={order.every((k) => picker.ids.has(k))} onclick={() => (picker.ids = pickPage(picker.ids, order))} aria-label="Select every downloaded track" />{/if}</th><th class="play" aria-label="Play"></th><th>#</th><th>Title</th><th>Rating</th><th>Plays</th><th>Length</th><th>Quality</th><th>Bitrate</th><th>Size</th><th>Status</th><th aria-label="Actions"></th></tr></thead>
      <tbody>
        {#each tracks as t (t.id)}
          {@const here = playingHere(t)}
          {@const on = here && !player.paused}
          <tr class:current={here} oncontextmenu={(e) => t.has_file && t.track_file_id > 0 && openSongMenu(e, toItem(t), extras(t))}>
            <td class="tick">{#if t.has_file && t.track_file_id > 0}<input type="checkbox" checked={picker.ids.has(t.id)} onclick={(e) => picker.pick(order, t.id, e.shiftKey)} aria-label={`Select ${t.title ?? 'this track'}`} />{/if}</td>
            <td class="play">
                {#if t.has_file && t.track_file_id > 0}
                  <IconButton plain icon={on ? icons.pause : icons.play} label={`${on ? 'Pause' : 'Play'} ${t.title ?? 'this track'}`} onclick={() => play(t)} />
                {:else if sab && t.title && !t.has_file}
                  <IconButton plain icon={icons.search} label={`Search Prowlarr for ${t.title}`} onclick={() => (finding = t)} />
                {/if}
            </td>
            <td class="num muted">{discs > 1 ? `${t.medium_number}-` : ''}{t.track_number ?? ''}</td>
            <td class="primary">{#if t.has_file && t.track_file_id > 0}<button type="button" class="song-title" tabindex="-1" onclick={() => play(t)}>{t.title ?? ''}</button>{:else}{t.title ?? ''}{/if}</td><!-- PLAY-38 -->
            <td class="rate">{#if t.has_file && t.track_file_id > 0}<RatingStars item={toItem(t)} onerror={(text) => toast(text, false)} />{/if}</td><!-- RATE-02 -->
            <td class="muted" data-label={t.has_file ? 'Plays' : undefined}>{#if t.has_file && t.track_file_id > 0}<PlayCount item={toItem(t)} />{/if}</td><!-- PLAY-29 -->
            <td class="muted">{length(t.duration)}</td>
            <td class="muted">{t.quality ?? '—'}</td>
            <td class="muted">{t.bitrate ?? '—'}</td>
            <td class="muted">{t.size ? bytes(t.size) : '—'}</td>
            <td><span class="badge {t.has_file ? 'good' : 'bad'}">{t.has_file ? 'Downloaded' : 'Missing'}</span></td>
            <!-- LIB-51: everything else a track can do is in its ⋮ menu, so the title stays in sight -->
            <td class="acts">
              <span class="track-actions">
                {#if t.has_file && t.track_file_id > 0}<LikeButton item={toItem(t)} onerror={(text) => toast(text, false)} />{/if}
                <IconButton plain icon={icons.more} label={`More for ${t.title ?? 'this track'}`} onclick={(e) => openSongMenu(e, toItem(t), extras(t))} />
              </span>
            </td>
          </tr>
          {#if t.backup}
            <tr class="backup">
              <td></td>
              <td class="play"></td>
              <td></td>
              <td class="primary muted">↳ {t.backup.name}</td>
              <td></td>
              <td></td>
              <td></td>
              <td class="muted">{t.backup.name.split('.').pop()?.toUpperCase()}</td>
              <td></td>
              <td class="muted">{t.backup.size ? bytes(t.backup.size) : '—'}</td>
              <td><span class="badge">Original</span></td>
              <td class="acts">
                <span class="track-actions">
                  <IconButton plain icon={icons.restore} label={`Restore the original of ${t.title ?? 'this track'}`} busy={restoringJob === t.backup.job_id}
                    disabled={restoringJob !== 0 || encodingBusy} onclick={() => (askingTrack = t)} />
                  <IconButton plain icon={icons.saveFile} label={`Download the original of ${t.title ?? 'this track'}`} href={`/api/encoding/jobs/${t.backup.job_id}/backup`} />
                </span>
              </td>
            </tr>
          {/if}
        {:else}
          <tr><td colspan="12" class="muted">No tracks.</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}

<ReleasePicker instanceId={id} app="Lidarr" bind:search={picking} ongrabbed={(text) => toast(text)} />

<Modal wide bind:open={() => finding !== null, (v) => { if (!v) finding = null; }} title={`Search Prowlarr for ${finding?.title ?? ''}`}>
  {#if sab && finding}<ProwlarrSearch {sab} track={trackQuery(finding)} />{/if}
  <p class="muted small">Lidarr imports a download only from the SABnzbd category it watches, and may want a single track imported by hand.</p>
</Modal>

<Modal bind:open={() => lyricsOf !== null, (v) => { if (!v) lyricsOf = null; }} title={`Lyrics · ${lyricsOf?.title ?? ''}`}>
  {#if lyricsOf}<LyricsEditor track={toItem(lyricsOf)} duration={lyricsOf.duration / 1000} />{/if}
</Modal>

<Modal bind:open={restoring} title="Restore original files">
  <form onsubmit={confirmRestore}>
    <p>Put back the <Count n={encodeInfo?.restorable ?? 0} /> original files of <strong>{artistName} – {album?.title}</strong> from the backup folder?</p>
    <p class="muted small">The encoded files are deleted, and Lidarr rescans the album's folder.</p>
    <div class="actions">
      <button type="button" onclick={() => (restoring = false)}>Cancel</button>
      <button class="danger">Restore</button>
    </div>
  </form>
</Modal>

<Modal bind:open={() => askingTrack !== null, (v) => { if (!v) askingTrack = null; }} title="Restore original file">
  <form onsubmit={(e) => { e.preventDefault(); const t = askingTrack; askingTrack = null; if (t) restoreOne(t); }}>
    <p>Put back the original of <strong>{askingTrack?.title ?? 'this track'}</strong> from the backup folder?</p>
    <p class="muted small">The encoded file is deleted, and Lidarr rescans the album's folder.</p>
    <div class="actions">
      <button type="button" onclick={() => (askingTrack = null)}>Cancel</button>
      <button class="danger">Restore</button>
    </div>
  </form>
</Modal>

<Modal bind:open={deleting} title="Delete album files">
  <form onsubmit={confirmDelete}>
    <p>Delete the files for <strong>{artistName} – {album?.title}</strong> (<Count n={tracks?.filter((t) => t.has_file).length ?? 0} /> tracks)?</p>
    <p class="muted small">Lidarr deletes the files from disk (or moves them to its recycle bin, if one is set). The album stays in Lidarr. This cannot be undone here.</p>
    {#if deleteError}<p class="error small" role="alert">{deleteError}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (deleting = false)}>Cancel</button>
      <button class="danger" disabled={busy}>Delete</button>
    </div>
  </form>
</Modal>

<style>
  .play, .acts { width: 1%; white-space: nowrap; }
  .acts { text-align: right; }
  .track-actions { display: inline-flex; }
  .tick { width: 1%; }
  .tick input { margin: 0; vertical-align: middle; }
  .rate { width: 1%; white-space: nowrap; }
  .rated { color: #ffc83d; }
  tr.backup td { border-top: none; font-size: 0.9em; }
  /* LIB-51: on a phone, play, the title and the menu share a line; the details flow under it */
  @media (max-width: 600px) {
    table.stack td { order: 1; }
    table.stack td.tick, table.stack td.play, table.stack td.primary, table.stack td.acts { order: 0; }
    table.stack td.primary { flex: 1 1 calc(100% - 12rem); }
    table.stack .num::before { content: 'Track '; }
  }
</style>
