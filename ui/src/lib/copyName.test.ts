import { expect, it } from 'vitest';
import { copyName } from './copyName';

it("names a playlist's copy", () => {
  expect(copyName('Mix', ['Mix'])).toBe('Mix (copy)');
  expect(copyName('Mix', ['Mix', 'mix (COPY)'])).toBe('Mix (copy 2)');
  expect(copyName('x'.repeat(100), [])).toHaveLength(100);
});
