import { expect, test } from 'vitest';
import { withSearch } from './recent';

test('MEDIA-92: the newest first, each once, six at most', () => {
  expect(withSearch(['dune', 'Alien'], ' alien ')).toEqual(['alien', 'dune']);
  expect(withSearch(['a1', 'a2', 'a3', 'a4', 'a5', 'a6'], 'new')).toEqual(['new', 'a1', 'a2', 'a3', 'a4', 'a5']);
  expect(withSearch(['dune'], ' d ')).toEqual(['dune']);
});
