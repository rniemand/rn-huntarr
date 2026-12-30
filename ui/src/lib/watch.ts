// WATCH-01/02/06: starting a stream for the video player, what this browser can play, and how far each item is watched.
import { api, get, post, put, statusMessage } from './api';
import { sendPlace } from './latePlaces';
import { databaseDown, lostMessage, unanswered } from './connection.svelte';

export interface Stream { session: string; mode: 'direct' | 'repackaged' | 'converted'; url: string; title: string; detail: string | null; poster: string | null; duration: number;
  position: number; next: Next | null; subtitles: Subtitle[]; audio_tracks: AudioTrack[]; audio_track: number | null;
  previous: Next | null; series_id: number; file_id: number; heights: number[]; skips: Skip[]; pictures: boolean; chapters: Chapter[];
  next_film: { item_id: number; title: string; year: number } | null; seconds_left: number | null } // seconds_left: USERS-38 // position: where to carry on (WATCH-07)

/** WATCH-33: when the video pauses by itself: in so many minutes, or at the end of this one. */
export type Sleep = null | 15 | 30 | 60 | 'end';
export const sleeps: Sleep[] = [null, 15, 30, 60, 'end'];

/** WATCH-34: how big text subtitles are, kept on this device: a TV and a phone differ. */
export type CueSize = 'small' | '' | 'large' | 'larger';
export const cueSizes: [CueSize, string][] = [['small', 'Small'], ['', 'Normal'], ['large', 'Large'], ['larger', 'Largest']];
const cueKey = 'rn-huntarr.subtitles-size';
export const savedCueSize = (): CueSize => cueSizes.find(([s]) => s === localStorage.getItem(cueKey))?.[0] ?? '';
export const saveCueSize = (size: CueSize) => localStorage.setItem(cueKey, size);

/** WATCH-41: how text subtitles look, kept on this device too. The first of each is as it always was. */
export const cueLooks = {
  color: { label: 'Colour', choices: [['', 'White'], ['yellow', 'Yellow'], ['blue', 'Light blue'], ['grey', 'Grey']] },
  back: { label: 'Background', choices: [['', 'Shaded'], ['none', 'None, outlined'], ['solid', 'Black']] },
  height: { label: 'Height', choices: [['', 'Bottom'], ['2', 'Higher'], ['4', 'Highest']] }, // lines up from the bottom
} as const;
export type CueLook = Record<keyof typeof cueLooks, string>;
const lookKey = 'rn-huntarr.subtitles-look';
export const cueLookOf = (stored: string | null) => {
  const parts = (stored ?? '').split('|');
  return Object.fromEntries(Object.entries(cueLooks).map(([key, { choices }], i) => [key, choices.find(([c]) => c === parts[i])?.[0] ?? ''])) as CueLook;
};
export const savedCueLook = () => cueLookOf(localStorage.getItem(lookKey));
export const saveCueLook = (look: CueLook) => localStorage.setItem(lookKey, Object.keys(cueLooks).map((k) => look[k as keyof CueLook]).join('|'));

/** The line a subtitle starts on to end `up` lines above the bottom: they're counted from there, from -1. One that wraps on a narrow screen ends lower. */
export const raisedLine = (text: string, up: number) => (up ? -(up + text.trim().split('\n').length) : 'auto');

/** WATCH-40: from: seconds into the video. */
export interface Chapter { from: number; title: string | null }
/** The chapter at `at`: its place in the list and its name; null before the first. */
export function chapterAt(chapters: Chapter[], at: number) {
  const index = chapters.filter((c) => c.from <= at).length - 1; // they are in order
  return index < 0 ? null : { index, name: chapterName(chapters, index) };
}
export const chapterName = (chapters: Chapter[], index: number) => chapters[index].title ?? `Chapter ${index + 1}`;

/** WATCH-29/30: a part to skip, in seconds. */
export interface Skip { kind: 'intro' | 'recap' | 'credits'; from: number; to: number }

/** The one playing at `at`, and what its button says. Credits that end the video are left for the next episode, or without one not at all.
 *  Not in a part's last second, when there's nothing left to skip. */
