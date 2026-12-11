<script lang="ts">
  import { get, message } from '../../lib/api';
  import { cover, date, albumState, type Album } from '../../lib/library';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';

  // LIB-06: one album: its cover, then the tracks.
  interface Track { id: number; track_number: string | null; medium_number: number; title: string | null; duration: number; has_file: boolean }

  let { id, artistId, albumId }: { id: string; artistId: string; albumId: string } = $props();
  let artistName = $state('');
  let album = $state<Album | null>(null);
  let tracks = $state<Track[] | null>(null);
  let error = $state('');

  $effect(() => {
    Promise.all([
      get<{ artist_name: string }>(`/api/instances/${id}/artists/${artistId}`),
      get<Album[]>(`/api/instances/${id}/artists/${artistId}/albums`),
      get<Track[]>(`/api/instances/${id}/albums/${albumId}/tracks`),
    ])
      .then(([a, list, t]) => {
        artistName = a.artist_name;
        album = list.find((x) => x.id === Number(albumId)) ?? null;
        tracks = t;
        if (!album) error = 'This album is not in Lidarr.';
      })
      .catch((e) => (error = message(e)));
  });

  const length = (ms: number) => (ms > 0 ? `${Math.floor(ms / 60000)}:${String(Math.round((ms % 60000) / 1000)).padStart(2, '0')}` : '—');
  const discs = $derived(new Set(tracks?.map((t) => t.medium_number)).size);
</script>

{#if error}
  <p class="error">{error}</p>
{:else if album === null || tracks === null}
  <p class="muted">Loading…</p>
{:else}
  {@const [label, tone] = albumState(album)}
  <LibraryHead crumbs={[['Lidarr library', `/lidarr/${id}`], [artistName, `/lidarr/${id}/${artistId}`]]} title={album.title}
    src={cover(id, album.images, 'cover')} square link={['Lidarr', album.link]}>
    <div class="facts">
      <span class="muted">{[album.album_type, date(album.release_date)].filter(Boolean).join(' · ')}</span>
      <span class="badge {tone}">{label}</span>
      <MonitorToggle bind:monitored={album.monitored} url={`/api/instances/${id}/albums/${album.id}/monitored`} />
    </div>
    <p class="muted small">{tracks.filter((t) => t.has_file).length} / {tracks.length} tracks downloaded</p>
  </LibraryHead>
  <div class="card">
    <table>
      <thead><tr><th>#</th><th>Title</th><th>Length</th><th>Status</th></tr></thead>
      <tbody>
        {#each tracks as t (t.id)}
          <tr>
            <td>{discs > 1 ? `${t.medium_number}-` : ''}{t.track_number ?? ''}</td>
            <td>{t.title ?? ''}</td>
            <td class="muted">{length(t.duration)}</td>
            <td><span class="badge {t.has_file ? 'good' : 'bad'}">{t.has_file ? 'Downloaded' : 'Missing'}</span></td>
          </tr>
        {:else}
          <tr><td colspan="4" class="muted">No tracks.</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}
