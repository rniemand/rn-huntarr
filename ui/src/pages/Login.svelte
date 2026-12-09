<script lang="ts">
  import { post, message } from '../lib/api';
  import { navigate } from '../lib/router.svelte';
  import { refreshSession } from '../lib/session.svelte';

  let username = $state('');
  let password = $state('');
  let error = $state('');
  let busy = $state(false);

  async function submit(event: SubmitEvent) {
    event.preventDefault();
    error = '';
    busy = true;
    try {
      await post('/api/auth/login', { username, password });
      await refreshSession();
      navigate('/', true);
    } catch (e) {
      error = message(e);
      password = '';
    } finally {
      busy = false;
    }
  }
</script>

<main class="center">
  <form class="card narrow" onsubmit={submit}>
    <h1>Sign in</h1>
    <label>Username <input bind:value={username} autocomplete="username" required /></label>
    <label>Password <input type="password" bind:value={password} autocomplete="current-password" required /></label>
    {#if error}<p class="error" role="alert">{error}</p>{/if}
    <button class="primary" disabled={busy}>{busy ? 'Signing in…' : 'Sign in'}</button>
  </form>
</main>
