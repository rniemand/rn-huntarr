import { expect, test } from 'vitest';
import { isTv, nearest, type Box } from './remote';

const box = (left: number, top: number, width = 100, height = 150): Box => ({ left, top, right: left + width, bottom: top + height });
// two rows of posters beside a side panel's links
const side = [box(0, 0, 80, 30), box(0, 40, 80, 30), box(0, 80, 80, 30)];
const row = (top: number) => [100, 210, 320].map((left) => box(left, top));
const all = [...side, ...row(0), ...row(200)]; // 0-2, 3-5, 6-8
const go = (from: number, way: Parameters<typeof nearest>[2]) => nearest(all[from], all, way);

test('goes to the next one in a row, and to the row below (UI-82)', () => {
  expect([go(3, 'ArrowRight'), go(4, 'ArrowLeft'), go(4, 'ArrowDown'), go(7, 'ArrowUp')]).toEqual([4, 3, 7, 4]);
});
test('from the first poster to the side panel, and back', () => {
  expect(go(3, 'ArrowLeft')).toBeLessThan(3);
  expect(go(1, 'ArrowRight')).toBe(3);
  expect([go(0, 'ArrowDown'), go(2, 'ArrowUp')]).toEqual([1, 1]);
});
test('nothing that way', () => expect([go(5, 'ArrowRight'), go(0, 'ArrowLeft'), go(4, 'ArrowUp')]).toEqual([-1, -1, -1]));
test('what is straight ahead comes before what is near but off to a side', () =>
  expect(nearest(box(0, 0), [box(110, 160, 20, 20), box(400, 0)], 'ArrowRight')).toBe(1));
test('a long slider just above the buttons is not beside them', () => {
  const buttons = [box(14, 660, 32, 32), box(60, 660, 32, 32)];
  expect(nearest(buttons[0], [...buttons, box(14, 640, 1230, 22)], 'ArrowRight')).toBe(1);
  expect(nearest(buttons[0], [...buttons, box(14, 640, 1230, 22)], 'ArrowUp')).toBe(2);
});
test('knows a TV', () => {
  expect(['Mozilla/5.0 (SMART-TV; LINUX; Tizen 6.5) AppleWebKit/537.36', 'Mozilla/5.0 (Web0S; Linux/SmartTV) AppleWebKit/537.36', 'Mozilla/5.0 (Linux; Android 9; AFTKA) Silk/120', 'Mozilla/5.0 (Linux; Android 12; BRAVIA 4K) Chrome/120'].map(isTv)).toEqual([true, true, true, true]);
  expect(['Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/140 Safari/537.36', 'Mozilla/5.0 (iPhone; CPU iPhone OS 19_0 like Mac OS X)', 'Mozilla/5.0 (Linux; Android 15; Pixel 9) Chrome/140 Mobile'].map(isTv)).toEqual([false, false, false]);
});
