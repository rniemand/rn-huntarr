<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { get, message } from '../lib/api';
  import type { SabInstance } from '../lib/sabnzbd';
  import SabnzbdCard from '../components/SabnzbdCard.svelte';
  import Tabs from '../components/Tabs.svelte';
  import RefreshForm from '../components/RefreshForm.svelte';
  import { downloadAlerts, setDownloadAlerts } from '../lib/downloadAlerts.svelte';
  import { toast } from '../lib/toast.svelte';

  const MAX_INSTANCES = 9;
  let instances = $state<SabInstance[] | null>(null);
  let newDraft = $state<SabInstance | null>(null);
  let error = $state('');
  let tab = $state('');

  // UI-08: one tab per instance (the primary one is marked).
  const tabs = $derived([
    ...(instances ?? []).map((i): [string, string] => [i.id!, i.primary ? `${i.name} ★` : i.name]),
    ...(newDraft ? [['new', 'New SABnzbd'] as [string, string]] : []),
  ]);
  $effect(() => {
    if (tabs.length && !tabs.some(([id]) => id === tab)) tab = tabs[0][0];
  });

  const load = () =>
    get<SabInstance[]>('/api/sabnzbd/instances')
      .then((list) => (instances = list))
      .catch((e) => (error = message(e)));
  load();

  function add() {
    const names = new Set(instances!.map((i) => i.name.toLowerCase()));
    let n = 1;
    while (names.has(`sabnzbd ${n}`)) n++;
    newDraft = { id: null, name: `SABnzbd ${n}`, api_url: '', has_api_key: false, enabled: true, primary: false };
    tab = 'new';
  }
</script>

<div class="page-head">
  <h1>SABnzbd</h1>
  <!-- UI-39 -->
  <label class="check small"><input type="checkbox" checked={downloadAlerts.on}
    onchange={async (e) => { const box = e.currentTarget; const why = await setDownloadAlerts(box.checked); if (why) { box.checked = false; toast(why, false); } }} />
    Notify me in this browser when a download finishes</label>
  {#if instances && !newDraft}
    {#if instances.length < MAX_INSTANCES}
      <button class="primary" onclick={add}>Add SABnzbd</button>
    {:else}
      <p class="muted small">SABnzbd has the maximum of {MAX_INSTANCES} instances.</p>
    {/if}
  {/if}
</div>

{#if error}
  <LoadError text={error} />
{:else if instances === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {#if instances.length === 0 && !newDraft}
    <p class="muted">SABnzbd is not configured. Add an instance to see its download queue on Home.</p>
  {:else}
    <Tabs {tabs} bind:active={tab} label="SABnzbd instances" />
  {/if}

  <!-- Panels are hidden, not removed, so unsaved edits survive switching tabs. -->
  {#each instances as instance (instance.id)}
    <div role="tabpanel" id={`panel-${instance.id}`} aria-labelledby={`tab-${instance.id}`} hidden={tab !== instance.id}>
      <SabnzbdCard {instance}
        onsaved={(s) => (instances = instances!.map((i) => (i.id === s.id ? s : i)))}
        onremoved={load}
        onprimary={load} />
    </div>
  {/each}

  {#if newDraft}
    <div role="tabpanel" id="panel-new" aria-labelledby="tab-new" hidden={tab !== 'new'}>
      <SabnzbdCard instance={newDraft}
        onsaved={(s) => {
          instances = [...instances!, s];
          newDraft = null;
          tab = s.id!;
        }}
        onremoved={() => (newDraft = null)}
        onprimary={load} />
    </div>
  {/if}
{/if}

<RefreshForm id="sabnzbd" fields={[
  ['sabnzbd_queue_refresh', 'Queue', 'The download queue on the Home card.'],
  ['sabnzbd_stats_refresh', 'Download totals', 'Today, this week, this month and all time, on the Home card.'],
  ['sabnzbd_history_refresh', 'History', 'The History tab of the Home card, while it is open.'],
]} />
