// MEDIA-61: which rows Home has, and in what order; follows the user to any browser (UI-24).
export const homeRows = { continue: 'Continue watching', music: 'Music', list: 'My List', aired: 'Recently aired shows', soon: 'Coming soon', leaving: 'Leaving soon', because: 'Because you watched…',
  movies: 'Recently added movies', episodes: 'Recently added episodes' } as const;
export type HomeRow = keyof typeof homeRows;
export interface RowChoice { id: HomeRow; shown: boolean }
const key = 'rn-huntarr.media-home.rows';
const all = Object.keys(homeRows) as HomeRow[];

/** Stored as "list,-soon": in this order, those with a minus hidden. A row it doesn't name yet (from a newer version) shows after the one it follows by default. */
export function readRows(stored: string | null): RowChoice[] {
  const rows = (stored ?? '').split(',').map((r) => ({ id: r.replace(/^-/, '') as HomeRow, shown: !r.startsWith('-') })).filter((r, i, list) => Object.hasOwn(homeRows, r.id) && list.findIndex((o) => o.id === r.id) === i);
  all.forEach((id, i) => {
    if (!rows.some((r) => r.id === id)) rows.splice(rows.findIndex((r) => r.id === all[i - 1]) + 1, 0, { id, shown: true });
  });
  return rows;
}
export const rows = $state<{ list: RowChoice[] }>({ list: readRows(localStorage.getItem(key)) });
export function saveRows(list: RowChoice[]) {
  rows.list = list;
  const text = list.map((r) => (r.shown ? r.id : `-${r.id}`)).join(',');
  if (text === all.join(',')) localStorage.removeItem(key);
  else localStorage.setItem(key, text);
}
export function moved<T>(list: T[], from: number, by: 1 | -1): T[] {
  const out = [...list];
  [out[from], out[from + by]] = [out[from + by], out[from]];
  return out;
}
