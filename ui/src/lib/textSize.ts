// UI-84: how large everything is, on this device; theme.js sets it before the first paint. It comes on top of the browser's own text size.
const key = 'rn-huntarr.text-size';
export const textSizes = [['', 'Normal'], ['large', 'Large'], ['larger', 'Larger']] as const;
export const savedTextSize = () => textSizes.find(([v]) => v === localStorage.getItem(key))?.[0] ?? '';
export function setTextSize(to: string) {
  if (to) localStorage.setItem(key, to);
  else localStorage.removeItem(key);
  document.documentElement.dataset.text = to;
}
