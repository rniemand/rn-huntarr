import { expect, test } from 'vitest';
import { seconds, sortQueue, timeLeft, type QueueOrder, withProgress } from './queueSort';

test('seconds reads days too', () => expect([seconds('00:01:05'), seconds('1.02:00:00'), seconds(null)]).toEqual([65, 93_600, Infinity]));

test('timeLeft (HOME-24)', () => expect(['1.02:03:04', '2.00:10:00', '02:05:00', '00:00:20', '00:00:00', null].map(timeLeft))
  .toEqual(['1 day 2 h', '2 days', '2 h 5 min', 'under a minute', '—', '—']));

test('sortQueue (HOME-23)', () => {
  const item = (title: string, tracked_status: string, size: number, size_left: number, time_left: string | null) => ({ title, tracked_status, status: 'downloading', size, size_left, time_left });
  const all = [item('C', 'ok', 100, 50, null), item('A', 'warning', 300, 30, '1.00:00:00'), item('B', 'error', 200, 200, '00:05:00')];
  const by = (order: QueueOrder) => sortQueue(all, order).map((i) => i.title).join('');
  expect([by(''), by('problems'), by('soonest'), by('least'), by('size'), by('title')]).toEqual(['CAB', 'BAC', 'BAC', 'BCA', 'ABC', 'ABC']);
});

test('an item shows how far SABnzbd is, never less than the *arr knows (SAB-28)', () => {
  const item = { title: 'a', tracked_status: 'ok', status: 'queued', size: 1000, size_left: 600, time_left: null };
  const now = { status: 'Downloading', percentage: 75, time_left: '0:05:00' };
  expect(withProgress(item, now)).toEqual({ ...item, status: 'downloading', size_left: 250, time_left: '0:05:00' });
  expect(withProgress(item, { ...now, percentage: 10 }).size_left).toBe(600);
  expect(withProgress(item, undefined)).toBe(item);
  expect(withProgress(item, { ...now, status: 'Grabbing' })).toBe(item);
  const done = { ...item, status: 'completed', size_left: 0 };
  expect(withProgress(done, now)).toBe(done);
});
