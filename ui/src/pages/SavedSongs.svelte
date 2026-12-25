<script lang="ts">
  import { canSave, offline, savedSongs, stopSaving } from '../lib/offline.svelte';
  import SavedList from '../components/SavedList.svelte';

  // PLAY-42: My Songs, On this device.
</script>

<h2>On this device</h2>
{#if offline.busy}<p role="status">Saving {offline.busy.done + 1} of {offline.busy.of}… Keep RnHuntarr open. <button type="button" class="link" onclick={stopSaving}>Stop</button></p>{/if}
{#if !canSave}
  <p class="muted">Songs can be saved on a device to play without a connection, but only when RnHuntarr is opened at an https address, and in a browser that can keep them.</p>
{:else if savedSongs().length}
  <SavedList />
{:else}
  <p class="muted">Nothing yet. Press Save on this device on an album or playlist, or in a song's menu. Those songs then play without a connection too: open RnHuntarr as always.</p>
{/if}
