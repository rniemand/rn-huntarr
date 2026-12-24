<script lang="ts">
  import { untrack } from 'svelte';
  import { api, get, message } from '../lib/api';
  import IconButton from './IconButton.svelte';
  import * as icons from '../lib/icons';
  import { poller } from '../lib/poll';
  import { every } from '../lib/refresh.svelte';
  import Count from './Count.svelte';
  import LoadError from './LoadError.svelte';

  // PSRCH-06: what was sent to SABnzbd from a Prowlarr search, newest first (the search's Sent tab).
  // Reloaded every prowlarr_sent_refresh seconds (REFRESH-01), as well as when remounted after a send.
  let { limit = 50 }: { limit?: number } = $props();

  interface Sent { id: number; title: string; indexer: string; category: string; sabnzbd: string; sent_at: string }
  let sent = $state<Sent[] | null>(null);
  let loadError = $state('');
  const load = () => get<Sent[]>(untrack(() => `/api/prowlarr/sent?limit=${limit}`)).then((s) => { sent = s; loadError = ''; }).catch((e) => (loadError = message(e)));
  const poll = poller(load, every('prowlarr_sent_refresh'));
  poll.run();
  $effect(() => poll.start());

  // PSRCH-10: forget one send (a record only: nothing changes in SABnzbd).
  let error = $state('');
  let deleting = $state<number | null>(null);
  async function remove(s: Sent) {
    deleting = s.id;
    error = '';
    try {
      await api('DELETE', `/api/prowlarr/sent/${s.id}`);
      sent = sent?.filter((x) => x.id !== s.id) ?? null;
    } catch (e) {
      error = message(e);
    } finally {
      deleting = null;
    }
  }
</script>

{#if loadError}<LoadError small text={`Couldn't read what was sent: ${loadError}`} retry={load} />{/if}
{#if error}<p class="error small" role="alert">{error}</p>{/if}
{#if sent?.length}
  <div class="table-wrap sent">
    <table class="small stack">
      <thead><tr><th>Title</th><th>Indexer</th><th>Category</th><th>SABnzbd</th><th>Sent</th><th></th></tr></thead>
      <tbody>
        {#each sent as s (s.id)}
          <tr>
            <td class="primary sent-title">{s.title}</td>
            <td data-label="Indexer" class="muted">{s.indexer}</td>
            <td data-label="Category">{s.category === '*' ? 'Default' : s.category}</td>
            <td data-label="SABnzbd" class="muted">{s.sabnzbd}</td>
            <td data-label="Sent" class="muted nowrap">{new Date(s.sent_at).toLocaleString()}</td>
            <td class="row-action">
              <IconButton icon={icons.trash} tone="danger" label={`Delete ${s.title} from the sent list (later searches stop marking it as sent)`}
                disabled={deleting !== null} onclick={() => remove(s)} />
            </td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  <p class="muted small">The latest <Count n={sent.length} /> sends. Search results with the same title are marked as sent.</p>
{:else if sent}
  <p class="muted small">Nothing sent yet. Releases sent from a search are listed here, and marked as sent in later searches.</p>
{:else if !loadError}
  <div class="skeleton small" role="status" aria-label="Loading"></div>
{/if}

<style>
  .sent-title { word-break: break-word; }
  .nowrap { white-space: nowrap; }
  .sent { max-height: 22rem; overflow: auto; }
  .row-action { width: 1%; text-align: right; white-space: nowrap; }
</style>
