// WATCH-58: playing on a TV: AirPlay in Safari, Chromecast in Chrome and Edge, by what the browser has for it. Nothing is loaded from Google or Apple.
interface AirPlayVideo { webkitShowPlaybackTargetPicker?: () => void; webkitCurrentPlaybackTargetIsWireless?: boolean }

export const canTv = typeof HTMLMediaElement !== 'undefined' && ('webkitShowPlaybackTargetPicker' in HTMLMediaElement.prototype || 'remote' in HTMLMediaElement.prototype);
export const HLS = 'application/vnd.apple.mpegurl';

/** A TV can't ask this device for it. */
export const onlyHere = (host: string) => /^(localhost|.*\.localhost|127\..*|\[::1\])$/.test(host);

/** Shows the browser's list of TVs; what to say when that doesn't work, '' when it was only closed. Call it straight from a click. */
export async function pickTv(video: HTMLMediaElement): Promise<string> {
  const airplay = video as AirPlayVideo;
  if (airplay.webkitShowPlaybackTargetPicker) {
    airplay.webkitShowPlaybackTargetPicker();
    return '';
  }
  try {
    await video.remote.prompt();
    return '';
  } catch (e) {
    const name = e instanceof DOMException ? e.name : '';
    if (name === 'NotAllowedError' || name === 'AbortError') return '';
    if (name === 'NotFoundError') return 'No TV or speaker was found. It has to be on, and on the same network as this device.';
    return "This browser can't send this to a TV or speaker.";
  }
}

export const isOnTv = (video: HTMLMediaElement) => !!(video as AirPlayVideo).webkitCurrentPlaybackTargetIsWireless || video.remote?.state === 'connected';

/** Calls back when the video goes to a TV or comes back. */
export function watchTv(video: HTMLMediaElement, changed: () => void) {
  const airplay = 'webkitcurrentplaybacktargetiswirelesschanged';
  video.addEventListener(airplay, changed);
  for (const e of ['connect', 'disconnect']) video.remote?.addEventListener(e, changed);
  return () => {
    video.removeEventListener(airplay, changed);
    for (const e of ['connect', 'disconnect']) video.remote?.removeEventListener(e, changed);
  };
}
