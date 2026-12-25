<script lang="ts">
  import { nearest, remoteOn, targets, type Way } from '../lib/remote';
  import { route } from '../lib/router.svelte';

  // UI-82: the app with a TV's remote. It listens before the players do: there the arrows seek and change the volume, which they still do in
  // the video player while nothing is picked.
  let on = $state(remoteOn());
  $effect(() => {
    document.documentElement.toggleAttribute('data-remote', on);
  });
  const watching = $derived(route.path.startsWith('/watch/'));
  const ways = ['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'];
  const tells = CSS.supports('selector(select:open)'); // else it closes with a choice, or any key that isn't an arrow
  let choosing: Element | null = null; // a list that is open: the arrows are its own until it closes
  const left = new Map<string, string>(); // page: the link that was picked there, to be back at it after Back
  let idle: ReturnType<typeof setTimeout> | undefined;

  const part = (): ParentNode => [...document.querySelectorAll('dialog[open]')].at(-1) ?? document.querySelector('[popover]:popover-open') ?? document.querySelector('.song-menu') ?? document;
  function pick(e: HTMLElement) {
    e.focus({ preventScroll: true });
    e.scrollIntoView({ block: 'center', inline: 'nearest', behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth' });
  }
  const seen = (e: HTMLElement) => { const r = e.getBoundingClientRect(); return r.bottom > 0 && r.top < innerHeight && r.right > 0 && r.left < innerWidth; };
  /** In the video player the controls stay while one is picked; so let go of it after a while. */
  function rest() {
    clearTimeout(idle);
    if (!watching) return;
    idle = setTimeout(() => {
      const video = document.querySelector('video');
      if (video && !video.paused && !document.querySelector('.watch .menu, .watch .next, dialog[open]')) (document.activeElement as HTMLElement | null)?.blur();
    }, 6000);
  }

  function arrow(e: KeyboardEvent, way: Way) {
    const at: Element | null = document.activeElement;
    const root = part();
    const flat = way === 'ArrowLeft' || way === 'ArrowRight';
    const field = at instanceof HTMLInputElement ? at : null;
    if (field && flat && (field.type === 'range' || (/^(text|search|password|email|url|number|time)$/.test(field.type) && field.value))) return; // it moves, or its cursor does
    const picked = !!at && at !== document.body && !at.matches('main, .skip') && at.getClientRects().length > 0 && (root === document || root.contains(at));
    if (watching && !picked && root === document && !document.querySelector('.watch .next, .watch .problem')) {
      if (flat) return; // back and forward
      const play = document.querySelector<HTMLElement>('.watch .buttons button');
      if (!play) return;
      take(e);
      return play.focus();
    }
    take(e);
    const all = targets(root).filter((t) => t !== (at as Element | null));
    if (!picked) {
      const main = targets(root === document ? (document.querySelector('main') ?? document) : root);
      const came = left.get(location.pathname);
      // where one was before; else the page itself, not the player or the tabs above it
      const first = (came && main.find((t) => t.getAttribute('href') === came)) || main.find((t) => seen(t) && !t.closest('nav, header, [role=tablist], .player, .media-head')) || main.find(seen) || all.find(seen) || all[0];
      return first && pick(first);
    }
    const next = nearest(at.getBoundingClientRect(), all.map((t) => t.getBoundingClientRect()), way);
    if (next >= 0) pick(all[next]);
    else if (!flat) scrollBy({ top: innerHeight * (way === 'ArrowDown' ? 0.6 : -0.6), behavior: 'smooth' });
  }
  function take(e: KeyboardEvent) {
    e.preventDefault();
    e.stopImmediatePropagation();
  }
  function back(e: KeyboardEvent) {
    const root = part();
    if (root instanceof HTMLDialogElement) return take(e), root.querySelector<HTMLElement>('.close')?.click();
    if (root !== document) return; // a menu closes itself
    const at = document.activeElement;
    if (watching && document.querySelector('.watch .menu')) return; // so does the player's
    if (watching && at instanceof HTMLElement && at.closest('.over')) return take(e), at.blur();
    if (at instanceof HTMLInputElement && at.type === 'search' && at.value) return; // clears it
    take(e);
    history.back();
  }
  function onkey(e: KeyboardEvent) {
    if (!on || e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey || e.shiftKey || e.isComposing) return;
    rest();
    const at = document.activeElement;
    if (choosing && choosing === at && (!tells || at.matches(':open'))) {
      if (!ways.includes(e.key)) choosing = null;
      return;
    }
    choosing = null;
    if (e.key === 'Enter' && at instanceof HTMLSelectElement && 'showPicker' in at) {
      take(e);
      at.showPicker();
      return void (choosing = at);
    }
    if (ways.includes(e.key)) return arrow(e, e.key as Way);
    if (e.key === 'Escape' || e.key === 'GoBack' || e.keyCode === 10009 || e.keyCode === 461) return back(e); // Samsung's and LG's Back have only a number
    if (e.key === 'Enter' && at instanceof HTMLAnchorElement) left.set(location.pathname, at.getAttribute('href') ?? '');
    // OK with nothing picked in the video player: pause
    if (e.key === 'Enter' && watching && (!document.activeElement || document.activeElement === document.body)) {
      const play = document.querySelector<HTMLElement>('.watch .buttons button');
      if (play) (take(e), play.click(), play.focus());
    }
  }
</script>

<svelte:window onkeydowncapture={onkey} onchangecapture={() => (choosing = null)} />

<style>
  :global(html[data-remote] :focus-visible) { outline: 3px solid var(--accent) !important; outline-offset: 3px !important; }
</style>
