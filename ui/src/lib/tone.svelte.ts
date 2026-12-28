// PLAY-50: bass, voices and treble of the music, in dB, kept on this device: headphones and a kitchen speaker differ. The browser does it to the sound it plays.
import { canNight } from './night';

export interface Tone { bass: number; voice: number; treble: number }
export const most = 10; // dB either way
export const tones: [name: string, tone: Tone][] = [
  ['As recorded', { bass: 0, voice: 0, treble: 0 }], ['More bass', { bass: 6, voice: 0, treble: 0 }], ['Clear voices', { bass: -3, voice: 5, treble: 1 }],
  ['Brighter', { bass: 0, voice: 1, treble: 5 }], ['Softer', { bass: -4, voice: 0, treble: -5 }],
];
export const canTone = canNight; // the same browsers can't (WATCH-39)

const key = 'rn-huntarr.sound';
export function readTone(stored: string | null): Tone {
  const [bass, voice, treble] = [0, 1, 2].map((i) => Math.max(-most, Math.min(most, Math.round(Number((stored ?? '').split(',')[i])) || 0)));
  return { bass, voice, treble };
}
export const tone = $state(readTone(localStorage.getItem(key)));
export function setTone(to: Partial<Tone>) {
  Object.assign(tone, to);
  localStorage.setItem(key, [tone.bass, tone.voice, tone.treble].join(','));
}
const same = (a: Tone, b: Tone) => a.bass === b.bass && a.voice === b.voice && a.treble === b.treble;
export const isFlat = (t: Tone) => same(t, tones[0][1]);
export const toneName = (t: Tone) => tones.find(([, x]) => same(t, x))?.[0] ?? 'Your own';
/** What is turned up is made room for first, or loud songs would distort. */
export const room = (t: Tone) => 10 ** (-Math.max(0, t.bass, t.voice, t.treble) / 20);

/** Takes over the sound of each <audio> while it is in the page. Make it once music plays: a browser keeps it silent before the user did something. */
export function shaper() {
  const context = new AudioContext({ latencyHint: 'playback' });
  const input = context.createGain();
  const filters = [new BiquadFilterNode(context, { type: 'lowshelf', frequency: 150 }), new BiquadFilterNode(context, { type: 'peaking', frequency: 2000, Q: 0.7 }), new BiquadFilterNode(context, { type: 'highshelf', frequency: 6000 })];
  [input, ...filters, context.destination].reduce((from, to) => (from.connect(to), to));
  const taken = new Map<HTMLMediaElement, MediaElementAudioSourceNode>();
  const resume = () => void context.resume().catch(() => {});
  resume();
  return {
    set(t: Tone) {
      [t.bass, t.voice, t.treble].forEach((db, i) => filters[i].gain.setTargetAtTime(db, context.currentTime, 0.03));
      input.gain.setTargetAtTime(room(t), context.currentTime, 0.03);
    },
    /** Only these: one that left the page is let go. */
    take(elements: HTMLMediaElement[]) {
      for (const [el, node] of taken) {
        if (elements.includes(el)) continue;
        node.disconnect();
        el.removeEventListener('play', resume);
        taken.delete(el);
      }
      for (const el of elements) {
        if (taken.has(el)) continue;
        const node = context.createMediaElementSource(el);
        node.connect(input);
        el.addEventListener('play', resume);
        taken.set(el, node);
      }
    },
  };
}
