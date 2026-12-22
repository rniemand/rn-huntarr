<script lang="ts">
  import { put, message, ApiError } from '../lib/api';
  import { session, startAfresh, logout } from '../lib/session.svelte';

  // USERS-18: signed in with a password someone else chose. Nothing else works until it is changed, so there is no menu.
  let current = $state('');
  let password = $state('');
  let confirm = $state('');
  let error = $state('');
  let fields = $state<Record<string, string[]>>({});
  let busy = $state(false);

  async function submit(event: SubmitEvent) {
    event.preventDefault();
    fields = {};
    error = password !== confirm ? 'The new passwords do not match.' : '';
    if (error) return;
    busy = true;
    try {
      await put('/api/user/password', { current_password: current, new_password: password });
      startAfresh(); // with this account's preferences, which open only now
    } catch (e) {
      if (e instanceof ApiError) fields = e.fields;
      if (!Object.keys(fields).length) error = message(e);
    } finally {
      busy = false;
    }
  }
</script>

<main class="center">
  <form class="card narrow" onsubmit={submit}>
    <h1>Choose a new password</h1>
    <p class="muted small">Welcome, {session.username}. Replace the password you were given with one only you know.</p>
    <label>Current password <input type="password" bind:value={current} autocomplete="current-password" required /></label>
    {#if fields.current_password}<p class="error small" role="alert">{fields.current_password[0]}</p>{/if}
    <label>New password <input type="password" bind:value={password} autocomplete="new-password" minlength="8" required /></label>
    {#if fields.new_password}<p class="error small" role="alert">{fields.new_password[0]}</p>{/if}
    <label>Confirm new password <input type="password" bind:value={confirm} autocomplete="new-password" required /></label>
    {#if error}<p class="error small" role="alert">{error}</p>{/if}
    <button class="primary" disabled={busy}>{busy ? 'Saving…' : 'Change password'}</button>
    <button type="button" class="link small" onclick={() => logout().catch((e) => (error = message(e)))}>Sign out</button>
  </form>
</main>
