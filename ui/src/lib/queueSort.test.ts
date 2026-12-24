import { expect, test } from 'vitest';
import { seconds, sortQueue, type QueueOrder } from './queueSort';

test('seconds reads days too', () => expect([seconds('00:01:05'), seconds('1.02:00:00'), seconds(null)]).toEqual([65, 93_600, Infinity]));

test('sortQueue (HOME-23)', () => {
  const item = (title: string, tracked_status: string, size: number, size_left: number, time_left: string | null) => ({ title, tracked_status, status: 'downloading', size, size_left, time_left });
  const all = [item('C', 'ok', 100, 50, null), item('A', 'warning', 300, 30, '1.00:00:00'), item('B', 'error', 200, 200, '00:05:00')];
  const by = (order: QueueOrder) => sortQueue(all, order).map((i) => i.title).join('');
  expect([by(''), by('problems'), by('soonest'), by('least'), by('size'), by('title')]).toEqual(['CAB', 'BAC', 'BAC', 'BCA', 'ABC', 'ABC']);
});
