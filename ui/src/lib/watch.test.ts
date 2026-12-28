import { expect, test, vi } from 'vitest';
import { alongside, eveningOf, sameTimeOn, secondOf, timeLeft, chapterAt, cueLookOf, forMoment, isOwn, languageOf, lowerHeight, opening, preferred, raisedLine, rememberLanguage, restorePlaces, resumeAt, skippable, useEverywhere, viewings, watchedText, type Skip, type Subtitle, savedHeight, saveHeight } from './watch';

const track = (key: string, language: string | null, more: Partial<Subtitle> = {}): Subtitle => ({ key, language, label: key, forced: false, sdh: false, picture: false, ...more });

test('says when an episode was watched (MEDIA-111)', () => {
  const p = { item_id: 1, position: 0, duration: 100, watched: true, updated_at: '2026-12-20T12:00:00Z' };
  expect(viewings({ ...p, before: ['2025-01-02T12:00:00Z'] })).toEqual(['2026-12-20T12:00:00Z', '2025-01-02T12:00:00Z']);
  expect(viewings({ ...p, position: 40, before: ['2025-01-02T12:00:00Z'] })).toEqual(['2025-01-02T12:00:00Z']); // being watched again
  expect([watchedText(undefined), watchedText({ ...p, watched: false })]).toEqual(['', '']);
  expect(watchedText(p)).toMatch(/^Watched on .*2026/);
  expect(watchedText({ ...p, before: Array(6).fill('2025-01-02T12:00:00Z') })).toMatch(/^Watched 7 times: .* and earlier$/);
});

test('names the chapter at a time (WATCH-40)', () => {
  const chapters = [{ from: 5, title: 'Opening' }, { from: 300, title: null }];
  expect([0, 5, 299, 300, 9999].map((at) => chapterAt(chapters, at)?.name)).toEqual([undefined, 'Opening', 'Opening', 'Chapter 2', 'Chapter 2']);
});

test('a stored look keeps only what there is to choose, and height counts lines from the bottom (WATCH-41)', () => {
  expect(cueLookOf(null)).toEqual({ color: '', back: '', height: '' });
  expect(cueLookOf('yellow|striped|4')).toEqual({ color: 'yellow', back: '', height: '4' });
  expect([raisedLine('one', 0), raisedLine('one', 2), raisedLine('one\ntwo\n', 2)]).toEqual(['auto', -3, -4]);
});

test('offers to skip what is playing, and the next episode at the last credits', () => {
  const skips: Skip[] = [{ kind: 'recap', from: 0, to: 30 }, { kind: 'intro', from: 30, to: 90 }, { kind: 'credits', from: 600, to: 660 }, { kind: 'credits', from: 1200, to: 1298 }];
  const says = (at: number, next = true) => { const s = skippable(skips, at, 1300, next); return s && `${s.label} ${s.to}`; };
  expect([0, 30, 89.5, 100, 610, 1250].map((at) => says(at))).toEqual(['Skip recap 30', 'Skip intro 90', null, null, 'Skip credits 660', 'Next episode null']);
  expect(says(1250, false)).toBeNull();
});

test('only an intro or recap skips by itself (WATCH-42)', () => {
  const skips: Skip[] = [{ kind: 'intro', from: 0, to: 60 }, { kind: 'credits', from: 1200, to: 1298 }];
  expect([0, 1, 59.5, 100, 1250].map((at) => opening(skips, at)?.to)).toEqual([undefined, 60, undefined, undefined, undefined]);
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
  const after = (hours: number) => resumeAt({ position: 100, duration: 6000, updated_at: new Date(Date.now() - hours * 3_600_000).toISOString() });
  expect([after(23), after(25)]).toEqual([95, 85]); // longer ago: more to get back into it
});

