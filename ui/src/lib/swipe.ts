// PLAY-26: a Svelte action for touch swipes on the player (phones). Swipes that start on a slider in the lyrics or in a menu don't count.
export type Swipe = 'left' | 'right' | 'up' | 'down';

export function swipe(node: HTMLElement, onswipe: (direction: Swipe) => void) {
  let start: { x: number; y: number } | null = null;
  const down = (e: TouchEvent) => {
    const t = e.target instanceof Element && e.target.closest('input, .lyrics-pane, [popover]');
    start = t || e.touches.length > 1 ? null : { x: e.touches[0].clientX, y: e.touches[0].clientY };
  };
  const up = (e: TouchEvent) => {
    if (!start) return;
    const dx = e.changedTouches[0].clientX - start.x;
    const dy = e.changedTouches[0].clientY - start.y;
    start = null;
    if (Math.abs(dx) > 60 && Math.abs(dy) < 40) onswipe(dx < 0 ? 'left' : 'right');
    else if (Math.abs(dy) > 90 && Math.abs(dx) < 50) onswipe(dy > 0 ? 'down' : 'up');
  };
  node.addEventListener('touchstart', down, { passive: true });
  node.addEventListener('touchend', up, { passive: true });
  return {
    update(next: (direction: Swipe) => void) { onswipe = next; },
    destroy() {
      node.removeEventListener('touchstart', down);
      node.removeEventListener('touchend', up);
    },
  };
}
