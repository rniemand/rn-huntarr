<script lang="ts">
  import { player } from '../lib/player.svelte';
  import PlayerBar from '../components/PlayerBar.svelte';
  import SavedList from '../components/SavedList.svelte';
  import Toasts from '../components/Toasts.svelte';

  // PLAY-42: the whole app while RnHuntarr is out of reach and songs are on this device. Once it answers the app opens, but not in the middle of a song.
  let back = $state(false);
  $effect(() => {
    const t = setInterval(async () => { back = await fetch('/api/auth/mode', { credentials: 'same-origin' }).then((r) => r.ok, () => false); }, 5000);
    return () => clearInterval(t);
  });
  $effect(() => { if (back && player.paused) location.reload(); });
</script>

<main class="away">
  <h1>On this device</h1>
  {#if back}<p role="status">RnHuntarr is back. <button type="button" class="link" onclick={() => location.reload()}>Open it</button> (the music stops)</p>
  {:else}<p class="muted" role="status">Can't reach RnHuntarr. The songs you saved play without it.</p>{/if}
  <PlayerBar />
  <SavedList away />
</main>
<Toasts />

<style>
  .away { max-width: 60rem; margin: 0 auto; padding: calc(1.25rem + env(safe-area-inset-top)) calc(1rem + env(safe-area-inset-right)) calc(7rem + env(safe-area-inset-bottom)) calc(1rem + env(safe-area-inset-left)); }
</style>
