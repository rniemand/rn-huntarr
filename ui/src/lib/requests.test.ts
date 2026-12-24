import { expect, test } from 'vitest';
import { newsText, unseen, type MediaRequest } from './requests.svelte';

const request = (id: number, r: Partial<MediaRequest>): MediaRequest => ({ id, kind: 'movie', instance_id: 'r', key: id, title: `Film ${id}`, year: 2000, poster: null, username: 'anna', created_at: '',
  approved: null, item_id: null, ready: false, reason: null, ...r });

test('an answer is news until it was seen, and again when it changes (REQ-08)', () => {
  const list = [request(1, {}), request(2, { approved: true, item_id: 5 }), request(3, { approved: true, item_id: 6, ready: true }), request(4, { approved: false }), request(5, { approved: false, item_id: 7 })];
  expect(unseen(list, {}).map((r) => r.id)).toEqual([3, 4]); // approved but not here yet, or added by hand after all: nothing to say
  expect(unseen(list, { 3: 'ready', 4: 'declined' })).toEqual([]);
  expect(unseen(list, { 3: 'declined', 4: 'declined' }).map((r) => r.id)).toEqual([3]);
  expect(newsText([list[2]])).toContain('ready to watch');
  expect(newsText([list[3]])).toContain('declined');
  expect(newsText([list[2], list[3]])).toContain('2 of your requests');
});
