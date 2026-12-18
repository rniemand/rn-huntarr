<script lang="ts">
  import { connection } from '../lib/connection.svelte';
  import { toast } from '../lib/toast.svelte';

  // UI-38: one banner while RnHuntarr can't be reached, in place of an error on every card; it checks every 5 seconds.
  $effect(() => {
    if (!connection.lost) return;
    const timer = setInterval(async () => {
      try {
        if ((await fetch('/api/auth/mode', { credentials: 'same-origin' })).ok && connection.lost) {
          connection.lost = false;
          toast('RnHuntarr is back.');
        }
      } catch {
        // still down
      }
    }, 5000);
    return () => clearInterval(timer);
  });
</script>

{#if connection.lost}
  <p class="lost" role="alert">Can't reach RnHuntarr. Checking again every few seconds…
    <button type="button" class="small" onclick={() => location.reload()}>Reload</button></p>
{/if}

<style>
  .lost { position: sticky; top: 0; z-index: 3; display: flex; flex-wrap: wrap; align-items: center; justify-content: center; gap: 0.75rem;
    margin: 0 0 1rem; padding: 0.5rem 1rem; border-radius: var(--radius-sm); color: var(--text);
    background: color-mix(in srgb, var(--error) 22%, var(--panel)); border: 1px solid var(--error); }
</style>
