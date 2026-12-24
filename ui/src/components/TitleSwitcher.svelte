<script lang="ts" module>
  export interface Choice { id: number; title: string; year?: number; image: string | null; href: string }
</script>

<script lang="ts">
  import { tick } from 'svelte';
  import { message } from '../lib/api';
  import { findTitles } from '../lib/library';
  import { navigate } from '../lib/router.svelte';
  import * as icons from '../lib/icons';
  import LoadError from './LoadError.svelte';

  // LIB-64: the last breadcrumb as a button that opens a list of the library's titles, to go straight to another one: type to
  // narrow it, arrows and Enter or a click to pick. The list is asked for when it's first opened.
  let { title, current, choices, load, noun }: {
    title: string; current: number; choices: Choice[] | null; load: () => Promise<void>; noun: string;
  } = $props();

  const one = $derived(`${/^[aeiou]/.test(noun) ? 'an' : 'a'} ${noun}`);

  const uid = $props.id();
  let open = $state(false);
  let query = $state('');
  let at = $state(0);
  let error = $state('');
  let wrap: HTMLElement;
  let button: HTMLButtonElement;
  let input = $state<HTMLInputElement>();
  let list = $state<HTMLUListElement>();
  const found = $derived(choices ? findTitles(choices, query) : []);

  const reveal = (block: ScrollLogicalPosition) => tick().then(() => list?.children[at]?.scrollIntoView({ block }));
  /** Starts at the title that's open, so its neighbours are at hand. */
  function toCurrent() {
    at = Math.max(0, found.findIndex((c) => c.id === current));
    reveal('center');
  }

  async function show() {
    open = true;
    query = '';
    error = '';
    await tick();
    input?.focus();
    if (choices) return toCurrent();
    try {
      await load();
      if (!query) toCurrent();
    } catch (e) {
      error = message(e);
    }
  }
  function close(refocus = false) {
    open = false;
    if (refocus) button.focus();
  }
  function go(c: Choice) {
    close(c.id === current);
    if (c.id !== current) navigate(c.href);
  }
  function onkey(e: KeyboardEvent) {
    if (e.key === 'Escape') { e.preventDefault(); close(true); }
    else if (e.key === 'Enter') { e.preventDefault(); if (found[at]) go(found[at]); }
    else if ((e.key === 'ArrowDown' || e.key === 'ArrowUp') && found.length) {
      e.preventDefault();
      at = (at + (e.key === 'ArrowDown' ? 1 : found.length - 1)) % found.length;
      reveal('nearest');
    }
  }
  const outside = (e: Event) => open && !(e.target instanceof Node && wrap.contains(e.target)) && close();
</script>

<svelte:window onpointerdown={outside} />

<span class="switcher" bind:this={wrap} onfocusout={(e) => open && e.relatedTarget instanceof Node && !wrap.contains(e.relatedTarget) && close()}>
  <button type="button" class="now" bind:this={button} aria-current="page" aria-haspopup="listbox" aria-expanded={open}
    aria-label={`${title}: switch to another ${noun}`} title={`Switch to another ${noun}`} onclick={() => (open ? close() : show())}>
    <span class="text">{title}</span><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.moveDown}")`}></span>
  </button>
  {#if open}
    <div class="pop">
      <input type="search" bind:this={input} bind:value={query} oninput={() => { at = 0; reveal('nearest'); }} onkeydown={onkey} placeholder={`Find ${one}…`} autocomplete="off"
        role="combobox" aria-label={`Find ${one}`} aria-expanded="true" aria-autocomplete="list" aria-controls={`${uid}-list`}
        aria-activedescendant={found.length ? `${uid}-${at}` : undefined} />
      {#if error}<LoadError small text={error} retry={show} />
      {:else if !choices}<p class="muted small" role="status">Loading…</p>
      {:else if !found.length}<p class="muted small" role="status">No {noun} matches.</p>{/if}
      <ul id={`${uid}-list`} bind:this={list} role="listbox" aria-label={`${noun}s`}>
        {#each found as c, i (c.id)}
          <li id={`${uid}-${i}`} role="option" aria-selected={i === at} class:at={i === at} onpointermove={() => (at = i)}>
            <a href={c.href} tabindex="-1" onclick={(e) => { if (e.metaKey || e.ctrlKey || e.shiftKey) return; e.preventDefault(); go(c); }}>
              <span class="thumb">{#if c.image}<img src={c.image} alt="" loading="lazy" onerror={(e) => (e.currentTarget as HTMLElement).remove()} />{/if}</span>
              <span class="name">{c.title}</span>
              {#if c.id === current}<span class="muted">Open now</span>{:else if c.year}<span class="muted">{c.year}</span>{/if}
            </a>
          </li>
        {/each}
      </ul>
    </div>
  {/if}
</span>

<style>
  .switcher { position: relative; }
  .now { display: inline-flex; align-items: center; gap: 0.35rem; max-width: 100%; min-height: 0; padding: 0.15rem 0.4rem; margin: -0.15rem 0 -0.15rem -0.4rem; vertical-align: baseline;
    background: none; border: 1px solid transparent; border-radius: var(--radius-sm); color: var(--text); font: inherit; text-align: left; }
  .now[aria-expanded='true'] { background: var(--panel-2); border-color: var(--border); }
  @media not ((hover: none) and (pointer: coarse)) { .now:hover { background: var(--panel-2); border-color: var(--border); } }
  .now .icon { width: 0.7rem; height: 0.7rem; flex: none; }
  .text { overflow-wrap: anywhere; }
  .pop { position: absolute; z-index: 20; top: calc(100% + 0.4rem); left: 0; width: 22rem; padding: 0.5rem; background: var(--panel); border: 1px solid var(--border);
    border-radius: var(--radius); box-shadow: 0 12px 32px rgb(0 0 0 / 0.45); }
  .pop input { width: 100%; }
  .pop p { margin: 0.6rem 0.4rem 0.2rem; }
  ul { list-style: none; margin: 0.4rem 0 0; padding: 0; max-height: min(24rem, 55vh); overflow-y: auto; overscroll-behavior: contain; }
  li { border-radius: var(--radius-sm); content-visibility: auto; contain-intrinsic-height: 3rem; }
  li.at { background: var(--hover); }
  li a { display: flex; align-items: center; gap: 0.6rem; min-height: 3rem; padding: 0.25rem 0.5rem; color: var(--text); text-decoration: none; }
  .thumb { flex: none; width: 1.7rem; aspect-ratio: 2 / 3; border-radius: 3px; overflow: hidden; background: var(--panel-2); }
  .thumb img { width: 100%; height: 100%; object-fit: cover; display: block; }
  .name { flex: 1; min-width: 0; overflow-wrap: anywhere; }
  @media (max-width: 600px) { /* as wide as the page: the crumb starts too far right */
    .switcher { position: static; }
    .pop { left: 0; right: 0; width: auto; top: 100%; }
    .now { min-height: 44px; }
  }
</style>
