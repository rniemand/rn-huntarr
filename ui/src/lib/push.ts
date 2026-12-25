import { get, post } from './api';

// REQ-11: RnHuntarr's messages on this device, also while it is closed, through the browser maker's own service.
export type PushState = 'on' | 'off' | 'blocked' | 'https' | 'home-screen' | 'none';

const bytes = (text: string) => Uint8Array.from(atob(text.replace(/-/g, '+').replace(/_/g, '/')), (c) => c.charCodeAt(0));
const same = (a: ArrayBuffer | null, b: Uint8Array) => !!a && a.byteLength === b.length && new Uint8Array(a).every((n, i) => n === b[i]);
const current = async () => (await navigator.serviceWorker?.getRegistration())?.pushManager?.getSubscription();
const tell = (s: PushSubscription) => {
  const { endpoint, keys } = s.toJSON();
  return post('/api/push', { endpoint, p256dh: keys?.p256dh, auth: keys?.auth });
};

export async function pushState(): Promise<PushState> {
  if (!isSecureContext) return 'https';
  if (!('serviceWorker' in navigator) || !('PushManager' in window)) return /iPhone|iPad/.test(navigator.userAgent) || (navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1) ? 'home-screen' : 'none';
  if (Notification.permission === 'denied') return 'blocked';
  const on = await current();
  if (!on) return 'off';
  const { key } = await get<{ key: string }>('/api/push');
  if (!same(on.options.applicationServerKey, bytes(key))) return 'off'; // made for another RnHuntarr at this address, or one set up afresh
  await tell(on); // it may have been another account's
  return 'on';
}

/** On a click: the browser asks first. */
export async function pushOn(): Promise<PushState> {
  const allowed = await Notification.requestPermission();
  if (allowed !== 'granted') return allowed === 'denied' ? 'blocked' : 'off';
  const { key } = await get<{ key: string }>('/api/push');
  await navigator.serviceWorker.register('/sw.js');
  const { pushManager } = await navigator.serviceWorker.ready;
  const old = await pushManager.getSubscription();
  if (old && !same(old.options.applicationServerKey, bytes(key))) await old.unsubscribe();
  await tell(await pushManager.subscribe({ userVisibleOnly: true, applicationServerKey: bytes(key) }));
  return 'on';
}

/** AUTH-11: another account uses this browser now: its messages come here, and no longer those of the last one. */
export async function pushMove() {
  const on = await current();
  if (on) await tell(on);
}

export async function pushOff() {
  const on = await current();
  if (!on) return;
  await post('/api/push/remove', { endpoint: on.endpoint });
  await on.unsubscribe();
}
export const pushTest = async () => post('/api/push/test', { endpoint: (await current())?.endpoint });
