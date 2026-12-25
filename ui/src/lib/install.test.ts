import { expect, test } from 'vitest';
import { stepsFor } from './install.svelte';

test('the steps fit the browser (UI-83)', () => {
  const of = (agent: string, more: Partial<Parameters<typeof stepsFor>[1]> = {}) => stepsFor(agent, { touch: false, secure: true, asks: false, ...more });
  expect(of('Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 Version/18.0 Mobile/15E148 Safari/604.1', { secure: false })).toBe('ios');
  const mac = 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15';
  expect([of(mac, { touch: true }), of(mac)]).toEqual(['ios', 'mac']); // an iPad says it is a Mac
  const android = 'Mozilla/5.0 (Linux; Android 10; K) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Mobile Safari/537.36';
  expect([of(android), of(android, { asks: true }), of(android, { secure: false })]).toEqual(['android', 'button', 'https']);
  expect(of('Mozilla/5.0 (Android 14; Mobile; rv:140.0) Gecko/140.0 Firefox/140.0')).toBe('firefox');
  expect(of('Mozilla/5.0 (Linux; Android 14; SM-S911B) AppleWebKit/537.36 (KHTML, like Gecko) SamsungBrowser/28.0 Chrome/130.0.0.0 Mobile Safari/537.36')).toBe('samsung');
  expect(of('Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:140.0) Gecko/20100101 Firefox/140.0')).toBe('none');
});
