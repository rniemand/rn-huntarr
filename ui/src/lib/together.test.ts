import { describe, expect, it } from 'vitest';
import { expected, follow, jumped, linkTo, names, type Heard } from './together';

const heard = (running: boolean, position = 100): Heard => ({ at: 10, state: { code: 'abc', version: 1, app: 'radarr', instance_id: 'i', item_id: 1, title: 'Dune', paused: !running, running, position, members: [], reactions: [] } });

describe('watching together (WATCH-45)', () => {
  it("knows the room's place", () => {
    expect(expected(heard(true), 15)).toBe(105);
    expect(expected(heard(false), 15)).toBe(100);
  });
  it('seeks when far off, and catches up when near', () => {
    expect(follow(heard(true), 15, { time: 90, duration: 1000 })).toEqual({ seek: 105, rate: 1 });
    expect(follow(heard(true), 15, { time: 104, duration: 1000 })).toEqual({ seek: null, rate: 1.05 });
    expect(follow(heard(true), 15, { time: 106, duration: 1000 })).toEqual({ seek: null, rate: 0.95 });
    expect(follow(heard(true), 15, { time: 105.1, duration: 1000 })).toEqual({ seek: null, rate: 1 });
    expect(follow(heard(false), 15, { time: 101, duration: 1000 })).toEqual({ seek: 100, rate: 1 }); // the same picture while paused
  });
  it('leaves the end alone, and never seeks past it', () => {
    expect(follow(heard(true), 1000, { time: 997, duration: 1000 })).toEqual({ seek: null, rate: 1 });
    expect(follow(heard(true), 1000, { time: 500, duration: 1000 })).toEqual({ seek: 1000, rate: 1 });
    expect(jumped(heard(true), 1000, { time: 1000, duration: 1000 })).toBe(false);
  });
  it("tells a viewer's jump from being a little off", () => {
    expect(jumped(heard(true), 15, { time: 115, duration: 0 })).toBe(true);
    expect(jumped(heard(true), 15, { time: 106, duration: 0 })).toBe(false);
  });
  it('names people, and links to the room', () => {
    expect([names(['Anna']), names(['Anna', 'Ben', 'Cas'])]).toEqual(['Anna', 'Anna, Ben and Cas']);
    expect(linkTo(heard(true).state)).toBe('/watch/radarr/i/1?together=abc');
  });
});
