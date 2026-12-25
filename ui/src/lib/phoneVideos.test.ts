import { expect, test } from 'vitest';
import { askedText, estimate, sizes } from './phoneVideos.svelte';

test('the estimate is the most a video can take, and the text says what comes next (MEDIA-74)', () => {
  expect(estimate(100, sizes[0].kbits)).toBe(1_971_000_000);
  expect(askedText([{ state: 'waiting' }])).toMatch(/^It is being made/);
  expect(askedText([{ state: 'ready' }, { state: 'making' }])).toMatch(/^2 videos are being made/);
  expect(askedText([{ state: 'ready' }])).toBe('It is ready to save already.');
});
