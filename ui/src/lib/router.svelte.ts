// Minimal history router: the current path as state, pushState navigation, back/forward support.

export const route = $state({ path: location.pathname });

export function navigate(path: string, replace = false) {
  if (path === route.path) return;
  if (replace) history.replaceState(null, '', path);
  else history.pushState(null, '', path);
  route.path = path;
  window.scrollTo(0, 0);
}

window.addEventListener('popstate', () => (route.path = location.pathname));

/** Same-origin <a href="/..."> clicks navigate in place instead of reloading the page. */
export function interceptLinks(event: MouseEvent) {
  if (event.defaultPrevented || event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
  const link = (event.target as Element).closest('a');
  const href = link?.getAttribute('href');
  if (!link || !href?.startsWith('/') || link.target) return;
  event.preventDefault();
  navigate(href);
}
