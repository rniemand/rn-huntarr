<script lang="ts">
  import { pageKey } from '../lib/router.svelte';

  // UI-33: a page that couldn't load says why, with a button that loads it again.
  let { text }: { text: string } = $props();
</script>

<p class="error" role="alert">{text} <button type="button" class="small" onclick={() => pageKey.n++}>Try again</button></p>
