<script lang="ts">
  import { untrack } from 'svelte';
  import { get } from '../lib/api';
  import { poller } from '../lib/poll';
  import { every } from '../lib/refresh.svelte';

  // PSRCH-06: what was sent to SABnzbd from a Prowlarr search, newest first (the search's Sent tab).
  // Reloaded every prowlarr_sent_refresh seconds (REFRESH-01), as well as when remounted after a send.
  let { limit = 50 }: { limit?: number } = $props();

  interface Sent { title: string; indexer: string; category: string; sabnzbd: string; sent_at: string }
  let sent = $state<Sent[] | null>(null);
  const load = () => get<Sent[]>(untrack(() => `/api/prowlarr/sent?limit=${limit}`)).then((s) => (sent = s)).catch(() => {});
  const poll = poller(load, every('prowlarr_sent_refresh'));
  poll.run();
  $effect(() => poll.start());
</script>

{#if sent?.length}
  <div class="table-wrap sent">
    <table class="small stack">
      <thead><tr><th>Title</th><th>Indexer</th><th>Category</th><th>SABnzbd</th><th>Sent</th></tr></thead>
      <tbody>
        {#each sent as s, n (n)}
          <tr>
            <td class="primary sent-title">{s.title}</td>
            <td data-label="Indexer" class="muted">{s.indexer}</td>
            <td data-label="Category">{s.category === '*' ? 'Default' : s.category}</td>
            <td data-label="SABnzbd" class="muted">{s.sabnzbd}</td>
            <td data-label="Sent" class="muted nowrap">{new Date(s.sent_at).toLocaleString()}</td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  <p class="muted small">The latest {sent.length} sends. Search results with the same title are marked as sent.</p>
{:else if sent}
  <p class="muted small">Nothing sent yet. Releases sent from a search are listed here, and marked as sent in later searches.</p>
{/if}

<style>
  .sent-title { word-break: break-word; }
  .nowrap { white-space: nowrap; }
  .sent { max-height: 22rem; overflow: auto; }
</style>
