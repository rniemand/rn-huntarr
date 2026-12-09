<script lang="ts">
  import { get, post, put, message, ApiError } from '../lib/api';
  import { refreshSession } from '../lib/session.svelte';
  import TwoFactorSetup from '../components/TwoFactorSetup.svelte';

  // AUTH-04: change username, change password, 2FA on/off.
  interface User { username: string; two_factor_enabled: boolean }

  let user = $state<User | null>(null);
  let loadError = $state('');

  let newName = $state('');
  let namePassword = $state('');
  let currentPassword = $state('');
  let newPassword = $state('');
  let confirmPassword = $state('');
  let offPassword = $state('');
  let offCode = $state('');
  let notes = $state<Record<string, { ok: boolean; text: string; fields?: Record<string, string[]> }>>({});
  let busy = $state(false);

  async function load() {
    try {
      user = await get<User>('/api/user');
      newName = user.username;
    } catch (e) {
      loadError = message(e);
    }
  }
  load();

  async function act(key: string, action: () => Promise<string>) {
    busy = true;
    delete notes[key];
    try {
      notes[key] = { ok: true, text: await action() };
    } catch (e) {
      notes[key] = { ok: false, text: message(e), fields: e instanceof ApiError ? e.fields : {} };
    } finally {
      busy = false;
    }
  }

  const fieldError = (key: string, field: string) => notes[key]?.fields?.[field]?.[0];

  function changeName(event: SubmitEvent) {
    event.preventDefault();
    act('name', async () => {
      user = await put<User>('/api/user/username', { username: newName.trim(), password: namePassword });
      namePassword = '';
      await refreshSession(); // the sidebar shows the name
      return 'Username changed.';
    });
  }

  function changePassword(event: SubmitEvent) {
    event.preventDefault();
    if (newPassword !== confirmPassword) {
      notes.password = { ok: false, text: 'The new passwords do not match.' };
      return;
    }
    act('password', async () => {
      await put('/api/user/password', { current_password: currentPassword, new_password: newPassword });
      currentPassword = newPassword = confirmPassword = '';
      return 'Password changed. Other signed-in browsers have been signed out.';
    });
  }

  function disable(event: SubmitEvent) {
    event.preventDefault();
    act('twofa', async () => {
      user = await post<User>('/api/user/2fa/disable', { password: offPassword, code: offCode });
      offPassword = offCode = '';
      return 'Two-factor sign-in is off.';
    });
  }

  async function enabled() {
    await load();
    notes.twofa = { ok: true, text: 'Two-factor sign-in is on. You will need a code each time you sign in.' };
  }
</script>

<h1>User</h1>

{#if loadError}
  <p class="error">{loadError}</p>
{:else if !user}
  <p class="muted">Loading…</p>
{:else}
  <div class="user-page">
    <form class="card" onsubmit={changeName}>
      <h2>Username</h2>
      <label>New username <input bind:value={newName} autocomplete="username" minlength="3" maxlength="64" required /></label>
      {#if fieldError('name', 'username')}<p class="error small">{fieldError('name', 'username')}</p>{/if}
      <label>Password <input type="password" bind:value={namePassword} autocomplete="current-password" required /></label>
      {#if fieldError('name', 'password')}<p class="error small">{fieldError('name', 'password')}</p>{/if}
      <div class="actions">
        <button class="primary" disabled={busy || newName.trim() === user.username || newName.trim().length < 3}>Change username</button>
        {#if notes.name}<span class="small" class:ok={notes.name.ok} class:error={!notes.name.ok} role="status">{notes.name.text}</span>{/if}
      </div>
    </form>

    <form class="card" onsubmit={changePassword}>
      <h2>Password</h2>
      <label>Current password <input type="password" bind:value={currentPassword} autocomplete="current-password" required /></label>
      {#if fieldError('password', 'current_password')}<p class="error small">{fieldError('password', 'current_password')}</p>{/if}
      <label>New password <input type="password" bind:value={newPassword} autocomplete="new-password" minlength="8" required /></label>
      {#if fieldError('password', 'new_password')}<p class="error small">{fieldError('password', 'new_password')}</p>{/if}
      <label>Confirm new password <input type="password" bind:value={confirmPassword} autocomplete="new-password" required /></label>
      <div class="actions">
        <button class="primary" disabled={busy || newPassword.length < 8}>Change password</button>
        {#if notes.password}<span class="small" class:ok={notes.password.ok} class:error={!notes.password.ok} role="status">{notes.password.text}</span>{/if}
      </div>
    </form>

    <section class="card">
      <h2>Two-factor sign-in</h2>
      {#if user.two_factor_enabled}
        <p><span class="badge good">On</span> A code from your authenticator app is needed at every sign-in.</p>
        <form onsubmit={disable}>
          <p class="small muted">To turn it off, enter your password and a current code.</p>
          <label>Password <input type="password" bind:value={offPassword} autocomplete="current-password" required /></label>
          {#if fieldError('twofa', 'password')}<p class="error small">{fieldError('twofa', 'password')}</p>{/if}
          <label>Code <input bind:value={offCode} inputmode="numeric" autocomplete="one-time-code" maxlength="7" required /></label>
          {#if fieldError('twofa', 'code')}<p class="error small">{fieldError('twofa', 'code')}</p>{/if}
          <div class="actions"><button class="danger" disabled={busy}>Turn off</button></div>
        </form>
      {:else}
        <p><span class="badge muted">Off</span> Add a code from an authenticator app to every sign-in.</p>
        <TwoFactorSetup ondone={enabled} />
      {/if}
      {#if notes.twofa}<p class="small" class:ok={notes.twofa.ok} class:error={!notes.twofa.ok} role="status">{notes.twofa.text}</p>{/if}
    </section>
  </div>
{/if}

<style>
  .user-page { display: grid; gap: 1rem; max-width: 36rem; }
  .user-page h2 { font-size: 1.1rem; margin: 0; }
  .user-page form { display: flex; flex-direction: column; gap: 0.75rem; }
</style>
