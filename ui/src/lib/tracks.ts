import { languageName } from './subtitles.svelte';

// LIB-79, SUBS-16: how a file's sound track is named.
export interface AudioTrack { language: string | null; codec: string; profile: string | null; layout: string | null; channels: number; title: string | null; extra: boolean; bytes: number }

const codecs: Record<string, string> = {
  h264: 'H.264 (AVC)', hevc: 'H.265 (HEVC)', av1: 'AV1', vp9: 'VP9', mpeg2video: 'MPEG-2', mpeg4: 'MPEG-4', vc1: 'VC-1',
  aac: 'AAC', ac3: 'Dolby Digital', eac3: 'Dolby Digital Plus', truehd: 'Dolby TrueHD', dts: 'DTS', flac: 'FLAC', opus: 'Opus', mp3: 'MP3',
  subrip: 'SRT', ass: 'ASS', mov_text: 'MP4 text', webvtt: 'WebVTT', hdmv_pgs_subtitle: 'PGS (pictures)', dvd_subtitle: 'VobSub (pictures)',
};
/** DTS-HD and Atmos are only in the profile. */
export const codecName = (t: { codec: string; profile: string | null }) =>
  (t.codec === 'dts' && t.profile ? t.profile : (codecs[t.codec] ?? t.codec.toUpperCase()) + (t.profile?.includes('Atmos') ? ' with Atmos' : ''));
export const channelsOf = (t: { layout: string | null; channels: number }) => t.layout?.replace(/\(.*\)/, '') ?? (t.channels > 0 ? `${t.channels}` : '');

/** SUBS-16: each audio track of a file, and what deleting the other languages does to it: those to `keep` (SUBS-17) stay, another goes, and one without a language stays too.
 * A commentary in one of those stays too, but isn't the film's sound (SUBS-12). `original`: SUBS-18, the language it was made in.
 * Without `tracks` (not scanned) there are only the languages that Sonarr or Radarr names. */
export function audioTracks(f: { audio: string[]; remove: string[] | null; tracks?: AudioTrack[] | null; original?: string | null }, keep: string[] = ['en']): { name: string; about: string; fate: 'kept' | 'goes' | 'stays' }[] {
  const all: Partial<AudioTrack>[] = f.tracks ?? f.audio.map((language) => ({ language }));
  return all.map((t) => {
    const known = !!t.language && t.language !== 'und';
    return {
      name: known ? languageName(t.language!) : 'No language',
      about: [t.codec && codecName({ codec: t.codec, profile: t.profile ?? null }), channelsOf({ layout: t.layout ?? null, channels: t.channels ?? 0 }), t.extra && 'commentary or description', !!f.original && t.language === f.original && !t.extra && '· original'].filter(Boolean).join(' '),
      fate: f.remove?.includes(t.language ?? '') ? 'goes' : keep.includes(t.language ?? '') && !t.extra ? 'kept' : 'stays',
    };
  });
}

/** SUBS-19: about how many bytes deleting its other languages gives back; `atLeast` when a track doesn't say how big it is. Null: not read yet. */
export function freed(f: { remove: string[] | null; tracks?: AudioTrack[] | null }) {
  const going = f.tracks?.filter((t) => f.remove?.includes(t.language ?? ''));
  return going?.length ? { bytes: going.reduce((n, t) => n + t.bytes, 0), atLeast: going.some((t) => !t.bytes) } : null;
}