export function skippable(skips: Skip[], at: number, duration: number, hasNext: boolean): { to: number | null; label: string } | null {
  const part = skips.find((s) => at >= s.from && at < s.to - 1);
  if (!part) return null;
  if (part.kind !== 'credits' || part.to < duration - 5) return { to: part.to, label: `Skip ${part.kind}` };
  return hasNext ? { to: null, label: 'Next episode' } : null;
}

/** WATCH-42: the intro or recap playing at `at`, which can be skipped by itself; credits lead on to the next episode instead. */
export const opening = (skips: Skip[], at: number) => skips.find((s) => s.kind !== 'credits' && at > 0 && at >= s.from && at < s.to - 1) ?? null;
const skipKey = 'rn-huntarr.watch.auto-skip'; // kept in this browser
export const autoSkip = () => localStorage.getItem(skipKey) === 'on';
export const saveAutoSkip = (on: boolean) => localStorage.setItem(skipKey, on ? 'on' : 'off');

/** WATCH-55: the quality chosen last, on this device: a phone on mobile data and a TV differ. null: as each video plays best. */
const heightKey = 'rn-huntarr.watch-height';
/** WATCH-05: the next size down, while one is converted to `height`; null: as it plays best, which when converted is the largest of them. */
export const lowerHeight = (heights: number[], height: number | null) => heights.find((h) => h < (height ?? heights[0])) ?? null;
export const savedHeight = () => { const was = Number(localStorage.getItem(heightKey)); return was > 0 ? was : null; };
export const saveHeight = (height: number | null) => (height ? localStorage.setItem(heightKey, String(height)) : localStorage.removeItem(heightKey));

/** WATCH-21: a sound track of the file; audio_track is the key of the one playing. */
export interface AudioTrack { key: number; language: string | null; label: string }

/** WATCH-09: an episode to play; code: S01E02. */
/** WATCH-32: whether the next episode starts by itself, kept in this browser. */
const autoKey = 'rn-huntarr.watch.auto-next';
export const autoNext = () => localStorage.getItem(autoKey) !== 'off';
export const saveAutoNext = (on: boolean) => localStorage.setItem(autoKey, on ? 'on' : 'off');

export interface Next { item_id: number; code: string; title: string | null }

// ffmpeg's codec names, each with a typical file of it (HEVC and AV1: 10-bit, as most are)
const VIDEO: Record<string, string> = {
  h264: 'video/mp4; codecs="avc1.640028"', hevc: 'video/mp4; codecs="hvc1.2.4.L153.B0"', av1: 'video/mp4; codecs="av01.0.12M.10"',
  vp9: 'video/webm; codecs="vp9"', vp8: 'video/webm; codecs="vp8"',
};
const AUDIO: Record<string, string> = {
  aac: 'audio/mp4; codecs="mp4a.40.2"', mp3: 'audio/mpeg', opus: 'audio/webm; codecs="opus"', vorbis: 'audio/webm; codecs="vorbis"',
  flac: 'audio/mp4; codecs="flac"', ac3: 'audio/mp4; codecs="ac-3"', eac3: 'audio/mp4; codecs="ec-3"',
};

