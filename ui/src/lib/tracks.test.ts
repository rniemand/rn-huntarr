import { expect, test } from 'vitest';
import { audioTracks, freed, type AudioTrack } from './tracks';

test('lists every audio track, English too, and what happens to it (SUBS-16)', () => {
  const track = (language: string | null, more: Partial<AudioTrack> = {}): AudioTrack => ({ language, codec: 'ac3', profile: null, layout: '5.1(side)', channels: 6, title: null, extra: false, bytes: 0, ...more });
  const file = { audio: ['fr', 'en', 'und'], remove: ['fr'], tracks: [track('fr'), track('fr', { codec: 'aac', layout: 'stereo' }), track('en'), track(null), track('en', { extra: true })] };
  expect(audioTracks(file).map((t) => `${t.name}, ${t.about}: ${t.fate}`)).toEqual(['French, Dolby Digital 5.1: goes', 'French, AAC stereo: goes', 'English, Dolby Digital 5.1: kept',
    'No language, Dolby Digital 5.1: stays', 'English, Dolby Digital 5.1 commentary or description: stays']);
  expect(audioTracks({ ...file, tracks: null }).map((t) => `${t.name}${t.about}: ${t.fate}`)).toEqual(['French: goes', 'English: kept', 'No language: stays']);

  // SUBS-17/18: other languages to keep, and the original's mark
  const dub = { audio: [], remove: ['en'], original: 'fr', tracks: [track('fr'), track('en', { bytes: 500 }), track('en', { bytes: 200 })] };
  expect(audioTracks(dub, ['fr']).map((t) => `${t.name} ${t.about}: ${t.fate}`)).toEqual(['French Dolby Digital 5.1 · original: kept', 'English Dolby Digital 5.1: goes', 'English Dolby Digital 5.1: goes']);
  expect(freed(dub)).toEqual({ bytes: 700, atLeast: false }); // SUBS-19
  expect(freed({ ...dub, tracks: [track('en', { bytes: 500 }), track('en')] })).toEqual({ bytes: 500, atLeast: true });
  expect(freed({ ...dub, tracks: null })).toBeNull();
});
