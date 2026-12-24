<script lang="ts">
  import { message } from '../../lib/api';
  import { pushOff, pushOn, pushState, pushTest, type PushState } from '../../lib/push';
  import { session } from '../../lib/session.svelte';
  import PushChoices from './PushChoices.svelte';
  import { toast } from '../../lib/toast.svelte';

  // REQ-11, 13: messages to this account on this device, also while RnHuntarr is closed. choices: say which even while they are off here, as another device may have them on.
  let { choices = false }: { choices?: boolean } = $props();
  const about = session.role === 'admin' ? 'when somebody asks for something or reports a problem, or something you follow has a new episode or album'
    : 'when a request is ready or declined, a problem you reported is solved, or something you follow has a new episode or album';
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
    https: 'To get messages on this device, open RnHuntarr at an https address.',
    'home-screen': 'To get messages on this device, add RnHuntarr to your Home Screen (Share → Add to Home Screen) and open it from there.',
  };
</script>

{#if now === 'on' || now === 'off'}
  <div class="push">
    <label class="check"><input type="checkbox" checked={now === 'on'} disabled={busy} onchange={(e) => { const box = e.currentTarget; void turn(box.checked).then(() => (box.checked = now === 'on')); }} /> Send a message to this device {about}</label>
    {#if now === 'on'}<button type="button" disabled={busy} onclick={() => run(async () => { await pushTest(); toast('Sent. It should show within a few seconds.'); })}>Send a test</button>{/if}
    {#if now === 'on' || choices}<PushChoices />{/if}<!-- NOTIFY-21 -->
  </div>
{:else if now && why[now]}
  <p class="muted small">{why[now]}</p>
  {#if choices}<PushChoices />{/if}
{/if}

<style>
  .push { display: flex; flex-wrap: wrap; align-items: center; gap: 0.5rem 1rem; margin-bottom: 0.75rem; }
</style>
