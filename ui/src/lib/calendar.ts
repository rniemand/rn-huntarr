// LIB-22/23/24/67: what each app's releases look like on a calendar.
import { getLatest } from './api';
import { albumState, dateOf, episodeState, type Album, type Tone } from './library';
import type { AppName } from './settings';

/** One thing on the calendar: an episode airing, or a movie or album release. `day` is the local day it falls on, with an episode's time; `from` the instance, when its app has several. */
export interface CalendarEntry { key: string; app: AppName; day: Date; title: string; sub?: string; meta: string; tone: Tone; href: string; tip: string; monitored: boolean; from?: string }

interface Episode {
  id: number; series_id: number; series_title: string | null; season_number: number; episode_number: number; title: string | null;
  air_date_utc: string | null; has_file: boolean; monitored: boolean;
}
interface Movie {
  id: number; title: string; year: number; in_cinemas: string | null; digital_release: string | null; physical_release: string | null;
  has_file: boolean; monitored: boolean; is_available: boolean;
}
type CalendarAlbum = Omit<Album, 'images'> & { artist_id: number; artist_name: string | null };

const code = (e: Episode) => `S${String(e.season_number).padStart(2, '0')}E${String(e.episode_number).padStart(2, '0')}`;
const time = (iso: string) => new Date(iso).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' });

function movieState(m: Movie, day: Date): [string, Tone] {
  if (m.has_file) return ['Downloaded', 'good'];
  if (!m.monitored) return ['Unmonitored', 'muted'];
  if (day > new Date() || !m.is_available) return ['Unreleased', 'muted'];
  return ['Missing', 'bad'];
}

const entries: Record<AppName, (id: string, items: any[]) => CalendarEntry[]> = {
  // LIB-22: at their local air time; each links to its season
  sonarr: (id, items: Episode[]) => items.flatMap((e) => {
    if (!e.air_date_utc) return [];
    const [state, tone] = episodeState(e);
    const show = e.series_title ?? 'Unknown show';
    return [{
      key: `${id}/${e.id}`, app: 'sonarr' as const, day: new Date(e.air_date_utc), title: show, sub: e.title ?? undefined, meta: `${code(e)} · ${time(e.air_date_utc)}`, tone,
      href: `/sonarr/${id}/${e.series_id}/${e.season_number}`, tip: `${show} ${code(e)}${e.title ? ` · ${e.title}` : ''} · ${state}`, monitored: e.monitored,
    }];
  }),
  // LIB-23: on each of their release dates; each links to its movie
  radarr: (id, items: Movie[]) => items.flatMap((m) =>
    ([[m.in_cinemas, 'In cinemas'], [m.digital_release, 'Digital'], [m.physical_release, 'Physical']] as const).flatMap(([iso, kind]) => {
      if (!iso) return [];
      const day = dateOf(iso);
      const [state, tone] = movieState(m, day);
      return [{
        key: `${id}/${m.id}-${kind}`, app: 'radarr' as const, day, title: m.title, meta: kind, tone, href: `/radarr/${id}/${m.id}`,
        tip: `${m.title} (${m.year}) · ${kind} release · ${state}`, monitored: m.monitored,
      }];
    })),
  // LIB-24: on their release dates; each links to its album page
  lidarr: (id, items: CalendarAlbum[]) => items.flatMap((a) => {
    if (!a.release_date) return [];
    const [state, tone] = albumState({ ...a, images: null });
    const artist = a.artist_name ?? 'Unknown artist';
    return [{
      key: `${id}/${a.id}`, app: 'lidarr' as const, day: dateOf(a.release_date), title: artist, meta: a.title, tone, href: `/lidarr/${id}/${a.artist_id}/${a.id}`,
      tip: `${artist} – ${a.title}${a.album_type ? ` (${a.album_type})` : ''} · ${state}`, monitored: a.monitored,
    }];
  }),
};
export const toEntries = (app: AppName, id: string, items: unknown[]) => entries[app](id, items);

/** A Sonarr, Radarr or Lidarr whose releases are shown; name: only when it must be told apart. */
export interface Source { id: string; app: AppName; name: string }
/** A source's releases; query: start=&end=. */
export async function releases({ id, app, name }: Source, query: string): Promise<CalendarEntry[]> {
  const found = toEntries(app, id, await getLatest<unknown[]>(`/api/instances/${id}/calendar?${query}`));
  return name ? found.map((e) => ({ ...e, tip: `${e.tip} · ${name}`, from: name })) : found;
}

/** CAL-04: the movie, show or artist an entry is of, as `instance/id`; its address names them. */
export const itemOf = (e: Pick<CalendarEntry, 'href'>) => e.href.split('/').slice(2, 4).join('/');

const order: AppName[] = ['sonarr', 'radarr', 'lidarr'];
/** LIB-67: by local day: the episodes by time, then the movies, then the albums. */
export function byDay(list: CalendarEntry[]): Map<string, CalendarEntry[]> {
  const days = new Map<string, CalendarEntry[]>();
  for (const e of [...list].sort((a, b) => order.indexOf(a.app) - order.indexOf(b.app) || a.day.getTime() - b.day.getTime() || (a.from ?? '').localeCompare(b.from ?? ''))) {
    const day = e.day.toDateString();
    days.set(day, [...(days.get(day) ?? []), e]);
  }
  return days;
}