test("a show keeps its own languages, until one is used for everything (WATCH-53)", () => {
  const kept = new Map<string, string>();
  vi.stubGlobal('localStorage', { getItem: (k: string) => kept.get(k) ?? null, setItem: (k: string, v: string) => void kept.set(k, v), removeItem: (k: string) => void kept.delete(k) });
  rememberLanguage('audio', 'en', 'i/7'); // the first ever: the usual one too
  rememberLanguage('audio', 'ja', 'i/8');
  rememberLanguage('subtitles', 'off', null);
  expect([null, 'i/7', 'i/8', 'i/9'].map((show) => languageOf('audio', show))).toEqual(['en', 'en', 'ja', 'en']);
  expect([isOwn('audio', 'i/8'), isOwn('audio', 'i/7'), isOwn('subtitles', 'i/8')]).toEqual([true, false, false]);
  rememberLanguage('subtitles', 'fr', 'i/8');
  useEverywhere('audio', 'i/8');
  expect([languageOf('audio', null), languageOf('audio', 'i/7'), languageOf('subtitles', 'i/8'), languageOf('subtitles', null)]).toEqual(['ja', 'ja', 'fr', 'off']);
  vi.unstubAllGlobals();
});

test('the quality chosen last stays on this device (WATCH-55)', () => {
  const store = new Map<string, string>();
  vi.stubGlobal('localStorage', { getItem: (k: string) => store.get(k) ?? null, setItem: (k: string, v: string) => void store.set(k, v), removeItem: (k: string) => void store.delete(k) });
  expect(savedHeight()).toBeNull();
  saveHeight(720);
  expect(savedHeight()).toBe(720);
  saveHeight(null);
  expect([savedHeight(), store.size]).toEqual([null, 0]);
  vi.unstubAllGlobals();
});

test('offers the next size down when the server or the connection cannot keep up (WATCH-05)', () => {
  expect(lowerHeight([1080, 720, 480], null)).toBe(720);
  expect(lowerHeight([1080, 720, 480], 720)).toBe(480);
  expect(lowerHeight([720, 480], 1080)).toBe(720); // kept from another video, larger than this one
  expect(lowerHeight([1080, 720, 480], 480)).toBeNull();
  expect(lowerHeight([480], null)).toBeNull();
  expect(lowerHeight([], null)).toBeNull();
});

test('the subtitles for a moment that was not heard (WATCH-59)', () => {
  const list = [track('a', 'en', { forced: true }), track('b', 'en', { picture: true }), track('c', 'fr'), track('d', 'en')];
  expect(forMoment(list, ['nl', 'en'])?.key).toBe('d');
  expect(forMoment(list, [null, undefined])?.key).toBe('c');
  expect(forMoment(list.slice(0, 2), ['en'])).toBeNull();
});

test('WATCH-64: another language along with the chosen subtitle, of the text ones only', () => {
  const track = (key: string, language: string | null, more: Partial<Subtitle> = {}): Subtitle => ({ key, language, label: key, forced: false, sdh: false, picture: false, ...more });
  const list = [track('en', 'en'), track('en-sdh', 'en', { sdh: true }), track('fr-forced', 'fr', { forced: true }), track('fr-sdh', 'fr', { sdh: true }), track('fr', 'fr'), track('de', 'de', { picture: true }), track('x', null)];
  expect(alongside(list, 'en')).toEqual(['fr']);
  expect([alongside(list, null), alongside(list, 'de')]).toEqual([[], []]);
  expect([secondOf(list, 'en', 'fr')?.key, secondOf(list, 'en', 'de'), secondOf(list, 'en', ''), secondOf(list, 'fr', 'en')?.key]).toEqual(['fr', null, null, 'en']);
});

test('time left is in whole minutes', () => {
  expect([timeLeft(20), timeLeft(62), timeLeft(290)]).toEqual(['Less than a minute left for now', '1 minute left for now', '5 minutes left for now']);
});

test('a day it was watched is that evening, or now while that is to come', () => {
  const now = new Date(2026, 11, 28, 12, 0, 7);
  expect(eveningOf('2026-12-24', now)).toBe(new Date(2026, 11, 24, 20, 0, 7).toISOString());
  expect(eveningOf('2026-12-28', now)).toBe(now.toISOString());
});

test('moves to the same time on another day, never to one still to come (MEDIA-105)', () => {
  const now = new Date(2026, 11, 28, 12);
  expect(sameTimeOn('2026-12-24', new Date(2026, 11, 28, 9, 30).toISOString(), now)).toBe(new Date(2026, 11, 24, 9, 30).toISOString());
  expect(sameTimeOn('2026-12-28', new Date(2026, 11, 20, 22).toISOString(), now)).toBe(now.toISOString());
});
