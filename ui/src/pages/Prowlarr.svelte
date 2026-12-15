<script lang="ts">
  import { get } from '../lib/api';
  import type { SabInstance } from '../lib/sabnzbd';
  import ConnectionForm from '../components/ConnectionForm.svelte';
  import ProwlarrSearch from '../components/ProwlarrSearch.svelte';
  import RefreshForm from '../components/RefreshForm.svelte';

  // PSRCH-01: the same search as the Home card, once Prowlarr is set up and there's a SABnzbd to send to.
  let configured = $state(false);
  let sab = $state<SabInstance | null>(null);
  const loadStatus = () =>
    get<{ configured: boolean }>('/api/prowlarr/status').then((s) => (configured = s.configured)).catch(() => {});
  loadStatus();
  get<SabInstance[]>('/api/sabnzbd/instances').then((list) => (sab = list.find((i) => i.primary) ?? null)).catch(() => {});
</script>

<div class="page-head"><h1>Prowlarr</h1></div>

<ConnectionForm slug="prowlarr" name="Prowlarr" placeholder="http://host:9696" onsaved={loadStatus}
  keyHelp="Found in Prowlarr under Settings → General → Security." />

{#if configured}
  <section class="card instance">
    <header><h2>Search</h2></header>
    {#if sab}
      <ProwlarrSearch {sab} />
    {:else}
      <p class="muted small">Add a <a href="/apps/sabnzbd">SABnzbd instance</a> to send search results to.</p>
    {/if}
  </section>
{/if}

<RefreshForm id="prowlarr" fields={[
  ['prowlarr_status_refresh', 'Status', 'Whether Prowlarr is online, on the Home card.'],
  ['prowlarr_sent_refresh', 'Sent list', 'The Sent tab of the Prowlarr search.'],
]} />
