import { afterEach, expect, test, vi } from 'vitest';
import { keepAwake } from './awake';

afterEach(() => vi.unstubAllGlobals());
const settle = () => new Promise((r) => setTimeout(r));

test('keeps the screen on, asks again when the page is back, and lets go at the end', async () => {
  const locks: { on: boolean }[] = [];
  const page = Object.assign(new EventTarget(), { hidden: false });
  vi.stubGlobal('document', page);
  vi.stubGlobal('navigator', { wakeLock: { request: async () => { const l = { on: true, release: async () => void (l.on = false) }; locks.push(l); return l; } } });
  const stop = keepAwake();
  await settle();
  locks[0].on = false; // the browser let go, as the page was hidden
  page.dispatchEvent(new Event('visibilitychange'));
  await settle();
  expect(locks.map((l) => l.on)).toEqual([false, true]);
  stop();
  page.dispatchEvent(new Event('visibilitychange'));
  keepAwake()(); // over before the browser answered
  await settle();
  expect(locks.map((l) => l.on)).toEqual([false, false, false]);
});

test('a browser that has none, or refuses, is no error', async () => {
  vi.stubGlobal('document', Object.assign(new EventTarget(), { hidden: false }));
  vi.stubGlobal('navigator', {});
  keepAwake()();
  vi.stubGlobal('navigator', { wakeLock: { request: async () => { throw new Error('low battery'); } } });
  keepAwake()();
  await settle();
});
