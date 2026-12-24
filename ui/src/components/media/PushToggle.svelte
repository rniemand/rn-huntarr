<script lang="ts">
  import { message } from '../../lib/api';
  import { pushOff, pushOn, pushState, pushTest, type PushState } from '../../lib/push';
  import { toast } from '../../lib/toast.svelte';

  // REQ-11: messages about this user's requests on this device, also while RnHuntarr is closed.
  let now = $state<PushState | null>(null);
  let busy = $state(false);
  const failed = (e: unknown) => toast(message(e), false);
  $effect(() => void pushState().then((s) => (now = s)).catch(() => {})); // without it the page is as before

  async function run(what: () => Promise<unknown>) {
    busy = true;
    await what().catch(failed);
    busy = false;
  }
  const turn = (on: boolean) => run(async () => {
    if (on) now = await pushOn();
    else { await pushOff(); now = 'off'; }
  });
  const why: Partial<Record<PushState, string>> = {
    blocked: 'This browser blocks messages from RnHuntarr. Allow them in its settings for this site.',
    https: 'To get a message on this device when a request is ready, open RnHuntarr at an https address.',
    'home-screen': 'To get a message when a request is ready, add RnHuntarr to your Home Screen (Share → Add to Home Screen) and open it from there.',
  };
</script>

{#if now === 'on' || now === 'off'}
  <div class="push">
    <label class="check"><input type="checkbox" checked={now === 'on'} disabled={busy} onchange={(e) => { const box = e.currentTarget; void turn(box.checked).then(() => (box.checked = now === 'on')); }} /> Send a message to this device when a request is ready or declined</label>
    {#if now === 'on'}<button type="button" disabled={busy} onclick={() => run(async () => { await pushTest(); toast('Sent. It should show within a few seconds.'); })}>Send a test</button>{/if}
  </div>
{:else if now && why[now]}
  <p class="muted small">{why[now]}</p>
{/if}

<style>
  .push { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; margin-bottom: 0.75rem; }
</style>
