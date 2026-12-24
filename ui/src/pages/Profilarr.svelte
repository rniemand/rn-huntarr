<script lang="ts">
  import { onDestroy } from 'svelte';
  import { get } from '../lib/api';
  import { poller } from '../lib/poll';
  import { every } from '../lib/refresh.svelte';
  import ConnectionForm from '../components/ConnectionForm.svelte';
  import RefreshForm from '../components/RefreshForm.svelte';
  import Tabs from '../components/Tabs.svelte';
  import * as icons from '../lib/icons';
  import { formatCount } from '../lib/count';
  import LoadError from '../components/LoadError.svelte';

  // The *arrs Profilarr syncs to, from its status (Profilarr's /api/v1/status).
  interface Sync { configured: boolean; status: string; last_synced_at: string | null }
  interface SyncedArr {
    name: string; type: string; enabled: boolean;
    quality_profiles: number; sync_status: string; quality_profiles_synced_at: string | null;
    delay_profiles: Sync; media_management: Sync;
  }
  interface Status { configured: boolean; online: boolean; error: string | null; arrs: SyncedArr[] | null }
  let status = $state<Status | null>(null);
  const loadStatus = () => get<Status>('/api/profilarr/status').then((s) => (status = s)).catch(() => {});
  const statusPoll = poller(loadStatus, every('profilarr_status_refresh')); // as Home's card refreshes
  statusPoll.run();
  onDestroy(statusPoll.start());

  // UI-08: tabs as on the other app pages; Synced apps once Profilarr is set up. Panels are hidden, not removed, so
  // unsaved edits survive switching tabs.
  let tab = $state<'connection' | 'synced' | 'refresh'>('connection');
  const tabs = $derived([
    ['connection', 'Connection'] as const,
    ...(status?.configured ? [['synced', 'Synced apps'] as const] : []),
    ['refresh', 'Refresh'] as const,
  ]);
  $effect(() => {
    if (!tabs.some(([id]) => id === tab)) tab = 'connection'; // Synced apps went away (Profilarr cleared)
  });

  const tones: Record<string, string> = { idle: 'good', pending: 'warn', in_progress: 'warn', failed: 'bad' };
  const when = (iso: string | null) => (iso ? new Date(iso).toLocaleString([], { dateStyle: 'short', timeStyle: 'short' }) : 'never');
</script>

<div class="page-head"><h1>Profilarr</h1></div>

<Tabs {tabs} bind:active={tab} label="Profilarr settings" icons={{ refresh: icons.refresh }} />

<div role="tabpanel" id="panel-connection" aria-labelledby="tab-connection" hidden={tab !== 'connection'}>
  <ConnectionForm slug="profilarr" name="Profilarr v2" placeholder="http://host:6868" onsaved={loadStatus}
    keyHelp="Create one in Profilarr under Settings → Security, with at least read access to System." />
</div>

{#if status?.configured}
  <div role="tabpanel" id="panel-synced" aria-labelledby="tab-synced" hidden={tab !== 'synced'}>
  <section class="card instance">
    <header><h2>Synced apps</h2></header>
    {#if !status.online}
      <LoadError small text={status.error ?? 'Profilarr could not be read.'} retry={loadStatus} />
    {:else if !status.arrs?.length}
      <p class="muted small">Profilarr isn't syncing to any app yet.</p>
    {:else}
      <div class="table-wrap">
        <table class="stack">
          <thead><tr><th>App</th><th>Quality profiles</th><th>Delay profiles</th><th>Media management</th></tr></thead>
          <tbody>
            {#each status.arrs as a (a.name)}
              <tr>
                <td class="primary">{a.name} <span class="muted small">{a.type}</span>{#if !a.enabled} <span class="badge muted">Disabled</span>{/if}</td>
                <td data-label="Quality profiles">
                  {@render state(a.quality_profiles > 0, a.sync_status, a.quality_profiles_synced_at, `${formatCount(a.quality_profiles)} synced`)}
                </td>
                <td data-label="Delay profiles">{@render state(a.delay_profiles.configured, a.delay_profiles.status, a.delay_profiles.last_synced_at)}</td>
                <td data-label="Media management">{@render state(a.media_management.configured, a.media_management.status, a.media_management.last_synced_at)}</td>
              </tr>
            {/each}
          </tbody>
        </table>
      </div>
    {/if}
  </section>
  </div>
{/if}

<div role="tabpanel" id="panel-refresh" aria-labelledby="tab-refresh" hidden={tab !== 'refresh'}>
  <RefreshForm id="profilarr" fields={[['profilarr_status_refresh', 'Status', 'The Profilarr card on Home and the synced apps here.']]} />
</div>

{#snippet state(managed: boolean, sync: string, at: string | null, detail = '')}
  {#if managed}
    <span class="badge {tones[sync] ?? 'muted'}">{sync.replace('_', ' ') || 'unknown'}</span>
    {#if detail}<span class="small">{detail}</span>{/if}
    <span class="muted small" title={at ? new Date(at).toLocaleString() : ''}>last {when(at)}</span>
  {:else}
    <span class="muted small">Not managed</span>
  {/if}
{/snippet}
