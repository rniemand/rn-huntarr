<script lang="ts">
  import { message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { canSave, isSaved, offline, removeSongs, saveSongs } from '../lib/offline.svelte';
  import type { QueueItem } from '../lib/player.svelte';
  import { songCount } from '../lib/playlists.svelte';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';

  // PLAY-42: keeps these songs on this device, or takes them off once all of them are. Not there where the browser can't (http).
  let { songs, name, plain = false }: { songs: () => QueueItem[]; name: string; plain?: boolean } = $props();
  const playable = $derived(songs().filter((s) => s.trackFileId > 0));
  const all = $derived(playable.length > 0 && playable.every(isSaved));
  async function run() {
    try {
      if (all) {
        await removeSongs(playable);
        toast(`Removed ${name} from this device.`);
      } else toast(`Saved ${songCount(await saveSongs(playable))} on this device. They are under My Songs, On this device.`);
    } catch (e) {
      toast(message(e), false);
    }
  }
</script>

{#if canSave && playable.length}
  <IconButton labelled={!plain} {plain} icon={all ? icons.onDevice : icons.toDevice} on={all} busy={!!offline.busy} onclick={run} text={offline.busy ? `Saving ${offline.busy.done + 1} of ${offline.busy.of}` : all ? 'On this device' : 'Save on this device'}
    label={all ? `Remove ${name} from this device` : `Save ${name} on this device, to play without a connection`} />
{/if}
