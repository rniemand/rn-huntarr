import { expect, test } from 'vitest';
import { lateAdditions } from './listen';

const songs = (keys: string) => [...keys].map((key) => ({ key }));

test('PLAY-47: a song added while another player was first is kept', () => {
  // a b c is playing; here d was added, there b left and e came
  expect(lateAdditions(songs('abcd'), ['a', 'b', 'c'], songs('ace'))).toEqual(songs('d'));
});
test('PLAY-47: the same song that ended for everybody changes nothing', () => {
  expect(lateAdditions(songs('bc'), ['a', 'b', 'c'], songs('bc'))).toEqual([]);
});
