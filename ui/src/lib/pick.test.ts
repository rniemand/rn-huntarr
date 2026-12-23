import { expect, test } from 'vitest';
import { pickPage, pickRows } from './pick';

const order = [1, 2, 3, 4, 5];

test('a click ticks or unticks one', () => {
  expect([...pickRows(new Set<number>(), order, 2, null, false)]).toEqual([2]);
  expect([...pickRows(new Set([2, 3]), order, 2, 3, false)]).toEqual([3]);
});

test('a shift-click ticks everything from the last one clicked, in the order shown', () => {
  expect([...pickRows(new Set([4]), order, 2, 4, true)].sort()).toEqual([2, 3, 4]);
  expect([...pickRows(new Set([1, 2, 3]), order, 3, 1, true)]).toEqual([]); // the one clicked was ticked, so the range is unticked
  expect([...pickRows(new Set<number>(), order, 2, 9, true)]).toEqual([2]); // the last one is no longer shown
});

test('select all ticks what is shown and keeps the rest, or unticks what is shown', () => {
  expect([...pickPage(new Set([9]), [1, 2])]).toEqual([9, 1, 2]);
  expect([...pickPage(new Set([9, 1, 2]), [1, 2])]).toEqual([9]);
});
