<script lang="ts">
  import { put, message } from '../lib/api';
  import { tip } from '../lib/tooltip';
  import * as icons from '../lib/icons';

  // LIB-08: sets the item's monitored flag in the *arr straight away: a labelled checkbox, or with `item` (for table rows)
  // a plain bookmark icon, filled while monitored, whose tooltip names the item and what a click does.
  let { monitored = $bindable(), url, item }: { monitored: boolean; url: string; item?: string } = $props();
  let busy = $state(false);
  let error = $state('');

  async function set(value: boolean) {
    busy = true;
    error = '';
    try {
      await put(url, { monitored: value });
      monitored = value;
    } catch (err) {
      error = message(err);
    } finally {
      busy = false;
    }
  }
  const tipText = $derived(`${item} is ${monitored ? 'monitored; click to unmonitor' : 'unmonitored; click to monitor'}`);
</script>

{#if item}
  <button type="button" class="icon-btn plain" aria-pressed={monitored} aria-label={`Monitor ${item}`} disabled={busy}
    onclick={() => set(!monitored)} use:tip={tipText}>
    <span class="icon" aria-hidden="true" style:mask-image={`url("${monitored ? icons.monitored : icons.unmonitored}")`}></span>
  </button>
{:else}
  <label class="check monitor">
    <input type="checkbox" checked={monitored} disabled={busy}
      onchange={(e) => { const input = e.currentTarget; set(input.checked).then(() => (input.checked = monitored)); }} /> Monitored
  </label>
{/if}
{#if error}<span class="error small" role="alert">{error}</span>{/if}

<style>
  .monitor { display: inline-flex; gap: 0.35rem; font-size: 0.85rem; }
</style>
