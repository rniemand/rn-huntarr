<script lang="ts">
  import type { Snippet } from 'svelte';
  import IconButton from './IconButton.svelte';
  import * as icons from '../lib/icons';
  import Count from './Count.svelte';

  // ENC-12: every table's pager: first / previous / page n of m / next / last, then anything the table adds (children).
  // Client-paged tables bind page; server-paged ones pass onpage to load the page asked for, and disabled while loading.
  let { page = $bindable(), pages, onpage, disabled = false, children }:
    { page: number; pages: number; onpage?: (page: number) => void; disabled?: boolean; children?: Snippet } = $props();
  const current = $derived(Math.max(1, Math.min(page, pages))); // the list may have shrunk under the saved page
  const to = (p: number) => (onpage ? onpage(p) : (page = p));
</script>

<div class="pager small">
  <IconButton icon={icons.first} label="First page" onclick={() => to(1)} disabled={disabled || current <= 1} />
  <IconButton icon={icons.previous} label="Previous page" onclick={() => to(current - 1)} disabled={disabled || current <= 1} />
  <span class="muted" aria-live="polite">Page <Count n={current} /> of <Count n={pages} /></span><!-- UI-35: announced as it changes -->
  <IconButton icon={icons.next} label="Next page" onclick={() => to(current + 1)} disabled={disabled || current >= pages} />
  <IconButton icon={icons.last} label="Last page" onclick={() => to(pages)} disabled={disabled || current >= pages} />
  {@render children?.()}
</div>

<style>
  .pager { display: flex; flex-wrap: wrap; align-items: center; gap: 0.6rem; margin-top: 0.6rem; }
  .pager :global(.spacer) { flex: 1; }
</style>
