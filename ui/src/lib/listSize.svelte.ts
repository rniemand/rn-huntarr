// UI-68: how many rows Missing, Upgrades, Discover and Radarr's Collections show to a page: one choice for all of them, kept in this browser.
const key = 'rn-huntarr.home.page-size';
export const listSizes = [10, 25, 50, 100];
export const listSize = $state({ n: listSizes.find((n) => n === Number(localStorage.getItem(key))) ?? 10 });
export function setListSize(n: number) {
  listSize.n = n;
  localStorage.setItem(key, String(n));
}
