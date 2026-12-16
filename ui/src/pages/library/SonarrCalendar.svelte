<script lang="ts">
  import { getLatest } from '../../lib/api';
  import { episodeState } from '../../lib/library';
  import ReleaseCalendar, { type CalendarEntry } from '../../components/ReleaseCalendar.svelte';

  // LIB-22: a Sonarr instance's airing episodes, at their local air time; each links to its season.
  interface Episode {
    id: number; series_id: number; series_title: string | null; season_number: number; episode_number: number; title: string | null;
    air_date_utc: string | null; has_file: boolean; monitored: boolean;
  }

  let { id }: { id: string } = $props();
  const code = (e: Episode) => `S${String(e.season_number).padStart(2, '0')}E${String(e.episode_number).padStart(2, '0')}`;
  const time = (iso: string) => new Date(iso).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });

  const load = async (query: string): Promise<CalendarEntry[]> =>
    (await getLatest<Episode[]>(`/api/instances/${id}/calendar?${query}`)).flatMap((e) => {
      if (!e.air_date_utc) return [];
      const [state, tone] = episodeState(e);
      const show = e.series_title ?? 'Unknown show';
      return [{
        key: String(e.id), day: new Date(e.air_date_utc), title: show, sub: e.title ?? undefined, meta: `${code(e)} · ${time(e.air_date_utc)}`, tone,
        href: `/sonarr/${id}/${e.series_id}/${e.season_number}`, tip: `${show} ${code(e)}${e.title ? ` · ${e.title}` : ''} · ${state}`,
        monitored: e.monitored,
      }];
    });
</script>

<ReleaseCalendar {id} app="Sonarr" {load} />
