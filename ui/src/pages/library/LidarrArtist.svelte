<script lang="ts">
  import { get, message } from '../../lib/api';
  import { cover, albumState, type Album, type ArrImage, type LidarrStats } from '../../lib/library';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';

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
  // Downloaded is the usual case, so only the others get a badge on the cover.
  const badge = (a: Album) => (albumState(a)[0] === 'Downloaded' ? null : albumState(a));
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
  </LibraryHead>
  <div class="section-head"><h2>Albums</h2><UnmonitoredToggle /></div>
  <div class="gallery small-tiles">
    {#each visible(albums) as a (a.id)}
      <PosterTile href={`/lidarr/${id}/${artist.id}/${a.id}`} src={cover(id, a.images, 'cover')} title={a.title} square
        subtitle={[a.album_type, a.release_date?.slice(0, 4)].filter(Boolean).join(' · ')} badge={badge(a)} />
    {/each}
  </div>
  {#if !visible(albums).length}<p class="muted">{albums.length ? 'No monitored albums.' : 'No albums.'}</p>{/if}
{/if}
