// UI-83: getting RnHuntarr on the Home Screen or desktop as an app, by what this browser has for it.
export type Steps = 'button' | 'ios' | 'android' | 'firefox' | 'samsung' | 'mac' | 'chrome' | 'https' | 'none';

interface InstallPrompt extends Event { prompt(): Promise<{ outcome: 'accepted' | 'dismissed' }> }
const laterKey = 'rnh-install-later'; // not named rn-huntarr.*: it is about this device, whoever is signed in
const media = (query: string) => typeof matchMedia === 'function' && matchMedia(query).matches;

/** What to tell somebody with this browser; asks: the browser offered a button of its own. */
export function stepsFor(agent: string, { touch, secure, asks }: { touch: boolean; secure: boolean; asks: boolean }): Steps {
  if (asks) return 'button';
  if (/iPhone|iPad|iPod/.test(agent) || (/Macintosh/.test(agent) && touch)) return 'ios'; // an iPad says it is a Mac
  if (!secure) return 'https';
  if (/Android/.test(agent)) return /Firefox/.test(agent) ? 'firefox' : /SamsungBrowser/.test(agent) ? 'samsung' : 'android';
  if (/Macintosh/.test(agent) && /Version\/\d+.*Safari/.test(agent)) return 'mac';
  return /Chrome\//.test(agent) ? 'chrome' : 'none';
}

export const install = $state<{ asks: InstallPrompt | null; here: boolean; later: boolean }>({
  asks: null, here: media('(display-mode: standalone)') || (typeof navigator !== 'undefined' && !!(navigator as { standalone?: boolean }).standalone), later: typeof localStorage !== 'undefined' && localStorage.getItem(laterKey) !== null,
});
export const steps = () => stepsFor(navigator.userAgent, { touch: navigator.maxTouchPoints > 1, secure: isSecureContext, asks: !!install.asks });
export const onPhone = () => media('(hover: none) and (pointer: coarse)');

export function notNow() {
  localStorage.setItem(laterKey, '1');
  install.later = true;
}
/** Straight from a click. The browser's question can be asked once. */
export async function askInstall() {
  const { asks } = install;
  install.asks = null;
  const answer = await asks?.prompt();
  if (answer?.outcome === 'accepted') install.here = true;
}

if (typeof window !== 'undefined') {
  addEventListener('beforeinstallprompt', (e) => {
    e.preventDefault(); // no banner of the browser's own: it is offered in the page
    install.asks = e as InstallPrompt;
  });
  addEventListener('appinstalled', () => { [install.here, install.asks] = [true, null]; });
}
