import { expect, test, vi } from 'vitest';
import { clock, Scrub } from './scrub.svelte';

/** A video loaded from 0 to 60 s which counts its seeks. */
function stub(at = 10) {
  const seeks: number[] = [];
  const video = { readyState: 4, buffered: { length: 1, start: () => 0, end: () => 60 }, get currentTime() { return at; }, set currentTime(t) { at = t; seeks.push(t); } };
  return { video, seeks, scrub: new Scrub(() => video as unknown as HTMLVideoElement, () => 300) };
}

test('a drag moves the bar and seeks once, on release', () => {
  const { seeks, scrub } = stub();
  scrub.drag(100);
  scrub.drag(200);
  scrub.drag(999);
  expect([scrub.target, seeks]).toEqual([300, []]);
  scrub.commit();
  scrub.commit(); // the pointer's release and the slider's change both ask
  expect([scrub.target, seeks]).toEqual([null, [300]]);
});

test('skips seek at once where the video is loaded, and once after a run of them elsewhere', () => {
  vi.useFakeTimers();
  const { video, seeks, scrub } = stub();
  scrub.skip(10);
  scrub.skip(-50);
  expect(seeks).toEqual([20, 0]);
  video.currentTime = 55;
  seeks.length = 0;
  for (let i = 0; i < 4; i++) scrub.skip(10);
  expect([scrub.target, seeks]).toEqual([95, []]);
  vi.runAllTimers();
  expect([scrub.target, seeks]).toEqual([null, [95]]);
  vi.useRealTimers();
});

test('the clock shows hours only when there are any', () => {
  expect([0, 65.9, 3599, 3600, 7505, NaN].map(clock)).toEqual(['0:00', '1:05', '59:59', '1:00:00', '2:05:05', '0:00']);
});
