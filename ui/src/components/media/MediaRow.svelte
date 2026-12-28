<script lang="ts" generics="T">
  import type { Snippet } from 'svelte';
  import * as icons from '../../lib/icons';
  import IconButton from '../IconButton.svelte';

  // MEDIA-08: a row of cards that scrolls sideways; with a mouse, by the arrows too. Empty: not there.
  let { title, href, list, key, wide = false, card, actions }: { title: string; href?: string; list: T[]; key: (x: T) => string; wide?: boolean; card: Snippet<[T]>; actions?: Snippet } = $props();

  let strip = $state<HTMLElement>();
  let start = $state(true);
  let end = $state(true);
  function edges() {
    if (!strip) return;
    start = strip.scrollLeft < 2;
    end = strip.scrollLeft + strip.clientWidth > strip.scrollWidth - 2;
  }
  // At the start it stays there: when a card comes in front, the browser would keep the old first one in place.
  let atStart = true;
  $effect.pre(() => {
    void list;
    atStart = !strip || strip.scrollLeft < 2;
  });
  $effect(() => {
    void list;
    if (!strip) return;
    const watch = new ResizeObserver(edges);
    watch.observe(strip);
    if (atStart) strip.scrollLeft = 0;
    edges();
    return () => watch.disconnect();
  });
  const move = (by: 1 | -1) => strip?.scrollBy({ left: by * strip.clientWidth * 0.9, behavior: matchMedia('(prefers-reduced-motion: reduce)').matches ? 'instant' : 'smooth' });
</script>

{#if list.length}
  <section aria-label={title}>
    <div class="head">
      <h2>{#if href}<a {href}>{title}<span class="more" aria-hidden="true" style:mask-image={`url("${icons.next}")`}></span></a>{:else}{title}{/if}</h2>
      {@render actions?.()}
      {#if !start || !end}
        <!-- for the mouse: the cards themselves are links, and moving the focus scrolls the row -->
        <div class="arrows">
          <IconButton icon={icons.previous} label={`${title}: back`} disabled={start} onclick={() => move(-1)} />
          <IconButton icon={icons.next} label={`${title}: more`} disabled={end} onclick={() => move(1)} />
        </div>
      {/if}
    </div>
    <ul class:wide bind:this={strip} onscroll={edges}>
      {#each list as x (key(x))}<li>{@render card(x)}</li>{/each}
    </ul>
  </section>
{/if}

<style>
  section { margin-bottom: 1.75rem; }
  .head { display: flex; align-items: center; justify-content: space-between; gap: 1rem; min-height: 2.25rem; margin-bottom: 0.4rem; }
  h2 { margin: 0; font-size: 1.2rem; }
  h2 a { display: inline-flex; align-items: center; gap: 0.35rem; color: inherit; text-decoration: none; }
  .more { width: 0.9rem; height: 0.9rem; background: var(--muted); mask-size: contain; mask-repeat: no-repeat; mask-position: center; }
  @media not ((hover: none) and (pointer: coarse)) { h2 a:hover { color: var(--accent); } }
  .arrows { display: flex; gap: 0.4rem; }
  @media (hover: none) and (pointer: coarse) { .arrows { display: none; } }
  /* the padding keeps a card's outline and lift inside the scrolling box */
  ul { display: flex; gap: 1rem; margin: 0 -1.5rem; padding: 4px 1.5rem; list-style: none; overflow-x: auto; overscroll-behavior-x: contain; scroll-snap-type: x proximity;
    scroll-padding-inline: 1.5rem; scrollbar-width: none; }
  li { flex: none; width: 10rem; scroll-snap-align: start; }
  .wide li { width: 18rem; }
  @media (max-width: 768px) {
    h2 a { min-height: 44px; }
    ul { gap: 0.75rem; margin-inline: -1rem; padding-inline: 1rem; scroll-padding-inline: 1rem; }
    li { width: 36vw; max-width: 10rem; }
    .wide li { width: 70vw; max-width: 18rem; }
  }
</style>
