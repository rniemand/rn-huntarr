// LIB-02/04/06/07: shared bits of the read-only library pages.
import { api, get, message } from './api';
import { toast } from './toast.svelte';
import type { InstanceStatus } from './settings';
import { byTitle } from './titleSort';

/** LIB-35: Radarr's file or an encoded copy. VENC-18: version names a copy made with Encode as (null: the plain one), preset what it was encoded with, when known. */
export interface MovieFile {
  kind: 'original' | 'encoded'; name: string; size: number; quality: string | null; resolution: string | null; video_codec: string | null; audio_codec: string | null;
  version: string | null; preset: string | null;
}
/** The query that names an encoded copy to its download and delete endpoints. */
export const versionQuery = (f: MovieFile) => (f.version === null ? '' : `version=${encodeURIComponent(f.version)}`);
export interface ArrImage { cover_type: string | null; url: string | null }
export type Tone = 'good' | 'warn' | 'bad' | 'muted';

/** The cover proxy URL for an image of the given type (poster, cover…), or null when the *arr has none. */
export function cover(instanceId: string, images: ArrImage[] | null | undefined, type: string): string | null {
  const url = images?.find((i) => i.cover_type === type)?.url;
  const at = url?.indexOf('MediaCover/') ?? -1;
  if (!url || at < 0) return null;
  return `/api/instances/${instanceId}/cover/${url.slice(at + 'MediaCover/'.length).split('?')[0]}`;
}

/** The instance's name for the page title ('' while unknown, or when it is just the app's name). */
export async function instanceName(id: string, appTitle: string): Promise<string> {
  const name = (await get<InstanceStatus[]>('/api/status')).find((i) => i.instance_id === id)?.name ?? '';
  return name === appTitle ? '' : name;
}

/** A Sonarr episode's status (LIB-02), on the season page and the calendar (LIB-22). */
export function episodeState(e: { has_file: boolean; monitored: boolean; air_date_utc: string | null }): [string, Tone] {
  if (e.has_file) return ['Downloaded', 'good'];
  if (!e.monitored) return ['Unmonitored', 'muted'];
  if (!e.air_date_utc || new Date(e.air_date_utc) > new Date()) return ['Unaired', 'muted'];
  return ['Missing', 'bad'];
}

/** LIB-54: a Sonarr show's status (continuing, ended, upcoming or deleted) as a badge. */
export function showStatus(status: string): [string, Tone] {
  const tones: Record<string, Tone> = { continuing: 'good', upcoming: 'warn', ended: 'bad', deleted: 'bad' };
  return [status.charAt(0).toUpperCase() + status.slice(1), tones[status] ?? 'muted'];
}

/** The local day of an *arr date-only value (Radarr/Lidarr release dates, midnight UTC), whatever the browser's time zone. */
export const dateOf = (iso: string) => new Date(Number(iso.slice(0, 4)), Number(iso.slice(5, 7)) - 1, Number(iso.slice(8, 10)));

export const date = (iso: string | null) => (iso ? new Date(iso).toLocaleDateString() : '—');
/** The same for a date-only value (an album's release), which names a day, not a moment. */
export const day = (iso: string | null) => (iso ? dateOf(iso).toLocaleDateString() : '—');
/** LIB-34, LIB-103: marks or unmarks a movie, show or artist as a favourite; the heart changes at once, and back if that fails. */
export async function toggleFavorite(instance: string, kind: 'movies' | 'series' | 'artists', item: { id: number; favorite: boolean }) {
  const on = !item.favorite;
  item.favorite = on;
  try {
    await api(on ? 'PUT' : 'DELETE', `/api/instances/${instance}/${kind}/${item.id}/favorite`);
  } catch (e) {
    item.favorite = !on;
    toast(message(e), false);
  }
}
export const gb = (bytes: number) => (bytes > 0 ? `${(bytes / 1024 ** 3).toFixed(1)} GB` : '—');
/** Sonarr seasons in order, specials (season 0) last. */
export const bySeason = <T extends { season_number: number }>(seasons: T[] | null | undefined) =>
  [...(seasons ?? [])].sort((a, b) => (a.season_number === 0 ? 1 : b.season_number === 0 ? -1 : a.season_number - b.season_number));
