<script lang="ts">
  import { pageKey } from '../lib/router.svelte';
  import LibraryHead from './LibraryHead.svelte';

  // UI-33: a page that couldn't load says why, with a button that loads it again. A detail page (UI-60) gives its title and
  // breadcrumbs, as its own head never loaded.
  let { text, title = '', crumbs = [] }: { text: string; title?: string; crumbs?: [string, string][] } = $props();
</script>

{#if title}<LibraryHead {title} {crumbs} />{/if}
<p class="error" role="alert">{text} <button type="button" class="small" onclick={() => pageKey.n++}>Try again</button></p>
