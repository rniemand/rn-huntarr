<script lang="ts">
  import { message } from '../lib/api';
  import * as icons from '../lib/icons';
  import { canSave, dropList, isKept, isSaved, keepList, offline, removeSongs, saveSongs } from '../lib/offline.svelte';
  import type { QueueItem } from '../lib/player.svelte';
  import { songCount } from '../lib/playlists.svelte';
  import { toast } from '../lib/toast.svelte';
  import IconButton from './IconButton.svelte';

  // PLAY-42: keeps these songs on this device, or takes them off once all of them are. Not there where the browser can't (http).
  // PLAY-44: list: a playlist's id (0: the liked songs), which then stays up to date.
  let { songs, name, plain = false, list }: { songs: () => QueueItem[]; name: string; plain?: boolean; list?: number } = $props();
  const playable = $derived(songs().filter((s) => s.trackFileId > 0));
  const all = $derived(list === undefined ? playable.length > 0 && playable.every(isSaved) : isKept(list));
  async function run() {
    try {
      if (list !== undefined && !all) {
        const saved = await keepList(list);
        toast(`Saved ${songCount(saved)} on this device. ${name[0].toUpperCase()}${name.slice(1)} stay${name.startsWith('the') ? '' : 's'} up to date here: what is added or removed later follows. See My Songs, On this device.`);
      } else if (all) {
        await (list === undefined ? removeSongs(playable) : dropList(list));
        toast(`Removed ${name} from this device.`);
      } else toast(`Saved ${songCount(await saveSongs(playable))} on this device. They are under My Songs, On this device.`);
    } catch (e) {
      toast(message(e), false);
    }
  }
</script>

{#if canSave && (playable.length || all)}
  <IconButton labelled={!plain} {plain} icon={all ? icons.onDevice : icons.toDevice} on={all} busy={!!offline.busy} onclick={run} text={offline.busy ? `Saving ${offline.busy.done + 1} of ${offline.busy.of}` : all ? 'On this device' : 'Save on this device'}
    label={all ? `Remove ${name} from this device` : `Save ${name} on this device, to play without a connection`} />
{/if}
