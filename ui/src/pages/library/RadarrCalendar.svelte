<script lang="ts">
  import { get } from '../../lib/api';
  import type { Tone } from '../../lib/library';
  import ReleaseCalendar, { type CalendarEntry } from '../../components/ReleaseCalendar.svelte';

  // LIB-23: a Radarr instance's movies on each of their release dates (cinema, digital, physical); each links to its movie.
  interface Movie {
    id: number; title: string; year: number; in_cinemas: string | null; digital_release: string | null; physical_release: string | null;
    has_file: boolean; monitored: boolean; is_available: boolean;
  }

  let { id }: { id: string } = $props();
  // Radarr's release dates are calendar dates (midnight UTC), so they go on that date whatever the browser's time zone.
  const dateOf = (iso: string) => new Date(Number(iso.slice(0, 4)), Number(iso.slice(5, 7)) - 1, Number(iso.slice(8, 10)));

  function movieState(m: Movie, day: Date): [string, Tone] {
    if (m.has_file) return ['Downloaded', 'good'];
    if (!m.monitored) return ['Unmonitored', 'muted'];
    if (day > new Date() || !m.is_available) return ['Unreleased', 'muted'];
    return ['Missing', 'bad'];
  }

  const load = async (query: string): Promise<CalendarEntry[]> =>
    (await get<Movie[]>(`/api/instances/${id}/calendar?${query}`)).flatMap((m) =>
      ([[m.in_cinemas, 'In cinemas'], [m.digital_release, 'Digital'], [m.physical_release, 'Physical']] as const).flatMap(([iso, kind]) => {
        if (!iso) return [];
        const day = dateOf(iso);
        const [state, tone] = movieState(m, day);
        return [{
          key: `${m.id}-${kind}`, day, title: m.title, meta: kind, tone, href: `/radarr/${id}/${m.id}`,
          tip: `${m.title} (${m.year}) · ${kind} release · ${state}`, monitored: m.monitored,
        }];
      }));
</script>

<ReleaseCalendar {id} app="Radarr" {load} />
