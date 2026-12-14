<script lang="ts">
  import { untrack } from 'svelte';
  import { get } from '../lib/api';

  // PSRCH-06: what was sent to SABnzbd from a Prowlarr search, newest first. Compact (the Home card): only once there is something to show.
  // refreshSeconds: reload on a timer (the Home card), as well as when remounted after a send.
  let { limit = 50, compact = false, refreshSeconds = 0 }: { limit?: number; compact?: boolean; refreshSeconds?: number } = $props();

  interface Sent { title: string; indexer: string; category: string; sabnzbd: string; sent_at: string }
  let sent = $state<Sent[] | null>(null);
  const load = () => get<Sent[]>(untrack(() => `/api/prowlarr/sent?limit=${limit}`)).then((s) => (sent = s)).catch(() => {});
  load();
  $effect(() => {
    if (refreshSeconds <= 0) return;
    const timer = setInterval(load, refreshSeconds * 1000);
    return () => clearInterval(timer);
  });
</script>

{#if sent?.length}
  {#if compact}<h3 class="small">Recently sent</h3>{/if}
  <div class="table-wrap" class:compact>
    <table class="small stack">
      <thead><tr><th>Title</th><th>Indexer</th><th>Category</th>{#if !compact}<th>SABnzbd</th>{/if}<th>Sent</th></tr></thead>
      <tbody>
        {#each sent as s, n (n)}
          <tr>
            <td class="primary sent-title">{s.title}</td>
            <td data-label="Indexer" class="muted">{s.indexer}</td>
            <td data-label="Category">{s.category === '*' ? 'Default' : s.category}</td>
            {#if !compact}<td data-label="SABnzbd" class="muted">{s.sabnzbd}</td>{/if}
            <td data-label="Sent" class="muted nowrap">{new Date(s.sent_at).toLocaleString()}</td>
          </tr>
        {/each}
      </tbody>
    </table>
  </div>
  {#if !compact}<p class="muted small">The latest {sent.length} sends. Search results with the same title are marked as sent.</p>{/if}
{:else if sent && !compact}
  <p class="muted small">Nothing sent yet. Releases sent from a search are listed here, and marked as sent in later searches.</p>
{/if}

<style>
  .sent-title { word-break: break-word; }
  .nowrap { white-space: nowrap; }
  h3 { margin: 0.75rem 0 0.25rem; }
  .compact { max-height: 14rem; overflow: auto; }
</style>