// WATCH-17/21: the language last chosen, or 'off'; with the user's other preferences, so on every device
const languageKeys = { audio: 'rn-huntarr.audio', subtitles: 'rn-huntarr.subtitles' };
export type Spoken = keyof typeof languageKeys;
// WATCH-64: the language shown along with the chosen subtitle; empty: none
const secondKey = 'rn-huntarr.subtitles-second';
export const savedSecond = () => localStorage.getItem(secondKey) ?? '';
export const saveSecond = (language: string) => localStorage.setItem(secondKey, language);
// WATCH-53: what was chosen in a show is for that show, by instance and show; the show changed last at the end
const showsKey = 'rn-huntarr.watch-shows';
type Shows = Record<string, Partial<Record<Spoken, string>>>;
const readShows = (): Shows => { try { return JSON.parse(localStorage.getItem(showsKey) ?? '{}') ?? {}; } catch { return {}; } };
/** show: null for a movie. */
export const languageOf = (what: Spoken, show: string | null) => (show && readShows()[show]?.[what]) || localStorage.getItem(languageKeys[what]);
/** The show has its own, which isn't what everything else goes by. */
export const isOwn = (what: Spoken, show: string | null) => languageOf(what, show) !== languageOf(what, null);
export function rememberLanguage(what: Spoken, language: string, show: string | null) {
  if (!show || localStorage.getItem(languageKeys[what]) === null) localStorage.setItem(languageKeys[what], language);
  if (!show) return;
  const { [show]: own, ...others } = readShows();
  localStorage.setItem(showsKey, JSON.stringify(Object.fromEntries([...Object.entries(others), [show, { ...own, [what]: language }]].slice(-200))));
}
/** The show's choice, for everything: the other shows' own ones go. */
export function useEverywhere(what: Spoken, show: string) {
  localStorage.setItem(languageKeys[what], languageOf(what, show)!);
  localStorage.setItem(showsKey, JSON.stringify(Object.fromEntries(Object.entries(readShows()).map(([k, v]) => [k, { ...v, [what]: undefined }] as const).filter(([, v]) => Object.values(v).some(Boolean)))));
}
export const rememberAudio = (track: AudioTrack, show: string | null) => { if (track.language) rememberLanguage('audio', track.language, show); };

const playable = (types: Record<string, string>) => {
  const video = document.createElement('video');
  return Object.keys(types).filter((codec) => video.canPlayType(types[codec]) !== '');
};

// WATCH-23: HEVC through hls.js; a browser can play it from a file and still not take it this way
const hevcSegments = () => {
  const source = (window as { ManagedMediaSource?: typeof MediaSource }).ManagedMediaSource ?? window.MediaSource; // the first: iPhones
  return !!source?.isTypeSupported(VIDEO.hevc);
};

// WATCH-26: this screen shows HDR; another browser window may be on one that doesn't
const hdr = () => matchMedia('(dynamic-range: high)').matches || matchMedia('(video-dynamic-range: high)').matches;

export const startStream = (instance: string, item: string, convert: boolean, burn: string | null, audio: number | null, height: number | null, tv: { late?: number; subtitles?: string | null } | null = null) =>
  post<Stream>(`/api/instances/${instance}/watch/${item}`, { ...(tv ? { video: ['h264'], audio: ['aac'], tv: true, late: tv.late, burn_language: tv.subtitles /* CAST-12 */ } /* WATCH-58: what every TV plays */ : { video: playable(VIDEO), audio: playable(AUDIO), hevc_segments: hevcSegments(), hdr: hdr() }), convert, height, burn, audio_track: audio, audio_language: languageOf('audio', null),
    show_audio: Object.fromEntries(Object.entries(readShows()).filter(([k, v]) => v.audio && k.startsWith(`${instance}/`)).map(([k, v]) => [k.split('/')[1], v.audio])) }); // which show it is, the server knows

/** WATCH-15/16: picture: drawn into the video, so picking it starts the stream again. */
export interface Subtitle { key: string; language: string | null; label: string; forced: boolean; sdh: boolean; picture: boolean; late?: number } // late: the timing kept for it (WATCH-61)

/** WATCH-25: the subtitles as they are now, once one was fetched. */
export const readSubtitles = (session: string) => get<Subtitle[]>(`/api/watch/${session}/subtitles`);

/** One whose language isn't known says nothing about the next thing played. */
export const rememberSubtitle = (track: Pick<Subtitle, 'language'> | null, show: string | null) => { if (!track || track.language) rememberLanguage('subtitles', track?.language ?? 'off', show); };

/** What to show at the start: of the language's tracks the full one first, and one that doesn't need converting. */
export function preferred(tracks: Subtitle[], language: string | null): Subtitle | null {
  const cost = (t: Subtitle) => (t.forced ? 4 : 0) + (t.picture ? 2 : 0) + (t.sdh ? 1 : 0);
  return tracks.filter((t) => t.language && t.language === language).sort((a, b) => cost(a) - cost(b))[0] ?? null;
}

