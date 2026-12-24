import { expect, test } from 'vitest';
import { newRules, rulesText } from './autoPlaylist';

test('says what a playlist fills itself with (QUEUE-24)', () => {
  expect(rulesText(newRules())).toBe('up to 100 songs, in a random order');
  expect(rulesText({ ...newRules(), genre: 'Rock', min_rating: 4, liked: true, not_played_days: 1, from_year: 1990, to_year: 1999, order: 'played', limit: 1 }))
    .toBe('Rock · rated 4 and up · liked · 1990–1999 · not played for 1 day · up to 1 song, the most played first');
});
