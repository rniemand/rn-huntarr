import { playsOf } from './plays.svelte';
import { ratingOf } from './ratings.svelte';
import type { SavedTrack } from './savedTracks';

export const songColumns = [['title', 'Title'], ['artist', 'Artist'], ['album', 'Album'], ['rating', 'Rating'], ['plays', 'Plays']] as const;
type Column = (typeof songColumns)[number][0];

/** UI-32, LIKE-05: how a My Songs table is sorted by its headings, kept in this browser as `column` or `column:desc`. */
export class SongSort {
  column = $state<Column | null>(null); // null: the list's own order
  desc = $state(false);

  constructor(key: string) {
    // Liked songs kept only the way its rating went
    const saved = (localStorage.getItem(key) ?? '').replace(/^descending$/, 'rating:desc').replace(/^ascending$/, 'rating').split(':');
    this.column = songColumns.find(([c]) => c === saved[0])?.[0] ?? null;
    this.desc = saved[1] === 'desc';
    $effect(() => localStorage.setItem(key, this.column ? `${this.column}${this.desc ? ':desc' : ''}` : ''));
  }

  /** The best rated or most played first, then lowest first, text A–Z first; a third click goes back to the list's own order. */
  by(c: Column) {
    const first = c === 'rating' || c === 'plays';
    if (this.column !== c) [this.column, this.desc] = [c, first];
    else if (this.desc !== first) this.column = null;
    else this.desc = !first;
  }
  aria = (c: Column) => (this.column !== c ? 'none' : this.desc ? 'descending' : 'ascending');

  apply<T extends { song: SavedTrack }>(list: T[]): T[] {
    const c = this.column;
    if (!c) return list;
    const by = (r: T) => (c === 'plays' ? playsOf : ratingOf)({ instanceId: r.song.instance_id, trackId: r.song.track_id }); // unrated: 0
    const way = this.desc ? -1 : 1;
    return [...list].sort((a, b) => way * (c === 'rating' || c === 'plays' ? by(a) - by(b) : a.song[c].localeCompare(b.song[c], undefined, { sensitivity: 'base' })));
  }
}
