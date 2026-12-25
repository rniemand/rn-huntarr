import { expect, test } from 'vitest';
import { onlyHere, pickTv } from './tv';

test("a TV can't reach this device's own name (WATCH-58)", () => {
  expect(['localhost', 'app.localhost', '127.0.0.1', '[::1]', '192.168.1.5', 'nas', 'localhost.example.com', 'media.example.com'].map(onlyHere)).toEqual([true, true, true, true, false, false, false, false]);
});

test('the list of TVs says why it stayed away, but not that it was closed (WATCH-58)', async () => {
  const said = (name: string | null) => pickTv({ remote: { prompt: async () => { if (name) throw new DOMException('', name); } } } as unknown as HTMLVideoElement);
  expect([await said(null), await said('NotAllowedError')]).toEqual(['', '']);
  expect(await said('NotFoundError')).toMatch('No TV or speaker was found');
  expect(await said('NotSupportedError')).toMatch("can't send this to a TV");
  let asked = 0;
  expect(await pickTv({ webkitShowPlaybackTargetPicker: () => asked++ } as unknown as HTMLVideoElement)).toBe('');
  expect(asked).toBe(1);
});
