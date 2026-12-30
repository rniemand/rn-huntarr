<script lang="ts">
  import { onDestroy } from 'svelte';
  import { get, post, put, message } from '../lib/api';
  import { setDirty } from '../lib/dirty.svelte';
  import { poller } from '../lib/poll';
  import { copyText, toast } from '../lib/toast.svelte';
  import ConnectionForm from '../components/ConnectionForm.svelte';
  import Help from '../components/Help.svelte';
  import Tabs from '../components/Tabs.svelte';
  import LoadError from '../components/LoadError.svelte';
  import PlexPlaying from '../components/PlexPlaying.svelte';

  // PLEX-01/02: the connection, and whose Plex plays go to which RnHuntarr account.
  interface Account { account_id: number; name: string; user_id: number | null; send: boolean }
  interface Accounts { accounts: Account[]; users: { id: number; username: string }[]; error: string | null; details: string | null }
  interface Status { syncing: boolean; synced_at: string | null; error: string | null; details: string[] }

  let tab = $state<'connection' | 'accounts' | 'playing'>('connection');
  let configured = $state<boolean | null>(null); // null until read
  let on = $state(false);
  let data = $state<Accounts | null>(null);
  let saved = $state('');
  let status = $state<Status | null>(null);
  let error = $state('');
  let note = $state<{ ok: boolean; text: string } | null>(null);
  let busy = $state(false);

  const chosen = (d: Accounts) => d.accounts.filter((a) => a.user_id !== null).map(({ account_id, user_id, send }) => ({ account_id, user_id, send }));
  const dirty = $derived(!!data && JSON.stringify(chosen(data)) !== saved);
  $effect(() => setDirty('plex-accounts', dirty));
  onDestroy(() => setDirty('plex-accounts', false));

  async function load() {
    error = '';
    try {
      const settings = await get<{ api_url: string; enabled: boolean }>('/api/plex/settings');
      [configured, on] = [!!settings.api_url, settings.enabled];
      if (!configured) return;
      const read = await get<Accounts>('/api/plex/accounts');
      [data, saved] = [read, JSON.stringify(chosen(read))];
    } catch (e) {
      error = message(e);
    }
  }
  load();
  const statusPoll = poller(async () => (status = await get<Status>('/api/plex/status')), 5000);
  statusPoll.run();
  onDestroy(statusPoll.start());
  // PLEX-12: only with something to sync
  const canSync = $derived(on && saved !== '' && saved !== '[]');
  const syncNow = () => post<Status>('/api/plex/sync').then((s) => (status = s)).catch((e) => toast(message(e), false));

  const tabs = [['connection', 'Connection'], ['accounts', 'Accounts'], ['playing', 'Playing now']] as const;

  async function save(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    note = null;
    try {
      const accounts = chosen(data!);
      await put('/api/plex/accounts', { accounts });
      saved = JSON.stringify(accounts);
      note = { ok: true, text: 'Saved.' };
      statusPoll.run();
    } catch (e) {
      note = { ok: false, text: message(e) };
    } finally {
      busy = false;
    }
  }
</script>

<!-- PLEX-13: which request failed and what was answered -->
{#snippet reason(text: string)}
  <details class="reason small">
    <summary>Show details</summary>
    <pre>{text}</pre>
    <button type="button" class="small" onclick={() => copyText(text, 'Details copied.')}>Copy</button>
    <a href="/logs?source=plex">Show the Plex logs</a>
  </details>
{/snippet}

<div class="page-head"><h1>Plex</h1></div>

<Tabs {tabs} bind:active={tab} label="Plex settings" />

<div role="tabpanel" id="panel-connection" aria-labelledby="tab-connection" hidden={tab !== 'connection'}>
  <p class="muted small">Copies what was watched in Plex to RnHuntarr, every 5 minutes, and if you choose so what is watched here to Plex. Save the connection, then choose whose
    plays to copy under Accounts.</p>
  <ConnectionForm slug="plex" name="Plex" placeholder="http://host:32400" onsaved={load} keyName="Plex token"
    keyHelp="The token of the server's owner. In Plex Web, open a movie's Get Info, then View XML: it's the X-Plex-Token at the end of the address. It is sent to your server, and to plex.tv to find the other accounts."
    enabledHelp="Turn off to stop syncing without removing the settings. What was synced stays." />
</div>

<div role="tabpanel" id="panel-accounts" aria-labelledby="tab-accounts" hidden={tab !== 'accounts'}>
  <section class="card instance">
    {#if error}<LoadError text={error} retry={load} />{/if}
    {#if configured === false}
      <p class="muted small">Save the connection first.</p>
    {:else if data}
      {#if data.error && !dirty}<LoadError small text={data.error} retry={load} />{:else if data.error}<p class="error small">{data.error}</p>{/if}<!-- loading again would undo unsaved choices -->
      {#if data.details}{@render reason(data.details)}{/if}
      <form onsubmit={save}>
        <p class="muted small">Choose the RnHuntarr account that gets each Plex account's plays. The first sync brings in everything Plex remembers. To read it all
          again, save an account as Not synced and then choose it again.</p>
        <div class="fields">
          {#each data.accounts as a (a.account_id)}
            <div class="field">
              <label for={`plex-${a.account_id}`}>
                <span>{a.name}</span>
                <select id={`plex-${a.account_id}`} bind:value={a.user_id}>
                  <option value={null}>Not synced</option>
                  {#each data.users as u (u.id)}<option value={u.id}>{u.username}</option>{/each}
                </select>
              </label>
              {#if a.user_id !== null}
                <label class="check" for={`plex-send-${a.account_id}`}>
                  <input id={`plex-send-${a.account_id}`} type="checkbox" bind:checked={a.send} />
                  <span>Also send plays to Plex</span>
                  <Help text="Marks what this RnHuntarr account watches from now on as watched in Plex, with the place in what isn't finished. Earlier plays aren't sent, and marking as unwatched never is." />
                </label>
              {/if}
            </div>
          {/each}
        </div>
        <div class="actions">
          <button class="primary" disabled={!dirty || busy}>Save</button>
          {#if note}<span class="small" class:error={!note.ok} class:ok={note.ok} role="status">{note.text}</span>{/if}
        </div>
      </form>
    {:else if !error}
      <div class="skeleton" role="status" aria-label="Loading"></div>
    {/if}
    {#if configured && status}
      <p class="muted small">{status.syncing ? 'Syncing…' : status.synced_at ? `Last synced ${new Date(status.synced_at).toLocaleString()}.` : 'Not synced yet.'}
        Titles that aren't in Sonarr or Radarr are named in the <a href="/logs?source=plex">logs</a>.</p>
      {#if status.error}<p class="error small">{status.error}</p>{/if}
      {#if status.details.length}{@render reason(status.details.join('\n'))}{/if}
      {#if canSync}<button type="button" class="small" disabled={status.syncing} onclick={syncNow}>Sync now</button>{/if}
    {/if}
  </section>
</div>

<div role="tabpanel" id="panel-playing" aria-labelledby="tab-playing" hidden={tab !== 'playing'}>
  {#if tab === 'playing'}<PlexPlaying />{/if}
</div>

<style>
  .reason { margin-bottom: 0.75rem; }
  .reason summary { cursor: pointer; }
  .reason pre { white-space: pre-wrap; overflow-wrap: anywhere; max-height: 16rem; overflow: auto; }
</style>
