import { api, ApiError } from './api';

// WATCH-68: the last place in each video that RnHuntarr hasn't confirmed, kept on this device until it does. Not named rn-huntarr.*: they are this device's.
export interface LatePlace { user: string; instance: string; item: string; position: number; duration: number; at: string }
const key = 'rnh-late-places';
const MOST = 200;
const read = (): LatePlace[] => { try { const list = JSON.parse(localStorage.getItem(key) ?? '[]'); return Array.isArray(list) ? list : []; } catch { return []; } };
const write = (list: LatePlace[]) => { try { list.length ? localStorage.setItem(key, JSON.stringify(list.slice(-MOST))) : localStorage.removeItem(key); } catch { /* no room: not kept */ } };
const same = (a: LatePlace, b: LatePlace) => a.user === b.user && a.instance === b.instance && a.item === b.item;

/** Sends a place, and keeps it until it is answered, also when the page goes away first. One that is refused (the movie is gone) is dropped. */
export async function sendPlace<T>(p: LatePlace, send: () => Promise<T>): Promise<T> {
  write([...read().filter((o) => !same(o, p)), p]);
  const drop = () => write(read().filter((o) => !same(o, p) || o.at !== p.at)); // a later one stays
  try {
    const answer = await send();
    drop();
    return answer;
  } catch (e) {
    if (e instanceof ApiError && e.status !== 0 && e.status !== 401 && e.status < 500) drop();
    throw e;
  }
}

/** Those of this account, once RnHuntarr answers again; it leaves one alone that it has a later place for. */
export async function tellLatePlaces(user: string, tell: (p: LatePlace) => Promise<unknown> = ({ instance, item, position, duration, at }) => api('PUT', `/api/instances/${instance}/watch/${item}/progress`, { position, duration, at }, true)) {
  for (const p of read().filter((x) => x.user === user))
    try { await sendPlace(p, () => tell(p)); } catch (e) { if (!(e instanceof ApiError) || e.status === 0 || e.status === 401 || e.status >= 500) return; }
}
