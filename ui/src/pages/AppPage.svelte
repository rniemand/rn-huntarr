<script lang="ts">
  import { onDestroy } from 'svelte';
  import { get, message } from '../lib/api';
  import {
    appTitles, pickSearch, type AppName, type Instance, type InstanceDraft, type InstanceStatus, type SearchSettings,
  } from '../lib/settings';
  import DefaultsForm from '../components/DefaultsForm.svelte';
  import InstanceCard from '../components/InstanceCard.svelte';

  // UI-02: app defaults plus one card per instance (CFG-04: at most 9).
  const MAX_INSTANCES = 9;
  let { app }: { app: AppName } = $props();

  let defaults = $state<SearchSettings | null>(null);
  let instances = $state<InstanceDraft[]>([]);
  let statuses = $state<Record<string, InstanceStatus>>({});
  let error = $state('');
  let copyFrom = $state('defaults');
  let newDraft = $state<InstanceDraft | null>(null);

  async function load() {
    try {
      [defaults, instances] = await Promise.all([
        get<SearchSettings>(`/api/apps/${app}/defaults`),
        get<Instance[]>(`/api/apps/${app}/instances`),
      ]);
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
  const timer = setInterval(() => refreshStatus().catch(() => {}), 5000);
  onDestroy(() => clearInterval(timer));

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
    };
  }

  function saved(instance: Instance, wasNew: boolean) {
    if (wasNew) {
      instances = [...instances, instance];
      newDraft = null;
    } else {
      instances = instances.map((i) => (i.id === instance.id ? instance : i));
    }
    setTimeout(() => refreshStatus().catch(() => {}), 1000);
  }
</script>

<h1>{appTitles[app]}</h1>

{#if error}
  <p class="error">{error}</p>
{:else if defaults === null}
  <p class="muted">Loading…</p>
{:else}
  <DefaultsForm {app} bind:defaults />

  {#if instances.length === 0 && !newDraft}
    <p class="muted">{appTitles[app]} is not configured. Add an instance to start hunting.</p>
  {/if}

  {#each instances as instance (instance.id)}
    <InstanceCard {app} {instance} status={statuses[instance.id!] ?? null}
      onsaved={(i) => saved(i, false)}
      onremoved={() => (instances = instances.filter((x) => x.id !== instance.id))} />
  {/each}

  {#if newDraft}
    <InstanceCard {app} instance={newDraft} onsaved={(i) => saved(i, true)} onremoved={() => (newDraft = null)} />
  {:else if instances.length < MAX_INSTANCES}
    <div class="actions add">
      <button class="primary" onclick={add}>Add instance</button>
      <label class="inline">
        <span class="muted small">settings from</span>
        <select bind:value={copyFrom}>
          <option value="defaults">App defaults</option>
          {#each instances as i (i.id)}<option value={i.id}>{i.name}</option>{/each}
        </select>
      </label>
    </div>
  {:else}
    <p class="muted small">{appTitles[app]} has the maximum of {MAX_INSTANCES} instances.</p>
  {/if}
{/if}
