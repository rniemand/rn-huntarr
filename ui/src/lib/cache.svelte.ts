import { getCached, type CacheMeta } from './api';

/** CACHE-02/09: a library page's cached read: the last answer's cache state, and whether a reload is running. */
export class Cached<T> {
  meta = $state<CacheMeta | null>(null);
  reloading = $state(false);

  constructor(private path: () => string, private apply: (data: T) => void, private changedOnly = false) {}

  /** Loads from the cache (then the *arr when stale); `refresh` goes to the *arr straight away. */
  load = async (refresh = false) => {
    if (refresh) this.reloading = true;
    try {
      await getCached<T>(this.path(), (data, meta) => { this.apply(data); this.meta = meta; }, refresh, this.changedOnly);
    } finally {
      this.reloading = false;
    }
  };
}

/** CACHE-06: of several cached reads on one page, the one to tell the user about: an offline one, else the first. */
export const worst = (...metas: (CacheMeta | null)[]) => metas.find((m) => m?.state === 'offline') ?? metas[0] ?? null;

/** "45 s", "12 min", "3 h", "2 days": how old cached data is. */
export function ago(seconds: number): string {
  if (seconds < 60) return `${Math.round(seconds)} s`;
  if (seconds < 3600) return `${Math.round(seconds / 60)} min`;
  if (seconds < 86400) return `${Math.round(seconds / 3600)} h`;
  const days = Math.round(seconds / 86400);
  return `${days} day${days === 1 ? '' : 's'}`;
}
