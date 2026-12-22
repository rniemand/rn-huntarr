// MEDIA-05/09/10: My Media's titles, for its grids and the search box on every page, and Home's rows. Kept while the app is open, so going
// between pages and Back doesn't start from nothing.
import { get } from './api';
import { Cached } from './cache.svelte';
import type { MediaHome, MediaTitles } from './media';

class Kept<T> {
  data = $state.raw<T | null>(null);
  read: Cached<T>;
  constructor(path: string) {
    this.read = new Cached<T>(() => path, (d) => (this.data = d));
  }
}
export const titles = new Kept<MediaTitles>('/api/media/titles');
/** MEDIA-19/20: what each show's files are, by instance and show; read once the posters are there, as the first time takes a while. */
export const showCodecs = $state<{ of: Record<string, { codecs: string[]; uhd: string | null }> }>({ of: {} });
export async function loadShowCodecs() {
  const all = await get<{ instance_id: string; id: number; codecs: string[]; uhd: string | null }[]>('/api/media/codecs');
  showCodecs.of = Object.fromEntries(all.map((s) => [`${s.instance_id}/${s.id}`, s]));
}
export const home = new Kept<MediaHome>('/api/media/home');
