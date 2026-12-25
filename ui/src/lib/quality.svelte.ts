// PLAY-43: how songs are sent to this device: the file itself (often FLAC), or a smaller copy the server makes. Kept on this device: a phone and a PC differ.
export type MusicQuality = 'original' | 'mobile' | 'light';
const key = 'rn-huntarr.music-quality';
const names: Record<MusicQuality, string> = { original: 'Original', mobile: 'Smaller on mobile data', light: 'Smaller' };
const connectionType = () => (navigator as { connection?: { type?: string } }).connection?.type;
/** Only some browsers say what they are connected with: Chrome on Android, not iPhones. */
export const tellsMobile = () => typeof connectionType() === 'string';
export const onMobile = () => connectionType() === 'cellular';
const read = (): MusicQuality => { const was = localStorage.getItem(key); return was === 'light' || was === 'mobile' ? was : 'original'; };
export const music = $state<{ quality: MusicQuality }>({ quality: read() });
export const qualities = (): [MusicQuality, string][] => (['original', ...(tellsMobile() || music.quality === 'mobile' ? ['mobile' as const] : []), 'light'] as MusicQuality[]).map((q) => [q, names[q]]);
export const qualityName = () => names[music.quality];
export function setMusicQuality(to: MusicQuality) {
  music.quality = to;
  localStorage.setItem(key, to);
}
/** What plays now. */
export const lighter = () => music.quality === 'light' || (music.quality === 'mobile' && onMobile());
/** What is saved on this device: small unless the original was chosen, as room counts too. */
export const savesLighter = () => music.quality !== 'original';
export const LIGHT = '?light=true';
