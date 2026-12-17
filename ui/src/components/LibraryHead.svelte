<script lang="ts">
  import type { Snippet } from 'svelte';
  import IconButton from './IconButton.svelte';
  import * as icons from '../lib/icons';

  // LIB-07: the top of a library detail page: breadcrumbs, then the cover beside the title and whatever the page adds.
  // LIB-09: link is [app title, the item's page in the *arr], shown as an open button beside the title.
  let {
    crumbs,
    title,
    src = null,
    square = false,
    link = null,
    reload = null,
    prev = null,
    next = null,
    children,
  }: {
    crumbs: [string, string][]; title: string; src?: string | null; square?: boolean; link?: [string, string | null | undefined] | null;
    /** CACHE-09: reload the page from the *arr (named by link[0]), skipping the cache. */
    reload?: { run: () => void; busy: boolean } | null;
    /** LIB-36: the next item in the library's gallery, e.g. the next artist. */
    next?: { href: string; label: string } | null;
    /** LIB-42: the previous item, e.g. the previous movie. */
    prev?: { href: string; label: string } | null;
    children?: Snippet;
  } = $props();

  let failed = $state(false);
</script>

<div class="top">
  <nav class="crumbs small" aria-label="Breadcrumbs">
    {#each crumbs as [label, href] (href)}<a {href}>{label}</a><span class="sep muted" aria-hidden="true">›</span>{/each}
    <span aria-current="page">{title}</span>
  </nav>
  <div class="tools">
    {#if reload}<IconButton icon={icons.refresh} label={`Reload from ${link?.[0] ?? 'the app'}`} busy={reload.busy} onclick={reload.run} />{/if}
    <!-- LIB-25: the instance's calendar from every library page; crumbs[0] is the library gallery -->
    <IconButton icon={icons.calendar} label="Calendar" href={`${crumbs[0][1]}/calendar`} sameTab />
    {#if prev}<IconButton icon={icons.previous} text="Prev" label={prev.label} href={prev.href} sameTab />{/if}
    {#if next}<IconButton icon={icons.next} text="Next" label={next.label} href={next.href} sameTab />{/if}
  </div>
</div>
<div class="detail">
  {#if src && !failed}
    <img class="art" class:square {src} alt="" onerror={() => (failed = true)} />
  {/if}
  <div class="info">
    <div class="title">
      <h1>{title}</h1>
      {#if link?.[1]}<IconButton icon={icons.open} label={`Open in ${link[0]}`} href={link[1]} />{/if}
    </div>
    {@render children?.()}
  </div>
</div>

<style>
  .top { display: flex; align-items: center; justify-content: space-between; gap: 1rem; margin-bottom: 0.75rem; }
  .sep { margin: 0 0.4rem; }
  .tools { display: flex; gap: 0.5rem; }
  .detail { display: flex; gap: 1.5rem; align-items: flex-start; margin-bottom: 1.5rem; }
  .art { width: 180px; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); border: 1px solid var(--border); flex: none; }
  .art.square { aspect-ratio: 1; }
  .info { min-width: 0; flex: 1; }
  .title { display: flex; align-items: center; gap: 0.75rem; margin-bottom: 0.5rem; }
  .title h1 { margin: 0; min-width: 0; overflow-wrap: anywhere; } /* a long title wraps instead of squashing the buttons (MOB-23) */
  @media (max-width: 600px) { .art { width: 110px; } }
</style>
