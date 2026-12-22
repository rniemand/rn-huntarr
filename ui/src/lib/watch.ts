// WATCH-01/02: starting a stream for the video player, and what this browser can play.
import { api, post } from './api';

export interface Stream { session: string; mode: 'direct' | 'converted'; url: string; title: string; detail: string | null; duration: number }

// ffmpeg's codec names, each with a typical file of it (HEVC and AV1: 10-bit, as most are)
const VIDEO: Record<string, string> = {
  h264: 'video/mp4; codecs="avc1.640028"', hevc: 'video/mp4; codecs="hvc1.2.4.L153.B0"', av1: 'video/mp4; codecs="av01.0.12M.10"',
  vp9: 'video/webm; codecs="vp9"', vp8: 'video/webm; codecs="vp8"',
};
const AUDIO: Record<string, string> = {
  aac: 'audio/mp4; codecs="mp4a.40.2"', mp3: 'audio/mpeg', opus: 'audio/webm; codecs="opus"', vorbis: 'audio/webm; codecs="vorbis"',
  flac: 'audio/mp4; codecs="flac"', ac3: 'audio/mp4; codecs="ac-3"', eac3: 'audio/mp4; codecs="ec-3"',
};

const playable = (types: Record<string, string>) => {
  const video = document.createElement('video');
  return Object.keys(types).filter((codec) => video.canPlayType(types[codec]) !== '');
};

export const startStream = (instance: string, item: string, convert: boolean) =>
  post<Stream>(`/api/instances/${instance}/watch/${item}`, { video: playable(VIDEO), audio: playable(AUDIO), convert });

/** WATCH-13: also as the page goes away. One that already ended is fine. */
export const endStream = (session: string) => void api('DELETE', `/api/watch/${session}`).catch(() => {});

/** Why an address of a stream doesn't answer: <video> and hls.js only say that it doesn't. Status 0: no answer; 200: it does. */
export async function whyNot(url: string): Promise<{ status: number; error: string }> {
  try {
    const res = await fetch(url, { headers: { Range: 'bytes=0-0' } });
    const body = res.ok ? null : await res.json().catch(() => null);
    void res.body?.cancel().catch(() => {});
    return { status: res.ok ? 200 : res.status, error: body?.error ?? `Request failed (${res.status}).` };
  } catch {
    return { status: 0, error: "Can't reach RnHuntarr." };
  }
}
