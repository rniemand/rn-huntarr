import { expect, test } from 'vitest';
import { onlyHere, pickTv } from './tv';

test("a TV can't reach this device's own name (WATCH-58)", () => {
  expect(['localhost', 'app.localhost', '127.0.0.1', '[::1]', '192.168.1.5', 'nas', 'localhost.example.com', 'media.example.com'].map(onlyHere)).toEqual([true, true, true, true, false, false, false, false]);
});

test("AirPlay's list comes from Safari (WATCH-58)", () => {
  let asked = 0;
  pickTv({ webkitShowPlaybackTargetPicker: () => asked++ } as unknown as HTMLVideoElement);
  pickTv({} as HTMLVideoElement);
  expect(asked).toBe(1);
});
