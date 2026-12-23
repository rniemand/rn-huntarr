<script lang="ts">
  import LoadError from '../components/LoadError.svelte';
  import { onDestroy, untrack } from 'svelte';
  import { get, message } from '../lib/api';
  import { poller } from '../lib/poll';
  import { every } from '../lib/refresh.svelte';
  import {
    appTitles, pickSearch, type AppName, type Instance, type InstanceDraft, type InstanceStatus, type SearchSettings,
  } from '../lib/settings';
  import DefaultsForm from '../components/DefaultsForm.svelte';
  import RefreshForm from '../components/RefreshForm.svelte';
  import InstanceCard from '../components/InstanceCard.svelte';
  import Tabs from '../components/Tabs.svelte';
  import * as icons from '../lib/icons';

  // UI-02: app defaults plus one card per instance (CFG-04: at most 9). UI-08: one tab per instance, then App defaults.
  const MAX_INSTANCES = 9;
  let { app }: { app: AppName } = $props();

  let defaults = $state<SearchSettings | null>(null);
  let instances = $state<InstanceDraft[]>([]);
  let statuses = $state<Record<string, InstanceStatus>>({});
  let error = $state('');
  let copyFrom = $state('defaults');
  let newDraft = $state<InstanceDraft | null>(null);
  let tab = $state('');

  const tabs = $derived([
    ...instances.map((i): [string, string] => [i.id!, i.primary ? `${i.name} ★` : i.name]),
    ...(newDraft ? [['new', 'New instance'] as [string, string]] : []),
    ['defaults', 'App defaults'] as [string, string],
    ['refresh', 'Refresh'] as [string, string],
  ]);
  // Fall back to the first tab when the open one goes away (first load, a removed instance).
  $effect(() => {
    if (!tabs.some(([id]) => id === tab)) tab = tabs[0][0];
  });

  async function load() {
    try {
      [defaults, instances] = await Promise.all([
        get<SearchSettings>(`/api/apps/${app}/defaults`),
        get<Instance[]>(`/api/apps/${app}/instances`),
      ]);
      tab = instances[0]?.id ?? 'defaults';
      await refreshStatus();
    } catch (e) {
      error = message(e);
    }
  }

  async function refreshStatus() {
    const all = await get<InstanceStatus[]>('/api/status');
    statuses = Object.fromEntries(all.filter((s) => s.app === app).map((s) => [s.instance_id, s]));
  }

  load();
  const statusPoll = poller(refreshStatus, every(untrack(() => `${app}_status_refresh` as const)));
  statusPoll.run();
  onDestroy(statusPoll.start());

  function add() {
    const source = copyFrom === 'defaults' ? defaults! : instances.find((i) => i.id === copyFrom)!;
    const names = new Set(instances.map((i) => i.name.toLowerCase()));
    let n = 1;
    while (names.has(`${appTitles[app]} ${n}`.toLowerCase())) n++;
    newDraft = {
      ...(pickSearch(source) as SearchSettings),
      app,
      id: null,
      name: `${appTitles[app]} ${n}`,
      api_url: '',
      has_api_key: false,
      enabled: true,
      import_path: null,
      quality_profile_id: null,
      only_tag_id: null,
      skip_tag_id: null,
      primary: false,
    };
    tab = 'new';
  }

  function saved(instance: Instance, wasNew: boolean) {
    if (wasNew) {
      instances = [...instances, instance];
      newDraft = null;
      tab = instance.id!;
    } else {
      instances = instances.map((i) => (i.id === instance.id ? instance : i));
    }
    setTimeout(() => refreshStatus().catch(() => {}), 1000);
  }
</script>

<div class="page-head">
  <h1>{appTitles[app]}</h1>
  {#if defaults !== null && !newDraft}
    {#if instances.length < MAX_INSTANCES}
      <div class="actions">
        <label class="inline">
          <span class="muted small">settings from</span>
          <select bind:value={copyFrom}>
            <option value="defaults">App defaults</option>
            {#each instances as i (i.id)}<option value={i.id}>{i.name}</option>{/each}
          </select>
        </label>
        <button class="primary" onclick={add}>Add instance</button>
      </div>
    {:else}
      <p class="muted small">{appTitles[app]} has the maximum of {MAX_INSTANCES} instances.</p>
    {/if}
  {/if}
</div>

{#if error}
  <LoadError text={error} />
{:else if defaults === null}
  <div class="skeleton" role="status" aria-label="Loading"></div>
{:else}
  {#if instances.length === 0 && !newDraft}
    <p class="muted">{appTitles[app]} is not configured. Add an instance to start hunting.</p>
  {/if}

  <Tabs {tabs} bind:active={tab} label={`${appTitles[app]} instances`} icons={{ refresh: icons.refresh }} />
  <!-- Panels are hidden, not removed, so unsaved edits survive switching tabs. -->
  {#each instances as instance (instance.id)}
    <div role="tabpanel" id={`panel-${instance.id}`} aria-labelledby={`tab-${instance.id}`} hidden={tab !== instance.id}>
      <InstanceCard {app} {instance} status={statuses[instance.id!] ?? null}
        onsaved={(i) => saved(i, false)}
        onprimary={() => (instances = instances.map((x) => ({ ...x, primary: x.id === instance.id })))}
        onremoved={() => {
          instances = instances.filter((x) => x.id !== instance.id);
          // Removing the primary hands the flag to another instance (HOME-01).
          if (instance.primary) get<Instance[]>(`/api/apps/${app}/instances`).then((list) => (instances = list)).catch(() => {});
        }} />
    </div>
  {/each}

  {#if newDraft}
    <div role="tabpanel" id="panel-new" aria-labelledby="tab-new" hidden={tab !== 'new'}>
      <InstanceCard {app} instance={newDraft} onsaved={(i) => saved(i, true)} onremoved={() => (newDraft = null)} />
    </div>
  {/if}

  <div role="tabpanel" id="panel-defaults" aria-labelledby="tab-defaults" hidden={tab !== 'defaults'}>
    <DefaultsForm {app} bind:defaults />
  </div>

  <div role="tabpanel" id="panel-refresh" aria-labelledby="tab-refresh" hidden={tab !== 'refresh'}>
    <RefreshForm id={app} fields={[
      [`${app}_status_refresh`, 'Status', `The ${appTitles[app]} card on Home and the instance status here. Home loads every app's status in one call, so it uses the shortest app's interval.`],
      [`${app}_stats_refresh`, 'Library counts', `Missing, upgrades and upcoming on the Home card. Loaded in one call for every app, like the status.`],
      [`${app}_queue_refresh`, 'Download queue', `The download queue on the Home card's Overview tab.`],
    ]} />
  </div>
{/if}
