// PLAY-44: plays RnHuntarr couldn't be told of, kept on this device until it answers. Not named rn-huntarr.*: they are this device's.
export interface LatePlay { user: string; instanceId: string; trackId: number; at: string }
const key = 'rnh-late-plays';
const MOST = 5000;
const read = (): LatePlay[] => { try { const list = JSON.parse(localStorage.getItem(key) ?? '[]'); return Array.isArray(list) ? list : []; } catch { return []; } };
const write = (list: LatePlay[]) => { try { list.length ? localStorage.setItem(key, JSON.stringify(list.slice(-MOST))) : localStorage.removeItem(key); } catch { /* no room: not counted */ } };

export const keepPlay = (play: LatePlay) => write([...read(), play]);

let telling: Promise<void> | null = null;
/** One after another, oldest first. tell: false when nobody answers; then the rest waits for the next time. */
export function tellPlays(user: string, tell: (play: LatePlay) => Promise<boolean>): Promise<void> {
  telling ??= (async () => {
    for (;;) {
      const all = read(); // again each time: another tab may be at it too, so one is taken out before it is told
      const at = all.findIndex((p) => p.user === user);
      if (at < 0) return;
      const [play] = all.splice(at, 1);
      write(all);
      if (await tell(play)) continue;
      write([play, ...read()]);
      return;
    }
  })().finally(() => (telling = null));
  return telling;
}
