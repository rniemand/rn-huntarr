<script lang="ts">
  import { getLatest } from '../../lib/api';
  import { albumState, dateOf, type Album } from '../../lib/library';
  import ReleaseCalendar, { type CalendarEntry } from '../../components/ReleaseCalendar.svelte';

  // LIB-24: a Lidarr instance's albums on their release dates; each links to its album page.
  type CalendarAlbum = Omit<Album, 'images'> & { artist_id: number; artist_name: string | null };

  let { id }: { id: string } = $props();

  const load = async (query: string): Promise<CalendarEntry[]> =>
    (await getLatest<CalendarAlbum[]>(`/api/instances/${id}/calendar?${query}`)).flatMap((a) => {
      if (!a.release_date) return [];
      const [state, tone] = albumState({ ...a, images: null });
      const artist = a.artist_name ?? 'Unknown artist';
      return [{
        key: String(a.id), day: dateOf(a.release_date), title: artist, meta: a.title, tone, href: `/lidarr/${id}/${a.artist_id}/${a.id}`,
        tip: `${artist} – ${a.title}${a.album_type ? ` (${a.album_type})` : ''} · ${state}`, monitored: a.monitored,
      }];
    });
</script>

<ReleaseCalendar {id} app="Lidarr" {load} />
