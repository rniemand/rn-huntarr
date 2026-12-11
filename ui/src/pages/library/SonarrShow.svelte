<script lang="ts">
  import { get, message } from '../../lib/api';
  import { cover, type ArrImage } from '../../lib/library';
  import PosterTile from '../../components/PosterTile.svelte';
  import UnmonitoredToggle from '../../components/UnmonitoredToggle.svelte';
  import { libraryPrefs, visible } from '../../lib/libraryPrefs.svelte';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';

  // LIB-02: one show: its poster and details, then its seasons as a gallery.
  interface Stats { episode_file_count: number; episode_count: number; total_episode_count: number }
  interface Season { season_number: number; monitored: boolean; statistics: Stats | null; images: ArrImage[] | null }
  interface Series {
    id: number; title: string; year: number; status: string | null; network: string | null; monitored: boolean;
    overview: string | null; seasons: Season[] | null; statistics: Stats | null; images: ArrImage[] | null; link: string | null;
  }

  let { id, seriesId }: { id: string; seriesId: string } = $props();
  let series = $state<Series | null>(null);
  let error = $state('');

  $effect(() => {
    get<Series>(`/api/instances/${id}/series/${seriesId}`).then((s) => (series = s)).catch((e) => (error = message(e)));
  });
  // Specials last.
  const seasons = $derived([...(series?.seasons ?? [])].sort((a, b) => (a.season_number === 0 ? 1 : b.season_number === 0 ? -1 : a.season_number - b.season_number)));
</script>

{#if error}
  <p class="error">{error}</p>
{:else if series === null}
  <p class="muted">Loading…</p>
{:else}
  {@const poster = cover(id, series.images, 'poster')}
  <LibraryHead crumbs={[['Sonarr library', `/sonarr/${id}`]]} title={series.title} src={poster} link={['Sonarr', series.link]}>
    <div class="facts">
      <span class="muted">{[series.year, series.network].filter(Boolean).join(' · ')}</span>
      {#if series.status}<span class="badge muted">{series.status}</span>{/if}
      <MonitorToggle bind:monitored={series.monitored} url={`/api/instances/${id}/series/${series.id}/monitored`} />
      {#if series.statistics}<span class="muted small">{series.statistics.episode_file_count} / {series.statistics.episode_count} episodes downloaded</span>{/if}
    </div>
    {#if series.overview}<p class="overview">{series.overview}</p>{/if}
  </LibraryHead>
  <div class="section-head"><h2>Seasons</h2><UnmonitoredToggle /></div>
  <div class="gallery small-tiles">
    {#each visible(seasons) as s (s.season_number)}
      <PosterTile href={`/sonarr/${id}/${series.id}/${s.season_number}`} src={cover(id, s.images, 'poster') ?? poster}
        title={s.season_number === 0 ? 'Specials' : `Season ${s.season_number}`}
        subtitle={s.statistics ? `${s.statistics.episode_file_count} / ${s.statistics.total_episode_count} episodes` : ''}
        badge={s.monitored ? null : ['Unmonitored', 'warn']} have={s.statistics?.episode_file_count} total={s.statistics?.episode_count} />
    {/each}
  </div>
{/if}
