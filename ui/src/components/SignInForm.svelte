<script lang="ts">
  import { post, message, ApiError } from '../lib/api';
  import CodeSignIn from './CodeSignIn.svelte';
  import PasswordField from './PasswordField.svelte';
  import { signInWithPasskey, whyNot } from '../lib/passkeys';

  // AUTH-01, 03, 09. AUTH-11: keep: next to the account used now, which stays signed in; as: the name to start with.
  let { keep = false, as = '', busy = $bindable(false), onin }: { keep?: boolean; as?: string; busy?: boolean; onin: () => void } = $props();
  // svelte-ignore state_referenced_locally
  let username = $state(as);
  let password = $state('');
  let code = $state('');
  let needCode = $state(false); // AUTH-03: the password was right and 2FA is on
  let recovery = $state(false); // AUTH-16
  let error = $state('');
  let byPhone = $state(false); // AUTH-12

  // AUTH-09: only where it can work; without one the browser says so
  const passkeys = !whyNot();
  async function passkey() {
    error = '';
    busy = true;
    try {
      if (await signInWithPasskey(keep)) onin();
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }

  async function submit(event: SubmitEvent) {
    event.preventDefault();
    error = '';
    busy = true;
    try {
      await post(`/api/auth/login${keep ? '?keep=true' : ''}`, { username, password, code: needCode ? code : undefined });
      onin();
    } catch (e) {
      if (e instanceof ApiError && e.data.two_factor_required) {
        error = needCode ? message(e) : '';
        needCode = true;
        code = '';
      } else {
        error = message(e);
        password = '';
      }
    } finally {
      busy = false;
    }
  }
</script>

{#if byPhone}
  <CodeSignIn {keep} {onin} oncancel={() => (byPhone = false)} />
{:else}
<form onsubmit={submit}>
  {#if needCode}
    {#if recovery}
      <p class="muted small">Enter one of your recovery codes. It works once.</p>
      <!-- svelte-ignore a11y_autofocus -->
      <label>Recovery code <input bind:value={code} autocomplete="off" autocapitalize="characters" spellcheck="false" maxlength="20" required autofocus /></label>
    {:else}
      <p class="muted small">Enter the 6-digit code from your authenticator app.</p>
      <!-- svelte-ignore a11y_autofocus -->
      <label>Code <input bind:value={code} inputmode="numeric" autocomplete="one-time-code" maxlength="7" required autofocus /></label>
    {/if}
    <button type="button" class="link small" onclick={() => { recovery = !recovery; code = error = ''; }}>{recovery ? 'Use the authenticator app' : 'Use a recovery code'}</button>
    <button type="button" class="link small" onclick={() => { needCode = recovery = false; password = ''; error = ''; }}>Use another account</button>
  {:else}
    <label>Username <input bind:value={username} autocomplete="username" required /></label>
    <PasswordField label="Password" bind:value={password} autocomplete="current-password" />
  {/if}
  {#if error}<p class="error" role="alert">{error}</p>{/if}
  <button class="primary" disabled={busy}>{busy ? 'Signing in…' : 'Sign in'}</button>
  {#if passkeys && !needCode}<button type="button" disabled={busy} onclick={passkey}>Sign in with a passkey</button>{/if}
  {#if !needCode}<button type="button" disabled={busy} onclick={() => (byPhone = true)}>Sign in with a phone</button>{/if}
  <!-- AUTH-10 -->
  <details class="small muted"><summary>{needCode ? 'Lost your phone?' : 'Forgot your password?'}</summary>
    {#if needCode}<p>Use one of the recovery codes you saved when you set up two-factor sign-in.</p>{/if}
    <p>An admin can {needCode ? 'turn off two-factor sign-in on the Users page' : 'send you a link with which you choose a new one'}.</p>
    <p>Is it the first account? Start RnHuntarr once with <code>RESET_AUTH=true</code>, then take that out again. It asks for a new first account and keeps everything else.</p>
  </details>
</form>
{/if}
