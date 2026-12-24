import { expect, test } from 'vitest';
import { newsLabel } from './mediaNews.svelte';

test('the number beside My Media says what it counts (MEDIA-48)', () => {
  expect(newsLabel({ requests: 0, open: 2, solved: 0 }, true)).toBe('2 open problems');
  expect(newsLabel({ requests: 1, open: 1, solved: 1 }, true)).toBe('1 request waits for an answer, 1 open problem, 1 problem you reported solved');
  expect(newsLabel({ requests: 2, open: 0, solved: 0 }, false)).toBe('2 of your requests were answered');
});
