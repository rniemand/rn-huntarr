// Minimal history router: the current path as state, pushState navigation, back/forward support.
// Leaving a page with unsaved changes asks first (UI-03), in the Modal App.svelte shows while `leaving.go` is set (MOB-27).
import { anyDirty, clearAll } from './dirty.svelte';

export const route = $state({ path: location.pathname });

/** The held navigation: App.svelte calls it on Leave and clears it on Cancel. */
export const leaving = $state<{ go: (() => void) | null }>({ go: null });

/** `force` skips the unsaved-changes question (used for auth redirects). */
export function navigate(path: string, replace = false, force = false) {
  const page = path.split('#')[0]; // a #fragment stays in the address (a page may read it) but isn't part of the route
  if (page === route.path) return;
  if (force) clearAll();
  else if (anyDirty()) {
    leaving.go = () => navigate(path, replace, true);
    return;
  }
  if (replace) history.replaceState(null, '', path);
  else history.pushState(null, '', path);
  route.path = page;
  window.scrollTo(0, 0);
}

window.addEventListener('popstate', () => {
  if (location.pathname === route.path) return;
  if (anyDirty()) {
    const path = location.pathname;
    history.pushState(null, '', route.path); // undo the back/forward step until the Modal is answered
    leaving.go = () => navigate(path, false, true);
    return;
  }
  route.path = location.pathname;
});

/** Same-origin <a href="/..."> clicks navigate in place instead of reloading the page. */
export function interceptLinks(event: MouseEvent) {
  if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
  const link = (event.target as Element).closest('a');
  const href = link?.getAttribute('href');
  if (!link || !href?.startsWith('/') || link.target) return;
  event.preventDefault();
  navigate(href);
}

/** UI-33: bumped by a load error's Try again: the page is built again, so it loads its data again (the player stays). */
export const pageKey = $state({ n: 0 });
