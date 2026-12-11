<script lang="ts">
  import { get, message } from '../../lib/api';
  import { cover, date, type ArrImage, type Tone } from '../../lib/library';
  import LibraryHead from '../../components/LibraryHead.svelte';
  import MonitorToggle from '../../components/MonitorToggle.svelte';

  // LIB-02: one season: its episodes with aired date and status.
  interface Season { season_number: number; monitored: boolean; images: ArrImage[] | null }
  interface Series { id: number; title: string; seasons: Season[] | null; images: ArrImage[] | null; link: string | null }
  interface Episode { id: number; season_number: number; episode_number: number; title: string | null; air_date_utc: string | null; has_file: boolean; monitored: boolean }

  let { id, seriesId, season }: { id: string; seriesId: string; season: string } = $props();
  let series = $state<Series | null>(null);
  let episodes = $state<Episode[] | null>(null);
  let error = $state('');

  $effect(() => {
    Promise.all([get<Series>(`/api/instances/${id}/series/${seriesId}`), get<Episode[]>(`/api/instances/${id}/series/${seriesId}/episodes`)])
      .then(([s, e]) => ([series, episodes] = [s, e.filter((x) => x.season_number === Number(season))]))
      .catch((e) => (error = message(e)));
  });

  function episodeState(e: Episode): [string, Tone] {
    if (e.has_file) return ['Downloaded', 'good'];
    if (!e.monitored) return ['Unmonitored', 'muted'];
    if (!e.air_date_utc || new Date(e.air_date_utc) > new Date()) return ['Unaired', 'muted'];
    return ['Missing', 'bad'];
  }
  const title = $derived(season === '0' ? 'Specials' : `Season ${season}`);
</script>

{#if error}
  <p class="error">{error}</p>
{:else if series === null || episodes === null}
  <p class="muted">Loading…</p>
{:else}
  {@const current = series.seasons?.find((s) => s.season_number === Number(season))}
  {@const art = cover(id, current?.images, 'poster') ?? cover(id, series.images, 'poster')}
  <LibraryHead crumbs={[['Sonarr library', `/sonarr/${id}`], [series.title, `/sonarr/${id}/${series.id}`]]} {title} src={art} link={['Sonarr', series.link]}>
    <div class="facts">
      <span class="muted">{episodes.filter((e) => e.has_file).length} / {episodes.length} episodes downloaded</span>
      {#if current}<MonitorToggle bind:monitored={current.monitored} url={`/api/instances/${id}/series/${series.id}/seasons/${season}/monitored`} />{/if}
    </div>
  </LibraryHead>
  <div class="card">
    <table>
      <thead><tr><th>#</th><th>Title</th><th>Aired</th><th>Status</th></tr></thead>
      <tbody>
        {#each episodes as e (e.id)}
          {@const [label, tone] = episodeState(e)}
          <tr><td>{e.episode_number}</td><td>{e.title ?? ''}</td><td class="muted">{date(e.air_date_utc)}</td><td><span class="badge {tone}">{label}</span></td></tr>
        {:else}
          <tr><td colspan="4" class="muted">No episodes.</td></tr>
        {/each}
      </tbody>
    </table>
  </div>
{/if}
