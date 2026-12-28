import { expect, test } from 'vitest';
import { daysText, nextText } from './wakeUps';

test('says on which days and when next (CAST-17)', () => {
  expect([0, 127, 62, 65, 2 + 8 + 1].map(daysText)).toEqual(['Once', 'Every day', 'Weekdays', 'Weekends', 'Mon, Wed, Sun']);
  const now = '2026-12-28T22:10:00';
  expect([nextText('2026-12-28T23:00:00', now), nextText('2026-12-29T07:00:00', now)]).toEqual(['today', 'tomorrow']);
  expect(nextText('2026-12-31T07:00:00', now)).not.toMatch(/today|tomorrow|\d/);
  expect(nextText('2027-01-04T07:00:00', now)).toMatch(/4/); // CAST-18: the same day a week on
});
