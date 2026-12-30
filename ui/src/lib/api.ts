// Fetch wrapper for the RnHuntarr API: JSON in and out, the CSRF header on state-changing requests (SEC-05),
// and a hook for 401s so the app can go back to the login page.

import { connection, databaseDown, lostMessage, unanswered } from './connection.svelte';

export class ApiError extends Error {
  constructor(
    public status: number,
    message: string,
    public fields: Record<string, string[]> = {},
    /** The parsed error body, for flags such as `two_factor_required`. */
    public data: Record<string, unknown> = {},
  ) {
    super(message);
  }
}

const CSRF_COOKIE = 'XSRF-TOKEN';
const CSRF_HEADER = 'X-CSRF-Token';

let onUnauthorized: (() => void) | null = null;

export function setUnauthorizedHandler(handler: () => void) {
  onUnauthorized = handler;
}

function cookie(name: string): string | null {
  for (const part of document.cookie.split(';')) {
    const [key, ...value] = part.trim().split('=');
    if (key === name) return decodeURIComponent(value.join('='));
  }
  return null;
}

/** UI-62: what to say when an answer has no message of its own. */
export function statusMessage(status: number): string {
  if (status === 403) return "You don't have access to this.";
  if (status === 404) return "This can't be found. It may have been removed.";
  if (status >= 502 && status <= 504) return `RnHuntarr isn't answering (${status}). It may be restarting.`;
  if (status >= 500) return `Something went wrong in RnHuntarr (${status}). Its logs may say why.`;
  return `Request failed (${status}).`;
}

async function toError(res: Response): Promise<ApiError> {
  if (res.status === 429) return new ApiError(429, 'Too many attempts. Wait a minute and try again.');
  let body: { error?: string; title?: string; errors?: Record<string, string[]>; [key: string]: unknown } = {};
  try {
    body = await res.json();
  } catch {
    // not JSON
  }
  const fields = body.errors ?? {};
  const first = Object.values(fields)[0]?.[0];
  return new ApiError(res.status, body.error ?? first ?? body.title ?? statusMessage(res.status), fields, body);
}

async function send(method: string, path: string, body?: unknown, keepalive = method === 'DELETE'): Promise<Response> {
  const unsafe = method !== 'GET' && method !== 'HEAD';
  // The token is bound to the signed-in user and changes on login/logout, so read the cookie every time.
  if (unsafe && !cookie(CSRF_COOKIE)) await fetch('/api/auth/mode', { credentials: 'same-origin' });

  const headers: Record<string, string> = { Accept: 'application/json' };
  if (body !== undefined) headers['Content-Type'] = body instanceof Blob ? 'application/octet-stream' : 'application/json'; // OPS-10: a backup; SUBS-23: a subtitle
  if (unsafe) headers[CSRF_HEADER] = cookie(CSRF_COOKIE) ?? '';

  let res: Response;
  try {
    res = await fetch(path, {
      method,
      headers,
      body: body === undefined || body instanceof Blob ? body : JSON.stringify(body),
      credentials: 'same-origin',
      keepalive, // WATCH-06/13: goes on as its page goes away
    });
  } catch (e) {
    if (e instanceof DOMException && e.name === 'AbortError') throw e;
    [connection.lost, connection.database] = [true, false]; // UI-38: no answer at all
    throw new ApiError(0, lostMessage(false));
  }
  [connection.lost, connection.database] = [unanswered(res), databaseDown(res)];
  if (connection.lost) throw new ApiError(0, lostMessage(connection.database));
  if (res.status === 401 && !path.startsWith('/api/auth/')) onUnauthorized?.();
  if (!res.ok) throw await toError(res);
  return res;
}

export async function api<T>(method: string, path: string, body?: unknown, keepalive?: boolean): Promise<T> {
  const res = await send(method, path, body, keepalive);
  if (res.status === 204) return undefined as T;
  return (await res.json()) as T;
}

/** CACHE-02/06: where a cached library read came from (the X-Cache headers); age in seconds. */
export interface CacheMeta { state: 'live' | 'fresh' | 'stale' | 'offline' | null; age: number; error: string | null }

function metaOf(res: Response): CacheMeta {
  const error = res.headers.get('X-Cache-Error');
  return {
    state: res.headers.get('X-Cache') as CacheMeta['state'],
    age: Number(res.headers.get('X-Cache-Age') ?? 0),
    error: error ? decodeURIComponent(error) : null,
  };
}

/**
 * CACHE-02: a cached library read. `apply` gets the answer at once; when it is stale, again with the *arr's answer
 * (`?refresh=true`). `refresh` skips the cache from the start (the reload button). `changedOnly`: the second ask only re-reads what
 * changed (CACHE-14), for lists that take many calls to the *arr.
 */
export async function getCached<T>(path: string, apply: (data: T, meta: CacheMeta) => void, refresh = false, changedOnly = false): Promise<void> {
  const url = (live: boolean) => (live ? `${path}${path.includes('?') ? '&' : '?'}refresh=true` : path);
  const res = await send('GET', url(refresh));
  const meta = metaOf(res);
  apply((await res.json()) as T, meta);
  if (meta.state !== 'stale') return;
  const fresh = await send('GET', url(true) + (changedOnly ? '&changed=true' : ''));
  apply((await fresh.json()) as T, metaOf(fresh));
}

export const get = <T>(path: string) => api<T>('GET', path);
/** LIB-70: a global search; `partial` when some library is still being read, so asking again finds more. LIB-107: `close`: nothing has the words, these are named almost like them. */
export async function getSearch<T>(path: string): Promise<{ hits: T[]; partial: boolean; close: boolean }> {
  const res = await send('GET', path);
  return { hits: (await res.json()) as T[], partial: res.headers.get('X-Search-Partial') === 'true', close: res.headers.get('X-Search-Close') === 'true' };
}
/** CACHE-02 for one-shot loaders (calendars, Discover): the cached answer, or the *arr's when that was stale. */
export async function getLatest<T>(path: string): Promise<T> {
  let latest!: T;
  await getCached<T>(path, (data) => (latest = data));
  return latest;
}
export const post = <T>(path: string, body?: unknown) => api<T>('POST', path, body);
export const put = <T>(path: string, body?: unknown) => api<T>('PUT', path, body);

export function message(error: unknown): string {
  return error instanceof Error ? error.message : String(error);
}
