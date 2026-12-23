import { expect, test } from 'vitest';
import { byTitle, sortName } from './titleSort';

test('titles sort without a leading The, A or An (LIB-71)', () => {
  expect(['The Wire', 'A Quiet Place', 'an Education', 'The A-Team'].map(sortName)).toEqual(['Wire', 'Quiet Place', 'Education', 'A-Team']);
  expect(['Theodora', 'A', 'The', 'A.I.', 'Anna', 'Them'].map(sortName)).toEqual(['Theodora', 'A', 'The', 'A.I.', 'Anna', 'Them']); // not an article
  expect(['Zodiac', 'The Wire', 'Élite', 'An Education', 'Fargo'].sort(byTitle)).toEqual(['An Education', 'Élite', 'Fargo', 'The Wire', 'Zodiac']);
});
