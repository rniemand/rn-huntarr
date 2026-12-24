<script lang="ts">
  import { post, put, message, ApiError } from '../lib/api';
  import PasswordField from '../components/PasswordField.svelte';
  import { navigate } from '../lib/router.svelte';
  import { session, refreshSession, type AuthMode } from '../lib/session.svelte';
  import TwoFactorSetup from '../components/TwoFactorSetup.svelte';

  // AUTH-02 wizard: account → auth mode → optional 2FA → done.
  type Step = 'account' | 'mode' | 'twofa' | 'done';
  const titles: Record<Step, string> = { account: 'Account', mode: 'Sign-in', twofa: 'Two-factor', done: 'Done' };

  let step = $state<Step>('account');
  let username = $state('');
  let password = $state('');
  let confirm = $state('');
  let mode = $state<AuthMode>('login');
  const steps = $derived<Step[]>(mode === 'no_login' ? ['account', 'mode', 'done'] : ['account', 'mode', 'twofa', 'done']); // nobody signs in, so no code either
  let error = $state('');
  let fields = $state<Record<string, string[]>>({});
  let busy = $state(false);

  const accountProblem = $derived(
    username.trim().length < 3
      ? 'Username needs at least 3 characters.'
      : password.length < 8
        ? 'Password needs at least 8 characters.'
        : password !== confirm
          ? 'Passwords do not match.'
          : '',
  );

  async function run(action: () => Promise<void>) {
    error = '';
    fields = {};
    busy = true;
    try {
      await action();
    } catch (e) {
      error = message(e);
      if (e instanceof ApiError) fields = e.fields;
    } finally {
      busy = false;
    }
  }

  function createAccount(event: SubmitEvent) {
    event.preventDefault();
    if (accountProblem) return;
    run(async () => {
      session.wizard = true;
      await post('/api/auth/setup', { username: username.trim(), password });
      password = confirm = '';
      await refreshSession();
      step = 'mode';
    });
  }

  function saveMode(event: SubmitEvent) {
    event.preventDefault();
    run(async () => {
      await put('/api/settings/general', { auth_mode: mode });
      await refreshSession();
      step = mode === 'no_login' ? 'done' : 'twofa';
    });
  }

  function finish() {
    session.wizard = false;
    navigate('/', true);
  }
</script>

<main class="center">
  <div class="card narrow">
    <h1>Set up RnHuntarr</h1>
    <ol class="steps">
      {#each steps as s (s)}
        <li class:current={s === step} class:past={steps.indexOf(s) < steps.indexOf(step)}>{titles[s]}</li>
      {/each}
    </ol>

    {#if step === 'account'}
      <form onsubmit={createAccount}>
        <p class="muted">Create the account you will sign in with.</p>
        <label>Username <input bind:value={username} autocomplete="username" required /></label>
        {#if fields.username}<p class="error">{fields.username[0]}</p>{/if}
        <PasswordField label="Password" bind:value={password} autocomplete="new-password" />
        {#if fields.password}<p class="error">{fields.password[0]}</p>{/if}
        <PasswordField label="Confirm password" bind:value={confirm} autocomplete="new-password" />
        {#if (username || password || confirm) && accountProblem}<p class="muted small">{accountProblem}</p>{/if}
        {#if error && !Object.keys(fields).length}<p class="error" role="alert">{error}</p>{/if}
        <button class="primary" disabled={busy || !!accountProblem}>Create account</button>
      </form>
    {:else if step === 'mode'}
      <form onsubmit={saveMode}>
        <p class="muted">Who has to sign in?</p>
        <label class="choice">
          <input type="radio" bind:group={mode} value="login" />
          <span><strong>Login</strong> (recommended) — everyone signs in.</span>
        </label>
        {#if session.otherAccounts}<!-- USERS-06 -->
          <p class="muted small">There are other accounts, so signing in can't be left out.</p>
        {:else}
        <label class="choice">
          <input type="radio" bind:group={mode} value="local_bypass" />
          <span><strong>Local bypass</strong> — no sign-in from your home network; others sign in.</span>
        </label>
        <label class="choice">
          <input type="radio" bind:group={mode} value="no_login" />
          <span><strong>No login</strong> — for use behind a reverse proxy that does its own sign-in.</span>
        </label>
        {/if}
        {#if mode === 'no_login'}
          <p class="warning">Anyone who can reach this address gets full control, including your *arr API keys. Only choose this behind an authenticating proxy.</p>
        {/if}
        {#if error}<p class="error" role="alert">{error}</p>{/if}
        <button class="primary" disabled={busy}>Continue</button>
      </form>
    {:else if step === 'twofa'}
      <p class="muted">Optional: ask for a code from an authenticator app at every sign-in. You can also do this later on the Account page.</p>
      <TwoFactorSetup ondone={() => (step = 'done')} />
      <button class="link" onclick={() => (step = 'done')}>Skip for now</button>
    {:else}
      <p>All set. Next, add your first *arr instance.</p>
      <button class="primary" onclick={finish}>Go to Home</button>
    {/if}
  </div>
</main>
