import type { Reaction } from './reactions';

// WATCH-45: the player follows the room's clock. What it should do is worked out here, apart from the browser.
export interface RoomState {
  code: string; version: number; app: 'sonarr' | 'radarr'; instance_id: string; item_id: number; title: string;
  paused: boolean; running: boolean; position: number; members: { name: string; waiting: boolean }[]; reactions: Reaction[];
}
/** What was heard last; at: when, in seconds of this browser's own clock. */
export interface Heard { state: RoomState; at: number }
/** What the clock needs of it (PLAY-47 has a room of its own). */
type Clock = { state: Pick<RoomState, 'position' | 'running'>; at: number };
export interface Playing { time: number; duration: number }

export const expected = ({ state, at }: Clock, now: number) => state.position + (state.running ? now - at : 0);
const clamp = (t: number, duration: number) => (duration > 0 ? Math.min(t, duration) : t);

/** Where to seek to (null: near enough), and how fast to play: a small difference is caught up without a jump. */
export function follow(heard: Clock, now: number, { time, duration }: Playing): { seek: number | null; rate: number } {
  const to = clamp(expected(heard, now), duration);
  if (duration > 0 && to >= duration - 1 && time >= duration - 5) return { seek: null, rate: 1 }; // it ends by itself
  const ahead = time - to;
  if (Math.abs(ahead) > (heard.state.running ? 2.5 : 0.5)) return { seek: to, rate: 1 };
  return { seek: null, rate: !heard.state.running || Math.abs(ahead) < 0.2 ? 1 : ahead > 0 ? 0.95 : 1.05 };
}

/** The viewer went elsewhere: further than the room's place can be off by itself. */
export const jumped = (heard: Clock, now: number, { time, duration }: Playing) => Math.abs(time - clamp(expected(heard, now), duration)) > 1.5;

export const names = (list: string[]) => (list.length < 2 ? (list[0] ?? '') : `${list.slice(0, -1).join(', ')} and ${list.at(-1)}`);
export const linkTo = (s: RoomState) => `/watch/${s.app}/${s.instance_id}/${s.item_id}?together=${s.code}`;
