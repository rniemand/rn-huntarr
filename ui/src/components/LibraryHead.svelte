<script lang="ts">
  import type { Snippet } from 'svelte';

  // LIB-07: the top of a library detail page: breadcrumbs, then the cover beside the title and whatever the page adds.
  let {
    crumbs,
    title,
    src = null,
    square = false,
    children,
  }: { crumbs: [string, string][]; title: string; src?: string | null; square?: boolean; children?: Snippet } = $props();

  let failed = $state(false);
</script>

<nav class="crumbs small" aria-label="Breadcrumbs">
  {#each crumbs as [label, href] (href)}<a {href}>{label}</a><span class="sep muted" aria-hidden="true">›</span>{/each}
  <span aria-current="page">{title}</span>
</nav>
<div class="detail">
  {#if src && !failed}
    <img class="art" class:square {src} alt="" onerror={() => (failed = true)} />
  {/if}
  <div class="info">
    <h1>{title}</h1>
    {@render children?.()}
  </div>
</div>

<style>
  .crumbs { margin-bottom: 0.75rem; }
  .sep { margin: 0 0.4rem; }
  .detail { display: flex; gap: 1.5rem; align-items: flex-start; margin-bottom: 1.5rem; }
  .art { width: 180px; aspect-ratio: 2 / 3; object-fit: cover; border-radius: var(--radius-sm); border: 1px solid var(--border); flex: none; }
  .art.square { aspect-ratio: 1; }
  .info { min-width: 0; flex: 1; }
  .info h1 { margin-top: 0; }
  @media (max-width: 600px) { .art { width: 110px; } }
</style>
