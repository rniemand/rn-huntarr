import { expect, test } from 'vitest';
import { inviteLink, inviteToken } from './invite';

test('the token of an invitation is only behind the # and comes back out (USERS-39)', () => {
  const link = new URL(inviteLink('https://media.example/', 'aB-_9'));
  expect([link.origin, link.pathname, link.search]).toEqual(['https://media.example', '/invite', '']);
  expect(inviteToken(link.hash)).toBe('aB-_9');
  expect(inviteToken('')).toBe('');
});
