<script lang="ts">
  import { put, message } from '../lib/api';

  // LIB-08: a checkbox that sets the item's monitored flag in the *arr straight away. With `label` it is a bare checkbox
  // (for table rows) named by that label.
  let { monitored = $bindable(), url, label }: { monitored: boolean; url: string; label?: string } = $props();
  let busy = $state(false);
  let error = $state('');

  async function change(e: Event) {
    const input = e.currentTarget as HTMLInputElement;
    const value = input.checked;
    busy = true;
    error = '';
    try {
      await put(url, { monitored: value });
      monitored = value;
    } catch (err) {
      input.checked = monitored;
      error = message(err);
    } finally {
      busy = false;
    }
  }
</script>

{#if label}
  <input type="checkbox" aria-label={label} title={label} checked={monitored} disabled={busy} onchange={change} />
{:else}
  <label class="check monitor"><input type="checkbox" checked={monitored} disabled={busy} onchange={change} /> Monitored</label>
{/if}
{#if error}<span class="error small" role="alert">{error}</span>{/if}

<style>
  .monitor { display: inline-flex; gap: 0.35rem; font-size: 0.85rem; }
</style>
