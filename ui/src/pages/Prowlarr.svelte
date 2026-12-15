<script lang="ts">
  import { get } from '../lib/api';
  import type { SabInstance } from '../lib/sabnzbd';
  import ConnectionForm from '../components/ConnectionForm.svelte';
  import ProwlarrSearch from '../components/ProwlarrSearch.svelte';
  import RefreshForm from '../components/RefreshForm.svelte';
  import Tabs from '../components/Tabs.svelte';
  import * as icons from '../lib/icons';

  // PSRCH-01: the same search as the Home card, once Prowlarr is set up and there's a SABnzbd to send to.
  let configured = $state(false);
  let sab = $state<SabInstance | null>(null);
  const loadStatus = () =>
    get<{ configured: boolean }>('/api/prowlarr/status').then((s) => (configured = s.configured)).catch(() => {});
  loadStatus();
  // UI-08: tabs as on the other app pages; Search once Prowlarr is set up. Panels are hidden, not removed, so unsaved
  // edits and search results survive switching tabs.
  let tab = $state<'connection' | 'search' | 'refresh'>('connection');
  const tabs = $derived([
    ['connection', 'Connection'] as const,
    ...(configured ? [['search', 'Search'] as const] : []),
    ['refresh', 'Refresh'] as const,
  ]);
  $effect(() => {
    if (!tabs.some(([id]) => id === tab)) tab = 'connection'; // Search went away (Prowlarr cleared)
  });
  get<SabInstance[]>('/api/sabnzbd/instances').then((list) => (sab = list.find((i) => i.primary) ?? null)).catch(() => {});
</script>

<div class="page-head"><h1>Prowlarr</h1></div>

<Tabs {tabs} bind:active={tab} label="Prowlarr settings" icons={{ refresh: icons.refresh }} />

<div role="tabpanel" id="panel-connection" aria-labelledby="tab-connection" hidden={tab !== 'connection'}>
  <ConnectionForm slug="prowlarr" name="Prowlarr" placeholder="http://host:9696" onsaved={loadStatus}
    keyHelp="Found in Prowlarr under Settings → General → Security." />
</div>

{#if configured}
  <div role="tabpanel" id="panel-search" aria-labelledby="tab-search" hidden={tab !== 'search'}>
  <section class="card instance">
    <header><h2>Search</h2></header>
    {#if sab}
      <ProwlarrSearch {sab} />
    {:else}
      <p class="muted small">Add a <a href="/apps/sabnzbd">SABnzbd instance</a> to send search results to.</p>
    {/if}
  </section>
  </div>
{/if}

<div role="tabpanel" id="panel-refresh" aria-labelledby="tab-refresh" hidden={tab !== 'refresh'}>
<RefreshForm id="prowlarr" fields={[
  ['prowlarr_status_refresh', 'Status', 'Whether Prowlarr is online, on the Home card.'],
  ['prowlarr_sent_refresh', 'Sent list', 'The Sent tab of the Prowlarr search.'],
]} />
</div>
