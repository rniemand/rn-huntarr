<script lang="ts">
  import { connection, databaseDown, lostMessage } from '../lib/connection.svelte';
  import { poller } from '../lib/poll';
  import { toast } from '../lib/toast.svelte';

  // UI-38: one banner while RnHuntarr can't be reached, in place of an error on every card; it checks every 5 seconds.
  $effect(() => {
    if (!connection.lost) return;
    const timer = setInterval(async () => {
      try {
        const res = await fetch('/api/auth/mode', { credentials: 'same-origin' });
        connection.database = databaseDown(res);
        if (res.ok && connection.lost) {
          connection.lost = false;
          toast('RnHuntarr is back.');
        }
      } catch {
        connection.database = false; // still down
      }
    }, 5000);
    return () => {
      clearInterval(timer);
      void builds.run(); // back, whichever request noticed it
    };
  });

  // UI-70: the server now has another build of the UI than this tab runs. Its page names its script, which is named after what's in it.
  let updated = $state(false);
  let later = $state(false);
  const script = document.querySelector('script[type="module"][src]')?.getAttribute('src');
  const builds = poller(async () => {
    const page = await fetch('/', { cache: 'no-store', credentials: 'same-origin' });
    const now = page.ok && (await page.text()).match(/<script type="module"[^>]* src="([^"]+)"/)?.[1];
    if (now) updated = now !== script;
  }, 5 * 60_000);
  $effect(() => {
    if (script && !later) return builds.start();
  });
</script>

{#if connection.lost}
  <p class="lost" role="alert">{lostMessage(connection.database)} Checking again every few seconds…
    <button type="button" class="small" onclick={() => location.reload()}>Reload</button></p>
{:else if updated && !later}
  <p class="lost updated" role="status">RnHuntarr was updated. This page still runs the old version.
    <button type="button" class="small primary" onclick={() => location.reload()}>Reload</button>
    <button type="button" class="small" onclick={() => (later = true)}>Later</button></p>
{/if}

<style>
  .lost { position: sticky; top: 0; z-index: 3; display: flex; flex-wrap: wrap; align-items: center; justify-content: center; gap: 0.75rem;
    margin: 0 0 1rem; padding: 0.5rem 1rem; border-radius: var(--radius-sm); color: var(--text);
    background: color-mix(in srgb, var(--error) 22%, var(--panel)); border: 1px solid var(--error); }
  .updated { background: color-mix(in srgb, var(--accent) 22%, var(--panel)); border-color: var(--accent); }
</style>
