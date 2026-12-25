import { beforeEach, expect, test, vi } from 'vitest';
import { all, newer, toldAll, untold } from './whatsNew';

const saved = new Map<string, string>();
vi.stubGlobal('localStorage', { getItem: (k: string) => saved.get(k) ?? null, setItem: (k: string, v: string) => void saved.set(k, v) });
beforeEach(() => saved.clear());

test('versions are compared by number (UPD-03)', () => {
  expect([newer('0.2.10', '0.2.9'), newer('0.2.9', '0.2.10'), newer('1.0.0', '0.9.9'), newer('0.2.9', '0.2.9')]).toEqual([true, false, true, false]);
  expect(all.every((n, i) => i === 0 || !newer(n.version, all[i - 1].version) && n.date <= all[i - 1].date)).toBe(true); // the newest first
});

test('a new account is told nothing from before it, an older one everything, once', () => {
  expect(untold(true, '2099-01-01T00:00:00Z')).toEqual([]);
  expect(untold(true, '2020-01-01T00:00:00Z')).toEqual(all);
  expect(untold(true, null)).toEqual(all);
  expect(untold(false, null).some((n) => n.admin)).toBe(false);
  toldAll();
  expect(untold(true, '2020-01-01T00:00:00Z')).toEqual([]);
});

test('skipped releases are told together', () => {
  saved.set('rn-huntarr.news-seen', '0.2.315');
  const told = new Set(untold(true, '2099-01-01T00:00:00Z').map((n) => n.version)); // told before, so its age says nothing
  expect(told.has('0.2.316') && told.has('0.2.317') && !told.has('0.2.315')).toBe(true);
});
