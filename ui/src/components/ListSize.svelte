<script lang="ts">
  import { formatCount } from '../lib/count';
  import { listSize, listSizes, setListSize } from '../lib/listSize.svelte';

  // UI-68: in the pager of a list longer than the smallest page. onchange: back to page 1.
  let { total, onchange }: { total: number; onchange: () => void } = $props();
</script>

{#if total > listSizes[0]}
  <label class="inline small">Per page
    <select value={listSize.n} onchange={(e) => { setListSize(Number(e.currentTarget.value)); onchange(); }}>
      {#each listSizes as n (n)}<option value={n}>{formatCount(n)}</option>{/each}
    </select>
  </label>
{/if}
