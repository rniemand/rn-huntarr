<script lang="ts">
  import type { Snippet } from 'svelte';
  import * as icons from '../../lib/icons';
  import { tip } from '../../lib/tooltip';

  // MEDIA-73: a title's lesser actions behind one button, by name. They are the page's own buttons, so they stay built while the menu is
  // closed: what one opens (a dialog) has to outlive the menu.
  let { title, children }: { title: string; children: Snippet } = $props();
  const id = $props.id();
  let button = $state<HTMLButtonElement>();
  let menu = $state<HTMLDivElement>();
  let open = $state(false);

  const items = () => [...menu!.querySelectorAll<HTMLElement>(':scope > .icon-btn:not(:disabled)')];
  function toggled(e: ToggleEvent) {
    open = e.newState === 'open';
    if (!open || !menu || !button) return;
    const [at, box] = [button.getBoundingClientRect(), menu.getBoundingClientRect()];
    menu.style.left = `${Math.max(8, Math.min(at.left, innerWidth - box.width - 8))}px`;
    menu.style.top = `${at.bottom + 4 + box.height <= innerHeight - 8 ? at.bottom + 4 : Math.max(8, at.top - 4 - box.height)}px`;
    items()[0]?.focus({ preventScroll: true });
  }
  /** After the item did its own: the focus is back on the button before a dialog opens, which returns it there. */
  function picked(e: MouseEvent) {
    if (open && e.target instanceof Element && e.target.closest('.icon-btn')) menu!.hidePopover();
  }
  function onkey(e: KeyboardEvent) {
    if (!open || (e.key !== 'ArrowDown' && e.key !== 'ArrowUp')) return;
    e.preventDefault();
    const all = items();
    const now = all.indexOf(document.activeElement as HTMLElement);
    all[(now + (e.key === 'ArrowDown' ? 1 : all.length - 1)) % all.length]?.focus();
  }
</script>

<svelte:window onscroll={() => open && menu?.hidePopover()} onresize={() => open && menu?.hidePopover()} />

<button type="button" class="icon-btn labelled" popovertarget={id} bind:this={button} aria-label={`More for ${title}`} use:tip={`More for ${title}`}>
  <span class="icon" aria-hidden="true" style:mask-image={`url("${icons.more}")`}></span><span class="icon-text" aria-hidden="true">More</span>
</button>
<!-- svelte-ignore a11y_click_events_have_key_events, a11y_no_noninteractive_element_interactions : the buttons in it are what is clicked -->
<div class="menu" {id} popover="auto" role="group" aria-label={`More for ${title}`} bind:this={menu} ontoggle={toggled} onclick={picked} onkeydown={onkey}>
  {@render children()}
</div>

<style>
  .menu:not(:popover-open) { display: contents; } /* not none, which would take an open dialog along */
  .menu:not(:popover-open) > :global(.icon-btn) { display: none; }
  .menu:popover-open { position: fixed; inset: auto; margin: 0; display: grid; min-width: 13rem; max-width: calc(100vw - 1rem); max-height: calc(100dvh - 1rem); overflow-y: auto; padding: 0.3rem;
    border: 1px solid var(--border); border-radius: var(--radius-sm); background: #1b2129; color: var(--text); box-shadow: 0 10px 28px rgb(0 0 0 / 0.5); }
  .menu:popover-open > :global(.icon-btn.labelled) { width: 100%; justify-content: start; border-color: transparent; background: transparent; }
  .menu:popover-open > :global(.icon-btn.labelled:is(:hover, :focus-visible):not(:disabled)) { background: var(--hover); }
</style>
