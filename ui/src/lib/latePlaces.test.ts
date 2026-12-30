// @vitest-environment jsdom
// @vitest-environment-options { "url": "http://localhost/" }
import { beforeEach, expect, test } from 'vitest';
import { ApiError } from './api';
import { sendPlace, tellLatePlaces, type LatePlace } from './latePlaces';

// WATCH-68
const kept = () => (JSON.parse(localStorage.getItem('rnh-late-places') ?? '[]') as LatePlace[]).map((p) => p.position);
const at = (position: number, item = '7', user = 'kim'): LatePlace => ({ user, instance: 'a', item, position, duration: 100, at: `t${position}` });
const down = () => Promise.reject(new ApiError(503, 'away'));
beforeEach(() => localStorage.clear());

test('only the last place of a video is kept until it is told, for its own account', async () => {
  await expect(sendPlace(at(10), down)).rejects.toThrow();
  await expect(sendPlace(at(20), down)).rejects.toThrow();
  await expect(sendPlace(at(5, '8', 'someone'), down)).rejects.toThrow();
  expect(kept()).toEqual([20, 5]);
  await tellLatePlaces('kim', down);
  expect(kept()).toHaveLength(2);
  const told: number[] = [];
  await tellLatePlaces('kim', async (p) => told.push(p.position));
  expect([told, kept()]).toEqual([[20], [5]]);
});
test('an answer to an earlier place leaves a later one; a refused one is dropped', async () => {
  let answer = () => {};
  const first = sendPlace(at(10), () => new Promise<void>((r) => (answer = r)));
  await expect(sendPlace(at(20), down)).rejects.toThrow();
  answer();
  await first;
  expect(kept()).toEqual([20]);
  await expect(sendPlace(at(30), () => Promise.reject(new ApiError(404, 'gone')))).rejects.toThrow();
  expect(kept()).toEqual([]);
});
