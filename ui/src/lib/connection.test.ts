import { afterEach, expect, test, vi } from 'vitest';
import { get, ApiError } from './api';
import { connection } from './connection.svelte';
import { whyNot } from './watch';

afterEach(() => vi.unstubAllGlobals());
const answer = (status: number, type: string, body: string) => vi.stubGlobal('fetch', async () => new Response(body, { status, headers: { 'Content-Type': type } }));

test("a proxy's error page is no answer from RnHuntarr, its own JSON error is (UI-77)", async () => {
  answer(502, 'text/html', '<h1>502 Bad Gateway</h1>');
  await expect(get('/x')).rejects.toMatchObject({ status: 0 });
  expect(connection.lost).toBe(true);
  expect((await whyNot('/x')).status).toBe(0);

  answer(502, 'application/json', '{"error":"Sonarr is offline."}');
  await expect(get('/x')).rejects.toEqual(new ApiError(502, 'Sonarr is offline.', {}, { error: 'Sonarr is offline.' }));
  expect(connection.lost).toBe(false);
  expect(await whyNot('/x')).toEqual({ status: 502, error: 'Sonarr is offline.' });

  answer(504, 'text/html', 'late'); // one slow answer
  await expect(get('/x')).rejects.toMatchObject({ status: 504 });
  expect(connection.lost).toBe(false);
});
