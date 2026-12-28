// Minimal history router: the current path as state, pushState navigation, back/forward support.
// Leaving a page with unsaved changes asks first (UI-03), in the Modal App.svelte shows while `leaving.go` is set (MOB-27).
import { anyDirty, clearAll } from './dirty.svelte';
import { session } from './session.svelte';
import { userPath } from './userPaths';

// HOME-17: History was a page of its own; old bookmarks and notifications still link to it
if (location.pathname === '/encoder') history.replaceState(history.state, '', `/jobs${location.search}`); // ENC-07: its old address, in sent notifications
if (location.pathname === '/history') history.replaceState(history.state, '', `/?app=history${location.search.replace('?', '&')}`);

export const route = $state({ path: location.pathname });

// UI-36: each history entry remembers how far down its page was scrolled; Back and Forward go back there (once the page
// is tall enough again: its data loads after it opens). A new page starts at the top. Kept for this tab, not a reload.
history.scrollRestoration = 'manual';
const newEntry = () => Math.random().toString(36).slice(2); // not crypto.randomUUID, which plain http doesn't have (UI-76)
let entry: string = history.state?.entry ?? newEntry();
if (!history.state?.entry) history.replaceState({ ...history.state, entry }, '');
const scrolled = new Map<string, number>();
addEventListener('scroll', () => scrolled.set(entry, scrollY), { passive: true });
function restoreScroll(y: number) {
  const until = Date.now() + 3000;
  const step = () => {
    if (document.documentElement.scrollHeight - innerHeight >= y || Date.now() > until) scrollTo(0, y);
    else requestAnimationFrame(step);
  };
  requestAnimationFrame(step);
}

/** The held navigation: App.svelte calls it on Leave and clears it on Cancel. */
export const leaving = $state<{ go: (() => void) | null }>({ go: null });

/** `force` skips the unsaved-changes question (used for auth redirects). */
export function navigate(path: string, replace = false, force = false) {
  if (session.role === 'user') path = userPath(path); // USERS-21
  const page = path.split(/[?#]/)[0]; // a ?query or #fragment stays in the address (a page may read it) but isn't part of the route
  if (page === route.path) return;
  if (force) clearAll();
  else if (anyDirty()) {
    leaving.go = () => navigate(path, replace, true);
    return;
  }
  entry = newEntry();
  if (replace) history.replaceState({ entry, from: history.state?.from }, '', path);
  else history.pushState({ entry, from: route.path }, '', path); // from: the player's Close goes back there (WATCH-01)
  route.path = page;
  window.scrollTo(0, 0);
}

/** UI-52: as navigate, also to a view (`?query` or `#fragment`) of the page that is open: a fragment is the page's to follow, a query builds it again. */
export function openView(path: string) {
  const [page, hash] = path.split('#');
  if (page.split('?')[0] !== route.path) navigate(path);
  else if (hash) location.hash = hash;
  else if (page.includes('?')) {
    history.replaceState({ entry }, '', path);
    pageKey.n++;
  }
}

window.addEventListener('popstate', () => {
  if (location.pathname === route.path) return void (entry = history.state?.entry ?? entry);
  if (anyDirty()) {
    const path = location.pathname;
    history.pushState({ entry }, '', route.path); // undo the back/forward step until the Modal is answered
    leaving.go = () => navigate(path, false, true);
    return;
  }
  entry = history.state?.entry ?? newEntry();
  route.path = location.pathname;
  restoreScroll(scrolled.get(entry) ?? 0);
});

/** Same-origin <a href="/..."> clicks navigate in place instead of reloading the page; also to another view of the open page (REQ-12). */
export function interceptLinks(event: MouseEvent) {
  if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
  const link = (event.target as Element).closest('a');
  const href = link?.getAttribute('href');
  if (!link || !href?.startsWith('/') || link.target) return;
  event.preventDefault();
  openView(href);
}

/** UI-33: bumped by a load error's Try again: the page is built again, so it loads its data again (the player stays). */
export const pageKey = $state({ n: 0 });
