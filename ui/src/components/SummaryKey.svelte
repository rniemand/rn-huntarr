<script lang="ts">
  import { api, get, message, post } from '../lib/api';
  import { copyText, toast } from '../lib/toast.svelte';
  import LoadError from './LoadError.svelte';

  // SUM-01: a key with which another dashboard reads a few numbers, and nothing else.
  let made = $state<boolean | null>(null);
  let key = $state(''); // only just after it was made: the server keeps no copy
  let error = $state('');
  let busy = $state(false);
  async function run(action: () => Promise<unknown>) {
    busy = true;
    error = '';
    try { await action(); } catch (e) { error = message(e); } finally { busy = false; }
  }
  const load = () => run(async () => { ({ made } = await get<{ made: boolean }>('/api/summary-key')); });
  load();
  const make = () => run(async () => { ({ key } = await post<{ key: string }>('/api/summary-key')); made = true; });
  const remove = () => run(async () => { await api('DELETE', '/api/summary-key'); [made, key] = [false, '']; toast('The key no longer works.'); });
</script>

<fieldset class="card" id="summary-key">
  <legend>Key for other dashboards</legend>
  <p class="muted small">Lets Homepage, Home Assistant and the like show how many items are missing and queued, what was hunted, and whether everything is healthy. It can't change anything, or read titles, names or addresses.</p>
  {#if made === null}
    {#if error}<LoadError small text={error} retry={load} />{:else}<p class="muted small" role="status">Loading…</p>{/if}
  {:else}
    {#if key}
      <label class="field"><span>Key</span><input readonly value={key} onfocus={(e) => e.currentTarget.select()} /></label>
      <p class="small"><strong>Copy it now:</strong> it isn't shown again.</p>
    {/if}
    {#if made}<p class="small">Read <code>{location.origin}/api/summary</code> with the header <code>X-Api-Key</code> set to the key.</p>{/if}
    <div class="actions">
      {#if made}<button type="button" class="danger" disabled={busy} onclick={remove}>Turn off</button>{/if}
      <button type="button" disabled={busy} onclick={make}>{made ? 'Replace the key' : 'Make a key'}</button>
      {#if key}<button type="button" class="primary" onclick={() => copyText(key, 'Key copied.')}>Copy</button>{/if}
    </div>
    {#if made && !key}<p class="muted small">Replacing it stops the old key.</p>{/if}
    {#if error}<p class="error small" role="alert">{error}</p>{/if}
  {/if}
</fieldset>

<style>
  code { overflow-wrap: anywhere; }
  .actions { flex-wrap: wrap; }
</style>
