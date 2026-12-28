<script lang="ts">
  import { ApiError, get, message, post } from '../lib/api';
  import { savePrefs } from '../lib/prefs';
  import { pushMove } from '../lib/push';
  import { session, startAfresh } from '../lib/session.svelte';
  import { toast } from '../lib/toast.svelte';
  import Modal from './Modal.svelte';
  import Who from './Who.svelte';
  import SignInForm from './SignInForm.svelte';

  // AUTH-11: the accounts that are signed in in this browser too, and one more.
  let open = $state(false);
  let others = $state<{ id: number; username: string; password: boolean; pin: boolean }[]>([]);
  let signIn = $state<string | null>(null); // the name to start with; null: choosing
  let busy = $state(false);
  let asking = $state<(typeof others)[number] | null>(null); // AUTH-15: whose PIN
  let pin = $state('');
  let wrong = $state('');
  export async function show() {
    try {
      others = await get<typeof others>('/api/auth/accounts');
      [signIn, asking] = [others.length ? null : '', null];
      open = true;
    } catch (e) {
      toast(message(e), false);
    }
  }
  async function arrived() {
    await pushMove().catch(() => {}); // messages on this device are for whoever uses it
    startAfresh('/');
  }
  async function to(o: (typeof others)[number]) {
    if (o.password) return void (signIn = o.username);
    if (o.pin && !asking) return void ([asking, pin, wrong] = [o, '', '']);
    busy = true;
    try {
      await savePrefs();
      await post('/api/auth/switch', { user_id: o.id, ...(asking && { pin }) });
      await arrived();
    } catch (e) {
      busy = false;
      if (e instanceof ApiError && (e.data.pin_required || e.status === 429)) return void ([asking, pin, wrong] = [o, '', asking ? message(e) : '']);
      toast(message(e), false);
      void show();
    }
  }
</script>

<Modal bind:open title={asking ? `PIN of ${asking.username}` : signIn === null ? 'Switch account' : signIn ? `Sign in as ${signIn}` : 'Add another account'}>
  {#if asking}
    <form onsubmit={(e) => { e.preventDefault(); void to(asking!); }}>
      <label>PIN <input type="password" inputmode="numeric" pattern="[0-9]*" autocomplete="off" maxlength="8" required bind:value={pin} {@attach (n) => n.focus()} /></label>
      {#if wrong}<p class="error small" role="alert">{wrong}</p>{/if}
      <div class="actions">
        <button type="button" onclick={() => (asking = null)}>Back</button>
        <button type="button" onclick={() => ([signIn, asking] = [asking!.username, null])}>Use the password</button>
        <button class="primary" disabled={busy || pin.length < 4}>Switch</button>
      </div>
    </form>
  {:else if signIn === null}
    <p class="muted">You are {session.username}.</p>
    <ul>
      {#each others as o (o.id)}
        <li><button type="button" disabled={busy} onclick={() => to(o)}><strong><Who name={o.username} /></strong>{#if o.password}<span class="muted small">Asks for the password</span>{:else if o.pin}<span class="muted small">Asks for the PIN</span>{/if}</button></li>
      {/each}
      <li><button type="button" disabled={busy} onclick={() => (signIn = '')}>Add another account…</button></li>
    </ul>
  {:else}
    <p class="muted small">{session.username} stays signed in, to switch back to. Signing out signs out both.</p>
    {#key signIn}<SignInForm keep as={signIn} onin={arrived} />{/key}
  {/if}
</Modal>

<style>
  ul { list-style: none; margin: 0; padding: 0; display: grid; gap: 0.5rem; }
  li button { width: 100%; justify-content: flex-start; gap: 0.75rem; min-height: 3rem; text-align: left; overflow-wrap: anywhere; }
</style>
