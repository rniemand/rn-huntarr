<script lang="ts">
  import { api, get, message, post } from '../lib/api';
  import { copyText, toast } from '../lib/toast.svelte';
  import LoadError from './LoadError.svelte';

  // AUTH-17: keys with which scripts call the API.
  interface Key { id: number; name: string; can_control: boolean; created_at: string; last_used_at: string | null }
  let keys = $state<Key[] | null>(null);
  let name = $state('');
  let control = $state(false);
  let made = $state(''); // only just after it was made: the server keeps no copy
  let removing = $state<number | null>(null); // asked in its row
  let error = $state('');
  let busy = $state(false);
  async function run(action: () => Promise<unknown>) {
    busy = true;
    error = '';
    try { await action(); } catch (e) { error = message(e); } finally { busy = false; }
  }
  const load = () => run(async () => { keys = await get<Key[]>('/api/keys'); });
  load();
  const make = () => run(async () => {
    const r = await post<{ key: string; made: Key }>('/api/keys', { name, can_control: control });
    [keys, made, name, control] = [[...keys!, r.made], r.key, '', false];
  });
  const remove = (k: Key) => run(async () => {
    await api('DELETE', `/api/keys/${k.id}`);
    [keys, removing, made] = [keys!.filter((x) => x.id !== k.id), null, ''];
    toast(`${k.name} no longer works.`);
  });
  const day = (iso: string) => new Date(iso).toLocaleString([], { dateStyle: 'medium', timeStyle: 'short' });
</script>

<fieldset class="card" id="api-keys">
  <legend>API keys</legend>
  <p class="muted small">For scripts and home automation. Every key reads the status, queues, history and health of your apps, with titles and addresses. It can't read or change settings, accounts or backups. Send it in the header <code>X-Api-Key</code>; <a href="/api/openapi.json" target="_blank" rel="noopener noreferrer">the API's description</a> lists what it opens.</p>
  {#if keys === null}
    {#if error}<LoadError small text={error} retry={load} />{:else}<p class="muted small" role="status">Loading…</p>{/if}
  {:else}
    {#if keys.length}
      <div class="table-wrap"><table class="stack small">
        <thead><tr><th>Name</th><th>May</th><th>Last used</th><th aria-label="Actions"></th></tr></thead>
        <tbody>
          {#each keys as k (k.id)}
            <tr>
              <td class="primary">{k.name}</td>
              <td>{k.can_control ? 'Read, and control hunting' : 'Read'}</td>
              <td class="muted" title={`Made ${day(k.created_at)}`}>{k.last_used_at ? day(k.last_used_at) : 'Never used'}</td>
              <td>
                {#if removing === k.id}
                  <button type="button" class="danger small" disabled={busy} onclick={() => remove(k)}>Remove {k.name}</button>
                  <button type="button" class="small" onclick={() => (removing = null)}>Keep</button>
                {:else}<button type="button" class="small" aria-label={`Remove ${k.name}`} onclick={() => (removing = k.id)}>Remove</button>{/if}
              </td>
            </tr>
          {/each}
        </tbody>
      </table></div>
    {/if}
    {#if made}
      <label class="field"><span>New key</span><input readonly value={made} onfocus={(e) => e.currentTarget.select()} /></label>
      <p class="small"><strong>Copy it now:</strong> it isn't shown again.</p>
      <div class="actions"><button type="button" class="primary" onclick={() => copyText(made, 'Key copied.')}>Copy</button><button type="button" onclick={() => (made = '')}>Done</button></div>
    {:else}
      <!-- inside the settings form: Enter makes the key, and doesn't save the settings -->
      <label class="field"><span>Name</span><input bind:value={name} maxlength="50" placeholder="Home Assistant" autocomplete="off"
        onkeydown={(e) => { if (e.key === 'Enter') { e.preventDefault(); if (name.trim() && !busy) make(); } }} /></label>
      <label class="check"><input type="checkbox" bind:checked={control} /> May also pause, resume and start hunting</label>
      <div class="actions"><button type="button" disabled={busy || !name.trim()} onclick={make}>Make a key</button></div>
    {/if}
    {#if error}<p class="error small" role="alert">{error}</p>{/if}
  {/if}
</fieldset>

<style>
  code { overflow-wrap: anywhere; }
</style>
