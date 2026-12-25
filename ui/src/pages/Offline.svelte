<script lang="ts">
  import { player } from '../lib/player.svelte';
  import PlayerBar from '../components/PlayerBar.svelte';
  import SavedList from '../components/SavedList.svelte';
  import SavedVideos from '../components/media/SavedVideos.svelte';
  import { savedSongs } from '../lib/offline.svelte';
  import { savedVideos } from '../lib/savedVideos.svelte';
  import Toasts from '../components/Toasts.svelte';

  // PLAY-42: the whole app while RnHuntarr is out of reach and songs or videos (MEDIA-75) are on this device. Once it answers the app opens, but not in the middle of one.
  let back = $state(false);
  $effect(() => {
    const t = setInterval(async () => { back = await fetch('/api/auth/mode', { credentials: 'same-origin' }).then((r) => r.ok, () => false); }, 5000);
    return () => clearInterval(t);
  });
  $effect(() => { if (back && player.paused && !document.querySelector('dialog[open]')) location.reload(); });
</script>

<main class="away">
  <h1>On this device</h1>
  {#if back}<p role="status">RnHuntarr is back. <button type="button" class="link" onclick={() => location.reload()}>Open it</button> (what plays stops)</p>
  {:else}<p class="muted" role="status">Can't reach RnHuntarr. What you saved plays without it.</p>{/if}
  <PlayerBar />
  {#if savedVideos().length}<h2>Videos</h2><SavedVideos away />{/if}
  {#if savedSongs().length}{#if savedVideos().length}<h2>Songs</h2>{/if}<SavedList away />{/if}
</main>
<Toasts />

<style>
  .away { max-width: 60rem; margin: 0 auto; padding: calc(1.25rem + env(safe-area-inset-top)) calc(1rem + env(safe-area-inset-right)) calc(7rem + env(safe-area-inset-bottom)) calc(1rem + env(safe-area-inset-left)); }
</style>
