import { expect, test } from 'vitest';
import { filterRequests, together, newsText, state, unseen, type MediaRequest } from './requests.svelte';

const request = (id: number, r: Partial<MediaRequest>): MediaRequest => ({ id, kind: 'movie', instance_id: 'r', key: id, title: `Film ${id}`, year: 2000, poster: null, username: 'anna', created_at: '',
  approved: null, item_id: null, ready: false, reason: null, waits: false, seasons: null, progress: null, seconds_left: null, rest: false, release: null, wanted: true, mbid: null, artist: null, album_id: null, note: null, ...r });

test('an answer is news until it was seen, and again when it changes (REQ-08)', () => {
  const list = [request(1, {}), request(2, { approved: true, item_id: 5 }), request(3, { approved: true, item_id: 6, ready: true }), request(4, { approved: false }), request(5, { approved: false, item_id: 7 })];
  expect(unseen(list, {}).map((r) => r.id)).toEqual([3, 4]); // approved but not here yet, or added by hand after all: nothing to say
  expect(unseen(list, { 3: 'ready', 4: 'declined' })).toEqual([]);
  expect(unseen(list, { 3: 'declined', 4: 'declined' }).map((r) => r.id)).toEqual([3]);
  expect(newsText([list[2]])).toContain('ready to watch');
  expect(newsText([list[3]])).toContain('declined');
  expect(newsText([list[2], list[3]])).toContain('2 of your requests');
});

test('what several ask for is one entry, and other seasons another (REQ-26)', () => {
  const list = [request(1, { key: 5, waits: true }), request(2, { key: 5, waits: true, username: 'ben' }), request(3, { key: 5, waits: true, seasons: [2] }), request(4, { key: 5, approved: false }), request(5, { key: 6, waits: true })];
  expect(together(list).map((g) => g.map((r) => r.id))).toEqual([[1, 2], [3], [4], [5]]);
});

test('finds requests by title, person and status (REQ-25)', () => {
  const list = [request(1, { title: 'Amélie', waits: true }), request(2, { title: 'Heat', username: 'ben', approved: true }), request(3, { title: 'OK Computer', artist: 'Radiohead', ready: true, approved: true })];
  const found = (text: string, status = '') => filterRequests(list, text, status).map((r) => r.id);
  expect([found('amelie'), found('BEN'), found('radiohead ok'), found('heat anna'), found('')]).toEqual([[1], [2], [3], [], [1, 2, 3]]);
  expect([found('', 'waiting'), found('', 'coming'), found('', 'ready'), found('', 'declined'), found('heat', 'ready')]).toEqual([[1], [2], [3], [], []]);
});

test('says how far a request is (REQ-09, REQ-10)', () => {
  const says = (r: Partial<MediaRequest>) => state(request(1, r))[0];
  expect(says({ waits: true })).toBe('Waiting for an answer');
  expect(says({ approved: true })).toBe('Being looked for');
  expect(says({ approved: true, item_id: 5, progress: 0.459, seconds_left: 700 })).toBe('Downloading 45% · 12 min left');
  expect(says({ approved: true, item_id: 5, progress: 0, seconds_left: null })).toBe('Downloading 0%');
  expect(says({ approved: false, item_id: 5 })).toBe('Being looked for'); // it came after all
  expect(says({ approved: true, item_id: 5, wanted: false })).toBe('Not looked for now'); // REQ-29
  expect(says({ approved: false, item_id: 5, seasons: [2] })).toBe('Declined'); // the show was here already
});

test('says when it comes out rather than that it is on its way, and names music as such (REQ-20, REQ-23)', () => {
  const says = (r: Partial<MediaRequest>) => state(request(1, { approved: true, item_id: 5, ...r }))[0];
  expect(says({ release: { kind: 'only_cinemas', at: null } })).toBe('Only in cinemas so far');
  expect(says({ release: { kind: 'home', at: '2999-03-14T00:00:00Z' } })).toMatch(/^Out .*2999/);
  expect(says({ release: { kind: 'home', at: '2999-03-14T00:00:00Z' }, progress: 0.5 })).toContain('Downloading');
  expect([says({ ready: true }), says({ ready: true, mbid: 'x' })]).toEqual(['Ready to watch', 'Ready to play']);
});
