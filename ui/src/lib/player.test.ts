// @vitest-environment jsdom
// @vitest-environment-options { "url": "http://localhost/" }
import { beforeEach, expect, test, vi } from 'vitest';

// Newer Node versions have a localStorage of their own, which hides the browser one
const page = (globalThis as unknown as { jsdom: { window: Window & typeof globalThis } }).jsdom.window;
Object.defineProperty(globalThis, 'localStorage', { value: page.localStorage, configurable: true });

const { player, entry, playNow, removeMany, restoreMany, startContinuous, upNextMany, startRadio } = await import('./player.svelte');
const { toasts } = await import('./toast.svelte');

const song = (id: number) => entry({ instanceId: 'x', trackFileId: id, trackId: id, artistId: 7, albumId: 1, title: `Song ${id}`, artist: 'Seven', album: '', albumUrl: '', cover: null });
const radio = { instanceId: 'x', artistId: 7, what: 'songs by Seven' };
const files = () => player.queue.map((q) => q.trackFileId);
let found: number[];
let asked: string;

beforeEach(() => {
  vi.stubGlobal('fetch', async (url: string) => {
    if (!url.includes('/shuffle')) return Response.json([]);
    asked = url;
    return Response.json(found.map((id) => ({ track_id: id, track_file_id: id, title: '', artist_id: 7, artist_name: 'Seven', album_id: 1, album_title: '', album_images: null })));
  });
  [player.queue, player.index, player.continuous, player.picked, player.repeat] = [[], 0, null, null, 'off'];
  toasts.length = 0;
});

test('a radio keeps the playing song, replaces the rest and goes on; Undo brings it all back', async () => {
  playNow([song(1), song(2), song(3)], 1);
  player.repeat = 'one';
  const playing = player.queue[1].key;
  found = [4, 2, 5];

  expect(await startRadio(radio, 'Seven')).toBe(true);
  expect(asked).toContain('artist_id=7');
  expect(files()).toEqual([2, 4, 5]); // the playing song once
  expect([player.queue[player.index].key, player.continuous, player.picked, player.repeat]).toEqual([playing, 'x', radio, 'off']);

  toasts.at(-1)!.action!.run();
  expect(files()).toEqual([1, 2, 3]);
  expect([player.queue[player.index].key, player.continuous, player.picked, player.repeat]).toEqual([playing, null, null, 'one']);
});

test('starting continuous play turns repeat off, so it gets past the first song', async () => {
  playNow([song(1)]);
  player.repeat = 'all';
  found = [4];
  expect(await startContinuous('x')).toBe(true);
  expect([player.repeat, player.continuous, player.paused]).toEqual(['off', 'x', false]);
  await vi.waitFor(() => expect(player.queue.length).toBe(2)); // a next song is there
});

test('a radio without songs leaves the queue alone', async () => {
  playNow([song(1), song(2)]);
  found = [];
  expect(await startRadio(radio, 'Seven')).toBe(false);
  expect([files(), player.continuous]).toEqual([[1, 2], null]);
});

test('a radio starts from another song, or with none, also when nothing plays', async () => {
  found = [4, 2, 5];
  expect(await startRadio(radio, 'Seven', null)).toBe(true);
  expect(files()).toEqual([4, 2, 5]);
  player.index = 1;
  await startRadio(radio, 'Seven', song(2)); // it plays already: it goes on
  expect([files(), player.index]).toEqual([[2, 4, 5], 0]);
  const playing = player.queue[0].key;
  await startRadio(radio, 'Seven', song(9));
  expect([files(), player.index, player.continuous]).toEqual([[9, 4, 2, 5], 0, 'x']);
  toasts.at(-1)!.action!.run();
  expect(player.queue[player.index].key).toBe(playing);
});

test('several songs leave the queue or move up at once, and the playing one stays', () => {
  playNow([1, 2, 3, 4, 5].map(song), 2);
  const keys = (...at: number[]) => new Set(at.map((i) => player.queue[i].key));
  upNextMany(keys(0, 2, 4));
  expect([files(), player.index]).toEqual([[2, 3, 1, 5, 4], 1]);
  const gone = removeMany(keys(0, 2, 4));
  expect([files(), player.index]).toEqual([[3, 5], 0]);
  restoreMany(gone);
  expect([files(), player.index]).toEqual([[2, 3, 1, 5, 4], 1]);
  removeMany(keys(1, 2)); // the playing one goes: the next that's left plays
  expect([files(), player.index]).toEqual([[2, 5, 4], 1]);
});
