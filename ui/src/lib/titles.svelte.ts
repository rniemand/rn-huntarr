// MEDIA-09/10: My Media's titles, for its grids and the search box on every page. Kept while the app is open, so going between pages and
// Back doesn't start from nothing.
import { Cached } from './cache.svelte';
import type { MediaTitles } from './media';

class Titles {
  data = $state.raw<MediaTitles | null>(null);
  read = new Cached<MediaTitles>(() => '/api/media/titles', (d) => (this.data = d));
}
export const titles = new Titles();
