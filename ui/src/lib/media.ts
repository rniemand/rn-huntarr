// MEDIA-04..10: My Media's titles and Home's cards, and how the grids sort, filter and search them.
import { findTitles, spaced } from './library';
import type { Spoken } from './spoken';
import { resumeAt } from './watch';
import { byTitle } from './titleSort';
import { formatCount } from './count';

export interface MediaTitle {
  kind: 'movie' | 'show'; instance_id: string; instance_name: string | null; id: number; title: string; year: number; added: string | null; rating: number | null;
  genres: string[]; poster: string | null; watched: boolean; unwatched: number; position: number; duration: number;
  listed: string | null; // MEDIA-14: when it was put on My List
  codec: string | null; // MEDIA-19: a movie's; a show's come from /api/media/codecs
  started: boolean; // MEDIA-29: partway through it
  uhd: string | null; // MEDIA-20: "4K", "HDR" or "4K HDR"; a show's likewise
  runtime: number; // MEDIA-45: minutes, of a show an episode's; 0: not known
  place: number; // MEDIA-68: on My List, from 1; 0: it has no order
  here: boolean; // MEDIA-66: false: nothing of it is downloaded; it only shows on lists
  hidden: boolean; // MEDIA-97: not for this account
}
export interface Unreachable { name: string; error: string; age: number | null }
export interface MediaTitles { titles: MediaTitle[]; unreachable: Unreachable[] }

/** USERS-26..28: Music; only what is downloaded. */
export interface MediaArtist { instance_id: string; instance_name: string | null; id: number; name: string; poster: string | null; songs: number; genres: string[] }
export interface MediaArtists { artists: MediaArtist[]; unreachable: Unreachable[] }
export interface ArtistAlbum { id: number; title: string; type: string | null; release_date: string | null; cover: string | null; songs: number }
/** MEDIA-102 */
export interface AlbumRow extends AlbumCard { released: string | null; genres: string[]; plays: number }
/** MEDIA-36 */
export interface AlbumCard { instance_id: string; instance_name: string | null; id: number; title: string; artist_id: number; artist: string; cover: string | null; added: string | null }
export interface MediaAlbums { added: AlbumCard[]; recent: AlbumCard[]; most: AlbumCard[]; unreachable: Unreachable[] }
export interface ArtistPage { id: number; name: string; overview: string | null; poster: string | null; albums: ArtistAlbum[]; genres: string[] }
export interface MediaSong { id: number; file_id: number; disc: number; number: string | null; title: string | null; duration: number } // ms
export interface AlbumPage extends Omit<ArtistAlbum, 'songs'> { artist_id: number; artist: string; songs: MediaSong[] }

/** MEDIA-05..07, 22: a card on Home. id: the movie's, the episode's, or the show's; at: when it was watched, added or aired; code: S01E02. */
export interface MediaCard {
  kind: 'movie' | 'episode' | 'show'; instance_id: string; instance_name: string | null; id: number; series_id: number; title: string; year: number; at: string;
  poster: string | null; fanart: string | null; overview: string | null; watched: boolean; position: number; duration: number;
  code: string | null; episode_title: string | null; season: number; new: number;
  picture: string | null; // MEDIA-15: an episode's own
  left?: number; left_minutes?: number; // MEDIA-98: episodes of the show still to watch, with this one
}
export interface MediaHome { continue: MediaCard[]; list: MediaCard[]; movies: MediaCard[]; episodes: MediaCard[]; aired: MediaCard[]; soon: MediaCard[]; unreachable: Unreachable[];
  leaving: MediaCard[] } // CLEAN-10

/** WATCH-57: what to offer when a film is over. */
export const afterFilm = (more: Pick<MediaMore, 'similar'>) => more.similar.filter((t) => !t.watched && !t.started).slice(0, 4);
export const keyOf = (t: Pick<MediaTitle, 'instance_id' | 'id'>) => `${t.instance_id}/${t.id}`;
export const playing = (c: MediaCard) => `/watch/${c.kind === 'movie' ? 'radarr' : 'sonarr'}/${c.instance_id}/${c.id}`;
/** A show opens at the season of its card's episodes; one on My List has none, so its page picks. */
export const about = (c: MediaCard) =>
  c.kind === 'movie' ? `/media/movie/${c.instance_id}/${c.id}` : `/media/show/${c.instance_id}/${c.series_id}${c.kind === 'episode' || c.new ? `/${c.season}` : ''}`;
