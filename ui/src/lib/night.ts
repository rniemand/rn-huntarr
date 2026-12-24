// WATCH-39: night mode: quiet speech louder, loud scenes quieter. The browser does it to the sound it plays, so nothing is converted.
// shortcut: not on iPhones and iPads, where a stream played by the system goes silent once it is taken over; offer it when Safari can.
export const canNight = typeof AudioContext !== 'undefined' && !/iP(hone|ad|od)/.test(navigator.userAgent) && !(navigator.platform === 'MacIntel' && navigator.maxTouchPoints > 1);
export const nightKey = 'rn-huntarr.night'; // stays with the device: a TV and headphones differ

/** Takes over a video's sound, for good: a browser can't give it back, so `set(false)` only goes round the compressor. Make it while the user is doing something. */
export function takeSound(video: HTMLVideoElement) {
  const context = new AudioContext();
  const source = context.createMediaElementSource(video);
  // It also brings what is left back up, which lifts the quiet parts by about 20 dB.
  const even = new DynamicsCompressorNode(context, { threshold: -45, knee: 20, ratio: 8, attack: 0.005, release: 0.25 });
  even.connect(context.destination);
  const resume = () => void context.resume().catch(() => {});
  video.addEventListener('play', resume);
  resume();
  return {
    set(on: boolean) {
      source.disconnect();
      source.connect(on ? even : context.destination);
    },
    close() {
      video.removeEventListener('play', resume);
      void context.close();
    },
  };
}
