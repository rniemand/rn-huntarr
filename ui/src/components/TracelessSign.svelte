<script lang="ts">
  import * as icons from '../lib/icons';
  import { setTraceless, traceless, tracelessUntil } from '../lib/traceless.svelte';

  // WATCH-67: on every page while it's on, so nobody forgets it
</script>

{#if traceless()}
  <p role="status"><span class="icon" aria-hidden="true" style:mask-image={`url("${icons.traceless}")`}></span>
    <span>Without a trace until {tracelessUntil()}: what plays here isn't kept.</span> <button type="button" class="small" onclick={() => setTraceless(false)}>Turn off</button></p>
{/if}

<style>
  p { display: flex; flex-wrap: wrap; align-items: center; justify-content: center; gap: 0.35rem 0.75rem; margin: 0 0 1rem; padding: 0.4rem 1rem; border: 1px solid var(--border); border-radius: var(--radius-sm); background: var(--panel-2); }
</style>