/** WATCH-64: the languages that can be shown along with this subtitle: of the text ones, as pictures are part of the video. */
export const alongside = (tracks: Subtitle[], first: string | null) => {
  const chosen = tracks.find((t) => t.key === first);
  if (!chosen || chosen.picture) return [];
  return [...new Set(tracks.filter((t) => t.language && t.language !== chosen.language && !t.picture && !t.forced).map((t) => t.language!))];
};
export const secondOf = (tracks: Subtitle[], first: string | null, language: string) =>
  alongside(tracks, first).includes(language) ? preferred(tracks.filter((t) => !t.picture && !t.forced), language) : null;

/** WATCH-59: the subtitles to go with a moment that wasn't heard: in one of these languages, the first that has any, else whatever there is. No pictures: those need the video converted. */
export function forMoment(tracks: Subtitle[], languages: (string | null | undefined)[]): Subtitle | null {
  const texts = tracks.filter((t) => !t.picture && !t.forced);
  for (const l of languages) { const found = preferred(texts, l ?? null); if (found) return found; }
  return texts[0] ?? null;
}

/** WATCH-13: also as the page goes away. One that already ended is fine. */
export const endStream = (session: string) => void api('DELETE', `/api/watch/${session}`).catch(() => {});

/** Why an address of a stream doesn't answer: <video> and hls.js only say that it doesn't. Status 0: no answer; 200: it does. */
export async function whyNot(url: string): Promise<{ status: number; error: string }> {
  try {
    const res = await fetch(url, { headers: { Range: 'bytes=0-0' } });
    if (unanswered(res)) return { status: 0, error: lostMessage(databaseDown(res)) };
    const body = res.ok ? null : await res.json().catch(() => null);
    void res.body?.cancel().catch(() => {});
    return { status: res.ok ? 200 : res.status, error: body?.error ?? statusMessage(res.status) };
  } catch {
    return { status: 0, error: "Can't reach RnHuntarr." };
  }
}

/** WATCH-06/08: how far an episode or movie is; position 0 when watched to the end. */
export interface Progress { item_id: number; position: number; duration: number; watched: boolean; updated_at?: string; before?: string[] } // before: WATCH-56: when it was watched before that, the last first

/** WATCH-56: when it was watched to the end, the last first. */
export const viewings = (p: Progress | undefined) => [...(p?.watched && !p.position && p.updated_at ? [p.updated_at] : []), ...(p?.before ?? [])];
/** MEDIA-111: an episode's, in a few words; '' when it wasn't. */
export function watchedText(p: Progress | undefined): string {
  const days = viewings(p).map((at) => new Date(at).toLocaleDateString(undefined, { day: 'numeric', month: 'short', year: 'numeric' }));
  if (!days.length) return p?.watched ? 'Watched' : '';
  return days.length === 1 ? `Watched on ${days[0]}` : `Watched ${days.length} times: ${days.slice(0, 5).join(', ')}${days.length > 5 ? ' and earlier' : ''}`;
}

/** WATCH-07: where the player will carry on, as the server decides it (WatchPlan.StartAt); 0: from the start. */
export const resumeAt = (p: Pick<Progress, 'position' | 'duration' | 'updated_at'> | undefined) =>
  p && p.position > 30 && p.position < p.duration ? p.position - (p.updated_at && Date.now() - Date.parse(p.updated_at) >= 86_400_000 ? 15 : 5) : 0;

let saving: Promise<void> = Promise.resolve();

