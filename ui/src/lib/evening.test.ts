import { expect, test, vi } from 'vitest';

const store = new Map<string, string>();
vi.stubGlobal('localStorage', { getItem: (k: string) => store.get(k) ?? null, setItem: (k: string, v: string) => store.set(k, v), removeItem: (k: string) => store.delete(k) });
vi.stubGlobal('Storage', class {}); // prefs.ts watches its writes
vi.stubGlobal('BroadcastChannel', class { postMessage() {} });
vi.stubGlobal('addEventListener', () => {});
vi.stubGlobal('document', { addEventListener: () => {} });
vi.stubGlobal('window', globalThis);

test('a movie night is planned for eight, this evening or tomorrow', async () => {
  const { evening, localInput, toTell } = await import('./nights.svelte');
  expect(localInput(evening(new Date(2026, 11, 28, 15, 0)))).toBe('2026-12-28T20:00');
  expect(localInput(evening(new Date(2026, 11, 31, 19, 45)))).toBe('2027-01-01T20:00');
  const night = { id: 1, kind: 'movie' as const, instance_id: 'i', item_id: 1, title: 'Up', note: '', at: '', host: 'anna', mine: false, coming: null, guests: [], open: false };
  expect(toTell([night, { ...night, id: 2, coming: true }, { ...night, id: 3, mine: true }, { ...night, id: 4, coming: true, open: true }, { ...night, id: 5, coming: false, open: true }]).map((n) => n.id)).toEqual([1, 4]);
});

test('a kept sound is read back within its limits, and what is turned up is made room for', async () => {
  const { readTone, room, toneName } = await import('./tone.svelte');
  expect(readTone('6,-99,x')).toEqual({ bass: 6, voice: -10, treble: 0 });
  expect([toneName(readTone(null)), toneName(readTone('6,0,0')), toneName(readTone('1,0,0'))]).toEqual(['As recorded', 'More bass', 'Your own']);
  expect(room(readTone('-5,-1,0'))).toBe(1);
  expect(room(readTone('6,0,0'))).toBeCloseTo(0.5, 1);
});

test('without a trace is of the account that turned it on, for twelve hours, and not for a limited one', async () => {
  vi.useFakeTimers();
  const { setTraceless, traceless } = await import('./traceless.svelte');
  const { session } = await import('./session.svelte');
  Object.assign(session, { ready: true, username: 'kim', limited: false });
  setTraceless(true);
  expect(traceless()).toBe(true);
  session.username = 'sam';
  expect(traceless()).toBe(false);
  Object.assign(session, { username: 'kim', limited: true });
  expect(traceless()).toBe(false);
  session.limited = false;
  vi.advanceTimersByTime(12 * 3600_000 + 1000);
  expect(traceless()).toBe(false);
  vi.useRealTimers();
});
