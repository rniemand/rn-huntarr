<script lang="ts">
  import type { Snippet } from 'svelte';
  import { sortName } from '../lib/titleSort';

  // LIB-41: an A–Z bar beside a list (# for anything else; accents and a leading The, A or An ignored): click or drag along it to jump to the first item
  // with that letter. `names` are the items' names in the shown order; `items` is the element whose children are the items.
  let { names, items, label, children }: { names: string[]; items: HTMLElement | undefined; label: string; children: Snippet } = $props();

  const LETTERS = ['#', ...'ABCDEFGHIJKLMNOPQRSTUVWXYZ'];
  const letterOf = (name: string) => {
    const c = sortName(name).normalize('NFD').charAt(0).toUpperCase();
    return c >= 'A' && c <= 'Z' ? c : '#';
  };
  const firstAt = $derived.by(() => {
    const at = new Map<string, number>();
    names.forEach((n, i) => {
      const l = letterOf(n);
      if (!at.has(l)) at.set(l, i);
    });
    return at;
  });
  let jumped = $state('');
  let dragging = $state(false); // shows the letter in a bubble beside the bar while a finger or the mouse is on it
  function jump(letter: string) {
    const i = firstAt.get(letter);
    if (i === undefined || !items) return;
    jumped = letter;
    items.children[i]?.scrollIntoView({ block: 'start' });
  }
  function drag(e: PointerEvent) {
    if (e.type === 'pointerdown') {
      (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
      dragging = true;
    } else if (!(e.buttons & 1)) return;
    const el = document.elementFromPoint(e.clientX, e.clientY)?.closest<HTMLElement>('[data-letter]');
    if (el && el.dataset.letter !== jumped) jump(el.dataset.letter!);
  }
</script>

<div class="browse">
  {#if names.length}
    <div class="rail">
      <nav class="scrubber" aria-label={label} onpointerdown={drag} onpointermove={drag} onpointerup={() => (dragging = false)}
        onpointercancel={() => (dragging = false)}>
        {#each LETTERS as l (l)}
          <button type="button" data-letter={l} class:current={jumped === l} disabled={!firstAt.has(l)} onclick={() => jump(l)}
            aria-label={`Starting with ${l === '#' ? 'a number or symbol' : l}`}>{l}</button>
        {/each}
        {#if dragging && jumped}<span class="bubble" aria-hidden="true" style:--i={LETTERS.indexOf(jumped)}>{jumped}</span>{/if}
      </nav>
    </div>
  {/if}
  <div class="list">{@render children()}</div>
</div>

<style>
  /* A column beside the list. The bar is sticky in that column, held at the screen's vertical centre while the page scrolls;
     being in the column, it never rides up over what is above or beside the list. --h is one letter's height. */
  .browse { --h: min(1.25rem, 2.6vh); --pad: 0.35rem; display: flex; flex-direction: row-reverse; align-items: stretch; gap: 0.75rem; }
  .rail { flex: none; width: 1.75rem; }
  .list { flex: 1; min-width: 0; }
  .list :global(*) { scroll-margin-top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + var(--bulk-height, 0px) + 1rem); } /* below the sticky top bar and player (LIB-50) */
  .scrubber { position: sticky; top: max(1rem, calc(50vh - (27 * var(--h) + 2 * var(--pad)) / 2)); z-index: 5;
    display: flex; flex-direction: column; padding: var(--pad) 0; touch-action: none; user-select: none;
    background: color-mix(in srgb, var(--panel) 85%, transparent); border: 1px solid var(--border); border-radius: 999px;
    backdrop-filter: blur(6px); box-shadow: 0 2px 10px rgb(0 0 0 / 0.15); }
  .scrubber button { min-height: 0; height: var(--h); width: 100%; padding: 0; border: none; background: none; color: var(--muted);
    font-size: min(0.68rem, 2vh); font-weight: 600; line-height: 1; border-radius: 999px; transition: color var(--ease), transform var(--ease); }
  .scrubber button:not(:disabled) { color: var(--text); }
  .scrubber button:disabled { opacity: 0.3; }
  .scrubber button.current { color: var(--accent); transform: scale(1.25); }
  @media not ((hover: none) and (pointer: coarse)) { .scrubber button:hover:not(:disabled) { color: var(--accent); transform: scale(1.25); } }
  .bubble { position: absolute; right: calc(100% + 0.6rem); top: calc(var(--pad) + (var(--i) + 0.5) * var(--h)); transform: translateY(-50%);
    width: 2.5rem; height: 2.5rem; display: grid; place-items: center; border-radius: 50%; pointer-events: none;
    background: var(--accent); color: var(--accent-text); font-size: 1.2rem; font-weight: 700; box-shadow: 0 2px 10px rgb(0 0 0 / 0.25); }
</style>
