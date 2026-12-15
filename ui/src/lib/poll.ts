/**
 * Runs `fn` every `ms` while started. Each run waits for the previous one, so slow answers can't pile up or land out
 * of order. `start()` returns a stop function; a start after a pause runs at once if a run is overdue, otherwise it
 * waits out the rest of the interval. `run()` is an extra run now (e.g. the first load), which also resets the clock.
 * `ms` may be a function, read before each wait, so a changed interval applies from the next run.
 */
export function poller(fn: () => unknown, ms: number | (() => number)) {
  const interval = typeof ms === 'number' ? () => ms : ms;
  let last = 0;
  const run = async () => {
    last = Date.now();
    try { await fn(); } catch { /* loaders show their own errors */ }
  };
  const start = () => {
    let stopped = false;
    let timer: ReturnType<typeof setTimeout>;
    const tick = async () => {
      await run();
      if (!stopped) timer = setTimeout(tick, interval());
    };
    timer = setTimeout(tick, Math.max(0, last + interval() - Date.now()));
    return () => { stopped = true; clearTimeout(timer); };
  };
  return { run, start };
}

/** `use:onscreen={(on) => ...}`: told whenever the element scrolls into or out of view, and false when it is removed. */
export function onscreen(node: HTMLElement, cb: (on: boolean) => void) {
  let current = cb;
  const io = new IntersectionObserver(([e]) => current(e.isIntersecting));
  io.observe(node);
  return {
    update: (next: (on: boolean) => void) => (current = next),
    destroy: () => { io.disconnect(); current(false); },
  };
}

/**
 * `use:scrollFade`: MOB-22 for any row that scrolls sideways (tabs, a card's buttons): sets `fade-start` / `fade-end`
 * while there is more to scroll that way, so the clipped edge fades out.
 */
export function scrollFade(node: HTMLElement) {
  const edges = () => {
    node.classList.toggle('fade-start', node.scrollLeft > 1);
    node.classList.toggle('fade-end', node.scrollLeft + node.clientWidth < node.scrollWidth - 1);
  };
  const ro = new ResizeObserver(edges);
  const observe = () => { ro.disconnect(); ro.observe(node); for (const c of node.children) ro.observe(c); edges(); };
  const mo = new MutationObserver(observe); // buttons come and go (collapsed cards, paused instances)
  observe();
  mo.observe(node, { childList: true });
  node.addEventListener('scroll', edges, { passive: true });
  return { destroy: () => { ro.disconnect(); mo.disconnect(); node.removeEventListener('scroll', edges); } };
}
