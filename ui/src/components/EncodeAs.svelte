<script lang="ts">
  import { untrack } from 'svelte';
  import { get, message, post } from '../lib/api';
  import { toast } from '../lib/toast.svelte';
  import { toastQueued } from '../lib/encoding.svelte';
  import Modal from './Modal.svelte';
  import LoadError from './LoadError.svelte';

  // VENC-18: encode a movie as an extra version, with a HandBrake preset picked here.
  let { open = $bindable(false), title, url, taken, onqueued }: {
    open?: boolean; title: string;
    /** The movie file's API path; its `/encode` takes the preset. */
    url: string;
    /** Presets this movie already has a version of, or has queued: [preset, why it can't be picked]. */
    taken: Map<string, string>;
    onqueued: () => Promise<unknown>;
  } = $props();

  interface Preset { category: string; name: string; description: string; available: boolean }
  let presets = $state<Preset[] | null>(null);
  let picked = $state('');
  let error = $state('');
  let busy = $state(false);
  const usable = $derived((presets ?? []).filter((p) => p.available)); // VENC-13: only what this machine can encode
  const description = $derived(presets?.find((p) => p.name === picked)?.description);
  $effect(() => { if (open) untrack(load); });

  async function load() {
    [picked, error] = ['', ''];
    try {
      presets = (await get<{ presets: Preset[] }>('/api/encoding/status')).presets;
      if (!presets.length) error = "HandBrakeCLI isn't installed, so files can't be encoded.";
    } catch (e) {
      error = message(e);
    }
  }
  async function queue(event: SubmitEvent) {
    event.preventDefault();
    busy = true;
    error = '';
    try {
      const r = await post<{ queued: number }>(`${url}/encode?preset=${encodeURIComponent(picked)}`);
      toastQueued(r.queued, `Queued ${title} to encode as ${picked}.`, `Nothing to encode: ${title} already has a ${picked} version, or it is queued.`);
      open = false;
      onqueued().catch((e) => toast(message(e), false));
    } catch (e) {
      error = message(e);
    } finally {
      busy = false;
    }
  }
</script>

<Modal bind:open title="Encode as">
  <form onsubmit={queue}>
    {#if presets?.length}
      <label>Preset for {title}
        <select bind:value={picked} disabled={busy} required>
          <option value="" disabled>Choose a preset</option>
          {#each new Set(usable.map((p) => p.category)) as category (category)}
            <optgroup label={category}>
              {#each usable.filter((p) => p.category === category) as p (p.name)}<option value={p.name} disabled={taken.has(p.name)}>{p.name}{taken.has(p.name) ? ` (${taken.get(p.name)})` : ''}</option>{/each}
            </optgroup>
          {/each}
        </select>
      </label>
      {#if description}<p class="small">{description}</p>{/if}
      <p class="muted small">Adds a version beside the movie's other encoded files, named after the preset. The original and the other versions stay, and this one is kept even if it's bigger than the original.</p>
    {:else if !error}<p class="muted small" role="status">Loading…</p>{/if}
    {#if error && !presets}<LoadError small text={error} retry={load} />{:else if error}<p class="error small" role="alert">{error}</p>{/if}
    <div class="actions">
      <button type="button" onclick={() => (open = false)}>Cancel</button>
      <button class="primary" disabled={busy || !picked}>Queue encode</button>
    </div>
  </form>
</Modal>
