<script lang="ts">
  import { post, message, ApiError } from '../lib/api';
  import PasswordField from '../components/PasswordField.svelte';
  import { startAfresh } from '../lib/session.svelte';

  let username = $state('');
  let password = $state('');
  let code = $state('');
  let needCode = $state(false); // AUTH-03: the password was right and 2FA is on
  let error = $state('');
  let busy = $state(false);

  async function submit(event: SubmitEvent) {
    event.preventDefault();
    error = '';
    busy = true;
    try {
      await post('/api/auth/login', { username, password, code: needCode ? code : undefined });
      startAfresh(); // USERS-24; App.svelte then goes back to the page asked for (UI-49)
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

<main class="center">
  <form class="card narrow" onsubmit={submit}>
    <h1>Sign in</h1>
    {#if needCode}
      <p class="muted small">Enter the 6-digit code from your authenticator app.</p>
      <!-- svelte-ignore a11y_autofocus -->
      <label>Code <input bind:value={code} inputmode="numeric" autocomplete="one-time-code" maxlength="7" required autofocus /></label>
      <button type="button" class="link small" onclick={() => { needCode = false; password = ''; error = ''; }}>Use another account</button>
    {:else}
      <label>Username <input bind:value={username} autocomplete="username" required /></label>
      <PasswordField label="Password" bind:value={password} autocomplete="current-password" />
    {/if}
    {#if error}<p class="error" role="alert">{error}</p>{/if}
    <button class="primary" disabled={busy}>{busy ? 'Signing in…' : 'Sign in'}</button>
  </form>
</main>
