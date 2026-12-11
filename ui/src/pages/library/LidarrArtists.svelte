<script module lang="ts">
  const filters: Record<string, string> = {}; // kept while the app is open, so coming back from an item keeps the search
</script>

<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message } from '../../lib/api';
  import { cover, instanceName, matches, type ArrImage, type LidarrStats } from '../../lib/library';
  import IconButton from '../../components/IconButton.svelte';
  import * as icons from '../../lib/icons';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';

  // LIB-06: a Lidarr instance's artists as a gallery.
  interface Artist { id: number; artist_name: string; monitored: boolean; statistics: LidarrStats | null; images: ArrImage[] | null }

  let { id }: { id: string } = $props();
  let name = $state('');
  let artists = $state<Artist[] | null>(null);
  let error = $state('');
  let filter = $state(untrack(() => filters[id] ?? '')); // the page is re-created for each id
  $effect(() => {
    filters[id] = filter;
  });

  $effect(() => {
    instanceName(id, 'Lidarr').then((n) => (name = n)).catch(() => {});
    get<Artist[]>(`/api/instances/${id}/artists`).then((a) => (artists = a)).catch((e) => (error = message(e)));
  });
  const shown = $derived(visible(artists ?? []).filter((a) => matches(a.artist_name, filter)));
  const albums = (n: number) => `${n} album${n === 1 ? '' : 's'}`;
</script>

<div class="page-head">
  <h1>Lidarr library{#if name} <span class="muted">· {name}</span>{/if}</h1>
  {#if artists}
    <div class="tools">
      <UnmonitoredToggle />
      <input type="search" placeholder="Filter artists" aria-label="Filter artists" bind:value={filter} />
      <IconButton icon={icons.calendar} label="Calendar" href={`/lidarr/${id}/calendar`} sameTab />
    </div>
  {/if}
</div>

{#if error}
  <p class="error">{error}</p>
{:else if artists === null}
  <p class="muted">Loading…</p>
{:else}
  <p class="muted small">{filter.trim() || !libraryPrefs.showUnmonitored ? `${shown.length} of ${artists.length}` : artists.length} artists</p>
  <div class="gallery">
    {#each shown as a (a.id)}
      <PosterTile href={`/lidarr/${id}/${a.id}`} src={cover(id, a.images, 'poster')} title={a.artist_name} square
        subtitle={a.statistics ? albums(a.statistics.album_count) : ''} badge={a.monitored ? null : ['Unmonitored', 'warn']}
        have={a.statistics?.track_file_count} total={a.statistics?.track_count} />
    {/each}
  </div>
  {#if !shown.length}<p class="muted">No artists match.</p>{/if}
{/if}
