<script lang="ts">
  import { get, message } from '../lib/api';
  import type { SabInstance } from '../lib/sabnzbd';
  import SabnzbdCard from '../components/SabnzbdCard.svelte';

  const MAX_INSTANCES = 9;
  let instances = $state<SabInstance[] | null>(null);
  let newDraft = $state<SabInstance | null>(null);
  let error = $state('');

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
  }
</script>

<h1>SABnzbd</h1>

{#if error}
  <p class="error">{error}</p>
{:else if instances === null}
  <p class="muted">Loading…</p>
{:else}
  {#if instances.length === 0 && !newDraft}
    <p class="muted">SABnzbd is not configured. Add an instance to see its download queue on Home.</p>
  {/if}

  {#each instances as instance (instance.id)}
    <SabnzbdCard {instance}
      onsaved={(s) => (instances = instances!.map((i) => (i.id === s.id ? s : i)))}
      onremoved={load}
      onprimary={load} />
  {/each}

  {#if newDraft}
    <SabnzbdCard instance={newDraft}
      onsaved={(s) => {
        instances = [...instances!, s];
        newDraft = null;
      }}
      onremoved={() => (newDraft = null)}
      onprimary={load} />
  {:else if instances.length < MAX_INSTANCES}
    <div class="actions add"><button class="primary" onclick={add}>Add SABnzbd</button></div>
  {:else}
    <p class="muted small">SABnzbd has the maximum of {MAX_INSTANCES} instances.</p>
  {/if}
{/if}
