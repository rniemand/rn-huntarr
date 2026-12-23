import { expect, test } from 'vitest';
import { formatCount } from './count';

test('counts are written as 1,000, and an unknown one as a dash (UI-64)', () => {
  expect([0, 999, 1000, 1234567, -1500, null, undefined].map(formatCount)).toEqual(['0', '999', '1,000', '1,234,567', '-1,500', '—', '—']);
});
