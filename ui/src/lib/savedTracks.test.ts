// @vitest-environment jsdom
// @vitest-environment-options { "url": "http://localhost/" }
import { expect, test, vi } from 'vitest';

// as in player.test.ts
const page = (globalThis as unknown as { jsdom: { window: Window & typeof globalThis } }).jsdom.window;
Object.defineProperty(globalThis, 'localStorage', { value: page.localStorage, configurable: true });
vi.stubGlobal('fetch', async (url: string) => Response.json(
  url.includes('dislikes') ? [{ instance_id: 'x', track_id: 2 }] : url.includes('skipped-albums') ? [{ instance_id: 'x', album_id: 9, artist_id: 7 }] : []));

const { shufflePlay } = await import('./savedTracks');
const { player, entry } = await import('./player.svelte');
const song = (id: number, albumId = 1) => entry({ instanceId: 'x', trackFileId: id, trackId: id, artistId: 7, albumId, title: '', artist: '', album: '', albumUrl: '', cover: null });
const files = () => player.queue.map((q) => q.trackFileId).sort();

test('shuffle leaves out disliked songs (LIKE-06), and skipped albums unless one was asked for', async () => {
  const songs = [song(1), song(2), song(3, 9)];
  await shufflePlay(songs);
  expect(files()).toEqual([1]);
  await shufflePlay(songs, false);
  expect(files()).toEqual([1, 3]);
});