/** The *arr's small copy of fanart: the original is often a few MB. */
export const small = (fanart: string) => `${fanart}?size=360`;
/** MEDIA-06: "23 min left", or "Next" for an episode not begun. */
export const upNext = (c: MediaCard) => (resumeAt(c) ? `${lasts(Math.max(1, Math.round((c.duration - c.position) / 60)))} left` : 'Next');
/** MEDIA-05: what Home opens with: the last thing watched, else the newest. */
export const first = (h: MediaHome): MediaCard | undefined =>
  h.continue[0] ?? [h.movies[0], h.episodes[0]].filter(Boolean).sort((a, b) => Date.parse(b.at) - Date.parse(a.at))[0] ?? h.list[0] ?? h.aired[0];

/** '' is A–Z (on My List the newest on it, MEDIA-14); the others put the largest first and ties A–Z. */
export const sorts: Record<string, [string, (t: MediaTitle) => number]> = {
  title: ['A–Z', () => 0], added: ['Recently added', (t) => Date.parse(t.added ?? '') || 0], year: ['Newest', (t) => t.year], rating: ['Highest rated', (t) => t.rating ?? -1],
};
export function sorted(titles: MediaTitle[], sort: string): MediaTitle[] {
  const value = sorts[sort]?.[1];
  return [...titles].sort((a, b) => (value ? value(b) - value(a) : 0) || byTitle(a.title, b.title));
}

/** MEDIA-33: the episodes that aren't here: coming (the next first), without a date yet, and those that aired. */
export function notHere<T extends { has_file: boolean; air_date_utc: string | null }>(episodes: T[], now: number) {
  const gone = episodes.filter((e) => !e.has_file);
  const airs = (e: T) => Date.parse(e.air_date_utc ?? '');
  return { coming: gone.filter((e) => airs(e) > now).sort((a, b) => airs(a) - airs(b)), undated: gone.filter((e) => Number.isNaN(airs(e))), missing: gone.filter((e) => airs(e) <= now) };
}
/** "Fri 3 Jan", in this browser's zone; with the year when it's another. */
export const onDay = (at: string) => new Date(at).toLocaleDateString(undefined, { weekday: 'short', day: 'numeric', month: 'short',
  ...(new Date(at).getFullYear() !== new Date().getFullYear() && { year: 'numeric' }) });

/** MEDIA-53: "yesterday", "today" or "tomorrow" in this browser's zone, for a sentence; null for any other day. */
export function near(at: string, now = new Date()): string | null {
  const day = (d: Date) => Date.UTC(d.getFullYear(), d.getMonth(), d.getDate()) / 86_400_000;
  return ['yesterday', 'today', 'tomorrow'][day(new Date(at)) - day(now) + 1] ?? null;
}
/** MEDIA-53: "Today", or as onDay. */
export const nearDay = (at: string) => near(at)?.replace(/^./, (c) => c.toUpperCase()) ?? onDay(at);

/** "47 min", "2 h 10 min"; null when the length isn't known. */
export const lasts = (minutes: number) => (minutes > 0 ? [minutes >= 60 && `${Math.floor(minutes / 60)} h`, minutes % 60 && `${minutes % 60} min`].filter(Boolean).join(' ') : null);

/** MEDIA-98: "2 h 10 min", or for a lot of it "about 9 hours". */
export const takes = (minutes: number) => (minutes < 180 ? lasts(Math.max(1, Math.round(minutes))) : `about ${formatCount(Math.round(minutes / 60))} hours`);
/** MEDIA-98: what is still to watch of these, in minutes. */
export const toWatch = (titles: Pick<MediaTitle, 'kind' | 'here' | 'watched' | 'runtime' | 'position' | 'unwatched'>[]) => titles.reduce((all, t) =>
  all + (!t.here || t.watched ? 0 : t.kind === 'show' ? t.runtime * t.unwatched : Math.max(0, t.runtime - t.position / 60)), 0);