/** USERS-38: how much video this account can still watch now; why: there is none left. */
export interface ScreenTime { seconds_left: number | null; why: string | null; asked: boolean } // asked: for more, USERS-40
export const timeLeft = (seconds: number) => `${seconds < 60 ? 'Less than a minute' : `${Math.round(seconds / 60)} ${Math.round(seconds / 60) === 1 ? 'minute' : 'minutes'}`} left for now`;
/** WATCH-06: also as the page goes away. One that fails is made good by the next, 10 s later, or once RnHuntarr is back (WATCH-68). Nothing: this account has no screen time. */
export const saveProgress = (user: string | null, instance: string, item: string, position: number, duration: number) => {
  const send = () => api<ScreenTime | undefined>('PUT', `/api/instances/${instance}/watch/${item}/progress`, { position, duration }, true);
  const sent = (user && duration > 0 ? sendPlace({ user, instance, item, position, duration, at: new Date().toISOString() }, send) : send()).catch(() => undefined);
  saving = sent.then(() => {});
  return sent;
};

/** MEDIA-24: takes back marking one movie or episode: its place as it was, or none. */
export const restorePlace = (instance: string, of: { movie_id: number } | { series_id: number; episode_id: number }, was: Progress | undefined) =>
  put(`/api/media/${instance}/watched`, was?.updated_at ? { ...of, watched: was.watched, position: was.position, duration: was.duration, updated_at: was.updated_at } : { ...of, watched: false });

/** MEDIA-26: takes back marking a season or a whole show: each episode's place as it was. `was` has one entry for each episode that changed. */
export async function restorePlaces(instance: string, of: { series_id: number; season?: number }, was: [episode: number, place: Progress | undefined][]) {
  const had = was.filter(([, p]) => p?.updated_at);
  if (!had.length) return void (await put(`/api/media/${instance}/watched`, { ...of, watched: false }));
  // Those with nothing first: a file with two episodes is one place, and so ends with the one it had.
  for (const [episode_id, p] of [...was.filter(([, p]) => !p?.updated_at), ...had]) await restorePlace(instance, { series_id: of.series_id, episode_id }, p);
}

/** MEDIA-101: today, for the day's field, which wants 2026-12-28 (as Swedish has it). */
export const today = () => new Date().toLocaleDateString('sv-SE');
/** That evening, or now when it is still to come. */
export function eveningOf(day: string, now = new Date()): string {
  const at = new Date(`${day}T20:00`);
  at.setSeconds(now.getSeconds(), now.getMilliseconds()); // unlike another one that day, so Undo takes back only this one
  return (at > now ? now : at).toISOString();
}
/** MEDIA-105: the same time on another day, or now when that is still to come. */
export function sameTimeOn(day: string, at: string, now = new Date()): string {
  const [y, m, d] = day.split('-').map(Number);
  const to = new Date(at);
  to.setFullYear(y, m - 1, d);
  return (to > now ? now : to).toISOString();
}
/** MEDIA-101: watched on a day (2026-12-24) in place of now; the moment it got. */
export async function markOn(instance: string, of: { movie_id: number } | { series_id: number; season?: number } | { series_id: number; episode_id: number }, day: string): Promise<string> {
  const on = eveningOf(day);
  await put(`/api/media/${instance}/watched`, { ...of, watched: true, on });
  return on;
}
/** Takes markOn back: the place as it was, and out of the history. A season's or show's places are put back apart (restorePlaces). */
export async function unmarkOn(instance: string, of: Parameters<typeof markOn>[1], on: string, was?: Progress) {
  if ('movie_id' in of || 'episode_id' in of) await restorePlace(instance, of, was);
  await put(`/api/media/${instance}/watched`, { ...of, watched: false, on });
}

/** Once the place saved last is there. */
export const saved = () => saving;

/** WATCH-08: by item id. Waits for a place just saved, so the page the player closes to shows it. */
export const loadProgress = async (instance: string, series?: string) => {
  await saving;
  const all = await get<Progress[]>(`/api/instances/${instance}/watch${series ? `?series_id=${series}` : ''}`);
  return Object.fromEntries(all.map((p) => [p.item_id, p])) as Record<number, Progress | undefined>;
};

/** WATCH-08: the episode a show goes on with, if any of it was watched. */
export const loadContinue = async (instance: string, series: string) => {
  await saving;
  return (await get<Next | undefined>(`/api/instances/${instance}/watch/continue?series_id=${series}`)) ?? null;
};
