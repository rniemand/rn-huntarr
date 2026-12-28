// MEDIA-74: movies and episodes made smaller for a phone.
import { api, get, post } from './api';
import { languageOf } from './watch';

export interface PhoneVideo { id: number; title: string; url: string; height: number; size: number; state: 'waiting' | 'making' | 'ready' | 'failed'; progress: number | null; error: string | null;
  instance_id: string; item_id: number; file_id: number; kept_until: string | null; file: string | null }

export const phoneVideos = $state<{ list: PhoneVideo[] | null }>({ list: null });
export const loadPhoneVideos = async () => void (phoneVideos.list = await get<PhoneVideo[]>('/api/phone-videos'));

/** The picture's size, what it is for, and the most kbit/s it takes with its sound: as the server has them (PhoneVideos.Sizes). */
export const sizes = [
  { height: 720, name: 'For a phone or tablet', kbits: 2628 },
  { height: 480, name: 'Smallest', kbits: 1128 },
];
/** The most bytes that many minutes can take. */
export const estimate = (minutes: number, kbits: number) => minutes * 60 * kbits * 125;

/** quiet: no message once it is made (MEDIA-76). show: `instance/series`, whose own language goes before the usual one; null for a movie. */
export const askPhoneVideo = (instance: string, file: number, height: number, show: string | null, quiet = false) =>
  post<PhoneVideo>(`/api/instances/${instance}/videofiles/${file}/phone`, { height, audio_language: languageOf('audio', show), quiet });

/** MEDIA-80: a failed one once more; the new one takes its place. */
export async function retryPhoneVideo(v: PhoneVideo) {
  await askPhoneVideo(v.instance_id, v.file_id, v.height, /^\/media\/show\/(.+)$/.exec(v.url)?.[1] ?? null);
  await api('DELETE', `/api/phone-videos/${v.id}`); // still there when the usual language is another one now
  await loadPhoneVideos();
}

/** What the dialog says once they are asked for. */
export function askedText(asked: Pick<PhoneVideo, 'state'>[]) {
  const ready = asked.filter((v) => v.state === 'ready').length;
  if (ready === asked.length) return ready === 1 ? 'It is ready to save already.' : 'They are ready to save already.';
  return `${asked.length === 1 ? 'It is' : `${asked.length} videos are`} being made. That can take a while: you get a message when ${asked.length === 1 ? 'it is' : 'they are'} ready. You can close RnHuntarr meanwhile.`;
}
