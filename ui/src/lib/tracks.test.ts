import { expect, test } from 'vitest';
import { audioTracks, type AudioTrack } from './tracks';

test('lists every audio track, English too, and what happens to it (SUBS-16)', () => {
  const track = (language: string | null, more: Partial<AudioTrack> = {}): AudioTrack => ({ language, codec: 'ac3', profile: null, layout: '5.1(side)', channels: 6, title: null, extra: false, ...more });
  const file = { audio: ['fr', 'en', 'und'], remove: ['fr'], tracks: [track('fr'), track('fr', { codec: 'aac', layout: 'stereo' }), track('en'), track(null), track('en', { extra: true })] };
  expect(audioTracks(file).map((t) => `${t.name}, ${t.about}: ${t.fate}`)).toEqual(['French, Dolby Digital 5.1: goes', 'French, AAC stereo: goes', 'English, Dolby Digital 5.1: english',
    'No language, Dolby Digital 5.1: stays', 'English, Dolby Digital 5.1 commentary or description: stays']);
  expect(audioTracks({ ...file, tracks: null }).map((t) => `${t.name}${t.about}: ${t.fate}`)).toEqual(['French: goes', 'English: english', 'No language: stays']);
});
