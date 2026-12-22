<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import IconButton from '../components/IconButton.svelte';
  import * as icons from '../lib/icons';
  import { date } from '../lib/library';
  import { skippedArtists, skippedAlbums, loadSkipped, toggleAlbum, toggleArtist } from '../lib/skipped.svelte';

  // SKIP-01/02: the artists or the albums skipped, each a list of its own in My Songs; each can be let back in.
  let { kind }: { kind: 'artists' | 'albums' } = $props();
  const artists = $derived(Object.values(skippedArtists).sort((a, b) => a.artist.localeCompare(b.artist)));
  const albums = $derived(Object.values(skippedAlbums).sort((a, b) => a.artist.localeCompare(b.artist) || a.album.localeCompare(b.album)));
</script>

{#await loadSkipped()}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:then error}
  {#if error}
    <LoadError text={error} />
  {:else if kind === 'artists'}
    {#if artists.length}
      <p class="muted small">Never picked by Shuffle or continuous play. You can still play and queue them yourself.</p>
      <div class="card table-wrap">
        <table>
          <thead><tr><th>Artist</th><th>Skipped</th><th aria-label="Actions"></th></tr></thead>
          <tbody>
            {#each artists as a (`${a.instance_id}:${a.artist_id}`)}
              <tr>
                <td><a href={`/lidarr/${a.instance_id}/${a.artist_id}`}>{a.artist || 'Artist'}</a></td>
                <td class="muted">{date(a.skipped_at)}</td>
                <td class="row-actions">
                  <IconButton plain icon={icons.clear} text="Remove" label={`Stop skipping ${a.artist}`} onclick={() => toggleArtist(a.instance_id, a.artist_id, a.artist)} />
                </td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
    {:else}
      <p class="muted">No skipped artists. Use “Skip this artist in shuffle” in the player's ⋮ menu, or the button on an artist's page.</p>
    {/if}
  {:else if albums.length}
    <p class="muted small">Never picked by Shuffle or continuous play. You can still play and queue them yourself.</p>
    <div class="card table-wrap">
      <table>
        <thead><tr><th>Album</th><th>Artist</th><th>Skipped</th><th aria-label="Actions"></th></tr></thead>
        <tbody>
          {#each albums as a (`${a.instance_id}:${a.album_id}`)}
            <tr>
              <td><a href={`/lidarr/${a.instance_id}/${a.artist_id}/${a.album_id}`}>{a.album || 'Album'}</a></td>
              <td><a href={`/lidarr/${a.instance_id}/${a.artist_id}`}>{a.artist}</a></td>
              <td class="muted">{date(a.skipped_at)}</td>
              <td class="row-actions">
                <IconButton plain icon={icons.clear} text="Remove" label={`Stop skipping ${a.album}`} onclick={() => toggleAlbum(a.instance_id, a.album_id, a.album, a.artist_id, a.artist)} />
              </td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
  {:else}
    <p class="muted">No skipped albums. Use “Skip this album in shuffle” in the player's ⋮ menu, or the button on an album's page.</p>
  {/if}
{/await}

<style>
  .row-actions { white-space: nowrap; text-align: right; width: 1%; }
</style>
