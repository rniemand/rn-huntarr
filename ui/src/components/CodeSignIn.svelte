<script lang="ts">
  import { ApiError, message, post } from '../lib/api';
  import { poller } from '../lib/poll';

  // AUTH-12: this device shows a code, and somebody signed in on their phone lets it in.
  let { keep = false, onin, oncancel }: { keep?: boolean; onin: () => void; oncancel: () => void } = $props();
  let shown = $state<{ code: string; key: string; qr_code: string | null } | null>(null);
  let error = $state('');
  async function start() {
    [shown, error] = [null, ''];
    try {
      shown = await post('/api/auth/tv', { origin: location.origin });
    } catch (e) {
      error = message(e);
    }
  }
  void start();
  $effect(() => {
    if (!shown) return;
    const { key } = shown;
    return poller(async () => {
      try {
        if (await post<{ username: string } | undefined>(`/api/auth/tv/enter${keep ? '?keep=true' : ''}`, { key })) onin();
      } catch (e) {
        if (e instanceof ApiError && e.status === 404) [shown, error] = [null, 'This code ran out.'];
      }
    }, 3000).start();
  });
</script>

{#if shown}
  <p>On your phone, where you are signed in, {shown.qr_code ? 'scan this, or open' : 'open'} <strong>{location.host}/tv</strong> and enter:</p>
  <p class="code">{shown.code}</p>
  {#if shown.qr_code}<img src={shown.qr_code} alt="QR code of that page, with the code" />{/if}
  <p class="muted small" role="status"><span class="spinner"></span> Waiting for your phone. The code works for 10 minutes.</p>
{:else if error}
  <p class="error" role="alert">{error}</p>
  <button type="button" class="primary" onclick={start}>Get a new code</button>
{:else}
  <p role="status"><span class="spinner"></span> Loading…</p>
{/if}
<button type="button" class="link" onclick={oncancel}>Sign in with a password</button>

<style>
  .code { margin: 0; font-size: 2.2rem; font-weight: 700; letter-spacing: 0.08em; font-variant-numeric: tabular-nums; text-align: center; white-space: nowrap; }
  img { display: block; width: 13rem; max-width: 100%; margin: 0 auto; border-radius: var(--radius-sm); image-rendering: pixelated; }
</style>
