import { expect, test } from 'vitest';
import { blends, levels, sleepLevel } from './crossfade';

const song = (albumId: number, instanceId = 'i') => ({ albumId, instanceId });
test('songs blend unless they follow each other on an album, or one is short (PLAY-41)', () => {
  expect(blends(song(1), song(2), 200, 6)).toBe(true);
  expect(blends(song(1), song(1), 200, 6)).toBe(false);
  expect(blends(song(1), song(1, 'other'), 200, 6)).toBe(true);
  expect(blends(song(1), song(2), 15, 6)).toBe(false);
  expect(blends(song(1), undefined, 200, 6)).toBe(false);
  expect(blends(song(1), song(2), 200, 0)).toBe(false);
});
test('one goes as the other comes, as loud together as one', () => {
  expect(levels(6, 6)).toEqual({ out: 1, into: 0 });
  expect(levels(0, 6).out).toBeCloseTo(0);
  for (const left of [5, 3, 1]) expect(levels(left, 6).out ** 2 + levels(left, 6).into ** 2).toBeCloseTo(1);
});

test('the sleep timer fades over the last 30 seconds', () => {
  expect([60_000, 30_000, 15_000, 0, -500].map(sleepLevel)).toEqual([1, 1, 0.5, 0, 0]);
});
