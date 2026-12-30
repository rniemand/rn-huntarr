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

test('too many attempts: the server says how long to wait, or a proxy says nothing (API-01)', async () => {
  answer(429, 'application/json', '{"error":"Too many attempts. Try again in 12 s."}');
  await expect(get('/x')).rejects.toMatchObject({ status: 429, message: 'Too many attempts. Try again in 12 s.' });
  answer(429, 'text/html', '');
  await expect(get('/x')).rejects.toMatchObject({ status: 429, message: 'Too many attempts. Wait a minute and try again.' });
});

test("RnHuntarr without its database counts as out of reach, and says why (DB-14)", async () => {
  vi.stubGlobal('fetch', async () => new Response('{}', { status: 503, headers: { 'Content-Type': 'application/json', 'X-Database-Down': 'true' } }));
  await expect(get('/x')).rejects.toMatchObject({ status: 0, message: "RnHuntarr can't reach its database." });
  expect(connection).toEqual({ lost: true, database: true });
  expect((await whyNot('/x')).error).toBe("RnHuntarr can't reach its database.");
  answer(200, 'application/json', '{}');
  await get('/x');
  expect(connection).toEqual({ lost: false, database: false });
});
