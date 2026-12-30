<script lang="ts">
  import { untrack } from 'svelte';
  import { post, message, ApiError } from '../lib/api';
  import { copyText } from '../lib/toast.svelte';
  import LoadError from './LoadError.svelte';
  import RecoveryCodes from './RecoveryCodes.svelte';

  // AUTH-04: QR code + secret with copy, then a code to switch it on. Used by the User page (in a modal, started at
  // once, with Cancel) and the setup wizard.
  let { ondone, autostart = false, oncancel }: { ondone: () => void; autostart?: boolean; oncancel?: () => void } = $props();

  let setup = $state<{ secret: string; otpauth_uri: string; qr_code: string } | null>(null);
  let code = $state('');
  let codes = $state<string[]>([]); // AUTH-16
  let error = $state('');
  let copied = $state(false);
  let busy = $state(false);

  async function start() {
    busy = true;
    error = '';
    try {
      setup = await post('/api/user/2fa/setup');
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }

  if (untrack(() => autostart)) start(); // read once: the modal recreates this component on each open

  async function copy() {
    if (!setup) return;
    copied = await copyText(setup.secret, 'Key copied.');
    if (!copied) error = "Couldn't copy: the browser refused. Select the key and copy it."; // the setup wizard shows no toasts
    setTimeout(() => (copied = false), 2000);
  }

  async function verify(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    error = '';
    try {
      codes = (await post<{ recovery_codes: string[] }>('/api/user/2fa/verify', { code })).recovery_codes;
    } catch (e) {
      error = e instanceof ApiError ? (e.fields.code?.[0] ?? e.message) : message(e);
      code = '';
    } finally {
      busy = false;
    }
  }
</script>

{#if codes.length}
  <RecoveryCodes {codes} {ondone} />
{:else if !setup && autostart}
  <p class="muted small">{busy ? 'Preparing…' : ''}</p>
{:else if !setup}
  <div class="actions">
    <button type="button" class="primary" disabled={busy} onclick={start}>Set up two-factor sign-in</button>
  </div>
{:else}
  <form class="twofa" onsubmit={verify}>
    <p class="small">Scan this with an authenticator app (Aegis, Google Authenticator, 1Password, …), then enter the 6-digit code it shows.</p>
    <img src={setup.qr_code} alt="QR code for your authenticator app" width="200" height="200" />
    <div class="secret">
      <span class="small muted">Or type this key:</span>
      <code>{setup.secret}</code>
      <button type="button" class="link small" onclick={copy}>{copied ? 'Copied' : 'Copy'}</button>
    </div>
    <label>Code
      <input bind:value={code} inputmode="numeric" autocomplete="one-time-code" pattern="[0-9 ]*" maxlength="7" required />
    </label>
    <div class="actions">
      {#if oncancel}<button type="button" onclick={oncancel}>Cancel</button>{/if}
      <button class="primary" disabled={busy || code.replace(/\s/g, '').length !== 6}>Turn on</button>
    </div>
  </form>
{/if}
{#if error && !setup && autostart}<LoadError small text={error} retry={start} />{:else if error}<p class="error small" role="alert">{error}</p>{/if}

<style>
  .twofa img { background: #fff; padding: 0.5rem; border-radius: 6px; image-rendering: pixelated; }
  .secret { display: flex; flex-wrap: wrap; align-items: baseline; gap: 0.5rem; }
  .secret code { word-break: break-all; font-size: 0.9rem; }
</style>
