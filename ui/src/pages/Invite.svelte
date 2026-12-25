<script lang="ts">
  import { post, message, ApiError } from '../lib/api';
  import { inviteToken } from '../lib/invite';
  import { session, startAfresh, returnKey } from '../lib/session.svelte';
  import PasswordField from '../components/PasswordField.svelte';

  // USERS-39: someone with an invitation makes their account, and is signed in at once.
  let token = $state(inviteToken(location.hash));
  let step = $state<'loading' | 'open' | 'gone' | 'failed'>('loading');
  let username = $state('');
  let password = $state('');
  let confirm = $state('');
  let error = $state('');
  let fields = $state<Record<string, string[]>>({});
  let busy = $state(false);

  async function look() {
    step = 'loading';
    try {
      username = (await post<{ name: string }>('/api/auth/invitation', { token })).name;
      step = 'open';
    } catch (e) {
      error = message(e);
      step = e instanceof ApiError && e.status === 404 ? 'gone' : 'failed';
    }
  }
  // another link pasted in the same tab changes only what is behind the #
  const other = () => { token = inviteToken(location.hash); error = ''; void look(); };
  if (!session.username) void look();

  async function submit(event: SubmitEvent) {
    event.preventDefault();
    fields = {};
    error = password !== confirm ? 'The passwords do not match.' : '';
    if (error) return;
    busy = true;
    try {
      await post('/api/auth/invitation/accept', { token, username: username.trim(), password });
      sessionStorage.removeItem(returnKey);
      startAfresh('/');
    } catch (e) {
      if (e instanceof ApiError) fields = e.fields;
      if (!Object.keys(fields).length) error = message(e);
      if (e instanceof ApiError && e.status === 404) step = 'gone';
      busy = false;
    }
  }
</script>

<svelte:window onhashchange={other} />

<main class="center">
  <div class="card narrow">
    <h1>Welcome to RnHuntarr</h1>
    {#if session.username}
      <p>You are signed in as <strong>{session.username}</strong>. An invitation is for making a new account: open the link in another browser, or sign out first.</p>
      <a href="/">Go to RnHuntarr</a>
    {:else if step === 'loading'}
      <p role="status"><span class="spinner"></span> Loading…</p>
    {:else if step === 'open'}
      <form onsubmit={submit}>
        <p class="muted small">You are invited to watch and listen here. Choose the name and password you will sign in with.</p>
        <label>Username <input bind:value={username} autocomplete="username" autocapitalize="none" spellcheck="false" minlength="3" maxlength="64" required /></label>
        {#if fields.username}<p class="error small" role="alert">{fields.username[0]}</p>{/if}
        <PasswordField label="Password" bind:value={password} autocomplete="new-password" minlength={8} />
        {#if fields.password}<p class="error small" role="alert">{fields.password[0]}</p>{/if}
        <PasswordField label="Confirm password" bind:value={confirm} autocomplete="new-password" />
        {#if error}<p class="error small" role="alert">{error}</p>{/if}
        <button class="primary" disabled={busy}>{busy ? 'Creating…' : 'Create account'}</button>
      </form>
    {:else}
      <p class="error" role="alert">{error}</p>
      {#if step === 'failed'}<button type="button" onclick={look}>Try again</button>{/if}
      <a href="/login">Sign in with an account you have</a>
    {/if}
  </div>
</main>