/** MEDIA-98: the episodes of a show still to watch, how long they take, and when they are done at the pace of the last 14 days; null while there's too little to tell.
 *  Those marked in one go have one time, and count once. */
export function showLeft(episodes: { id: number; season_number: number; runtime: number }[], progress: Record<number, { watched: boolean; position: number; updated_at?: string } | undefined>, runtime: number, now: number) {
  const regular = episodes.filter((e) => e.season_number > 0);
  const left = regular.filter((e) => !progress[e.id]?.watched);
  const minutes = left.reduce((all, e) => all + Math.max(0, (e.runtime || runtime) - (progress[e.id]?.position ?? 0) / 60), 0);
  const times = [...new Set(regular.filter((e) => progress[e.id]?.watched).map((e) => Date.parse(progress[e.id]!.updated_at ?? '')))].filter((t) => now - t < 14 * DAY);
  const days = Math.max(1, (now - Math.min(...times)) / DAY);
  return { episodes: left.length, minutes, done: left.length && times.length >= 3 ? new Date(now + (left.length / times.length) * days * DAY).toISOString() : null };
}
const DAY = 24 * 3600_000;

/** MEDIA-12: the first episode not watched, else the first; specials only when there is nothing else. The list is in order, specials first. */
export function firstUp<T extends { season_number: number }>(episodes: T[], watched: (e: T) => boolean): T | undefined {
  const list = episodes.some((e) => e.season_number > 0) ? episodes.filter((e) => e.season_number > 0) : episodes;
  return list.find((e) => !watched(e)) ?? list[0];
}

/** MEDIA-79: the last watched episodes before the one to go on with, at most three, when the last time was at least 14 days ago; else none. The list is in order, specials first. */
export function lastSeen<T extends { id: number; season_number: number; overview: string | null }>(episodes: T[], up: T | undefined, progress: Record<number, { watched: boolean; updated_at?: string } | undefined>, now: number): T[] {
  const last = Math.max(0, ...Object.values(progress).map((p) => Date.parse(p?.updated_at ?? '') || 0));
  if (!up || !last || now - last < 14 * 24 * 3600_000) return [];
  return episodes.slice(0, episodes.findIndex((e) => e.id === up.id)).filter((e) => (e.season_number === 0) === (up.season_number === 0) && progress[e.id]?.watched && e.overview).slice(-3);
}

/** MEDIA-27: the episodes up to that one, as the server marks them: specials apart, and all in its file. */
export const upTo = <T extends { season_number: number; episode_number: number; episode_file_id: number }>(episodes: T[], e: T) =>
  episodes.filter((x) => x.episode_file_id === e.episode_file_id || (x.season_number === 0) === (e.season_number === 0)
    && (x.season_number < e.season_number || x.season_number === e.season_number && x.episode_number < e.episode_number));

/** MEDIA-19/20: what the badges say of a title's files. */
export interface Files { codecs: string[]; uhd: string | null }
/** MEDIA-21: "4K" and "HDR" are also in "4K HDR". */
export const pictures = ['4K', 'HDR', '4K HDR'];
export interface Filter { genre: string; seen: '' | Seen; picture: string; codec: string; length: string; decade: string; rating: string;
  sound: string; subtitles: string } // MEDIA-64: codes
