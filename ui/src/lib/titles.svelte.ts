// MEDIA-05/09/10: My Media's titles, for its grids and the search box on every page, and Home's rows. Kept while the app is open, so going
// between pages and Back doesn't start from nothing.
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
export const home = new Kept<MediaHome>('/api/media/home');
