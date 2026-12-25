// UI-82: a TV's remote has arrows, OK and Back: the arrows go to the nearest button, link or field in that direction.
export type Way = 'ArrowLeft' | 'ArrowRight' | 'ArrowUp' | 'ArrowDown';
export interface Box { left: number; right: number; top: number; bottom: number }

/** The index of the one to go to, or -1. What is straight ahead comes before what is off to a side, however near that is. */
export function nearest(from: Box, boxes: Box[], way: Way): number {
  const flat = way === 'ArrowLeft' || way === 'ArrowRight';
  const sign = way === 'ArrowRight' || way === 'ArrowDown' ? 1 : -1;
  // along the way: start and end as seen by who goes there; across: the other axis
  const along = (b: Box) => { const [a, z] = flat ? [b.left, b.right] : [b.top, b.bottom]; return sign > 0 ? { near: a, far: z } : { near: -z, far: -a }; };
  const across = (b: Box) => (flat ? { from: b.top, to: b.bottom } : { from: b.left, to: b.right });
  const [me, mine] = [along(from), across(from)];
  let [best, cost] = [-1, Infinity];
  boxes.forEach((b, i) => {
    const [it, its] = [along(b), across(b)];
    if (it.near < me.far - 4 && (it.near + it.far) / 2 <= (me.near + me.far) / 2 + 4) return; // beside or behind
    if (it.far <= me.far) return; // inside it
    const ahead = Math.max(0, it.near - me.far);
    const both = Math.min(its.to, mine.to) - Math.max(its.from, mine.from); // how much of them is level with each other
    const aside = both > Math.min(its.to - its.from, mine.to - mine.from) / 4 ? 0 : 1 + Math.max(0, -both); // edges that just touch aren't
    const off = Math.abs(its.from + its.to - mine.from - mine.to) / 2;
    const c = ahead + (aside > 0 ? 1000 + aside * 4 : 0) + off * 0.15;
    if (c < cost) [best, cost] = [i, c];
  });
  return best;
}

const key = 'rn-huntarr.remote'; // stays with the device (prefs.ts)
export const isTv = (agent: string) => /\b(TV|SmartTV|SMART-TV|Tizen|Web0S|webOS|AFT[A-Z0-9]+|BRAVIA|CrKey|GoogleTV|HbbTV|NetCast|Viera)\b|AppleTV|AndroidTV/i.test(agent);
export const remoteOn = () => { const s = localStorage.getItem(key); return s === 'on' || (s !== 'off' && isTv(navigator.userAgent)); };
export function setRemote(on: boolean) {
  localStorage.setItem(key, on ? 'on' : 'off');
  dispatchEvent(new Event('rnh-remote'));
}

const reachable = 'a[href], button:not(:disabled), input:not(:disabled):not([type=hidden]), select:not(:disabled), textarea:not(:disabled), summary, [tabindex="0"]';
/** What the arrows can go to in this part of the page. */
export const targets = (root: ParentNode) => [...root.querySelectorAll<HTMLElement>(reachable)].filter((e) => e.tabIndex >= 0 && !e.matches('.skip') && !e.closest('[inert]') && e.getClientRects().length > 0
  && (e.checkVisibility?.({ visibilityProperty: true, opacityProperty: false }) ?? true));
