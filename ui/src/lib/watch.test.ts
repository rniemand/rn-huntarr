import { expect, test } from 'vitest';
import { preferred, resumeAt, type Subtitle } from './watch';

const track = (key: string, language: string | null, more: Partial<Subtitle> = {}): Subtitle => ({ key, language, label: key, forced: false, sdh: false, picture: false, ...more });

test('the remembered language picks the full text track first, then pictures, and forced ones last', () => {
  const all = [track('forced', 'en', { forced: true }), track('picture', 'en', { picture: true }), track('sdh', 'en', { sdh: true }), track('text', 'en'), track('french', 'fr'), track('unknown', null)];
  const pick = (tracks: Subtitle[], language: string | null) => preferred(tracks, language)?.key ?? null;
  expect(pick(all, 'en')).toBe('text');
  expect(pick(all.slice(0, 3), 'en')).toBe('sdh');
  expect(pick(all.slice(0, 2), 'en')).toBe('picture');
  expect(pick(all.slice(0, 1), 'en')).toBe('forced');
  expect([pick(all, 'de'), pick(all, 'off'), pick(all, null)]).toEqual([null, null, null]);
});

test('resumes a little before the saved place, but not one hardly begun or past the end', () => {
  const at = (position: number, duration = 6000) => resumeAt({ item_id: 1, position, duration, watched: false });
  expect([at(100), at(30), at(7000), resumeAt(undefined)]).toEqual([95, 0, 0, 0]);
});
