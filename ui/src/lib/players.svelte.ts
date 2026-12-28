// PLAY-49: what this account plays on its other devices, and moving it here. Each player says every few seconds what it plays, and hears then whether another device wants to go on with it.
import { ApiError, api, get, post, put } from './api';
import { toast } from './toast.svelte';
import { traceless } from './traceless.svelte';

export interface Playing { kind: 'video' | 'music'; title: string; detail: string | null; position: number; duration: number; paused: boolean }
export interface Elsewhere extends Playing { id: string; device: string }
/** give: what the other device needs to go on. stop: it does, so this one is done. */
export interface Announced extends Playing { give: () => unknown; stop: () => void }
export interface GivenVideo { app: 'sonarr' | 'radarr'; instance: string; item: string; position: number; list: number | null }

/** crypto.randomUUID isn't there on a plain http address. */
function newId() {
  const b = crypto.getRandomValues(new Uint8Array(16));
  [b[6], b[8]] = [(b[6] & 15) | 64, (b[8] & 63) | 128];
  return [...b].map((x, i) => ([4, 6, 8, 10].includes(i) ? '-' : '') + x.toString(16).padStart(2, '0')).join('');
}
const mine = new Set<string>(); // this page's own

/** Says what `now` tells while it tells something; without a trace nothing is said. Returns what ends it. */
export function announce(now: () => Announced | null) {
  const id = newId();
  mine.add(id);
  let said = false;
  let busy = false;
  const gone = () => { if (said) void api('DELETE', `/api/players/${id}`, undefined, true).catch(() => {}); said = false; };
  async function say() {
    const what = traceless() ? null : now();
    if (!what) return gone();
    if (busy) return;
    busy = true;
    try {
      const { give, stop, ...playing } = what;
      said = true;
      const { wanted } = await put<{ wanted: boolean }>(`/api/players/${id}`, { ...playing, title: playing.title.slice(0, 300), detail: playing.detail?.slice(0, 300) ?? null });
      if (!wanted) return;
      await post(`/api/players/${id}/give`, give());
      said = false;
      stop();
      toast(`Your other device goes on with ${what.title}.`);
    } catch (e) {
      if (e instanceof ApiError && e.status === 409) return; // it waited too long: this one plays on
    } finally {
      busy = false;
    }
  }
  const t = setInterval(() => void say(), 4000);
  addEventListener('pagehide', gone);
  return () => {
    clearInterval(t);
    removeEventListener('pagehide', gone);
    gone();
    mine.delete(id);
  };
}

export const elsewhere = async () => (await get<Elsewhere[]>('/api/players')).filter((p) => !mine.has(p.id));
export const take = <T>(p: Elsewhere) => post<T>(`/api/players/${p.id}/take`);
