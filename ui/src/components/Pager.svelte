<script lang="ts">
  import IconButton from './IconButton.svelte';
  import * as icons from '../lib/icons';

  // ENC-12: first / previous / page n of m / next / last, as the wanted lists page theirs.
  let { page = $bindable(), pages }: { page: number; pages: number } = $props();
</script>

<div class="pager small">
  <IconButton icon={icons.first} label="First page" onclick={() => (page = 1)} disabled={page <= 1} />
  <IconButton icon={icons.previous} label="Previous page" onclick={() => (page = page - 1)} disabled={page <= 1} />
  <span class="muted">Page {page} of {pages}</span>
  <IconButton icon={icons.next} label="Next page" onclick={() => (page = page + 1)} disabled={page >= pages} />
  <IconButton icon={icons.last} label="Last page" onclick={() => (page = pages)} disabled={page >= pages} />
</div>

<style>
  .pager { display: flex; align-items: center; gap: 0.6rem; margin-top: 0.6rem; }
</style>
