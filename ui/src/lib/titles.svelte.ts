// MEDIA-05/09/10: My Media's titles, for its grids and the search box on every page, and Home's rows. Kept while the app is open, so going
// between pages and Back doesn't start from nothing.
import { get } from './api';
import { Cached } from './cache.svelte';
import type { Spoken } from './spoken';
import type { AlbumRow, Unreachable, Files, MediaAlbums, MediaArtists, MediaBecause, MediaCollections, MediaHome, MediaTitle, MediaTitles } from './media';

class Kept<T> {
  data = $state.raw<T | null>(null);
  read: Cached<T>;
  constructor(path: string) {
    this.read = new Cached<T>(() => path, (d) => (this.data = d));
  }
}
export const titles = new Kept<MediaTitles>('/api/media/titles');
/** MEDIA-19/20: what each show's files are, by instance and show; read once the posters are there, as the first time takes a while. */
export const showCodecs = $state<{ of: Record<string, Files> }>({ of: {} });
export async function loadShowCodecs() {
  const all = await get<({ instance_id: string; id: number } & Files)[]>('/api/media/codecs');
  showCodecs.of = Object.fromEntries(all.map((s) => [`${s.instance_id}/${s.id}`, s]));
}
/** Undefined: a show whose files aren't known (yet). */
export const filesOf = (t: MediaTitle): Files | undefined =>
  t.kind === 'show' ? showCodecs.of[`${t.instance_id}/${t.id}`] : { codecs: t.codec ? [t.codec] : [], uhd: t.uhd };
/** MEDIA-64: the languages of each title's files, by instance and title. */
export const spoken = $state<{ of: Record<string, Spoken> }>({ of: {} });
export async function loadSpoken() {
  const all = await get<({ instance_id: string; id: number } & Spoken)[]>('/api/media/languages');
  spoken.of = Object.fromEntries(all.map((s) => [`${s.instance_id}/${s.id}`, s]));
}
export const spokenOf = (t: MediaTitle): Spoken | undefined => spoken.of[`${t.instance_id}/${t.id}`];
export const home = new Kept<MediaHome>('/api/media/home');
export const because = new Kept<MediaBecause[]>('/api/media/because'); // MEDIA-37
export const collections = new Kept<MediaCollections>('/api/media/collections'); // MEDIA-38
export const artists = new Kept<MediaArtists>('/api/media/artists'); // USERS-26
export const albums = new Kept<MediaAlbums>('/api/media/albums'); // MEDIA-36
export const allAlbums = new Kept<{ albums: AlbumRow[]; unreachable: Unreachable[] }>('/api/media/albums/all'); // MEDIA-102
/** USERS-25: the enabled libraries, which say what My Media has; null until known. */
export const sources = $state<{ list: { instance_id: string; app: string; name: string; primary: boolean }[] | null }>({ list: null });
let asking: Promise<void> | null = null; // the side panel and the page ask at the same moment
export const loadSources = () => (asking ??= get<typeof sources.list>('/api/media/sources').then((list) => void (sources.list = list)).finally(() => (asking = null)));
