<script lang="ts">
  import { get, message, post } from '../lib/api';
  import { savePrefs } from '../lib/prefs';
  import { pushMove } from '../lib/push';
  import { session, startAfresh } from '../lib/session.svelte';
  import { toast } from '../lib/toast.svelte';
  import Modal from './Modal.svelte';
  import Who from './Who.svelte';
  import SignInForm from './SignInForm.svelte';

  // AUTH-11: the accounts that are signed in in this browser too, and one more.
  let open = $state(false);
  let others = $state<{ id: number; username: string; password: boolean }[]>([]);
  let signIn = $state<string | null>(null); // the name to start with; null: choosing
  let busy = $state(false);
  export async function show() {
    try {
      others = await get<typeof others>('/api/auth/accounts');
      signIn = others.length ? null : '';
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
    busy = true;
    try {
      await savePrefs();
      await post('/api/auth/switch', { user_id: o.id });
      await arrived();
    } catch (e) {
      toast(message(e), false);
      busy = false;
      void show();
    }
  }
</script>

<Modal bind:open title={signIn === null ? 'Switch account' : signIn ? `Sign in as ${signIn}` : 'Add another account'}>
  {#if signIn === null}
    <p class="muted">You are {session.username}.</p>
    <ul>
      {#each others as o (o.id)}
        <li><button type="button" disabled={busy} onclick={() => to(o)}><strong><Who name={o.username} /></strong>{#if o.password}<span class="muted small">Asks for the password</span>{/if}</button></li>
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
