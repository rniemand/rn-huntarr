// @vitest-environment jsdom
import { expect, test, vi } from 'vitest';
import { poller } from './poll';

test('a poller rests while the browser tab is hidden and catches up when it is back', async () => {
  vi.useFakeTimers();
  let hidden = false;
  vi.spyOn(document, 'hidden', 'get').mockImplementation(() => hidden);
  const show = (on: boolean) => { hidden = !on; document.dispatchEvent(new Event('visibilitychange')); };
  let runs = 0;
  const stop = poller(async () => { runs++; }, 1000).start();
  await vi.advanceTimersByTimeAsync(2500);
  expect(runs).toBe(3); // at 0, 1 and 2 s
  show(false);
  await vi.advanceTimersByTimeAsync(10_000);
  expect(runs).toBe(3);
  show(true);
  await vi.advanceTimersByTimeAsync(0);
  expect(runs).toBe(4);
  show(false); show(true); // a quick look away: no extra run, and still one timer
  await vi.advanceTimersByTimeAsync(1000);
  expect(runs).toBe(5);
  stop();
  show(false); show(true);
  await vi.advanceTimersByTimeAsync(5000);
  expect(runs).toBe(5);
});