export type Seen = 'unwatched' | 'started' | 'watched';
/** MEDIA-29: '' is all of them. */
export const seens: Record<Seen, [string, (t: MediaTitle) => boolean]> = {
  unwatched: ['Not watched', (t) => !t.watched], started: ['In progress', (t) => t.started], watched: ['Watched', (t) => t.watched],
};
/** MEDIA-45: how long a movie, or a show's episode, is. */
export const lengths: Record<string, [string, (minutes: number) => boolean]> = {
  '30': ['Under 30 min', (m) => m < 30], '60': ['Under 1 h', (m) => m < 60], '90': ['Under 1 h 30 min', (m) => m < 90], '100': ['Under 1 h 40 min', (m) => m < 100],
  '120': ['Under 2 h', (m) => m < 120], long: ['2 h or longer', (m) => m >= 120],
};
export const isLength = (t: MediaTitle, length: string) => t.runtime > 0 && lengths[length][1](t.runtime);
/** MEDIA-56: "1990", and the least a title is rated. */
export const decadeOf = (t: MediaTitle) => (t.year ? String(Math.floor(t.year / 10) * 10) : '');
export const ratings = ['9', '8', '7', '6', '5'];
export const isRated = (t: MediaTitle, rating: string) => (t.rating ?? 0) >= Number(rating);
const filterKeys = ['genre', 'seen', 'picture', 'codec', 'length', 'decade', 'rating', 'sound', 'subtitles'] as const;
/** MEDIA-29: the filters in an address; null when it has none. */
export function readFilter(params: URLSearchParams): Filter | null {
  if (!filterKeys.some((k) => params.get(k))) return null;
  const [genre, seen, picture, codec, length, decade, rating, sound, subtitles] = filterKeys.map((k) => params.get(k) ?? '');
  return { genre, seen: Object.hasOwn(seens, seen) ? (seen as Seen) : '', picture, codec, length: Object.hasOwn(lengths, length) ? length : '',
    decade: /^\d{3}0$/.test(decade) ? decade : '', rating: ratings.includes(rating) ? rating : '', sound, subtitles };
}
export function writeFilter(params: URLSearchParams, f: Filter) {
  for (const k of filterKeys) if (f[k]) params.set(k, f[k]); else params.delete(k);
}
/** MEDIA-51: what a title's page says of it; a list is of links to more like it. */
export type Fact = string | number | { text: string; href: string }[];
export const isFact = (f: Fact | false | null | undefined): f is Fact => (Array.isArray(f) ? f.length > 0 : !!f);
export const genreLinks = (page: 'movies' | 'shows', genres: string[] | null | undefined) =>
  (genres ?? []).slice(0, 3).map((text) => ({ text, href: `/media/${page}?${new URLSearchParams({ genre: text })}` }));
export const keep = (t: MediaTitle, f: Filter, files?: Files, spoken?: Spoken) => (!f.genre || t.genres.includes(f.genre)) && (!f.seen || seens[f.seen][1](t))
  && (!f.picture || !!files?.uhd?.includes(f.picture)) && (!f.codec || !!files?.codecs.includes(f.codec))
  && (!f.length || isLength(t, f.length)) && (!f.decade || decadeOf(t) === f.decade) && (!f.rating || isRated(t, f.rating))
  && (!f.sound || !!spoken?.audio.includes(f.sound)) && (!f.subtitles || !!spoken?.subtitles.includes(f.subtitles));

/** MEDIA-37 */
export interface MediaBecause { title: string; titles: MediaTitle[]; liked: boolean }
/** MEDIA-38: films by year. */
export interface MediaCollection { instance_id: string; id: number; title: string; films: MediaTitle[]; missing: MissingFilm[] }
/** MEDIA-46: key: its TMDB id. */
export interface MissingFilm { instance_id: string; key: number; title: string; year: number; poster: string | null; asked: boolean }
export interface MediaCollections { collections: MediaCollection[]; unreachable: Unreachable[] }

/** MEDIA-31 */
export interface MediaHistory { items: MediaCard[]; total: number; unreachable: Unreachable[]; seen: boolean; username: string | null; months: string[] } // USERS-43: seen: by the admins too; username: whose, when an admin looks
/** MEDIA-32: trailer: YouTube's id. */
export interface MediaMore { trailer: string | null; cast: { name: string; role: string | null; picture: string | null; id: number }[]; collection: string | null; together: MediaTitle[]; similar: MediaTitle[];
  makers: { name: string; id: number }[] } // MEDIA-65

/** The titles with every word of the text (LIB-105); those that start with it first. */
export function search<T extends { title: string }>(titles: T[], text: string): T[] {
  const q = spaced(text);
  if (!q) return [];
  const starts = (t: T) => (spaced(t.title).startsWith(q) ? 0 : 1);
  return findTitles(titles, text).sort((a, b) => starts(a) - starts(b) || byTitle(a.title, b.title));
}
