<script lang="ts">
  import { message, put } from '../lib/api';
  import * as icons from '../lib/icons';
  import { pickPage } from '../lib/pick';
  import type { Picker } from '../lib/pick.svelte';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';
  import QualityProfile from './QualityProfile.svelte';
  import Count from './Count.svelte';
  import { formatCount } from '../lib/count';

  // LIB-68: the bar shown while selecting in a library: changes the ticked shows, movies or artists together.
  let { picker, id, app, noun, url, items, reload }: {
    picker: Picker; id: string; app: 'Sonarr' | 'Radarr' | 'Lidarr'; noun: string;
    /** Their API path; its `/edit` takes the change. */
    url: string;
    /** What the gallery shows: only these count as ticked. */
    items: { id: number; monitored: boolean; quality_profile_id: number }[];
    reload: () => Promise<unknown>;
  } = $props();

  const picked = $derived(items.filter((i) => picker.ids.has(i.id)));
  const count = (n: number) => `${formatCount(n)} ${noun}${n === 1 ? '' : 's'}`;
  const profile = $derived(picked.length && picked.every((i) => i.quality_profile_id === picked[0].quality_profile_id) ? picked[0].quality_profile_id : 0);
  const all = $derived(items.length > 0 && picked.length === items.length);
  let busy = $state(false);
  let choosing = $state(false);
  let height = $state(0);
  $effect(() => { // so a jump by letter stops below the bar (Scrubber)
    document.documentElement.style.setProperty('--bulk-height', `${picker.on ? height : 0}px`);
    return () => document.documentElement.style.removeProperty('--bulk-height');
  });

  /** Reads the library again even when the change failed: some of a large selection may have changed. */
  async function edit(change: { monitored: boolean } | { quality_profile_id: number }) {
    busy = true;
    try {
      await put(`${url}/edit`, { ids: picked.map((i) => i.id), ...change });
    } finally {
      await reload().catch((e) => toast(message(e), false));
      busy = false;
    }
  }
  async function monitor(monitored: boolean) {
    const n = picked.length;
    try {
      await edit({ monitored });
      toast(`${count(n)} ${n === 1 ? 'is' : 'are'} now ${monitored ? 'monitored' : 'unmonitored'}.`);
    } catch (e) {
      toast(message(e), false);
    }
  }
</script>

{#if picker.on}
  <div class="bulk edit" bind:offsetHeight={height} role="toolbar" aria-label={`Selected ${noun}s`}>
    <strong class="small" role="status"><Count n={picked.length} /> selected</strong>
    <button type="button" class="link small" disabled={busy || !items.length} onclick={() => (picker.ids = pickPage(picker.ids, items.map((i) => i.id)))}>{all ? 'Select none' : 'Select all'}</button>
    <IconButton labelled icon={icons.monitored} text="Monitor" label={`Monitor the selected ${noun}s`} disabled={busy || picked.every((i) => i.monitored)} onclick={() => monitor(true)} />
    <IconButton labelled icon={icons.unmonitored} text="Unmonitor" label={`Stop monitoring the selected ${noun}s`} disabled={busy || !picked.some((i) => i.monitored)} onclick={() => monitor(false)} />
    <IconButton labelled icon={icons.quality} text="Change quality" label={`Change the selected ${noun}s' quality profile`} disabled={busy || !picked.length} onclick={() => (choosing = true)} />
    {#if busy}<span class="muted small" role="status">Saving…</span>{/if}
    <button type="button" class="link small" disabled={busy} onclick={() => picker.toggle()}>Done</button>
  </div>
  <QualityProfile {id} {app} {noun} name={count(picked.length)} current={profile} reload={async () => {}} bind:open={choosing}
    save={(p) => edit({ quality_profile_id: p })} />
{/if}

<style>
  /* in view while the gallery scrolls: under the player, over the tiles and the letter bar */
  .edit { position: sticky; top: calc(var(--topbar-height, 0px) + var(--player-height, 0px) + 0.25rem); z-index: 6; margin-bottom: 1rem; }
</style>
