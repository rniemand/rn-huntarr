<script lang="ts">
  import { pageKey } from '../lib/router.svelte';
  import LibraryHead from './LibraryHead.svelte';

  // UI-33: a page that couldn't load says why, with a button that loads it again. A detail page (UI-60) gives its title and
  // breadcrumbs, as its own head never loaded. `retry` (UI-66) loads only the part that failed; without it the whole page is built again.
  let { text, title = '', crumbs = [], small = false, retry = () => { pageKey.n++; } }:
    { text: string; title?: string; crumbs?: [string, string][]; small?: boolean; retry?: () => unknown } = $props();
  let busy = $state(false);
  async function again() {
    if (busy) return; // not disabled, which would lose the keyboard focus
    busy = true;
    try { await retry(); } finally { busy = false; }
  }
</script>

{#if title}<LibraryHead {title} {crumbs} />{/if}
<p class="error" class:small role="alert">{text} <button type="button" class="small" aria-disabled={busy} onclick={again}>{busy ? 'Trying…' : 'Try again'}</button></p>
