// MEDIA-92: what this account searched for in My Media, the newest first.
const key = 'rn-huntarr.media-searches';
const most = 6;
export const withSearch = (list: string[], text: string) => {
  const t = text.trim().slice(0, 100);
  return t.length < 2 ? list : [t, ...list.filter((x) => x.toLowerCase() !== t.toLowerCase())].slice(0, most);
};
export function recentSearches(): string[] {
  try {
    const list = JSON.parse(localStorage.getItem(key) ?? '[]');
    return Array.isArray(list) ? list.filter((x) => typeof x === 'string').slice(0, most) : [];
  } catch {
    return [];
  }
}
export function saveSearches(list: string[]) {
  localStorage.setItem(key, JSON.stringify(list));
  return list;
}
