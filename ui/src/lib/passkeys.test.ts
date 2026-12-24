import { expect, test } from 'vitest';
import { decode, encode, whyNot } from './passkeys';

test('bytes come back the same, in letters an address can hold', () => {
  const bytes = Uint8Array.from({ length: 256 }, (_, i) => i);
  expect(encode(bytes.buffer)).not.toMatch(/[+/=]/);
  expect(decode(encode(bytes.buffer))).toEqual(bytes);
});

test('passkeys need https and a name', () => {
  expect(whyNot('home.example', false, true)).toMatch(/https/);
  expect(whyNot('192.168.1.4', true, true)).toMatch(/IP address/);
  expect(whyNot('home.example', true, false)).toMatch(/browser/);
  expect(whyNot('home.example', true, true)).toBe('');
});