/** LIB-105: lower case, accents and apostrophes gone, other punctuation a space; a name of nothing but punctuation stays as it is. */
export const spaced = (s: string) =>
  s.normalize('NFD').replace(/[\p{M}'’]/gu, '').toLowerCase().replace(/[^\p{L}\p{N}]+/gu, ' ').trim() || s.trim().toLowerCase();
/** Every word is in the text, or across words from where one starts: "spiderman" is in "spider man", "hear" isn't in "the ark". Both sides `spaced`. */
const hasWords = (text: string, words: string[]) => words.every((w) => {
  if (text.includes(w)) return true;
  const parts = text.split(' ');
  return parts.some((_, i) => parts.slice(i).join('').startsWith(w));
});
export const matches = (text: string, filter: string) => !filter.trim() || hasWords(spaced(text), spaced(filter).split(' '));

/** LIB-64: the titles with every word typed, accents and punctuation aside ("swat" finds S.W.A.T.); those that start with it first. */
export function findTitles<T extends { title: string }>(all: T[], query: string): T[] {
  const q = spaced(query);
  if (!q) return all;
  const words = q.split(' ');
  const hits = all.map((item) => ({ item, text: spaced(item.title) }))
    .filter(({ text }) => hasWords(text, words));
  const [first, rest] = [hits.filter((h) => h.text.startsWith(q)), hits.filter((h) => !h.text.startsWith(q))];
  return [...first, ...rest].map((h) => h.item);
}

const slips = (word: string) => (word.length < 4 ? 0 : word.length < 8 ? 1 : 2);
/** Letters added, left out, changed, or swapped with the next one. */
function edits(a: string, b: string, most: number): number {
  if (Math.abs(a.length - b.length) > most) return Infinity;
  let [before, last] = [[] as number[], Array.from({ length: b.length + 1 }, (_, j) => j)];
  for (let i = 1; i <= a.length; i++) {
    const row = [i];
    for (let j = 1; j <= b.length; j++) {
      row[j] = Math.min(last[j] + 1, row[j - 1] + 1, last[j - 1] + (a[i - 1] === b[j - 1] ? 0 : 1));
      if (i > 1 && j > 1 && a[i - 1] === b[j - 2] && a[i - 2] === b[j - 1]) row[j] = Math.min(row[j], before[j - 2] + 1);
    }
    [before, last] = [last, row];
  }
  return last[b.length] <= most ? last[b.length] : Infinity;
}
/** LIB-107: how many letters must change for a title to have every word of the query; Infinity: too many. As the server's SearchQuery.Typos. */
export function typos(query: string, title: string): number {
  const [words, text] = [spaced(query).split(' ').filter(Boolean), spaced(title)];
  if (!words.length) return Infinity;
  const parts = text.split(' ');
  const each = words.reduce((sum, w) => sum + (hasWords(text, [w]) ? 0 : Math.min(...parts.flatMap((p) => [edits(w, p, slips(w)),
    w.length >= 5 && p.length > w.length ? edits(w, p.slice(0, w.length), slips(w)) : Infinity]))), 0); // the second: not typed to its end
  const whole = words.join('');
  return Math.min(each, edits(whole, parts.join(''), Math.min(1, slips(whole)))); // "spidermn": Spider-Man
}
/** LIB-107: for a query nothing has: the titles named almost like it, the closest first. */
export const almost = <T extends { title: string }>(all: T[], query: string): T[] =>
  all.map((item) => ({ item, off: typos(query, item.title) })).filter((x) => x.off < Infinity)
    .sort((a, b) => a.off - b.off || a.item.title.length - b.item.title.length || a.item.title.localeCompare(b.item.title)).slice(0, 12).map((x) => x.item);

/** LIB-83: the Prev and Next links of a page's item, from the list it's in; null at an end, or when it isn't in the list. */
export function neighbours<T extends { id: number }>(list: T[], id: string, noun: string, name: (x: T) => string, href: (x: T) => string) {
  const at = list.findIndex((x) => String(x.id) === id);
  const link = (x: T | undefined, what: string) => (at >= 0 && x ? { href: href(x), label: `${what} ${noun}: ${name(x)}` } : null);
  return { prev: link(list[at - 1], 'Previous'), next: link(list[at + 1], 'Next') };
}

export interface LidarrStats { album_count: number; track_file_count: number; track_count: number; size_on_disk: number }
export interface Album {
  id: number; title: string; album_type: string | null; release_date: string | null; monitored: boolean; link?: string | null;
  statistics: LidarrStats | null; images: ArrImage[] | null; qualities?: string[] | null; // ENC-08: its track files' Lidarr qualities
  in_format?: boolean | null; // ENC-14: every track file is in the encoding format; null without files
  encodable?: boolean; // ENC-11: while encoding is on, it has files Encode would queue
  added?: string | null; // LIB-47: when Lidarr added it
}

/** LIB-102: the orders an artist's albums can be in; undated ones come last by date. */
export const albumOrders = { oldest: 'Oldest first', newest: 'Newest first', title: 'A–Z', size: 'Largest first' };
export type AlbumOrder = keyof typeof albumOrders;
/** The Lidarr library's, kept in this browser; the album page's Prev and Next follow it. */
export const albumOrderKey = 'rn-huntarr.lidarr-albums.order';
export function savedAlbumOrder(key: string, usual: AlbumOrder): AlbumOrder {
  const saved = localStorage.getItem(key) ?? '';
  return saved in albumOrders ? (saved as AlbumOrder) : usual;
}
export function sortAlbums<T extends { title: string; release_date: string | null; statistics?: { size_on_disk: number } | null }>(albums: T[], order: AlbumOrder): T[] {
  if (order === 'title') return [...albums].sort((a, b) => byTitle(a.title, b.title));
  if (order === 'size') return [...albums].sort((a, b) => (b.statistics?.size_on_disk ?? 0) - (a.statistics?.size_on_disk ?? 0));
  const way = order === 'oldest' ? 1 : -1;
  return [...albums].sort((a, b) => (a.release_date && b.release_date ? way * (Date.parse(a.release_date) - Date.parse(b.release_date)) : Number(!a.release_date) - Number(!b.release_date)));
}

export function albumState(a: Album): [string, Tone] {
  const s = a.statistics;
  if (s && s.track_count > 0 && s.track_file_count >= s.track_count) return ['Downloaded', 'good'];
  if (s && s.track_file_count > 0) return ['Partial', 'warn'];
  if (!a.monitored) return ['Unmonitored', 'muted'];
  if (!a.release_date || new Date(a.release_date) > new Date()) return ['Unreleased', 'muted'];
  return ['Missing', 'bad'];
}

/** UI-43: a gallery's sort, remembered per app; the address's `sort` wins. '' is the server's A–Z order. */
export const gallerySortKey = (app: string) => `rn-huntarr.${app}-gallery.sort`;
export function savedGallerySort(app: string, choices: Record<string, unknown>) {
  const key = localStorage.getItem(gallerySortKey(app)) ?? '';
  return key in choices ? key : '';
}
/** Sorted by `value`, largest first and ties A–Z; without one, the list as it is. */
export function sortGallery<T>(list: T[], value: ((x: T) => number) | undefined, name: (x: T) => string): T[] {
  return value ? [...list].sort((a, b) => value(b) - value(a) || byTitle(name(a), name(b))) : list;
}
