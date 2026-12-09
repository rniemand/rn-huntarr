// Minimal history router: the current path as state, pushState navigation, back/forward support.
// Leaving a page with unsaved changes asks first (UI-03).
import { anyDirty, clearAll } from './dirty.svelte';

export const route = $state({ path: location.pathname });

function mayLeave(): boolean {
  if (!anyDirty()) return true;
  if (!confirm('You have unsaved changes. Leave this page and discard them?')) return false;
  clearAll();
  return true;
}

/** `force` skips the unsaved-changes question (used for auth redirects). */
export function navigate(path: string, replace = false, force = false) {
  if (path === route.path) return;
  if (force) clearAll();
  else if (!mayLeave()) return;
  if (replace) history.replaceState(null, '', path);
  else history.pushState(null, '', path);
  route.path = path;
  window.scrollTo(0, 0);
}

window.addEventListener('popstate', () => {
  if (location.pathname === route.path) return;
  if (!mayLeave()) {
    history.pushState(null, '', route.path); // undo the back/forward step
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
