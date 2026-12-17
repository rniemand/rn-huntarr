<script lang="ts">
  import type { Snippet } from 'svelte';

  // LIB-41: an A–Z bar beside a list (# for anything else; accents ignored): click or drag along it to jump to the first item
  // with that letter. `names` are the items' names in the shown order; `items` is the element whose children are the items.
  let { names, items, label, children }: { names: string[]; items: HTMLElement | undefined; label: string; children: Snippet } = $props();

  const LETTERS = ['#', ...'ABCDEFGHIJKLMNOPQRSTUVWXYZ'];
  const letterOf = (name: string) => {
    const c = name.normalize('NFD').charAt(0).toUpperCase();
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
  let jumped = '';
  function jump(letter: string) {
    const i = firstAt.get(letter);
    if (i === undefined || !items) return;
    jumped = letter;
    items.children[i]?.scrollIntoView({ block: 'start' });
  }
  function drag(e: PointerEvent) {
    if (e.type === 'pointerdown') (e.currentTarget as HTMLElement).setPointerCapture(e.pointerId);
    else if (!(e.buttons & 1)) return;
    const el = document.elementFromPoint(e.clientX, e.clientY)?.closest<HTMLElement>('[data-letter]');
    if (el && el.dataset.letter !== jumped) jump(el.dataset.letter!);
  }
</script>

<div class="browse">
  {#if names.length}
    <div class="rail">
      <nav class="scrubber" aria-label={label} onpointerdown={drag} onpointermove={drag}>
        {#each LETTERS as l (l)}
          <button type="button" data-letter={l} disabled={!firstAt.has(l)} onclick={() => jump(l)} aria-label={`Starting with ${l === '#' ? 'a number or symbol' : l}`}>{l}</button>
        {/each}
      </nav>
    </div>
  {/if}
  <div class="list">{@render children()}</div>
</div>

<style>
  /* A column beside the list (the rail keeps its room); the bar is fixed at the screen's vertical centre, in the rail's column
     (left and right are auto), so it stays put while the page scrolls. */
  .browse { display: flex; flex-direction: row-reverse; align-items: flex-start; gap: 0.5rem; }
  .rail { flex: none; width: 1.5rem; }
  .list { flex: 1; min-width: 0; }
  .list :global(*) { scroll-margin-top: 1rem; }
  .scrubber { position: fixed; top: 50%; transform: translateY(-50%); z-index: 5; display: flex; flex-direction: column; touch-action: none; user-select: none; }
  @media (max-width: 768px) { .list :global(*) { scroll-margin-top: 4.5rem; } } /* below the sticky top bar */
  .scrubber button { min-height: 0; height: min(1.35rem, 2.6vh); width: 1.5rem; padding: 0; border: none; background: none; color: var(--accent);
    font-size: min(0.7rem, 2.1vh); font-weight: 600; line-height: 1; }
  .scrubber button:disabled { color: var(--muted); opacity: 0.4; }
  @media not ((hover: none) and (pointer: coarse)) { .scrubber button:hover:not(:disabled) { color: var(--text); } }
</style>
