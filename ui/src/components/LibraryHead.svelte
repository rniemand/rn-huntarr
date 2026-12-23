<script lang="ts">
  import type { Snippet } from 'svelte';
  import IconButton from './IconButton.svelte';
  import * as icons from '../lib/icons';

  // LIB-07: the top of a library detail page: breadcrumbs, then the cover beside the title and whatever the page adds.
  // LIB-09: link is [app title, the item's page in the *arr], shown as an open button beside the title. A page without it isn't a library's (USERS-27).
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
    actions,
    current,
  }: {
    crumbs: [string, string][]; title: string; src?: string | null; square?: boolean; link?: [string, string | null | undefined] | null;
    /** CACHE-09: reload the page from the *arr (named by link[0]), skipping the cache. */
    reload?: { run: () => void; busy: boolean } | null;
    /** LIB-36: the next item in the library's gallery, e.g. the next artist. */
    next?: { href: string; label: string } | null;
    /** LIB-42: the previous item, e.g. the previous movie. */
    prev?: { href: string; label: string } | null;
    children?: Snippet;
    /** UI-56: the page's actions, as a bar of labelled buttons under the details; the head is then a card and Open joins the bar. */
    actions?: Snippet;
    /** LIB-64: in place of the title as the last breadcrumb. */
    current?: Snippet;
  } = $props();

  let failed = $state(false);
</script>

<div class="top">
  <nav class="crumbs small" aria-label="Breadcrumbs">
    {#each crumbs as [label, href] (href)}<a {href}>{label}</a><span class="sep muted" aria-hidden="true">›</span>{/each}
    {#if current}{@render current()}{:else}<span aria-current="page">{title}</span>{/if}
  </nav>
  <div class="tools">
    {#if reload}<IconButton icon={icons.refresh} label={`Reload from ${link?.[0] ?? 'Lidarr'}`} busy={reload.busy} onclick={reload.run} />{/if}
    <!-- LIB-25: the instance's calendar from every library page; crumbs[0] is the library gallery. Not on My Media's music pages, which have no link. -->
    {#if link}<IconButton icon={icons.calendar} label="Calendar" href={`${crumbs[0][1]}/calendar`} sameTab />{/if}
    {#if prev}<IconButton icon={icons.previous} text="Prev" label={prev.label} href={prev.href} sameTab />{/if}
    {#if next}<IconButton icon={icons.next} text="Next" label={next.label} href={next.href} sameTab />{/if}
  </div>
</div>
<div class:card={!!actions} class:head={!!actions}>
<div class="detail">
  {#if src && !failed}
    <img class="art" class:square {src} alt="" onerror={() => (failed = true)} />
  {/if}
  <div class="info">
    <div class="title">
      <h1>{title}</h1>
      {#if link?.[1] && !actions}<IconButton icon={icons.open} label={`Open in ${link[0]}`} href={link[1]} />{/if}
    </div>
    {@render children?.()}
  </div>
</div>
{#if actions}
  <div class="action-bar" role="group" aria-label={`Actions for ${title}`}>
    {@render actions()}
    {#if link?.[1]}<IconButton labelled icon={icons.open} text={`Open in ${link[0]}`} label={`Open in ${link[0]}`} href={link[1]} />{/if}
  </div>
{/if}
</div>

<style>
  .top { position: relative; display: flex; align-items: center; justify-content: space-between; gap: 1rem; margin-bottom: 0.75rem; }
  .sep { margin: 0 0.4rem; }
  .tools { display: flex; gap: 0.5rem; }
  .detail { display: flex; gap: 1.5rem; align-items: flex-start; margin-bottom: 1.5rem; }
  .head { margin-bottom: 1.5rem; }
  .head :global(.summary) { grid-template-columns: repeat(auto-fit, minmax(8rem, max-content)); margin-bottom: 0.75rem; }
  .head :global(.summary dd) { font-size: 1.05rem; overflow-wrap: anywhere; }
  .head .detail { margin-bottom: 0; }
  .art { width: 180px; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); border: 1px solid var(--border); flex: none; }
  .art.square { aspect-ratio: 1; }
  .info { min-width: 0; flex: 1; }
  .title { display: flex; align-items: center; gap: 0.75rem; margin-bottom: 0.5rem; }
  .title h1 { margin: 0; min-width: 0; overflow-wrap: anywhere; } /* a long title wraps instead of squashing the buttons (MOB-23) */
  .head .art { width: 150px; }
  @media (max-width: 600px) {
    .art, .head .art { width: 110px; }
    /* title and facts beside the cover; the tiles and overview get the whole width under it */
    .head .detail:has(.art) { display: grid; grid-template: auto 1fr / 110px minmax(0, 1fr); gap: 0.5rem 1rem; }
    .head .detail:has(.art) .art { grid-row: 1 / span 2; }
    .head .detail:has(.art) .info { display: contents; }
    .head .title, .head :global(.facts) { margin: 0; align-self: start; align-content: start; }
    .head :global(:is(.summary, .overview)) { grid-column: 1 / -1; margin: 0; }
    .head :global(.summary) { grid-template-columns: repeat(auto-fit, minmax(6rem, 1fr)); }
  }
</style>
