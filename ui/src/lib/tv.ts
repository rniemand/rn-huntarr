// WATCH-58: AirPlay, by what Safari has for it; nothing is loaded from Apple. Chromecasts are the server's to steer (cast.svelte.ts): what Chrome and Edge
// have for them refuses every video that has to be converted, and all music.
interface AirPlayVideo { webkitShowPlaybackTargetPicker?: () => void; webkitCurrentPlaybackTargetIsWireless?: boolean }

export const canAirPlay = typeof HTMLMediaElement !== 'undefined' && 'webkitShowPlaybackTargetPicker' in HTMLMediaElement.prototype;

/** A TV can't ask this device for it. */
export const onlyHere = (host: string) => /^(localhost|.*\.localhost|127\..*|\[::1\])$/.test(host);

/** Shows Safari's list of TVs. Call it straight from a click. */
export const pickTv = (video: HTMLMediaElement) => (video as AirPlayVideo).webkitShowPlaybackTargetPicker?.();

export const isOnTv = (video: HTMLMediaElement) => !!(video as AirPlayVideo).webkitCurrentPlaybackTargetIsWireless;

/** Calls back when the video goes to a TV or comes back. */
export function watchTv(video: HTMLMediaElement, changed: () => void) {
  const event = 'webkitcurrentplaybacktargetiswirelesschanged';
  video.addEventListener(event, changed);
  return () => video.removeEventListener(event, changed);
}
