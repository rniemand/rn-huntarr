import { expect, test } from 'vitest';
import { oldEnough, tabOf, type CleanupTitle } from './cleanup';

const now = new Date('2026-07-15T12:00:00Z');

test('CLEAN-03: older than so many months', () => {
  expect(oldEnough('2026-06-15T11:00:00Z', 1, now)).toBe(true);
  expect(oldEnough('2026-06-16T12:00:00Z', 1, now)).toBe(false);
  expect(oldEnough('2025-07-14T00:00:00Z', 12, now)).toBe(true);
});

test('CLEAN-03: a title without a date shows only under any age', () => {
  expect(oldEnough(null, 1, now)).toBe(false);
  expect(oldEnough(null, 0, now)).toBe(true);
});

test('CLEAN-05: a kept title is only under Kept', () => {
  const t = { reason: 'watched', kept: false } as CleanupTitle;
  expect(tabOf(t)).toBe('watched');
  expect(tabOf({ ...t, kept: true })).toBe('kept');
  expect(tabOf({ ...t, leaves_on: '2026-08-01T00:00:00Z' })).toBe('leaving');
});
