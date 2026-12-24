import { expect, test } from 'vitest';
import { nextRun } from './schedule';

const now = new Date('2026-12-24T14:00:00Z'); // a Thursday
const next = (s: Partial<Parameters<typeof nextRun>[0]>) => nextRun({ hour: 14, minute: 30, days: [], enabled: true, last_fired_on: null, ...s }, now)?.toISOString().slice(0, 16);

test('when a schedule runs next', () => {
  expect(next({})).toBe('2026-12-24T14:30');
  expect(next({ hour: 2 })).toBe('2026-12-25T02:30'); // passed today
  expect(next({ hour: 13, minute: 57 })).toBe('2026-12-24T13:57'); // about to run
  expect(next({ hour: 13, minute: 57, last_fired_on: '2026-12-24' })).toBe('2026-12-25T13:57'); // it has
  expect(next({ days: ['monday', 'wednesday'] })).toBe('2026-12-28T14:30');
  expect(next({ hour: 2, days: ['thursday'] })).toBe('2026-12-31T02:30'); // a week on
  expect(next({ enabled: false })).toBeUndefined();
});
