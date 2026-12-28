<script lang="ts">
  import { post, message, ApiError } from '../lib/api';
  import { inviteToken } from '../lib/invite';
  import { navigate } from '../lib/router.svelte';
  import { session, startAfresh, returnKey } from '../lib/session.svelte';
  import { toast } from '../lib/toast.svelte';
  import PasswordField from '../components/PasswordField.svelte';

  // AUTH-13: whoever forgot their password chooses a new one with the link an admin sent.
  let token = $state(inviteToken(location.hash));
  let step = $state<'loading' | 'open' | 'gone' | 'failed'>('loading');
  let name = $state('');
  let password = $state('');
  let confirm = $state('');
  let error = $state('');
  let busy = $state(false);

  async function look() {
    step = 'loading';
    try {
      name = (await post<{ name: string }>('/api/auth/password-link', { token })).name;
      step = 'open';
    } catch (e) {
      error = message(e);
      step = e instanceof ApiError && e.status === 404 ? 'gone' : 'failed';
    }
  }
  const other = () => { token = inviteToken(location.hash); error = ''; void look(); };
  if (!session.username) void look();

  async function submit(event: SubmitEvent) {
    event.preventDefault();
    error = password !== confirm ? 'The passwords do not match.' : '';
    if (error) return;
    busy = true;
    try {
      const done = await post<{ signed_in: boolean }>('/api/auth/password-link/accept', { token, password });
      sessionStorage.removeItem(returnKey);
      if (done.signed_in) return startAfresh('/');
      toast('Your new password works. Sign in with it and your code.');
      navigate('/login', true, true);
    } catch (e) {
      error = (e instanceof ApiError && e.fields.password?.[0]) || message(e);
      if (e instanceof ApiError && e.status === 404) step = 'gone';
      busy = false;
    }
  }
</script>

<svelte:window onhashchange={other} />

<main class="center">
  <div class="card narrow">
    <h1>Choose a new password</h1>
    {#if session.username}
      <p>You are signed in as <strong>{session.username}</strong>. Open the link in another browser, or sign out first.</p>
      <a href="/">Go to RnHuntarr</a>
    {:else if step === 'loading'}
      <p role="status"><span class="spinner"></span> Loading…</p>
    {:else if step === 'open'}
      <form onsubmit={submit}>
        <p class="muted small">You are signed out everywhere else, and passkeys have to be added again.</p>
        <label>Username <input value={name} readonly autocomplete="username" /></label>
        <PasswordField label="New password" bind:value={password} autocomplete="new-password" minlength={8} />
        <PasswordField label="Confirm password" bind:value={confirm} autocomplete="new-password" />
        {#if error}<p class="error small" role="alert">{error}</p>{/if}
        <button class="primary" disabled={busy}>{busy ? 'Saving…' : 'Save password'}</button>
      </form>
    {:else}
      <p class="error" role="alert">{error}</p>
      {#if step === 'failed'}<button type="button" onclick={look}>Try again</button>{/if}
      <a href="/login">Sign in</a>
    {/if}
  </div>
</main>
