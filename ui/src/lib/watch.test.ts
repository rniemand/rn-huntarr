import { expect, test, vi } from 'vitest';
import { preferred, restorePlaces, resumeAt, skippable, type Skip, type Subtitle } from './watch';

const track = (key: string, language: string | null, more: Partial<Subtitle> = {}): Subtitle => ({ key, language, label: key, forced: false, sdh: false, picture: false, ...more });

test('offers to skip what is playing, and the next episode at the last credits', () => {
  const skips: Skip[] = [{ kind: 'recap', from: 0, to: 30 }, { kind: 'intro', from: 30, to: 90 }, { kind: 'credits', from: 600, to: 660 }, { kind: 'credits', from: 1200, to: 1298 }];
  const says = (at: number, next = true) => { const s = skippable(skips, at, 1300, next); return s && `${s.label} ${s.to}`; };
  expect([0, 30, 89.5, 100, 610, 1250].map((at) => says(at))).toEqual(['Skip recap 30', 'Skip intro 90', null, null, 'Skip credits 660', 'Next episode null']);
  expect(says(1250, false)).toBeNull();
});

test('taking back a marked season clears it in one go, or puts back each place, those with one last', async () => {
  const sent: unknown[] = [];
  vi.stubGlobal('document', { cookie: 'XSRF-TOKEN=x' });
  vi.stubGlobal('fetch', async (_url: string, init: RequestInit) => (sent.push(JSON.parse(String(init.body))), new Response(null, { status: 204 })));
  const place = { item_id: 1, position: 60, duration: 100, watched: false, updated_at: '2026-01-01T00:00:00Z' };
  await restorePlaces('i', { series_id: 7, season: 2 }, [[1, undefined], [2, undefined]]);
  await restorePlaces('i', { series_id: 7, season: 2 }, [[1, place], [2, undefined]]);
  expect(sent).toEqual([{ series_id: 7, season: 2, watched: false }, { series_id: 7, episode_id: 2, watched: false },
    { series_id: 7, episode_id: 1, watched: false, position: 60, duration: 100, updated_at: place.updated_at }]);
  vi.unstubAllGlobals();
});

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
  const at = (position: number, duration = 6000) => resumeAt({ position, duration });
  expect([at(100), at(30), at(7000), resumeAt(undefined)]).toEqual([95, 0, 0, 0]);
});
