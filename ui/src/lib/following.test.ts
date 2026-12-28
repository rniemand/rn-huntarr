import { expect, test } from 'vitest';
import { byNext, nextOf, type Followed } from './following';

const one = (title: string, p: Partial<Followed> = {}): Followed => ({ instance_id: 'i', instance_name: null, id: 1, title, year: 0, poster: null, next: null, next_title: null, release: null, ...p });
test('what comes soonest is first, and what has no date last (MEDIA-104)', () => {
  const list = [one('a'), one('b', { next: '2027-03-01T00:00:00Z' }), one('c', { release: { kind: 'home', at: '2027-01-05T00:00:00Z' } }), one('d', { release: { kind: 'unknown', at: null } })];
  expect(byNext(list).map((s) => s.title)).toEqual(['c', 'b', 'a', 'd']);
  expect(nextOf(list[0], 'show')).toBe('');
  expect(nextOf(one('e', { next: '2027-03-01T00:00:00Z', next_title: 'Fourth' }), 'music')).toMatch(/^Fourth · .*1/); // its day, in any zone
});
