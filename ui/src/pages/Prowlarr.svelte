<script lang="ts">
  import { get } from '../lib/api';
  import type { SabInstance } from '../lib/sabnzbd';
  import ConnectionForm from '../components/ConnectionForm.svelte';
  import ProwlarrSearch from '../components/ProwlarrSearch.svelte';

  // PSRCH-01: the same search as the Home card, once Prowlarr is set up and there's a SABnzbd to send to.
  let configured = $state(false);
  let sab = $state<SabInstance | null>(null);
  const loadStatus = () =>
    get<{ configured: boolean }>('/api/prowlarr/status').then((s) => (configured = s.configured)).catch(() => {});
  loadStatus();
  // PSRCH-06: what was sent to SABnzbd from a Prowlarr search, newest first.
  interface Sent { title: string; indexer: string; category: string; sabnzbd: string; sent_at: string }
  let sent = $state<Sent[] | null>(null);
  const loadSent = () => get<Sent[]>('/api/prowlarr/sent?limit=50').then((s) => (sent = s)).catch(() => {});
  loadSent();
  get<SabInstance[]>('/api/sabnzbd/instances').then((list) => (sab = list.find((i) => i.primary) ?? null)).catch(() => {});
</script>

<div class="page-head"><h1>Prowlarr</h1></div>

<ConnectionForm slug="prowlarr" name="Prowlarr" placeholder="http://host:9696" onsaved={loadStatus}
  keyHelp="Found in Prowlarr under Settings → General → Security." />

{#if configured}
  <section class="card instance">
    <header><h2>Search</h2></header>
    {#if sab}
      <ProwlarrSearch {sab} onsent={loadSent} />
    {:else}
      <p class="muted small">Add a <a href="/apps/sabnzbd">SABnzbd instance</a> to send search results to.</p>
    {/if}
  </section>
{/if}

{#if sent?.length}
  <section class="card instance">
    <header><h2>Sent to SABnzbd</h2></header>
    <div class="table-wrap">
      <table class="small stack">
        <thead><tr><th>Title</th><th>Indexer</th><th>Category</th><th>SABnzbd</th><th>Sent</th></tr></thead>
        <tbody>
          {#each sent as s, n (n)}
            <tr>
              <td class="primary sent-title">{s.title}</td>
              <td data-label="Indexer" class="muted">{s.indexer}</td>
              <td data-label="Category">{s.category === '*' ? 'Default' : s.category}</td>
              <td data-label="SABnzbd" class="muted">{s.sabnzbd}</td>
              <td data-label="Sent" class="muted">{new Date(s.sent_at).toLocaleString()}</td>
            </tr>
          {/each}
        </tbody>
      </table>
    </div>
    <p class="muted small">The latest {sent.length} sends. Search results with the same title are marked as sent.</p>
  </section>
{/if}

<style>
  .sent-title { word-break: break-word; }
</style>
