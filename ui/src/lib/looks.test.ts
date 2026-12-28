import { expect, test } from 'vitest';
import { colours, look, pictures } from './looks';

test('USERS-44: a choice shows; without one, or with one from a later version, the first letter', () => {
  expect(look('kim', { colour: 'teal', icon: 'fox' })).toEqual({ colour: colours.teal, text: pictures.fox });
  expect(look('kim', { colour: 'nope', icon: 'nope' })).toEqual(look('kim'));
  expect(look('kim').text).toBe('K');
  expect(look('')).toMatchObject({ text: '?' });
});
test('USERS-44: the server takes every name', () => {
  for (const n of [...Object.keys(colours), ...Object.keys(pictures)]) expect(n).toMatch(/^[a-z]{1,20}$/);
});
