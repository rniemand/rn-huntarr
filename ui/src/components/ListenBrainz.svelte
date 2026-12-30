<script lang="ts">
  import { api, get, message, put } from '../lib/api';
  import { toast } from '../lib/toast.svelte';

  // PLAY-54: what this account plays, also on its ListenBrainz.
  interface State { connected: boolean; problem: string | null; name: string | null }
  let now = $state<State>();
  let token = $state('');
  let busy = $state(false);
  let error = $state('');
  get<State>('/api/user/listenbrainz').then((r) => (now = r)).catch((e) => toast(message(e), false));

  async function act(run: () => Promise<void>) {
    [busy, error] = [true, ''];
    try { await run(); } catch (e) { error = message(e); } finally { busy = false; }
  }
  const connect = (e: SubmitEvent) => { e.preventDefault(); void act(async () => {
    now = await put<State>('/api/user/listenbrainz', { token });
    token = '';
    toast(`Connected to ListenBrainz as ${now.name}.`);
  }); };
  const disconnect = () => act(async () => {
    await api('DELETE', '/api/user/listenbrainz');
    now = { connected: false, problem: null, name: null };
    toast('Disconnected from ListenBrainz.');
  });
</script>

{#if now}
  <div class="row">
    <div><strong>ListenBrainz</strong><span class="muted small">{now.connected ? 'The songs you play are sent to your ListenBrainz account.' : 'Send the songs you play to your ListenBrainz account. Other people can see what you play there.'} Nothing is sent while Without a trace is on.</span></div>
    {#if now.connected}<button type="button" disabled={busy} onclick={disconnect}>Disconnect</button>{/if}
  </div>
  {#if now.problem}<p class="error small" role="status">{now.problem}</p>{/if}
  {#if !now.connected || now.problem}
    <form onsubmit={connect}>
      <label><span>User token, from <a href="https://listenbrainz.org/settings/" target="_blank" rel="noopener noreferrer">your ListenBrainz settings</a></span>
        <input type="password" autocomplete="off" maxlength="100" bind:value={token} /></label>
      <button class="primary" disabled={busy || !token.trim()}>{busy ? 'Connecting…' : 'Connect'}</button>
    </form>
  {/if}
  {#if error}<p class="error small" role="alert">{error}</p>{/if}
{/if}

<style>
  .row { display: flex; align-items: center; justify-content: space-between; gap: 1rem; padding: 0.9rem 0; }
  .row div { display: flex; flex-direction: column; gap: 0.2rem; }
  form { display: flex; flex-flow: row wrap; align-items: flex-end; gap: 0.5rem; padding-bottom: 1rem; }
  label { flex: 1 1 14rem; display: flex; flex-direction: column; gap: 0.2rem; }
</style>
