// MEDIA-55: whether the pictures and stories of episodes not watched yet are hidden; follows the user to any browser (UI-24).
const key = 'rn-huntarr.hide-spoilers';
export const spoilers = $state({ hide: localStorage.getItem(key) === '1' });
export function hideSpoilers(on: boolean) {
  spoilers.hide = on;
  localStorage.setItem(key, on ? '1' : '0');
}
