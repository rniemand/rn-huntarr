<script lang="ts">
  import Pager from './Pager.svelte';
  import { pageSizes, type Paged } from '../lib/paged.svelte';
  import { formatCount } from '../lib/count';

  // QUEUE-17: the pager under a My Songs list, once it is longer than the smallest page.
  let { paged }: { paged: Paged<any> } = $props();
</script>

{#if paged.total > pageSizes[0]}
  <Pager bind:page={paged.page} pages={paged.pages}>
    <span class="spacer"></span>
    <label class="inline small">Per page
      <select value={paged.size} onchange={(e) => paged.resize(Number(e.currentTarget.value))}>
        {#each pageSizes as n (n)}<option value={n}>{formatCount(n)}</option>{/each}
      </select>
    </label>
  </Pager>
{/if}
