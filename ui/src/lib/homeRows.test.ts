import { expect, test, vi } from 'vitest';

const kept = new Map<string, string>();
vi.stubGlobal('localStorage', { getItem: (k: string) => kept.get(k) ?? null, setItem: (k: string, v: string) => void kept.set(k, v), removeItem: (k: string) => void kept.delete(k) });
const { moved, readRows, saveRows } = await import('./homeRows.svelte');

const text = (list: ReturnType<typeof readRows>) => list.map((r) => (r.shown ? r.id : `-${r.id}`)).join(',');
const usual = 'continue,music,list,aired,soon,leaving,because,movies,episodes';

test('nothing chosen: every row, as it was', () => expect([text(readRows(null)), text(readRows(''))]).toEqual([usual, usual]));
test('keeps the order and what is hidden, and drops what it does not know or has twice', () =>
  expect(text(readRows('episodes,-soon,toString,continue,-soon,list,aired,leaving,because,movies'))).toBe('episodes,-soon,continue,music,list,aired,leaving,because,movies'));
test('a row from a newer version follows the one it usually follows', () =>
  expect(text(readRows('movies,episodes,-because,leaving,continue,list,aired'))).toBe('movies,episodes,-because,leaving,continue,music,list,aired,soon'));
test('keeps nothing when it is as it was', () => {
  saveRows(moved(readRows(null), 0, 1));
  expect([...kept.values()]).toEqual(['music,continue,list,aired,soon,leaving,because,movies,episodes']);
  saveRows(readRows(null));
  expect(kept.size).toBe(0);
});
test('moves a row by one', () => expect(text(moved(readRows(null), 1, -1))).toBe('music,continue,list,aired,soon,leaving,because,movies,episodes'));
