import { expect, test } from 'vitest';
import { shareBody, shareOf, shareReady, sharingText } from './sharing';

test('MEDIA-91: what is saved comes back as it was picked', () => {
  for (const [shared, users, to] of [[false, [], 'me'], [true, [], 'all'], [true, [2, 5], 'some']] as const) {
    const s = shareOf(shared, [...users]);
    expect(s.to).toBe(to);
    expect(shareBody(s)).toEqual({ shared, shared_with: users });
  }
});
test('MEDIA-91: chosen people with nobody chosen is not everyone', () => {
  expect(shareReady({ to: 'some', users: [] })).toBe(false);
  expect(shareReady({ to: 'all', users: [] })).toBe(true);
});
test('MEDIA-91: beside its name', () => {
  expect(sharingText({ owner: 'Kim', shared: true })).toBe("Kim's");
  expect(sharingText({ shared: true, shared_with: [2, 5] })).toBe('Shared with 2');
  expect(sharingText({ shared: true, shared_with: [] })).toBe('Shared');
  expect(sharingText({ shared: false, shared_with: [2] })).toBe('');
});
