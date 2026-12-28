<script lang="ts">
  import { ApiError, get, message, post } from '../lib/api';
  import { ago } from '../lib/cache.svelte';
  import { session } from '../lib/session.svelte';
  import { urlParam } from '../lib/url';
  import PasswordField from '../components/PasswordField.svelte';

  // AUTH-12: a TV shows a code; whoever is signed in here lets it in with their account.
  interface Asking { device: string; address: string | null; asked_at: string; password: boolean }
  let code = $state(urlParam('code') ?? '');
  let asking = $state<Asking | null>(null);
  let password = $state('');
  let error = $state('');
  let done = $state(false);
  let busy = $state(false);
  const path = () => `/api/user/tv/${encodeURIComponent(code.trim())}`;

  async function run(what: () => Promise<void>) {
    [busy, error] = [true, ''];
    try {
      await what();
    } catch (e) {
      error = (e instanceof ApiError && e.fields.password?.[0]) || message(e);
      if (e instanceof ApiError && e.status === 404) asking = null;
    } finally {
      busy = false;
    }
  }
  const find = () => run(async () => { asking = await get<Asking>(path()); });
  // svelte-ignore state_referenced_locally
  if (code) void find();
  function submit(event: SubmitEvent) {
    event.preventDefault();
    if (!asking) return void find();
    void run(async () => {
      await post(path(), { password: asking!.password ? password : null });
      done = true;
    });
  }
</script>

<h1>Sign in on a TV</h1>
<section class="card">
  {#if done}
    <p role="status"><strong>{asking?.device}</strong> will be signed in as {session.username} in a moment.</p>
    <p class="muted small">To sign it out again, open Account → Devices.</p>
    <a href="/">Go to RnHuntarr</a>
  {:else}
    <form onsubmit={submit}>
      {#if asking}
        <p>Let <strong>{asking.device}</strong>{asking.address ? ` at ${asking.address}` : ''} in as <strong>{session.username}</strong>? It asked {ago((Date.now() - Date.parse(asking.asked_at)) / 1000)} ago.</p>
        <p class="note">Only do this for a screen you see yourself, showing {code.toUpperCase()}. It can do everything your account can.</p>
        {#if asking.password}<PasswordField label="Your password" bind:value={password} autocomplete="current-password" />{/if}
      {:else}
        <p class="muted">On the TV, choose <strong>Sign in with a phone</strong>. Then enter the code it shows.</p>
        <label>Code <input bind:value={code} autocomplete="off" autocapitalize="characters" spellcheck="false" maxlength="12" placeholder="ABCD-2345" required /></label>
      {/if}
      {#if error}<p class="error small" role="alert">{error}</p>{/if}
      <div class="actions">
        {#if asking}<button type="button" onclick={() => { asking = null; code = ''; }}>Cancel</button>{/if}
        <button class="primary" disabled={busy || (!!asking?.password && !password)}>{asking ? 'Let it in' : 'Next'}</button>
      </div>
    </form>
  {/if}
</section>

<style>
  .card { max-width: 32rem; }
</style>
